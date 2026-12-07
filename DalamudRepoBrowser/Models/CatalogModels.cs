using System;
using System.Collections.Generic;
using System.Linq;
using DalamudRepoBrowser.Services;
using Newtonsoft.Json.Linq;

namespace DalamudRepoBrowser.Models;

/// <summary>
/// Represents a single plugin entry from the Aetherfeed v2 catalog.
/// </summary>
public sealed class PluginInfo
{
    private static readonly IReadOnlyList<string> DefaultLanguages = ["en"];

    public string InternalName { get; }
    public string Author { get; }
    public string Name { get; }
    public string Description { get; }
    public string Version { get; }
    public string RepoUrl { get; }
    public string DiscordUrl { get; }
    public string IconUrl { get; }
    public byte ApiLevel { get; }
    public IReadOnlyList<byte> ApiLevels { get; }
    public long LastUpdate { get; }
    public IReadOnlyList<string> Languages { get; }
    public bool IsClosedSource { get; }
    public bool IsAiAttributed { get; }
    public RepoInfo? ParentRepo { get; internal set; }

    private PluginInfo(
        string internalName,
        string author,
        string name,
        string description,
        string version,
        string repoUrl,
        string discordUrl,
        string iconUrl,
        IReadOnlyList<byte> apiLevels,
        long lastUpdate,
        IReadOnlyList<string> languages,
        bool isClosedSource,
        bool isAiAttributed)
    {
        InternalName = internalName;
        Author = author;
        Name = name;
        Description = description;
        Version = version;
        RepoUrl = repoUrl;
        DiscordUrl = discordUrl;
        IconUrl = iconUrl;
        ApiLevels = apiLevels;
        ApiLevel = apiLevels.Count > 0 ? apiLevels.Max() : (byte)0;
        LastUpdate = lastUpdate;
        Languages = languages.Count > 0 ? languages : DefaultLanguages;
        IsClosedSource = isClosedSource;
        IsAiAttributed = isAiAttributed;
    }

    /// <summary>
    /// Creates a <see cref="PluginInfo"/> from an Aetherfeed v2 catalog plugin entry.
    /// </summary>
    public static PluginInfo FromV2(JToken json, string fallbackRepoUrl, string fallbackDiscordUrl)
    {
        var internalName = (string?)json["id"] ?? string.Empty;
        var name = (string?)json["name"] ?? internalName;
        var author = (string?)json["author"] ?? string.Empty;
        var description = (string?)json["description"] ?? string.Empty;
        var version = (string?)json["version"] ?? string.Empty;
        var source = (string?)json["source"];
        var repoUrl = !string.IsNullOrWhiteSpace(source) ? source : fallbackRepoUrl;
        var discord = (string?)json["discord"];
        var discordUrl = !string.IsNullOrWhiteSpace(discord) ? discord : fallbackDiscordUrl;
        var iconUrl = ((string?)json["icon"] ?? string.Empty).Trim();
        var apiLevels = ParseApiLevels(json["api"]);
        var lastUpdate = (long?)json["updated"] ?? 0;
        var languages = ParseLanguageList(json["lang"]);
        var isClosedSource = json.Value<bool?>("closedSource") ?? false;
        var isAiAttributed = json.Value<bool?>("ai") ?? false;

        return new PluginInfo(
            internalName,
            author,
            name,
            description,
            version,
            repoUrl,
            discordUrl,
            iconUrl,
            apiLevels,
            lastUpdate,
            languages,
            isClosedSource,
            isAiAttributed);
    }

    /// <summary>
    /// Returns true if the plugin targets the given Dalamud API level (or reports no API level).
    /// </summary>
    public bool SupportsApiLevel(int currentApiLevel)
    {
        if (ApiLevels.Count == 0 || ApiLevel == 0 || currentApiLevel <= 0)
        {
            return true;
        }

        foreach (var level in ApiLevels)
        {
            if (level == currentApiLevel)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if the plugin matches any of the selected language codes (empty selection matches all).
    /// </summary>
    public bool MatchesLanguageFilter(IReadOnlyCollection<string> selectedLanguages)
    {
        if (selectedLanguages.Count == 0)
        {
            return true;
        }

        foreach (var lang in Languages)
        {
            if (selectedLanguages.Contains(lang, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<byte> ParseApiLevels(JToken? token)
    {
        if (token is not JArray array || array.Count == 0)
        {
            return Array.Empty<byte>();
        }

        var levels = new List<byte>(array.Count);
        foreach (var item in array)
        {
            var value = item.Value<int?>() ?? 0;
            if (value > 0 && value <= byte.MaxValue)
            {
                var asByte = (byte)value;
                if (!levels.Contains(asByte))
                {
                    levels.Add(asByte);
                }
            }
        }

        levels.Sort((a, b) => b.CompareTo(a));
        return levels;
    }

    private static IReadOnlyList<string> ParseLanguageList(JToken? token)
    {
        if (token is not JArray array || array.Count == 0)
        {
            return DefaultLanguages;
        }

        var langs = new List<string>(array.Count);
        foreach (var item in array)
        {
            var code = item.Value<string>()?.Trim().ToLowerInvariant();
            if (!string.IsNullOrEmpty(code) && !langs.Contains(code, StringComparer.OrdinalIgnoreCase))
            {
                langs.Add(code);
            }
        }

        return langs.Count > 0 ? langs : DefaultLanguages;
    }
}

/// <summary>
/// Represents a custom Dalamud plugin repository from Aetherfeed v2.
/// </summary>
public sealed class RepoInfo
{
    public string Owner { get; }
    public string Name { get; }
    public string FullName { get; }
    public long LastUpdated { get; }
    public byte ApiLevel { get; }
    public string Url { get; }
    public string RawUrl { get; }
    public string NormalizedUrl { get; }
    public string GitRepoUrl { get; }
    public string DiscordUrl { get; }
    public string Brand { get; }
    public string Tier { get; }
    public IReadOnlyList<PluginInfo> Plugins { get; }

    public string PrimaryWebsiteUrl => !string.IsNullOrEmpty(GitRepoUrl) ? GitRepoUrl : DiscordUrl;

    public RepoInfo(
        string url,
        string rawUrl,
        string owner,
        string name,
        string gitRepoUrl,
        string discordUrl,
        string brand,
        string tier,
        IReadOnlyList<PluginInfo> plugins)
    {
        Url = url;
        RawUrl = rawUrl;
        NormalizedUrl = RepoUrlHelper.NormalizeForCompare(url);
        Owner = owner;
        Name = name;
        FullName = BuildFullName(owner, name);
        GitRepoUrl = gitRepoUrl;
        DiscordUrl = discordUrl;
        Brand = brand;
        Tier = tier;
        Plugins = plugins;
        LastUpdated = Plugins.Count > 0 ? Plugins.Max(p => p.LastUpdate) : 0;
        ApiLevel = Plugins.Count > 0 ? Plugins.Max(p => p.ApiLevel) : (byte)0;

        foreach (var plugin in plugins)
        {
            plugin.ParentRepo = this;
        }
    }

    private static string BuildFullName(string owner, string name)
    {
        if (!string.IsNullOrEmpty(owner) && !string.IsNullOrEmpty(name))
        {
            return string.Equals(owner, name, StringComparison.OrdinalIgnoreCase)
                ? name
                : $"{owner}/{name}";
        }

        return !string.IsNullOrEmpty(name) ? name : owner;
    }
}

/// <summary>
/// Snapshot of a custom repository configured in Dalamud's <c>ThirdRepoList</c>.
/// </summary>
public sealed record ConfiguredRepoSnapshot(
    string Url,
    string NormalizedUrl,
    bool IsEnabled,
    string DalamudState,
    int DalamudPluginCount,
    int InstalledPluginCount);

/// <summary>
/// Snapshot of a plugin currently installed in Dalamud's <c>PluginManager</c>.
/// </summary>
public sealed record InstalledPluginSnapshot(
    string InstanceKey,
    string InternalName,
    string Name,
    string Version,
    string State,
    bool IsLoaded,
    bool IsDev,
    bool IsThirdParty,
    bool IsOutdated,
    bool IsOrphaned,
    bool IsDecommissioned,
    bool IsBanned,
    bool IsTesting,
    string InstalledFromUrl,
    string NormalizedSourceUrl,
    Guid WorkingPluginId,
    string ManifestPath,
    string LocalDescription,
    string LocalRepoUrl,
    string LocalIconUrl,
    bool IsSelf);

/// <summary>
/// Health status level for a custom repository manifest check.
/// </summary>
public enum RepoHealthStatus
{
    Unknown = 0,
    Checking = 1,
    Healthy = 2,
    Warning = 3,
    Error = 4,
}

/// <summary>
/// Result of probing a single custom repository manifest URL.
/// </summary>
public sealed record RepoHealthResult(
    string Url,
    RepoHealthStatus Status,
    int HttpStatusCode,
    long LatencyMs,
    int TotalPlugins,
    int CompatiblePlugins,
    string Summary,
    bool IsDuplicate,
    DateTimeOffset CheckedAtUtc);
