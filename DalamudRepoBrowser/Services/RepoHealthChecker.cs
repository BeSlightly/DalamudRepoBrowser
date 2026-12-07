using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using DalamudRepoBrowser.Models;
using Newtonsoft.Json.Linq;

namespace DalamudRepoBrowser.Services;

/// <summary>
/// Probes configured custom Dalamud repositories in parallel to verify reachability,
/// manifest validity, API compatibility, latency, and duplicate URLs.
/// </summary>
internal sealed class RepoHealthChecker : IDisposable
{
    private readonly IPluginLog log;
    private readonly HttpClient httpClient;
    private readonly ConcurrentDictionary<string, RepoHealthResult> results = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? activeCts;
    private int checkedCount;
    private int totalCount;
    private int running;

    public RepoHealthChecker(IPluginLog log)
    {
        this.log = log;
        httpClient = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        })
        {
            Timeout = TimeSpan.FromSeconds(12),
        };
        var asmVer = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "4.0.0";
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"DalamudRepoBrowser-HealthCheck/{asmVer}");
    }

    public bool IsRunning => Volatile.Read(ref running) != 0;
    public int CheckedCount => Volatile.Read(ref checkedCount);
    public int TotalCount => Volatile.Read(ref totalCount);
    public bool HasResults => !results.IsEmpty;

    public bool TryGetResult(string url, out RepoHealthResult? result)
    {
        return results.TryGetValue(url.Trim(), out result);
    }

    public int CountIssues(IEnumerable<ConfiguredRepoSnapshot> configuredRepos)
    {
        var issues = 0;
        foreach (var repo in configuredRepos)
        {
            if (!repo.IsEnabled)
            {
                continue;
            }

            if (results.TryGetValue(repo.Url, out var r) && r.Status is RepoHealthStatus.Error or RepoHealthStatus.Warning)
            {
                issues++;
            }
            else if (string.Equals(repo.DalamudState, "Fail", StringComparison.OrdinalIgnoreCase))
            {
                issues++;
            }
        }

        return issues;
    }

    /// <summary>
    /// Starts an asynchronous health check across all provided repositories.
    /// </summary>
    public void StartCheck(IReadOnlyList<ConfiguredRepoSnapshot> repos, int currentApiLevel)
    {
        Cancel();

        if (repos.Count == 0)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        activeCts = cts;
        Interlocked.Exchange(ref running, 1);
        Interlocked.Exchange(ref checkedCount, 0);
        Interlocked.Exchange(ref totalCount, repos.Count);

        // Identify duplicate normalized URLs up front
        var normCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var repo in repos)
        {
            normCounts[repo.NormalizedUrl] = normCounts.GetValueOrDefault(repo.NormalizedUrl) + 1;
        }

        foreach (var repo in repos)
        {
            var isDup = normCounts.GetValueOrDefault(repo.NormalizedUrl) > 1;
            results[repo.Url] = new RepoHealthResult(
                repo.Url,
                RepoHealthStatus.Checking,
                0,
                0,
                0,
                0,
                "Checking...",
                isDup,
                DateTimeOffset.UtcNow);
        }

        _ = Task.Run(async () =>
        {
            using var gate = new SemaphoreSlim(6, 6);
            try
            {
                var tasks = repos.Select(async repo =>
                {
                    await gate.WaitAsync(cts.Token).ConfigureAwait(false);
                    try
                    {
                        var isDup = normCounts.GetValueOrDefault(repo.NormalizedUrl) > 1;
                        var result = await CheckSingleAsync(repo.Url, currentApiLevel, isDup, cts.Token).ConfigureAwait(false);
                        results[repo.Url] = result;
                    }
                    finally
                    {
                        Interlocked.Increment(ref checkedCount);
                        gate.Release();
                    }
                });

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                log.Debug("Repository health check cancelled.");
            }
            catch (Exception ex)
            {
                log.Error(ex, "Repository health check failed unexpectedly.");
            }
            finally
            {
                Interlocked.Exchange(ref running, 0);
            }
        });
    }

    public void Cancel()
    {
        var old = Interlocked.Exchange(ref activeCts, null);
        if (old is not null)
        {
            try
            {
                old.Cancel();
            }
            catch
            {
            }

            old.Dispose();
        }

        Interlocked.Exchange(ref running, 0);
    }

    public void Clear()
    {
        Cancel();
        results.Clear();
    }

    public void Dispose()
    {
        Cancel();
        httpClient.Dispose();
    }

    private async Task<RepoHealthResult> CheckSingleAsync(
        string url,
        int currentApiLevel,
        bool isDuplicate,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            sw.Stop();

            var statusCode = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                return new RepoHealthResult(
                    url,
                    RepoHealthStatus.Error,
                    statusCode,
                    sw.ElapsedMilliseconds,
                    0,
                    0,
                    $"HTTP {statusCode} ({response.ReasonPhrase ?? "Error"})",
                    isDuplicate,
                    DateTimeOffset.UtcNow);
            }

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            JToken token;
            try
            {
                token = JToken.Parse(body);
            }
            catch
            {
                return new RepoHealthResult(
                    url,
                    RepoHealthStatus.Error,
                    statusCode,
                    sw.ElapsedMilliseconds,
                    0,
                    0,
                    "Invalid JSON payload",
                    isDuplicate,
                    DateTimeOffset.UtcNow);
            }

            if (token is not JArray pluginsArray)
            {
                return new RepoHealthResult(
                    url,
                    RepoHealthStatus.Error,
                    statusCode,
                    sw.ElapsedMilliseconds,
                    0,
                    0,
                    "Manifest is not a JSON array",
                    isDuplicate,
                    DateTimeOffset.UtcNow);
            }

            var total = pluginsArray.Count;
            var compatible = 0;
            foreach (var item in pluginsArray)
            {
                if (item is not JObject obj)
                {
                    continue;
                }

                var api = obj.Value<int?>("DalamudApiLevel") ?? 0;
                var testApi = obj.Value<int?>("TestingDalamudApiLevel") ?? 0;
                if (currentApiLevel <= 0 || api == currentApiLevel || testApi == currentApiLevel)
                {
                    compatible++;
                }
            }

            if (total == 0)
            {
                return new RepoHealthResult(
                    url,
                    RepoHealthStatus.Warning,
                    statusCode,
                    sw.ElapsedMilliseconds,
                    0,
                    0,
                    "Empty repository (0 plugins)",
                    isDuplicate,
                    DateTimeOffset.UtcNow);
            }

            if (currentApiLevel > 0 && compatible == 0)
            {
                return new RepoHealthResult(
                    url,
                    RepoHealthStatus.Warning,
                    statusCode,
                    sw.ElapsedMilliseconds,
                    total,
                    0,
                    $"No API {currentApiLevel} plugins ({total} outdated)",
                    isDuplicate,
                    DateTimeOffset.UtcNow);
            }

            if (isDuplicate)
            {
                return new RepoHealthResult(
                    url,
                    RepoHealthStatus.Warning,
                    statusCode,
                    sw.ElapsedMilliseconds,
                    total,
                    compatible,
                    $"Duplicate URL ({compatible}/{total} API {currentApiLevel})",
                    true,
                    DateTimeOffset.UtcNow);
            }

            return new RepoHealthResult(
                url,
                RepoHealthStatus.Healthy,
                statusCode,
                sw.ElapsedMilliseconds,
                total,
                compatible,
                $"Healthy ({compatible}/{total} API {currentApiLevel}, {sw.ElapsedMilliseconds}ms)",
                false,
                DateTimeOffset.UtcNow);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new RepoHealthResult(
                url,
                RepoHealthStatus.Error,
                0,
                sw.ElapsedMilliseconds,
                0,
                0,
                "Request timed out",
                isDuplicate,
                DateTimeOffset.UtcNow);
        }
        catch (HttpRequestException ex)
        {
            sw.Stop();
            var code = ex.StatusCode.HasValue ? (int)ex.StatusCode.Value : 0;
            return new RepoHealthResult(
                url,
                RepoHealthStatus.Error,
                code,
                sw.ElapsedMilliseconds,
                0,
                0,
                code > 0 ? $"HTTP {code}" : $"Connection error: {ex.Message}",
                isDuplicate,
                DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new RepoHealthResult(
                url,
                RepoHealthStatus.Error,
                0,
                sw.ElapsedMilliseconds,
                0,
                0,
                ex.Message,
                isDuplicate,
                DateTimeOffset.UtcNow);
        }
    }
}
