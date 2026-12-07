using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin;
using DalamudRepoBrowser.Models;

namespace DalamudRepoBrowser.Services;

internal sealed partial class DalamudBridge
{
    /// <summary>
    /// Installs a plugin from a repository, automatically adding and enabling the repository first if needed.
    /// </summary>
    public async Task<(bool Ok, string Message)> InstallPluginAsync(string repoUrl, string internalName, string displayName, bool useTesting = false)
    {
        if (string.IsNullOrWhiteSpace(internalName))
        {
            return (false, "Plugin internal name is empty.");
        }

        var normRepo = RepoUrlHelper.NormalizeForCompare(repoUrl);
        var busyKey = !string.IsNullOrEmpty(normRepo) ? $"{internalName}@{normRepo}" : internalName;
        busyPlugins[busyKey] = 1;
        if (!string.IsNullOrEmpty(normRepo))
        {
            busyRepos[normRepo] = 1;
        }

        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            if (FindLocalPluginFromRepo(internalName, repoUrl) is not null)
            {
                RefreshSnapshotsLocked();
                return (true, $"{displayName} is already installed from this repository.");
            }

            // Step 1: Ensure the source repository is added and enabled in Dalamud
            var repoAddedOrEnabled = false;
            if (!string.IsNullOrWhiteSpace(repoUrl) && RepoUrlHelper.IsValidHttpUrl(repoUrl))
            {
                var list = GetThirdRepoList();
                if (list is not null && thirdPartyRepoSettingsType is not null)
                {
                    var existingRepo = FindRepoSettingObject(list, repoUrl);
                    if (existingRepo is null)
                    {
                        activeOperation = $"Adding repository for {displayName}...";
                        var entry = Activator.CreateInstance(thirdPartyRepoSettingsType);
                        if (entry is not null)
                        {
                            SetProp(entry, "Url", repoUrl.Trim());
                            SetProp(entry, "IsEnabled", true);
                            list.GetType().GetMethod("Add", BindingFlags.Instance | BindingFlags.Public)?.Invoke(list, [entry]);
                            repoAddedOrEnabled = true;
                        }
                    }
                    else if (!GetProp<bool>(existingRepo, "IsEnabled"))
                    {
                        activeOperation = $"Enabling repository for {displayName}...";
                        SetProp(existingRepo, "IsEnabled", true);
                        repoAddedOrEnabled = true;
                    }
                }
            }

            if (repoAddedOrEnabled)
            {
                await SaveAndReloadReposAsync().ConfigureAwait(false);
            }

            // Step 2: Locate the RemotePluginManifest in Dalamud's loaded repos
            activeOperation = $"Finding manifest for {displayName}...";
            var manifest = FindRemoteManifestObject(repoUrl, internalName);
            if (manifest is null)
            {
                // One more reload attempt in case the repo wasn't loaded yet
                if (!repoAddedOrEnabled && reloadAllReposMethod?.Invoke(pluginManager, null) is Task reloadTask)
                {
                    await reloadTask.ConfigureAwait(false);
                    manifest = FindRemoteManifestObject(repoUrl, internalName);
                }
            }

            if (manifest is null)
            {
                var repoLabel = !string.IsNullOrWhiteSpace(repoUrl) ? RepoUrlHelper.GetDisplayLabel(repoUrl) : "the target repository";
                var msg = $"Could not find {displayName} in {repoLabel}. The repository may be unreachable, disabled, or incompatible with API {CurrentApiLevel}.";
                Notify(msg, NotificationType.Error);
                return (false, msg);
            }

            // Step 3: Invoke PluginManager.InstallPluginAsync(manifest, useTesting || manifest.IsTestingExclusive, PluginLoadReason.Installer)
            activeOperation = $"Installing {displayName}...";
            var isTestingExclusive = GetProp<bool>(manifest, "IsTestingExclusive");
            var loadReason = pluginLoadReasonType is not null
                ? Enum.Parse(pluginLoadReasonType, "Installer")
                : (object)0;

            if (installPluginMethod?.Invoke(pluginManager, [manifest, useTesting || isTestingExclusive, loadReason]) is Task installTask)
            {
                await installTask.ConfigureAwait(false);
            }

            RefreshSnapshotsLocked();
            Notify($"Installed {displayName}.", NotificationType.Success);
            return (true, $"Installed {displayName}.");
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            log.Error(tie.InnerException, $"Failed installing plugin {internalName}");
            Notify($"Install failed for {displayName}: {tie.InnerException.Message}", NotificationType.Error);
            return (false, tie.InnerException.Message);
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed installing plugin {internalName}");
            Notify($"Install failed for {displayName}: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            busyPlugins.TryRemove(busyKey, out _);
            if (!string.IsNullOrEmpty(normRepo))
            {
                busyRepos.TryRemove(normRepo, out _);
            }

            mutationLock.Release();
        }
    }

    /// <summary>
    /// Enables and loads a specific installed plugin instance via Dalamud's <c>ProfileManager</c> and <c>LocalPlugin.LoadAsync</c>.
    /// </summary>
    public async Task<(bool Ok, string Message)> EnablePluginAsync(InstalledPluginSnapshot target)
    {
        if (string.IsNullOrWhiteSpace(target.InternalName))
        {
            return (false, "Plugin internal name is empty.");
        }

        busyPlugins[target.InstanceKey] = 1;
        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            var localPlugin = FindLocalPluginObject(target);
            if (localPlugin is null)
            {
                return (false, $"Plugin {target.Name} is no longer installed.");
            }

            var displayName = GetProp<string>(localPlugin, "Name") ?? target.Name;
            activeOperation = $"Enabling {displayName}...";

            await UpdateDefaultProfileAsync(localPlugin, wantLoaded: true).ConfigureAwait(false);

            var loadMethod = localPlugin.GetType().GetMethod("LoadAsync", BindingFlags.Instance | BindingFlags.Public);
            var loadReason = pluginLoadReasonType is not null
                ? Enum.Parse(pluginLoadReasonType, "Installer")
                : (object)0;

            if (loadMethod?.Invoke(localPlugin, [loadReason, false, CancellationToken.None]) is Task loadTask)
            {
                await loadTask.ConfigureAwait(false);
            }

            RefreshSnapshotsLocked();
            Notify($"Enabled {displayName}.", NotificationType.Success);
            return (true, $"Enabled {displayName}.");
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            log.Error(tie.InnerException, $"Failed enabling {target.InternalName} ({target.InstanceKey})");
            Notify($"Failed enabling {target.Name}: {tie.InnerException.Message}", NotificationType.Error);
            return (false, tie.InnerException.Message);
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed enabling {target.InternalName} ({target.InstanceKey})");
            Notify($"Failed enabling {target.Name}: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            busyPlugins.TryRemove(target.InstanceKey, out _);
            mutationLock.Release();
        }
    }

    /// <summary>
    /// Unloads and disables a specific installed plugin instance via <c>LocalPlugin.UnloadAsync</c> and <c>ProfileManager</c>.
    /// </summary>
    public async Task<(bool Ok, string Message)> DisablePluginAsync(InstalledPluginSnapshot target)
    {
        if (target.IsSelf)
        {
            return (false, "Cannot disable DalamudRepoBrowser from within itself.");
        }

        busyPlugins[target.InstanceKey] = 1;
        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            var localPlugin = FindLocalPluginObject(target);
            if (localPlugin is null)
            {
                return (false, $"Plugin {target.Name} is no longer installed.");
            }

            var displayName = GetProp<string>(localPlugin, "Name") ?? target.Name;
            activeOperation = $"Disabling {displayName}...";

            await UnloadLocalPluginAsync(localPlugin).ConfigureAwait(false);
            await UpdateDefaultProfileAsync(localPlugin, wantLoaded: false).ConfigureAwait(false);

            RefreshSnapshotsLocked();
            Notify($"Disabled {displayName}.", NotificationType.Success);
            return (true, $"Disabled {displayName}.");
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            log.Error(tie.InnerException, $"Failed disabling {target.InternalName} ({target.InstanceKey})");
            Notify($"Failed disabling {target.Name}: {tie.InnerException.Message}", NotificationType.Error);
            return (false, tie.InnerException.Message);
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed disabling {target.InternalName} ({target.InstanceKey})");
            Notify($"Failed disabling {target.Name}: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            busyPlugins.TryRemove(target.InstanceKey, out _);
            mutationLock.Release();
        }
    }

    /// <summary>
    /// Unloads (if active), marks for deletion, and removes a specific installed plugin instance from Dalamud.
    /// </summary>
    public async Task<(bool Ok, string Message)> UninstallPluginAsync(InstalledPluginSnapshot target)
    {
        if (target.IsSelf)
        {
            return (false, "Cannot uninstall DalamudRepoBrowser from within itself.");
        }

        if (target.IsDev)
        {
            return (false, "Dev plugins cannot be uninstalled here. Remove them from your dev plugins folder.");
        }

        busyPlugins[target.InstanceKey] = 1;
        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            var localPlugin = FindLocalPluginObject(target);
            if (localPlugin is null)
            {
                return (false, $"Plugin {target.Name} is no longer installed.");
            }

            if (GetProp<bool>(localPlugin, "IsDev"))
            {
                return (false, "Dev plugins cannot be uninstalled here. Remove them from your dev plugins folder.");
            }

            var displayName = GetProp<string>(localPlugin, "Name") ?? target.Name;
            activeOperation = $"Uninstalling {displayName}...";

            if (GetProp<bool>(localPlugin, "IsLoaded"))
            {
                await UnloadLocalPluginAsync(localPlugin).ConfigureAwait(false);
                await UpdateDefaultProfileAsync(localPlugin, wantLoaded: false).ConfigureAwait(false);
            }

            localPlugin.GetType()
                .GetMethod("ScheduleDeletion", BindingFlags.Instance | BindingFlags.Public)
                ?.Invoke(localPlugin, [true]);

            var stateName = localPlugin.GetType().GetProperty("State")?.GetValue(localPlugin)?.ToString() ?? string.Empty;
            var hasEverStartedLoad = GetProp<bool>(localPlugin, "HasEverStartedLoad");
            var removedImmediately = false;
            if (stateName == "Unloaded"
                || (!hasEverStartedLoad && stateName is "DependencyResolutionFailed" or "LoadError"))
            {
                removePluginMethod?.Invoke(pluginManager, [localPlugin]);
                removedImmediately = true;
            }

            RefreshSnapshotsLocked();
            var msg = removedImmediately
                ? $"Uninstalled {displayName}."
                : $"Scheduled {displayName} for removal on next restart.";
            Notify(msg, NotificationType.Success);
            return (true, msg);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            log.Error(tie.InnerException, $"Failed uninstalling {target.InternalName} ({target.InstanceKey})");
            Notify($"Failed uninstalling {target.Name}: {tie.InnerException.Message}", NotificationType.Error);
            return (false, tie.InnerException.Message);
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed uninstalling {target.InternalName} ({target.InstanceKey})");
            Notify($"Failed uninstalling {target.Name}: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            busyPlugins.TryRemove(target.InstanceKey, out _);
            mutationLock.Release();
        }
    }

    private async Task UnloadLocalPluginAsync(object localPlugin)
    {
        var unloadMethod = localPlugin.GetType().GetMethod("UnloadAsync", BindingFlags.Instance | BindingFlags.Public);
        if (unloadMethod is null)
        {
            return;
        }

        var disposalMode = pluginDisposalModeType is not null
            ? Enum.Parse(pluginDisposalModeType, "WaitBeforeDispose")
            : (object)0;

        if (unloadMethod.Invoke(localPlugin, [disposalMode]) is Task unloadTask)
        {
            await unloadTask.ConfigureAwait(false);
        }
    }

    private async Task UpdateDefaultProfileAsync(object localPlugin, bool wantLoaded)
    {
        if (profileManager is null || defaultProfileProp is null)
        {
            return;
        }

        var defaultProfile = defaultProfileProp.GetValue(profileManager);
        if (defaultProfile is null)
        {
            return;
        }

        var workingId = GetProp<Guid>(localPlugin, "EffectiveWorkingPluginId");
        var internalName = GetProp<string>(localPlugin, "InternalName") ?? string.Empty;
        var isTesting = GetProp<bool>(localPlugin, "IsTesting");

        var addOrUpdate = defaultProfile.GetType().GetMethod("AddOrUpdateAsync", BindingFlags.Instance | BindingFlags.Public);
        if (addOrUpdate?.Invoke(defaultProfile, [workingId, internalName, wantLoaded, isTesting]) is Task profileTask)
        {
            await profileTask.ConfigureAwait(false);
        }
    }
}
