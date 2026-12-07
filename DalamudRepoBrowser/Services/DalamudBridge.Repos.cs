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
    /// <summary>
    /// Adds a custom repository URL to Dalamud's <c>ThirdRepoList</c> and reloads repositories.
    /// </summary>
    public async Task<(bool Ok, string Message)> AddRepoAsync(string url, bool enabled = true)
    {
        var trimmed = url.Trim();
        if (!RepoUrlHelper.IsValidHttpUrl(trimmed))
        {
            return (false, "Invalid repository URL. Must start with http:// or https://.");
        }

        var norm = RepoUrlHelper.NormalizeForCompare(trimmed);
        busyRepos[norm] = 1;
        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            activeOperation = $"Adding repository {RepoUrlHelper.GetDisplayLabel(trimmed)}...";
            var list = GetThirdRepoList();
            if (list is null || thirdPartyRepoSettingsType is null)
            {
                return (false, "Could not access Dalamud ThirdRepoList.");
            }

            var existing = FindRepoSettingObject(list, trimmed);
            if (existing is not null)
            {
                SetProp(existing, "IsEnabled", enabled);
                await SaveAndReloadReposAsync().ConfigureAwait(false);
                RefreshSnapshotsLocked();
                return (true, "Repository already existed and was updated.");
            }

            var entry = Activator.CreateInstance(thirdPartyRepoSettingsType);
            if (entry is null)
            {
                return (false, "Failed to create ThirdPartyRepoSettings instance.");
            }

            SetProp(entry, "Url", trimmed);
            SetProp(entry, "IsEnabled", enabled);
            list.GetType().GetMethod("Add", BindingFlags.Instance | BindingFlags.Public)?.Invoke(list, [entry]);

            await SaveAndReloadReposAsync().ConfigureAwait(false);
            RefreshSnapshotsLocked();
            Notify($"Added repository:\n{RepoUrlHelper.GetDisplayLabel(trimmed)}", NotificationType.Success);
            return (true, "Repository added.");
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed adding repository {trimmed}");
            Notify($"Failed adding repository: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            busyRepos.TryRemove(norm, out _);
            mutationLock.Release();
        }
    }

    /// <summary>
    /// Toggles a repository's enabled state, adding it first if not present in Dalamud's list.
    /// </summary>
    public async Task<(bool Ok, string Message)> ToggleRepoAsync(string url)
    {
        var trimmed = url.Trim();
        var norm = RepoUrlHelper.NormalizeForCompare(trimmed);
        busyRepos[norm] = 1;
        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            activeOperation = $"Updating repository {RepoUrlHelper.GetDisplayLabel(trimmed)}...";
            var list = GetThirdRepoList();
            if (list is null || thirdPartyRepoSettingsType is null)
            {
                return (false, "Could not access Dalamud ThirdRepoList.");
            }

            var existing = FindRepoSettingObject(list, trimmed);
            if (existing is not null)
            {
                var wasEnabled = GetProp<bool>(existing, "IsEnabled");
                SetProp(existing, "IsEnabled", !wasEnabled);
            }
            else
            {
                var entry = Activator.CreateInstance(thirdPartyRepoSettingsType);
                if (entry is null)
                {
                    return (false, "Failed to create ThirdPartyRepoSettings instance.");
                }

                SetProp(entry, "Url", trimmed);
                SetProp(entry, "IsEnabled", true);
                list.GetType().GetMethod("Add", BindingFlags.Instance | BindingFlags.Public)?.Invoke(list, [entry]);
            }

            await SaveAndReloadReposAsync().ConfigureAwait(false);
            RefreshSnapshotsLocked();
            return (true, "Repository updated.");
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed toggling repository {trimmed}");
            Notify($"Failed toggling repository: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            busyRepos.TryRemove(norm, out _);
            mutationLock.Release();
        }
    }

    /// <summary>
    /// Removes a repository URL from Dalamud's <c>ThirdRepoList</c> and reloads repositories.
    /// </summary>
    public async Task<(bool Ok, string Message)> RemoveRepoAsync(string url)
    {
        return await RemoveMultipleReposAsync([url]).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes one or more exact repository URLs from Dalamud's <c>ThirdRepoList</c> in a single reload.
    /// </summary>
    public async Task<(bool Ok, string Message)> RemoveMultipleReposAsync(IEnumerable<string> urls)
    {
        var targets = urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 0)
        {
            return (false, "No repositories specified.");
        }

        foreach (var t in targets)
        {
            busyRepos[RepoUrlHelper.NormalizeForCompare(t)] = 1;
        }

        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            activeOperation = targets.Count == 1
                ? $"Removing {RepoUrlHelper.GetDisplayLabel(targets[0])}..."
                : $"Removing {targets.Count} repositories...";

            var list = GetThirdRepoList();
            if (list is null)
            {
                return (false, "Could not access Dalamud ThirdRepoList.");
            }

            var removeMethod = list.GetType().GetMethod("Remove", BindingFlags.Instance | BindingFlags.Public);
            if (removeMethod is null)
            {
                return (false, "Could not bind ThirdRepoList.Remove.");
            }

            var toRemove = new List<object>();
            var targetSet = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
            foreach (var obj in list)
            {
                if (obj is null)
                {
                    continue;
                }

                var entryUrl = (GetProp<string>(obj, "Url") ?? string.Empty).Trim();
                if (targetSet.Contains(entryUrl))
                {
                    toRemove.Add(obj);
                }
            }

            if (toRemove.Count == 0)
            {
                // Fallback to normalized URL match if exact match didn't hit
                var normSet = new HashSet<string>(targets.Select(RepoUrlHelper.NormalizeForCompare), StringComparer.OrdinalIgnoreCase);
                foreach (var obj in list)
                {
                    if (obj is null)
                    {
                        continue;
                    }

                    var entryNorm = RepoUrlHelper.NormalizeForCompare(GetProp<string>(obj, "Url"));
                    if (normSet.Contains(entryNorm))
                    {
                        toRemove.Add(obj);
                    }
                }
            }

            foreach (var item in toRemove)
            {
                removeMethod.Invoke(list, [item]);
            }

            if (toRemove.Count == 0)
            {
                return (false, "Repository not found in Dalamud settings.");
            }

            await SaveAndReloadReposAsync().ConfigureAwait(false);
            RefreshSnapshotsLocked();
            Notify($"Removed {toRemove.Count} repositor{(toRemove.Count == 1 ? "y" : "ies")}.", NotificationType.Success);
            return (true, $"Removed {toRemove.Count} repositories.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed removing repository(s).");
            Notify($"Failed removing repository: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            foreach (var t in targets)
            {
                busyRepos.TryRemove(RepoUrlHelper.NormalizeForCompare(t), out _);
            }

            mutationLock.Release();
        }
    }

    /// <summary>
    /// Adds multiple custom repository URLs in a single Dalamud reload (skipping already-configured URLs).
    /// </summary>
    public async Task<(bool Ok, string Message)> AddMultipleReposAsync(IEnumerable<string> urls, bool enabled = true)
    {
        var candidates = urls
            .Where(RepoUrlHelper.IsValidHttpUrl)
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0)
        {
            return (false, "No valid repository URLs found.");
        }

        foreach (var c in candidates)
        {
            busyRepos[RepoUrlHelper.NormalizeForCompare(c)] = 1;
        }

        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            activeOperation = $"Adding {candidates.Count} repositories...";
            var list = GetThirdRepoList();
            if (list is null || thirdPartyRepoSettingsType is null)
            {
                return (false, "Could not access Dalamud ThirdRepoList.");
            }

            var addMethod = list.GetType().GetMethod("Add", BindingFlags.Instance | BindingFlags.Public);
            if (addMethod is null)
            {
                return (false, "Could not bind ThirdRepoList.Add.");
            }

            var added = 0;
            foreach (var url in candidates)
            {
                if (FindRepoSettingObject(list, url) is not null)
                {
                    continue;
                }

                var entry = Activator.CreateInstance(thirdPartyRepoSettingsType);
                if (entry is null)
                {
                    continue;
                }

                SetProp(entry, "Url", url);
                SetProp(entry, "IsEnabled", enabled);
                addMethod.Invoke(list, [entry]);
                added++;
            }

            if (added == 0)
            {
                return (true, "All pasted repositories were already configured.");
            }

            await SaveAndReloadReposAsync().ConfigureAwait(false);
            RefreshSnapshotsLocked();
            Notify($"Added {added} new repositor{(added == 1 ? "y" : "ies")}.", NotificationType.Success);
            return (true, $"Added {added} new repositories.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed adding multiple repositories.");
            Notify($"Failed adding repositories: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            foreach (var c in candidates)
            {
                busyRepos.TryRemove(RepoUrlHelper.NormalizeForCompare(c), out _);
            }

            mutationLock.Release();
        }
    }

    /// <summary>
    /// Disables multiple repositories in Dalamud's <c>ThirdRepoList</c> in a single reload.
    /// </summary>
    public async Task<(bool Ok, string Message)> DisableMultipleReposAsync(IEnumerable<string> urls)
    {
        var targets = urls.Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (targets.Count == 0)
        {
            return (false, "No repositories specified.");
        }

        foreach (var t in targets)
        {
            busyRepos[RepoUrlHelper.NormalizeForCompare(t)] = 1;
        }

        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return (false, "Dalamud internal services unavailable.");
            }

            activeOperation = $"Disabling {targets.Count} repositories...";
            var list = GetThirdRepoList();
            if (list is null)
            {
                return (false, "Could not access Dalamud ThirdRepoList.");
            }

            var normSet = new HashSet<string>(targets.Select(RepoUrlHelper.NormalizeForCompare), StringComparer.OrdinalIgnoreCase);
            var changed = 0;
            foreach (var obj in list)
            {
                if (obj is null)
                {
                    continue;
                }

                var norm = RepoUrlHelper.NormalizeForCompare(GetProp<string>(obj, "Url"));
                if (normSet.Contains(norm) && GetProp<bool>(obj, "IsEnabled"))
                {
                    SetProp(obj, "IsEnabled", false);
                    changed++;
                }
            }

            if (changed == 0)
            {
                return (true, "No enabled repositories matched.");
            }

            await SaveAndReloadReposAsync().ConfigureAwait(false);
            RefreshSnapshotsLocked();
            Notify($"Disabled {changed} unused repositor{(changed == 1 ? "y" : "ies")}.", NotificationType.Success);
            return (true, $"Disabled {changed} repositories.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed disabling multiple repositories.");
            Notify($"Failed disabling repositories: {ex.Message}", NotificationType.Error);
            return (false, ex.Message);
        }
        finally
        {
            activeOperation = string.Empty;
            foreach (var t in targets)
            {
                busyRepos.TryRemove(RepoUrlHelper.NormalizeForCompare(t), out _);
            }

            mutationLock.Release();
        }
    }

    /// <summary>
    /// Triggers Dalamud's own <c>ReloadAllReposAsync</c> to refresh live repo manifests.
    /// </summary>
    public async Task ReloadAllReposAsync()
    {
        await mutationLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!EnsureInitialized())
            {
                return;
            }

            activeOperation = "Reloading Dalamud repositories...";
            if (reloadAllReposMethod?.Invoke(pluginManager, null) is Task task)
            {
                await task.ConfigureAwait(false);
            }

            RefreshSnapshotsLocked();
            Notify("Dalamud repositories reloaded.", NotificationType.Success);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed reloading Dalamud repositories.");
            Notify($"Failed reloading repositories: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            activeOperation = string.Empty;
            mutationLock.Release();
        }
    }

    private async Task SaveAndReloadReposAsync()
    {
        configQueueSaveMethod?.Invoke(dalamudConfig, null);
        if (setPluginReposMethod?.Invoke(pluginManager, [true]) is Task reloadTask)
        {
            await reloadTask.ConfigureAwait(false);
        }
    }
}
