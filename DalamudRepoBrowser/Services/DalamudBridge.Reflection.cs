using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using DalamudRepoBrowser.Models;

namespace DalamudRepoBrowser.Services;

internal sealed partial class DalamudBridge
{
    private IEnumerable? GetThirdRepoList() => (IEnumerable?)thirdRepoListProp?.GetValue(dalamudConfig);

    private object? FindRepoSettingObject(IEnumerable list, string url)
    {
        var norm = RepoUrlHelper.NormalizeForCompare(url);
        object? normalizedMatch = null;
        foreach (var obj in list)
        {
            if (obj is null)
            {
                continue;
            }

            var entryUrl = GetProp<string>(obj, "Url") ?? string.Empty;
            if (string.Equals(entryUrl.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return obj;
            }

            if (normalizedMatch is null && RepoUrlHelper.NormalizeForCompare(entryUrl) == norm)
            {
                normalizedMatch = obj;
            }
        }

        return normalizedMatch;
    }

    private object? FindLocalPluginObject(InstalledPluginSnapshot target)
    {
        if (installedPluginsProp?.GetValue(pluginManager) is not IEnumerable installed)
        {
            return null;
        }

        object? sourceMatch = null;
        foreach (var obj in installed)
        {
            if (obj is null)
            {
                continue;
            }

            var iname = GetProp<string>(obj, "InternalName");
            if (!string.Equals(iname, target.InternalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var workingId = GetProp<Guid>(obj, "EffectiveWorkingPluginId");
            if (target.WorkingPluginId != Guid.Empty && workingId == target.WorkingPluginId)
            {
                return obj;
            }

            var manifestPath = ReadLocalPluginPath(obj);
            if (!string.IsNullOrEmpty(target.ManifestPath)
                && string.Equals(manifestPath, target.ManifestPath, StringComparison.OrdinalIgnoreCase))
            {
                return obj;
            }

            var isDev = GetProp<bool>(obj, "IsDev");
            var isThirdParty = GetProp<bool>(obj, "IsThirdParty");
            var manifest = obj.GetType().GetProperty("Manifest")?.GetValue(obj);
            var installedFrom = manifest is not null ? (GetProp<string>(manifest, "InstalledFromUrl") ?? string.Empty) : string.Empty;
            var normSource = RepoUrlHelper.NormalizeForCompare(installedFrom);

            if (isDev == target.IsDev
                && isThirdParty == target.IsThirdParty
                && string.Equals(normSource, target.NormalizedSourceUrl, StringComparison.OrdinalIgnoreCase))
            {
                sourceMatch ??= obj;
            }
        }

        return sourceMatch;
    }

    private object? FindLocalPluginFromRepo(string internalName, string? repoUrl)
    {
        if (installedPluginsProp?.GetValue(pluginManager) is not IEnumerable installed)
        {
            return null;
        }

        var targetNorm = RepoUrlHelper.NormalizeForCompare(repoUrl);
        if (string.IsNullOrEmpty(targetNorm))
        {
            return null;
        }

        foreach (var obj in installed)
        {
            if (obj is null)
            {
                continue;
            }

            if (GetProp<bool>(obj, "IsDev") || !GetProp<bool>(obj, "IsThirdParty"))
            {
                continue;
            }

            var iname = GetProp<string>(obj, "InternalName");
            if (!string.Equals(iname, internalName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var manifest = obj.GetType().GetProperty("Manifest")?.GetValue(obj);
            var installedFrom = manifest is not null ? (GetProp<string>(manifest, "InstalledFromUrl") ?? string.Empty) : string.Empty;
            if (string.Equals(RepoUrlHelper.NormalizeForCompare(installedFrom), targetNorm, StringComparison.OrdinalIgnoreCase))
            {
                return obj;
            }
        }

        return null;
    }

    private object? FindRemoteManifestObject(string repoUrl, string internalName)
    {
        var targetNorm = RepoUrlHelper.NormalizeForCompare(repoUrl);

        // First search inside the exact matching PluginRepository so forks/same-name plugins strictly install from the chosen repo
        if (!string.IsNullOrEmpty(targetNorm) && reposProp?.GetValue(pluginManager) is IEnumerable repos)
        {
            foreach (var repo in repos)
            {
                if (repo is null)
                {
                    continue;
                }

                var masterUrl = GetProp<string>(repo, "PluginMasterUrl");
                if (RepoUrlHelper.NormalizeForCompare(masterUrl) != targetNorm)
                {
                    continue;
                }

                if (repo.GetType().GetProperty("PluginMaster")?.GetValue(repo) is IEnumerable manifests)
                {
                    foreach (var manifest in manifests)
                    {
                        if (manifest is null)
                        {
                            continue;
                        }

                        var iname = GetProp<string>(manifest, "InternalName");
                        if (string.Equals(iname, internalName, StringComparison.OrdinalIgnoreCase))
                        {
                            return manifest;
                        }
                    }
                }
            }
        }

        // Check AvailablePlugins too, but NEVER install from a different source when a specific repoUrl was requested
        if (availablePluginsProp?.GetValue(pluginManager) is IEnumerable available)
        {
            foreach (var manifest in available)
            {
                if (manifest is null)
                {
                    continue;
                }

                var iname = GetProp<string>(manifest, "InternalName");
                if (!string.Equals(iname, internalName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var sourceRepo = manifest.GetType().GetProperty("SourceRepo")?.GetValue(manifest);
                var sourceUrl = sourceRepo is not null ? GetProp<string>(sourceRepo, "PluginMasterUrl") : null;
                if (string.IsNullOrEmpty(targetNorm))
                {
                    return manifest;
                }

                if (RepoUrlHelper.NormalizeForCompare(sourceUrl) == targetNorm)
                {
                    return manifest;
                }
            }
        }

        return null;
    }

    private Dictionary<string, (string State, int PluginCount)> ReadLiveRepoStatesInternal()
    {
        var result = new Dictionary<string, (string State, int PluginCount)>(StringComparer.OrdinalIgnoreCase);
        if (reposProp?.GetValue(pluginManager) is not IEnumerable repos)
        {
            return result;
        }

        foreach (var repo in repos)
        {
            if (repo is null)
            {
                continue;
            }

            if (!GetProp<bool>(repo, "IsThirdParty"))
            {
                continue;
            }

            var url = GetProp<string>(repo, "PluginMasterUrl") ?? string.Empty;
            var norm = RepoUrlHelper.NormalizeForCompare(url);
            if (string.IsNullOrEmpty(norm))
            {
                continue;
            }

            var state = repo.GetType().GetProperty("State")?.GetValue(repo)?.ToString() ?? "Unknown";
            var count = 0;
            if (repo.GetType().GetProperty("PluginMaster")?.GetValue(repo) is ICollection col)
            {
                count = col.Count;
            }

            result[norm] = (state, count);
        }

        return result;
    }

    private List<ConfiguredRepoSnapshot> ReadConfiguredReposInternal(
        Dictionary<string, (string State, int PluginCount)> liveStates,
        Dictionary<string, int> installedCounts)
    {
        var list = new List<ConfiguredRepoSnapshot>();
        var thirdRepos = GetThirdRepoList();
        if (thirdRepos is null)
        {
            return list;
        }

        foreach (var obj in thirdRepos)
        {
            if (obj is null)
            {
                continue;
            }

            var url = (GetProp<string>(obj, "Url") ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(url))
            {
                continue;
            }

            var enabled = GetProp<bool>(obj, "IsEnabled");
            var norm = RepoUrlHelper.NormalizeForCompare(url);
            var (state, count) = liveStates.TryGetValue(norm, out var live)
                ? live
                : (enabled ? "Unknown" : "Disabled", 0);
            var installedCount = installedCounts.GetValueOrDefault(norm);

            list.Add(new ConfiguredRepoSnapshot(url, norm, enabled, state, count, installedCount));
        }

        return list;
    }

    private List<InstalledPluginSnapshot> ReadInstalledPluginsInternal()
    {
        var list = new List<InstalledPluginSnapshot>();
        if (installedPluginsProp?.GetValue(pluginManager) is not IEnumerable installed)
        {
            return list;
        }

        var selfAssemblyLocation = typeof(Plugin).Assembly.Location;
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var obj in installed)
        {
            if (obj is null)
            {
                continue;
            }

            var internalName = GetProp<string>(obj, "InternalName") ?? string.Empty;
            var name = GetProp<string>(obj, "Name") ?? internalName;
            var versionObj = obj.GetType().GetProperty("EffectiveVersion")?.GetValue(obj);
            var version = versionObj?.ToString() ?? string.Empty;
            var state = obj.GetType().GetProperty("State")?.GetValue(obj)?.ToString() ?? "Unknown";
            var isLoaded = GetProp<bool>(obj, "IsLoaded");
            var isDev = GetProp<bool>(obj, "IsDev");
            var isThirdParty = GetProp<bool>(obj, "IsThirdParty");
            var isOutdated = GetProp<bool>(obj, "IsOutdated");
            var isOrphaned = GetProp<bool>(obj, "IsOrphaned");
            var isDecommissioned = GetProp<bool>(obj, "IsDecommissioned");
            var isBanned = GetProp<bool>(obj, "IsBanned");
            var isTesting = GetProp<bool>(obj, "IsTesting");
            var workingId = GetProp<Guid>(obj, "EffectiveWorkingPluginId");

            var manifest = obj.GetType().GetProperty("Manifest")?.GetValue(obj);
            var installedFrom = manifest is not null ? (GetProp<string>(manifest, "InstalledFromUrl") ?? string.Empty) : string.Empty;
            var normSource = RepoUrlHelper.NormalizeForCompare(installedFrom);
            var localDesc = manifest is not null
                ? (GetProp<string>(manifest, "Description") ?? GetProp<string>(manifest, "Punchline") ?? string.Empty)
                : string.Empty;
            var localRepoUrl = manifest is not null ? (GetProp<string>(manifest, "RepoUrl") ?? string.Empty) : string.Empty;
            var localIconUrl = manifest is not null ? (GetProp<string>(manifest, "IconUrl") ?? string.Empty) : string.Empty;

            var manifestPath = ReadLocalPluginPath(obj);
            var baseKey = workingId != Guid.Empty
                ? workingId.ToString("N")
                : $"{internalName}|{(isDev ? "dev" : (isThirdParty ? "3p" : "off"))}|{normSource}|{manifestPath}";
            var instanceKey = baseKey;
            var disambig = 1;
            while (!seenKeys.Add(instanceKey))
            {
                instanceKey = $"{baseKey}#{disambig++}";
            }

            var isSelfName = string.Equals(internalName, SelfInternalName, StringComparison.OrdinalIgnoreCase);
            var isSelf = false;
            if (isSelfName)
            {
                if (!string.IsNullOrEmpty(selfAssemblyLocation)
                    && !string.IsNullOrEmpty(manifestPath)
                    && string.Equals(
                        System.IO.Path.GetDirectoryName(manifestPath),
                        System.IO.Path.GetDirectoryName(selfAssemblyLocation),
                        StringComparison.OrdinalIgnoreCase))
                {
                    isSelf = true;
                }
                else if (isLoaded)
                {
                    isSelf = true;
                }
            }

            list.Add(new InstalledPluginSnapshot(
                instanceKey,
                internalName,
                name,
                version,
                state,
                isLoaded,
                isDev,
                isThirdParty,
                isOutdated,
                isOrphaned,
                isDecommissioned,
                isBanned,
                isTesting,
                installedFrom,
                normSource,
                workingId,
                manifestPath,
                localDesc,
                localRepoUrl,
                localIconUrl,
                isSelf));
        }

        list.Sort((a, b) =>
        {
            var cmp = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : string.Compare(a.InstanceKey, b.InstanceKey, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    private static string ReadLocalPluginPath(object localPlugin)
    {
        try
        {
            var type = localPlugin.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var dllFile = type.GetProperty("DllFile", flags)?.GetValue(localPlugin);
            if (dllFile is System.IO.FileSystemInfo dfi)
            {
                return dfi.FullName;
            }

            var manifestFile = type.GetProperty("ManifestFile", flags)?.GetValue(localPlugin);
            if (manifestFile is System.IO.FileSystemInfo mfi)
            {
                return mfi.FullName;
            }

            var assemblyObj = type.GetProperty("Assembly", flags)?.GetValue(localPlugin);
            if (assemblyObj is System.IO.FileSystemInfo afi)
            {
                return afi.FullName;
            }

            if (assemblyObj is Assembly asm && !string.IsNullOrEmpty(asm.Location))
            {
                return asm.Location;
            }
        }
        catch
        {
        }

        return string.Empty;
    }

    private bool EnsureInitialized()
    {
        if (initialized)
        {
            return true;
        }

        lock (initLock)
        {
            if (initialized)
            {
                return true;
            }

            try
            {
                var dalamudAssembly = typeof(IDalamudPluginInterface).Assembly;
                serviceType = dalamudAssembly.GetType("Dalamud.Service`1");
                thirdPartyRepoSettingsType = dalamudAssembly.GetType("Dalamud.Configuration.ThirdPartyRepoSettings");
                pluginLoadReasonType = dalamudAssembly.GetType("Dalamud.Plugin.PluginLoadReason");
                pluginDisposalModeType = dalamudAssembly.GetType("Dalamud.Plugin.Internal.Types.PluginLoaderDisposalMode");

                if (serviceType is null || thirdPartyRepoSettingsType is null)
                {
                    initFailed = true;
                    log.Error("Failed to locate Dalamud Service<T> or ThirdPartyRepoSettings types.");
                    return false;
                }

                pluginManager = GetService("Dalamud.Plugin.Internal.PluginManager");
                dalamudConfig = GetService("Dalamud.Configuration.Internal.DalamudConfiguration");
                profileManager = GetService("Dalamud.Plugin.Internal.Profiles.ProfileManager");

                if (pluginManager is null || dalamudConfig is null)
                {
                    initFailed = true;
                    log.Error("Failed to locate Dalamud PluginManager or DalamudConfiguration instances.");
                    return false;
                }

                var pmType = pluginManager.GetType();
                var cfgType = dalamudConfig.GetType();

                thirdRepoListProp = cfgType.GetProperty("ThirdRepoList", BindingFlags.Instance | BindingFlags.Public);
                configQueueSaveMethod = cfgType.GetMethod("QueueSave", BindingFlags.Instance | BindingFlags.Public);

                reposProp = pmType.GetProperty("Repos", BindingFlags.Instance | BindingFlags.Public);
                installedPluginsProp = pmType.GetProperty("InstalledPlugins", BindingFlags.Instance | BindingFlags.Public);
                availablePluginsProp = pmType.GetProperty("AvailablePlugins", BindingFlags.Instance | BindingFlags.Public);
                setPluginReposMethod = pmType.GetMethod("SetPluginReposFromConfigAsync", BindingFlags.Instance | BindingFlags.Public);
                reloadAllReposMethod = pmType.GetMethod("ReloadAllReposAsync", BindingFlags.Instance | BindingFlags.Public);
                installPluginMethod = pmType.GetMethod("InstallPluginAsync", BindingFlags.Instance | BindingFlags.Public);
                removePluginMethod = pmType.GetMethod("RemovePlugin", BindingFlags.Instance | BindingFlags.Public);

                if (profileManager is not null)
                {
                    defaultProfileProp = profileManager.GetType()
                        .GetProperty("DefaultProfile", BindingFlags.Instance | BindingFlags.Public);
                }

                if (thirdRepoListProp is null || setPluginReposMethod is null || configQueueSaveMethod is null)
                {
                    initFailed = true;
                    log.Error("Failed to bind core Dalamud repo configuration members.");
                    return false;
                }

                initialized = true;
                initFailed = false;
            }
            catch (Exception ex)
            {
                initFailed = true;
                log.Error(ex, "Failed to initialize DalamudBridge.");
            }

            return initialized;
        }
    }

    private object? GetService(string typeName)
    {
        if (serviceType is null)
        {
            return null;
        }

        var targetType = serviceType.Assembly.GetType(typeName);
        if (targetType is null)
        {
            return null;
        }

        var getMethod = serviceType.MakeGenericType(targetType)
            .GetMethod("Get", BindingFlags.Public | BindingFlags.Static);
        return getMethod?.Invoke(null, null);
    }

    private static T? GetProp<T>(object target, string propertyName)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        var val = prop?.GetValue(target);
        return val is T typed ? typed : default;
    }

    private static void SetProp(object target, string propertyName, object? value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        prop?.SetValue(target, value);
    }

    private static void Notify(string content, NotificationType type)
    {
        Plugin.NotificationManager.AddNotification(new Notification
        {
            Title = "Aetherfeed Browser",
            Content = content,
            Type = type,
        });
    }
}
