using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DalamudRepoBrowser.Config;
using DalamudRepoBrowser.Models;
using Newtonsoft.Json.Linq;

namespace DalamudRepoBrowser.Services;

/// <summary>
/// Loads, caches, indexes, and sorts the Aetherfeed v2 plugin catalog.
/// </summary>
internal sealed class CatalogService : IDisposable
{
    private const long CacheTtlMilliseconds = 21600000; // 6 hours
    private const long UpdateIntervalSeconds = 21600; // 6 hours
    private const long RemoteCheckCooldownMs = 300000; // 5 minutes between remote-schedule checks

    public const string CatalogV2Url = "https://raw.githubusercontent.com/Aetherfeed/aetherfeed.github.io/refs/heads/main/public/data/v2/catalog.json";
    public const string PriorityReposUrl = "https://raw.githubusercontent.com/Aetherfeed/aetherfeed.github.io/refs/heads/main/public/data/priority-repos.json";

    private static readonly IReadOnlyList<string> DefaultAvailableLanguages =
        ["en", "zh", "ja", "fr", "de", "ko", "ru", "es", "pt", "th", "tr", "vi"];

    private readonly Configuration config;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;
    private readonly HttpClient httpClient;

    private IReadOnlyList<RepoInfo> repos = Array.Empty<RepoInfo>();
    private IReadOnlyList<PluginInfo> allPlugins = Array.Empty<PluginInfo>();
    private IReadOnlyDictionary<string, RepoInfo> repoByNormalizedUrl =
        new Dictionary<string, RepoInfo>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, PluginInfo> pluginByInternalName =
        new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, IReadOnlyList<PluginInfo>> pluginsByInternalName =
        new Dictionary<string, IReadOnlyList<PluginInfo>>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> availableLanguages = DefaultAvailableLanguages;
    private volatile HashSet<string> priorityReposSnapshot;

    private int catalogApiLevel;
    private int fetchId;
    private int loading;
    private int catalogVersion;
    private long lastRemoteAttemptMs;
    private volatile string lastCatalogEtag = string.Empty;
    private volatile string lastError = string.Empty;
    private volatile bool usingStaleCache;

    public CatalogService(Configuration config, IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.config = config;
        this.pluginInterface = pluginInterface;
        this.log = log;
        priorityReposSnapshot = new HashSet<string>(config.PriorityRepos, StringComparer.OrdinalIgnoreCase);

        httpClient = new HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
        })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

        var asmVer = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "4.0.0";
        httpClient.DefaultRequestHeaders.Add("Application-Name", "DalamudRepoBrowser");
        httpClient.DefaultRequestHeaders.Add(
            "Application-Version",
            Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? asmVer);
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"DalamudRepoBrowser/{asmVer}");
    }

    public IReadOnlyList<RepoInfo> Repos => repos;
    public IReadOnlyList<PluginInfo> AllPlugins => allPlugins;
    public IReadOnlyList<string> AvailableLanguages => availableLanguages;
    public int CatalogApiLevel => Volatile.Read(ref catalogApiLevel);
    public bool IsLoading => Volatile.Read(ref loading) != 0;
    public int Version => Volatile.Read(ref catalogVersion);
    public string LastError => lastError;
    public bool IsUsingStaleCache => usingStaleCache;

    /// <summary>
    /// Returns true if the in-memory catalog is empty, the local 6-hour cache TTL has elapsed,
    /// or Aetherfeed's scheduled build time has passed (rate-limited to avoid rapid re-checks).
    /// </summary>
    public bool NeedsRefresh()
    {
        if (repos.Count == 0)
        {
            return true;
        }

        if (ShouldFetchCatalog(GetCatalogFilePath(), forceRefresh: false))
        {
            var lastAttempt = Interlocked.Read(ref lastRemoteAttemptMs);
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return lastAttempt == 0 || nowMs >= lastAttempt + RemoteCheckCooldownMs;
        }

        return false;
    }

    public bool TryGetRepo(string? url, out RepoInfo? repo)
    {
        var norm = RepoUrlHelper.NormalizeForCompare(url);
        if (string.IsNullOrEmpty(norm))
        {
            repo = null;
            return false;
        }

        return repoByNormalizedUrl.TryGetValue(norm, out repo);
    }

    public bool TryGetPlugin(string? internalName, out PluginInfo? plugin)
    {
        if (string.IsNullOrEmpty(internalName))
        {
            plugin = null;
            return false;
        }

        return pluginByInternalName.TryGetValue(internalName, out plugin);
    }

    /// <summary>
    /// Looks up a catalog plugin by <paramref name="internalName"/>, preferring an exact match for
    /// <paramref name="repoUrlOrNorm"/> when provided so forks with the same internal name resolve to their own metadata.
    /// </summary>
    public bool TryGetPlugin(string? internalName, string? repoUrlOrNorm, out PluginInfo? plugin, bool allowFallback = true)
    {
        if (string.IsNullOrEmpty(internalName))
        {
            plugin = null;
            return false;
        }

        var targetNorm = RepoUrlHelper.NormalizeForCompare(repoUrlOrNorm);
        if (!string.IsNullOrEmpty(targetNorm) && pluginsByInternalName.TryGetValue(internalName, out var list))
        {
            foreach (var candidate in list)
            {
                if (candidate.ParentRepo is not null
                    && string.Equals(candidate.ParentRepo.NormalizedUrl, targetNorm, StringComparison.OrdinalIgnoreCase))
                {
                    plugin = candidate;
                    return true;
                }
            }
        }

        if (allowFallback)
        {
            return pluginByInternalName.TryGetValue(internalName, out plugin);
        }

        plugin = null;
        return false;
    }

    /// <summary>
    /// Returns every catalog entry sharing the given <paramref name="internalName"/> across repositories
    /// (for fork &amp; multi-repo collision awareness).
    /// </summary>
    public IReadOnlyList<PluginInfo> GetPluginsByInternalName(string? internalName)
    {
        if (string.IsNullOrEmpty(internalName))
        {
            return Array.Empty<PluginInfo>();
        }

        return pluginsByInternalName.TryGetValue(internalName, out var list) ? list : Array.Empty<PluginInfo>();
    }

    public bool IsPriorityRepo(RepoInfo repo)
    {
        var snap = priorityReposSnapshot;
        return snap.Contains(repo.Url)
               || snap.Contains(repo.RawUrl)
               || repo.Tier is "core" or "partner";
    }

    public void Load(bool forceRefresh = false)
    {
        var started = Interlocked.Increment(ref fetchId);
        Interlocked.Exchange(ref loading, 1);
        lastError = string.Empty;

        _ = Task.Run(async () =>
        {
            try
            {
                var pTask = FetchPriorityReposAsync(forceRefresh);
                var cTask = FetchCatalogAsync(started, forceRefresh);
                await Task.WhenAll(pTask, cTask).ConfigureAwait(false);

                if (forceRefresh)
                {
                    if (cTask.Result)
                    {
                        Plugin.NotificationManager.AddNotification(new Notification
                        {
                            Title = "Aetherfeed Browser",
                            Content = $"Aetherfeed catalog updated ({repos.Count} repos, {allPlugins.Count} plugins).",
                            Type = NotificationType.Success,
                        });
                    }
                    else if (!string.IsNullOrEmpty(lastError))
                    {
                        Plugin.NotificationManager.AddNotification(new Notification
                        {
                            Title = "Aetherfeed Browser",
                            Content = lastError,
                            Type = NotificationType.Error,
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                log.Error(ex, "Unexpected error loading Aetherfeed v2 catalog.");
                lastError = ex.Message;
            }
            finally
            {
                if (Volatile.Read(ref fetchId) == started)
                {
                    Interlocked.Exchange(ref loading, 0);
                }
            }
        });
    }

    /// <summary>
    /// Marks all currently loaded repositories as seen in configuration.
    /// </summary>
    public void MarkAllReposSeen()
    {
        var changed = false;
        foreach (var repo in repos)
        {
            if (config.SeenRepos.Add(repo.Url))
            {
                changed = true;
            }
        }

        if (changed)
        {
            config.Save();
        }
    }

    public void Dispose()
    {
        httpClient.Dispose();
    }

    private string GetCatalogFilePath() => Path.Combine(pluginInterface.ConfigDirectory.FullName, "catalog-v2.json");
    private string GetPriorityFilePath() => Path.Combine(pluginInterface.ConfigDirectory.FullName, "priority-repos.json");

    private bool ShouldFetchFile(string path, long lastUpdatedMs, bool forceRefresh)
    {
        if (forceRefresh)
        {
            return true;
        }

        try
        {
            if (!File.Exists(path) || lastUpdatedMs <= 0)
            {
                return true;
            }

            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= lastUpdatedMs + CacheTtlMilliseconds;
        }
        catch
        {
            return true;
        }
    }

    private bool ShouldFetchCatalog(string path, bool forceRefresh)
    {
        if (ShouldFetchFile(path, config.LastUpdatedRepoList, forceRefresh))
        {
            return true;
        }

        var nextRemoteSec = config.NextRemoteRepoListUpdatedUtc;
        if (nextRemoteSec > 0)
        {
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var lastFetchedSec = config.LastUpdatedRepoList / 1000L;
            if (nowSec >= nextRemoteSec && lastFetchedSec < nextRemoteSec)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task WriteFileAtomicAsync(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = path + ".tmp";
        await File.WriteAllTextAsync(tempPath, content).ConfigureAwait(false);
        File.Move(tempPath, path, overwrite: true);
    }

    private async Task<bool> FetchPriorityReposAsync(bool forceRefresh)
    {
        var path = GetPriorityFilePath();
        try
        {
            string data;
            var fetched = false;
            if (ShouldFetchFile(path, config.LastUpdatedPriorityRepos, forceRefresh))
            {
                try
                {
                    data = await httpClient.GetStringAsync(PriorityReposUrl).ConfigureAwait(false);
                    fetched = true;
                }
                catch when (File.Exists(path))
                {
                    data = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                }
            }
            else
            {
                data = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            }

            var array = JArray.Parse(data);
            var nextSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in array)
            {
                var url = item.Value<string>();
                if (!string.IsNullOrWhiteSpace(url))
                {
                    nextSet.Add(url.Trim());
                }
            }

            if (fetched)
            {
                await WriteFileAtomicAsync(path, data).ConfigureAwait(false);
                config.LastUpdatedPriorityRepos = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }

            priorityReposSnapshot = nextSet;
            config.PriorityRepos = new HashSet<string>(nextSet, StringComparer.OrdinalIgnoreCase);
            config.Save();
            return fetched;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Could not fetch priority-repos.json; continuing with catalog tiers.");
            return false;
        }
    }

    private async Task<bool> FetchCatalogAsync(int startedFetch, bool forceRefresh)
    {
        var path = GetCatalogFilePath();
        var fetchedFromNetwork = false;
        try
        {
            string? data = null;
            if (ShouldFetchCatalog(path, forceRefresh))
            {
                Interlocked.Exchange(ref lastRemoteAttemptMs, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                log.Debug($"Fetching Aetherfeed v2 catalog from {CatalogV2Url}");

                using var request = new HttpRequestMessage(HttpMethod.Get, CatalogV2Url);
                var etag = lastCatalogEtag;
                if (!forceRefresh && !string.IsNullOrEmpty(etag) && File.Exists(path))
                {
                    request.Headers.IfNoneMatch.TryParseAdd(etag);
                }

                using var response = await httpClient.SendAsync(request).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotModified && File.Exists(path))
                {
                    config.LastUpdatedRepoList = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    config.Save();
                    usingStaleCache = false;
                    if (repos.Count > 0)
                    {
                        return false;
                    }

                    data = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                }
                else
                {
                    response.EnsureSuccessStatusCode();
                    data = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (response.Headers.ETag is EntityTagHeaderValue newEtag)
                    {
                        lastCatalogEtag = newEtag.ToString();
                    }

                    fetchedFromNetwork = true;
                }
            }
            else
            {
                data = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            }

            if (Volatile.Read(ref fetchId) != startedFetch || data is null)
            {
                return false;
            }

            // Parse and validate BEFORE persisting to disk so a bad response never poisons the cache.
            if (!ParseAndApplyCatalog(data))
            {
                lastError = "Aetherfeed catalog response did not match schema v2.";
                log.Error(lastError);
                if (fetchedFromNetwork)
                {
                    await TryLoadStaleFallbackAsync(path, startedFetch, lastError).ConfigureAwait(false);
                }

                return false;
            }

            if (fetchedFromNetwork)
            {
                await WriteFileAtomicAsync(path, data).ConfigureAwait(false);
                config.LastUpdatedRepoList = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                config.Save();
            }

            usingStaleCache = false;
            lastError = string.Empty;
            Interlocked.Increment(ref catalogVersion);
            return fetchedFromNetwork;
        }
        catch (Exception ex)
        {
            var errMsg = $"Failed to fetch Aetherfeed catalog: {ex.Message}";
            log.Error(ex, "Failed loading Aetherfeed v2 catalog.");
            await TryLoadStaleFallbackAsync(path, startedFetch, errMsg).ConfigureAwait(false);
            return false;
        }
    }

    private async Task TryLoadStaleFallbackAsync(string path, int startedFetch, string errorReason)
    {
        try
        {
            if (Volatile.Read(ref fetchId) != startedFetch)
            {
                return;
            }

            if (repos.Count > 0)
            {
                usingStaleCache = true;
                lastError = $"{errorReason} Showing cached catalog.";
                return;
            }

            if (File.Exists(path))
            {
                var cached = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                if (ParseAndApplyCatalog(cached))
                {
                    usingStaleCache = true;
                    lastError = $"{errorReason} Showing cached catalog.";
                    Interlocked.Increment(ref catalogVersion);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Failed loading stale cached catalog fallback.");
        }

        lastError = errorReason;
    }

    private bool ParseAndApplyCatalog(string jsonText)
    {
        var root = JToken.Parse(jsonText) as JObject;
        if (root is null || (root.Value<int?>("schema") ?? 0) != 2)
        {
            return false;
        }

        if (root["repos"] is not JArray reposArray || root["plugins"] is not JArray pluginsArray)
        {
            return false;
        }

        if (root["meta"] is JObject meta)
        {
            var updatedAt = meta.Value<long?>("updatedAt") ?? 0;
            if (updatedAt > 0)
            {
                config.LastRemoteRepoListUpdatedUtc = updatedAt;
                config.NextRemoteRepoListUpdatedUtc = updatedAt + UpdateIntervalSeconds;
                config.Save();
            }

            var apiLevel = meta.Value<int?>("dalamudApiLevel") ?? 0;
            if (apiLevel > 0)
            {
                Interlocked.Exchange(ref catalogApiLevel, apiLevel);
            }

            if (meta["languages"] is JArray langsArray && langsArray.Count > 0)
            {
                var parsedLangs = langsArray
                    .Values<string>()
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Select(code => code!.Trim().ToLowerInvariant())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (parsedLangs.Count > 0)
                {
                    availableLanguages = parsedLangs;
                }
            }
        }

        var repoMeta = new (string Url, string RawUrl, string Owner, string Name, string Source, string Discord, string Brand, string Tier)[reposArray.Count];
        var pluginsByRepo = new List<PluginInfo>[reposArray.Count];

        for (var i = 0; i < reposArray.Count; i++)
        {
            var r = reposArray[i];
            var url = (string?)r["url"] ?? string.Empty;
            var rawUrl = RepoUrlHelper.GetRawUrl(url);
            var owner = (string?)r["developer"] ?? string.Empty;
            var name = (string?)r["name"] ?? string.Empty;
            var source = (string?)r["source"] ?? string.Empty;
            var discord = (string?)r["discord"] ?? string.Empty;
            var brand = (string?)r["brand"] ?? string.Empty;
            var tier = (string?)r["tier"] ?? string.Empty;
            repoMeta[i] = (url, rawUrl, owner, name, source, discord, brand, tier);
            pluginsByRepo[i] = new List<PluginInfo>();
        }

        var flatPlugins = new List<PluginInfo>(pluginsArray.Count);
        foreach (var token in pluginsArray)
        {
            var repoIdx = token.Value<int?>("repo") ?? -1;
            if (repoIdx < 0 || repoIdx >= repoMeta.Length)
            {
                continue;
            }

            var metaEntry = repoMeta[repoIdx];
            try
            {
                var plugin = PluginInfo.FromV2(token, metaEntry.Source, metaEntry.Discord);
                pluginsByRepo[repoIdx].Add(plugin);
                flatPlugins.Add(plugin);
            }
            catch (Exception ex)
            {
                log.Debug(ex, $"Skipping malformed plugin entry in {metaEntry.Url}");
            }
        }

        var parsedRepos = new List<RepoInfo>(reposArray.Count);
        var byNorm = new Dictionary<string, RepoInfo>(StringComparer.OrdinalIgnoreCase);
        var byPluginId = new Dictionary<string, PluginInfo>(StringComparer.OrdinalIgnoreCase);
        var multiByPluginId = new Dictionary<string, List<PluginInfo>>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < repoMeta.Length; i++)
        {
            var m = repoMeta[i];
            var plist = pluginsByRepo[i];
            if (string.IsNullOrEmpty(m.Url) || plist.Count == 0)
            {
                continue;
            }

            var norm = RepoUrlHelper.NormalizeForCompare(m.Url);
            if (byNorm.ContainsKey(norm))
            {
                continue;
            }

            plist.Sort((a, b) => b.LastUpdate.CompareTo(a.LastUpdate));
            var repoInfo = new RepoInfo(m.Url, m.RawUrl, m.Owner, m.Name, m.Source, m.Discord, m.Brand, m.Tier, plist);
            parsedRepos.Add(repoInfo);
            byNorm[norm] = repoInfo;

            foreach (var p in plist)
            {
                if (!string.IsNullOrEmpty(p.InternalName))
                {
                    if (!byPluginId.ContainsKey(p.InternalName))
                    {
                        byPluginId[p.InternalName] = p;
                    }

                    if (!multiByPluginId.TryGetValue(p.InternalName, out var bucket))
                    {
                        bucket = new List<PluginInfo>(2);
                        multiByPluginId[p.InternalName] = bucket;
                    }

                    bucket.Add(p);
                }
            }
        }

        var frozenMulti = new Dictionary<string, IReadOnlyList<PluginInfo>>(multiByPluginId.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var kv in multiByPluginId)
        {
            if (kv.Value.Count > 1)
            {
                kv.Value.Sort((a, b) =>
                {
                    var apiCmp = b.ApiLevel.CompareTo(a.ApiLevel);
                    return apiCmp != 0 ? apiCmp : b.LastUpdate.CompareTo(a.LastUpdate);
                });
            }

            frozenMulti[kv.Key] = kv.Value;
        }

        flatPlugins.Sort((a, b) => b.LastUpdate.CompareTo(a.LastUpdate));

        repos = parsedRepos;
        allPlugins = flatPlugins;
        repoByNormalizedUrl = byNorm;
        pluginByInternalName = byPluginId;
        pluginsByInternalName = frozenMulti;

        log.Debug($"Loaded Aetherfeed v2 catalog: {parsedRepos.Count} repos, {flatPlugins.Count} plugins");
        return true;
    }
}
