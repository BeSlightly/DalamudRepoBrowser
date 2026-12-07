using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace DalamudRepoBrowser.Config;

/// <summary>
/// Persistent user configuration for DalamudRepoBrowser.
/// </summary>
[Serializable]
public class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 12;

    public int Version { get; set; } = 0;
    public bool HideEnabledRepos { get; set; } = false;
    public long LastUpdatedRepoList { get; set; } = 0;
    public long LastUpdatedPriorityRepos { get; set; } = 0;
    public int MaxPlugins { get; set; } = 25;
    public bool LimitPluginsPerRepo { get; set; } = false;
    public int RepoSort { get; set; } = 0;
    public int PluginsBrowseSort { get; set; } = 0;
    public int InstalledPluginsSort { get; set; } = 0;
    public int MyReposSort { get; set; } = 0;
    public float ListPaneWidth { get; set; } = 390f;
    public HashSet<string> SeenRepos { get; set; } = new();
    public HashSet<string> PriorityRepos { get; set; } = new();
    public bool HideClosedSourcePlugins { get; set; }
    public bool HideAiPlugins { get; set; }
    public bool HideNonEnglishPlugins { get; set; }
    public HashSet<string> SelectedLanguages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool ShowOutdatedPlugins { get; set; }
    public bool DismissedModernWarning { get; set; }
    public bool DismissedAiNotice { get; set; }
    public bool ShowPluginIcons { get; set; } = true;
    public int LastSelectedTab { get; set; }
    public long LastRemoteRepoListUpdatedUtc { get; set; }
    public long NextRemoteRepoListUpdatedUtc { get; set; }

    /// <summary>
    /// Applies versioned migrations and ensures all collections are initialized.
    /// </summary>
    public void Initialize()
    {
        SeenRepos ??= new HashSet<string>();
        PriorityRepos ??= new HashSet<string>();
        SelectedLanguages = SelectedLanguages is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(SelectedLanguages, StringComparer.OrdinalIgnoreCase);

        if (Version == 0)
        {
            // Fresh install: keep clean modern defaults instead of replaying historical migrations.
            Version = CurrentVersion;
            return;
        }

        if (Version < 2)
        {
            ShowOutdatedPlugins = true;
            Version = 2;
        }

        if (Version < 4)
        {
            HideNonEnglishPlugins = true;
            Version = 4;
        }

        if (Version < 5)
        {
            HideClosedSourcePlugins = false;
            Version = 5;
        }

        if (Version < 6)
        {
            LastRemoteRepoListUpdatedUtc = 0;
            Version = 6;
        }

        if (Version < 7)
        {
            NextRemoteRepoListUpdatedUtc = 0;
            Version = 7;
        }

        if (Version < 8)
        {
            SelectedLanguages.Clear();
            if (HideNonEnglishPlugins)
            {
                SelectedLanguages.Add("en");
            }

            HideAiPlugins = false;
            LastUpdatedRepoList = 0;
            Version = 8;
        }

        if (Version < 9)
        {
            DismissedAiNotice = false;
            LastSelectedTab = 0;
            Version = 9;
        }

        if (Version < 10)
        {
            ShowPluginIcons = true;
            Version = 10;
        }

        if (Version < 11)
        {
            if (RepoSort == 4)
            {
                RepoSort = 0;
            }

            LimitPluginsPerRepo = MaxPlugins < 50;
            if (MaxPlugins >= 50)
            {
                MaxPlugins = 25;
            }

            PluginsBrowseSort = 0;
            MyReposSort = 0;
            Version = 11;
        }

        if (Version < 12)
        {
            // Priority sort was removed from Repositories (index 0 is now Recently Updated).
            RepoSort = RepoSort <= 1 ? 0 : Math.Clamp(RepoSort - 1, 0, 3);
            Version = 12;
        }
    }

    private static readonly object SaveLock = new();

    public void Save()
    {
        lock (SaveLock)
        {
            Plugin.PluginInterface.SavePluginConfig(this);
        }
    }
}
