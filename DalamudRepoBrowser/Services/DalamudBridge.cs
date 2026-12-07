using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DalamudRepoBrowser.Models;

namespace DalamudRepoBrowser.Services;

/// <summary>
/// Thread-safe reflection bridge into Dalamud's internal <c>PluginManager</c>,
/// <c>DalamudConfiguration</c>, and <c>ProfileManager</c> services.
/// Supports full custom repository management and direct plugin install/enable/disable/uninstall.
/// </summary>
internal sealed partial class DalamudBridge
{
    private const string SelfInternalName = "DalamudRepoBrowser";

    private readonly IPluginLog log;
    private readonly object initLock = new();
    private readonly SemaphoreSlim mutationLock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> busyPlugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> busyRepos = new(StringComparer.OrdinalIgnoreCase);

    private volatile bool initialized;
    private volatile bool initFailed;
    private Type? serviceType;
    private Type? thirdPartyRepoSettingsType;
    private Type? pluginLoadReasonType;
    private Type? pluginDisposalModeType;
    private object? pluginManager;
    private object? dalamudConfig;
    private object? profileManager;

    private PropertyInfo? thirdRepoListProp;
    private PropertyInfo? reposProp;
    private PropertyInfo? installedPluginsProp;
    private PropertyInfo? availablePluginsProp;
    private PropertyInfo? defaultProfileProp;

    private MethodInfo? setPluginReposMethod;
    private MethodInfo? reloadAllReposMethod;
    private MethodInfo? installPluginMethod;
    private MethodInfo? removePluginMethod;
    private MethodInfo? configQueueSaveMethod;

    private volatile string activeOperation = string.Empty;
    private long lastSnapshotTicks;
    private IReadOnlyList<ConfiguredRepoSnapshot> cachedConfiguredRepos = Array.Empty<ConfiguredRepoSnapshot>();
    private IReadOnlyList<InstalledPluginSnapshot> cachedInstalledPlugins = Array.Empty<InstalledPluginSnapshot>();
    private IReadOnlyDictionary<string, ConfiguredRepoSnapshot> configuredRepoByNorm =
        new Dictionary<string, ConfiguredRepoSnapshot>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, InstalledPluginSnapshot> installedByInstanceKey =
        new Dictionary<string, InstalledPluginSnapshot>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, IReadOnlyList<InstalledPluginSnapshot>> installedByInternalName =
        new Dictionary<string, IReadOnlyList<InstalledPluginSnapshot>>(StringComparer.OrdinalIgnoreCase);

    public DalamudBridge(IPluginLog log)
    {
        this.log = log;
        CurrentApiLevel = typeof(IDalamudPluginInterface).Assembly.GetName().Version?.Major ?? 0;
    }

    public int CurrentApiLevel { get; }
    public bool IsUnavailable => initFailed && !initialized;
    public string ActiveOperation => activeOperation;
    public bool IsBusy => !string.IsNullOrEmpty(activeOperation);
    public IReadOnlyList<ConfiguredRepoSnapshot> ConfiguredRepos => cachedConfiguredRepos;
    public IReadOnlyList<InstalledPluginSnapshot> InstalledPlugins => cachedInstalledPlugins;

    public bool IsPluginBusy(string keyOrInternalName) =>
        !string.IsNullOrEmpty(keyOrInternalName) && busyPlugins.ContainsKey(keyOrInternalName);

    public bool IsPluginBusy(string internalName, string? repoUrl)
    {
        if (string.IsNullOrEmpty(internalName))
        {
            return false;
        }

        var normRepo = RepoUrlHelper.NormalizeForCompare(repoUrl);
        if (!string.IsNullOrEmpty(normRepo) && busyPlugins.ContainsKey($"{internalName}@{normRepo}"))
        {
            return true;
        }

        return busyPlugins.ContainsKey(internalName);
    }

    public bool IsPluginBusy(InstalledPluginSnapshot plugin) =>
        busyPlugins.ContainsKey(plugin.InstanceKey)
        || (!string.IsNullOrEmpty(plugin.NormalizedSourceUrl) && busyPlugins.ContainsKey($"{plugin.InternalName}@{plugin.NormalizedSourceUrl}"))
        || busyPlugins.ContainsKey(plugin.InternalName);

    public bool IsRepoBusy(string url) =>
        !string.IsNullOrEmpty(url) && busyRepos.ContainsKey(RepoUrlHelper.NormalizeForCompare(url));

    public bool TryGetConfiguredRepo(string url, out ConfiguredRepoSnapshot? snapshot)
    {
        var norm = RepoUrlHelper.NormalizeForCompare(url);
        return configuredRepoByNorm.TryGetValue(norm, out snapshot);
    }

    public bool IsRepoEnabled(string url)
    {
        return TryGetConfiguredRepo(url, out var snap) && snap is { IsEnabled: true };
    }

    public bool HasRepo(string url)
    {
        return TryGetConfiguredRepo(url, out _);
    }

    public bool TryGetInstalledPluginByKey(string? instanceKey, out InstalledPluginSnapshot? snapshot)
    {
        if (string.IsNullOrEmpty(instanceKey))
        {
            snapshot = null;
            return false;
        }

        return installedByInstanceKey.TryGetValue(instanceKey, out snapshot);
    }

    /// <summary>
    /// Returns every installed plugin instance sharing <paramref name="internalName"/>
    /// (for example a local Dev build alongside a third-party or Official build).
    /// </summary>
    public IReadOnlyList<InstalledPluginSnapshot> GetInstalledPlugins(string? internalName)
    {
        if (string.IsNullOrEmpty(internalName))
        {
            return Array.Empty<InstalledPluginSnapshot>();
        }

        return installedByInternalName.TryGetValue(internalName, out var list)
            ? list
            : Array.Empty<InstalledPluginSnapshot>();
    }

    /// <summary>
    /// Returns the installed third-party plugin instance matching BOTH <paramref name="internalName"/>
    /// and the normalized <paramref name="repoUrl"/>, or null if this specific repository copy is not installed.
    /// </summary>
    public InstalledPluginSnapshot? GetInstalledPluginFromRepo(string? internalName, string? repoUrl)
    {
        if (string.IsNullOrEmpty(internalName))
        {
            return null;
        }

        var normRepo = RepoUrlHelper.NormalizeForCompare(repoUrl);
        if (string.IsNullOrEmpty(normRepo))
        {
            return null;
        }

        var all = GetInstalledPlugins(internalName);
        foreach (var item in all)
        {
            if (!item.IsDev && item.IsThirdParty
                && string.Equals(item.NormalizedSourceUrl, normRepo, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// Returns installed plugin instances sharing <paramref name="internalName"/> that come from a DIFFERENT source
    /// than <paramref name="repoUrl"/> (e.g., Dev build, Official Dalamud, or another custom repository).
    /// </summary>
    public IReadOnlyList<InstalledPluginSnapshot> GetOtherInstalledInstances(string? internalName, string? repoUrl)
    {
        var all = GetInstalledPlugins(internalName);
        if (all.Count == 0)
        {
            return Array.Empty<InstalledPluginSnapshot>();
        }

        var normRepo = RepoUrlHelper.NormalizeForCompare(repoUrl);
        List<InstalledPluginSnapshot>? others = null;
        foreach (var item in all)
        {
            var isSameRepo = !item.IsDev
                             && item.IsThirdParty
                             && !string.IsNullOrEmpty(normRepo)
                             && string.Equals(item.NormalizedSourceUrl, normRepo, StringComparison.OrdinalIgnoreCase);
            if (!isSameRepo)
            {
                others ??= new List<InstalledPluginSnapshot>(all.Count);
                others.Add(item);
            }
        }

        return others is not null ? others : Array.Empty<InstalledPluginSnapshot>();
    }

    public bool TryGetInstalledPlugin(string internalName, out InstalledPluginSnapshot? snapshot)
    {
        var all = GetInstalledPlugins(internalName);
        if (all.Count == 0)
        {
            snapshot = null;
            return false;
        }

        snapshot = all.FirstOrDefault(p => p.IsLoaded) ?? all[0];
        return true;
    }

    /// <summary>
    /// Refreshes cached snapshots of Dalamud's configured repos and installed plugins at most once per interval.
    /// Non-blocking: skips if a background repo/plugin mutation currently holds <see cref="mutationLock"/>.
    /// </summary>
    public void RefreshSnapshots(bool force = false)
    {
        var nowTicks = Environment.TickCount64;
        if (!force && lastSnapshotTicks > 0 && nowTicks - lastSnapshotTicks < 1200)
        {
            return;
        }

        if (!EnsureInitialized())
        {
            return;
        }

        if (!mutationLock.Wait(0))
        {
            return;
        }

        try
        {
            RefreshSnapshotsLocked();
        }
        finally
        {
            mutationLock.Release();
        }
    }

    private void RefreshSnapshotsLocked()
    {
        if (!EnsureInitialized())
        {
            return;
        }

        var nowTicks = Environment.TickCount64;
        try
        {
            var installed = ReadInstalledPluginsInternal();
            var installedCountByNormRepo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var byKey = new Dictionary<string, InstalledPluginSnapshot>(StringComparer.OrdinalIgnoreCase);
            var byNameMutable = new Dictionary<string, List<InstalledPluginSnapshot>>(StringComparer.OrdinalIgnoreCase);

            foreach (var p in installed)
            {
                byKey[p.InstanceKey] = p;

                if (!string.IsNullOrEmpty(p.InternalName))
                {
                    if (!byNameMutable.TryGetValue(p.InternalName, out var bucket))
                    {
                        bucket = new List<InstalledPluginSnapshot>(1);
                        byNameMutable[p.InternalName] = bucket;
                    }

                    bucket.Add(p);
                }

                if (!p.IsDev && p.IsThirdParty && !string.IsNullOrEmpty(p.NormalizedSourceUrl))
                {
                    installedCountByNormRepo[p.NormalizedSourceUrl] =
                        installedCountByNormRepo.GetValueOrDefault(p.NormalizedSourceUrl) + 1;
                }
            }

            var byName = new Dictionary<string, IReadOnlyList<InstalledPluginSnapshot>>(byNameMutable.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kv in byNameMutable)
            {
                byName[kv.Key] = kv.Value;
            }

            var liveRepoState = ReadLiveRepoStatesInternal();
            var configured = ReadConfiguredReposInternal(liveRepoState, installedCountByNormRepo);
            var configuredMap = new Dictionary<string, ConfiguredRepoSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in configured)
            {
                // Prefer enabled entry if a duplicate normalized URL exists
                if (!configuredMap.TryGetValue(r.NormalizedUrl, out var existing) || (!existing.IsEnabled && r.IsEnabled))
                {
                    configuredMap[r.NormalizedUrl] = r;
                }
            }

            cachedInstalledPlugins = installed;
            installedByInstanceKey = byKey;
            installedByInternalName = byName;
            cachedConfiguredRepos = configured;
            configuredRepoByNorm = configuredMap;
            lastSnapshotTicks = nowTicks;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Failed refreshing Dalamud state snapshots.");
        }
    }
}
