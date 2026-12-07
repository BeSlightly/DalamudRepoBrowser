using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using DalamudRepoBrowser.Config;
using DalamudRepoBrowser.Models;
using DalamudRepoBrowser.Services;

namespace DalamudRepoBrowser.UI.Tabs;

/// <summary>
/// Unified flush Master-Detail views for Catalog Plugins and Installed Plugins,
/// with full-width top toolbar, draggable splitter, jitter-free 56px clipper rows,
/// 2x2 metadata grid, and multi-repo fork comparison.
/// </summary>
internal sealed partial class PluginsTab
{
    private enum InstallFilter
    {
        All = 0,
        NotInstalled = 1,
        InstalledOnly = 2,
    }

    private enum InstalledScope
    {
        All = 0,
        Loaded = 1,
        Off = 2,
        Issues = 3,
    }

    private static readonly string[] BrowseSortLabels = ["Recently Updated", "Name", "Author"];
    private static readonly string[] InstalledSortLabels = ["Status", "Recently Updated", "Name", "Repository"];

    private readonly Configuration config;
    private readonly CatalogService catalog;
    private readonly DalamudBridge bridge;
    private readonly PluginIconCache iconCache;
    private readonly IFontHandle headerFont;
    private readonly Action<string> openRepoInDiscover;
    private readonly Action<string> openRepoInMyRepos;
    private readonly Action<string> openPluginInInstalled;

    private InstallFilter browseInstallFilter = InstallFilter.All;
    private InstalledScope installedScope = InstalledScope.All;
    private bool showOfficialPlugins;
    private bool fromEnabledReposOnly;
    private bool bypassFiltersForSearch;
    private string browseSearch = string.Empty;
    private string installedSearch = string.Empty;

    private string selectedCatalogKey = string.Empty;
    private string pinnedCatalogKey = string.Empty;
    private bool scrollCatalogToSelected;

    private string selectedInstalledKey = string.Empty;
    private bool scrollInstalledToSelected;

    private InstalledPluginSnapshot? pendingUninstallPlugin;
    private bool openUninstallModal;

    private int cachedCatalogVersion = -1;
    private int cachedApiLevel = -1;
    private int cachedSort = -1;
    private InstallFilter cachedInstallFilter = InstallFilter.All;
    private bool cachedFromEnabledOnly;
    private bool cachedBypass;
    private bool cachedShowOutdated;
    private bool cachedHideClosed;
    private bool cachedHideAi;
    private string cachedSearch = string.Empty;
    private string cachedLangSig = string.Empty;
    private string cachedPinnedKey = string.Empty;
    private int cachedInstalledHash;
    private int cachedEnabledRepoHash;
    private List<PluginInfo> filteredCatalogPlugins = [];
    private int hiddenSearchMatches;
    private int hiddenByOutdated;
    private int hiddenByOther;

    public PluginsTab(
        Configuration config,
        CatalogService catalog,
        DalamudBridge bridge,
        PluginIconCache iconCache,
        IFontHandle headerFont,
        Action<string> openRepoInDiscover,
        Action<string> openRepoInMyRepos,
        Action<string> openPluginInInstalled)
    {
        this.config = config;
        this.catalog = catalog;
        this.bridge = bridge;
        this.iconCache = iconCache;
        this.headerFont = headerFont;
        this.openRepoInDiscover = openRepoInDiscover;
        this.openRepoInMyRepos = openRepoInMyRepos;
        this.openPluginInInstalled = openPluginInInstalled;
    }

    public void SelectCatalogPlugin(string internalName, string repoNormUrl)
    {
        var key = $"{internalName}|{repoNormUrl}";
        browseSearch = string.Empty;
        bypassFiltersForSearch = false;
        selectedCatalogKey = key;
        pinnedCatalogKey = key;
        scrollCatalogToSelected = true;
    }

    public void SelectInstalledAllScope()
    {
        installedSearch = string.Empty;
        installedScope = InstalledScope.All;
        scrollInstalledToSelected = true;
    }

    public void SelectInstalledIssuesScope()
    {
        installedSearch = string.Empty;
        installedScope = InstalledScope.Issues;
        scrollInstalledToSelected = true;
    }

    public void SelectInstalledPlugin(string keyOrInternalName)
    {
        if (string.IsNullOrEmpty(keyOrInternalName))
        {
            return;
        }

        installedSearch = string.Empty;
        InstalledPluginSnapshot? snap = null;
        if (bridge.TryGetInstalledPluginByKey(keyOrInternalName, out var byKey) && byKey is not null)
        {
            snap = byKey;
        }
        else if (bridge.TryGetInstalledPlugin(keyOrInternalName, out var byName) && byName is not null)
        {
            snap = byName;
        }

        if (snap is not null)
        {
            if (!snap.IsThirdParty && !snap.IsDev)
            {
                showOfficialPlugins = true;
            }

            if ((installedScope == InstalledScope.Loaded && !snap.IsLoaded)
                || (installedScope == InstalledScope.Off && snap.IsLoaded)
                || (installedScope == InstalledScope.Issues && !HasPluginIssue(snap)))
            {
                installedScope = InstalledScope.All;
            }

            selectedInstalledKey = snap.InstanceKey;
        }
        else
        {
            selectedInstalledKey = keyOrInternalName;
        }

        scrollInstalledToSelected = true;
    }

    public static bool HasPluginIssue(InstalledPluginSnapshot p) =>
        p.IsOutdated
        || p.IsOrphaned
        || p.IsDecommissioned
        || p.IsBanned
        || p.State.Contains("Error", StringComparison.OrdinalIgnoreCase)
        || p.State.Contains("Failed", StringComparison.OrdinalIgnoreCase);

    public static string GetPluginIssueSummary(InstalledPluginSnapshot p)
    {
        var reasons = new List<string>(4);
        if (p.State.Contains("Error", StringComparison.OrdinalIgnoreCase)
            || p.State.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add($"Dalamud reported {p.State}");
        }

        if (p.IsBanned) reasons.Add("Banned by Dalamud");
        if (p.IsDecommissioned) reasons.Add("Decommissioned by its repository");
        if (p.IsOutdated) reasons.Add("Targets an older Dalamud API level");
        if (p.IsOrphaned) reasons.Add("Source repository is missing or disabled");
        return string.Join(" · ", reasons);
    }

    public void DrawCatalog(int currentApiLevel)
    {
        var scale = ImGuiHelpers.GlobalScale;

        if (string.IsNullOrWhiteSpace(browseSearch) && bypassFiltersForSearch)
        {
            bypassFiltersForSearch = false;
        }

        EnsureBrowseListFresh(currentApiLevel);
        DrawCatalogTopBar(scale);

        if (catalog.IsLoading && catalog.AllPlugins.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(20f * scale, ImGui.GetCursorPosY() + (14f * scale)));
            UiWidgets.DrawStatusDot("Loading Aetherfeed v2 plugins...", Theme.Accent, scale, Theme.TextSecondary);
            return;
        }

        var avail = ImGui.GetContentRegionAvail();
        var maxListUnscaled = MathF.Max(310f, (avail.X / scale) - 420f);
        var listW = Math.Clamp(config.ListPaneWidth, 300f, maxListUnscaled) * scale;

        DrawCatalogMaster(listW, scale, currentApiLevel);
        ImGui.SameLine(0f, 0f);
        var widthUnscaled = config.ListPaneWidth;
        UiWidgets.DrawVerticalSplitter("##PlgSplitter", ref widthUnscaled, 390f, 300f, maxListUnscaled, scale, () =>
        {
            config.ListPaneWidth = widthUnscaled;
            config.Save();
        });
        config.ListPaneWidth = widthUnscaled;

        ImGui.SameLine(0f, 0f);
        DrawCatalogDetail(scale, currentApiLevel);

        DrawUninstallConfirmModal(scale);
    }

    public void DrawInstalled()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var currentApiLevel = bridge.CurrentApiLevel > 0 ? bridge.CurrentApiLevel : catalog.CatalogApiLevel;

        var query = installedSearch.Trim();
        var scoped = new List<InstalledPluginSnapshot>(bridge.InstalledPlugins.Count);
        foreach (var p in bridge.InstalledPlugins)
        {
            if (!showOfficialPlugins && !p.IsThirdParty && !p.IsDev) continue;
            scoped.Add(p);
        }

        var list = new List<InstalledPluginSnapshot>(scoped.Count);
        foreach (var p in scoped)
        {
            if (installedScope == InstalledScope.Loaded && !p.IsLoaded) continue;
            if (installedScope == InstalledScope.Off && p.IsLoaded) continue;
            if (installedScope == InstalledScope.Issues && !HasPluginIssue(p)) continue;

            if (!string.IsNullOrEmpty(query)
                && !p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !p.InternalName.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !p.InstalledFromUrl.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            list.Add(p);
        }

        var sortMode = Math.Clamp(config.InstalledPluginsSort, 0, InstalledSortLabels.Length - 1);
        list.Sort((a, b) => CompareInstalled(a, b, sortMode));

        DrawInstalledTopBar(scoped, scale);

        var avail = ImGui.GetContentRegionAvail();
        var maxListUnscaled = MathF.Max(310f, (avail.X / scale) - 420f);
        var listW = Math.Clamp(config.ListPaneWidth, 300f, maxListUnscaled) * scale;

        DrawInstalledMaster(list, listW, scale);
        ImGui.SameLine(0f, 0f);
        var widthUnscaled = config.ListPaneWidth;
        UiWidgets.DrawVerticalSplitter("##InstSplitter", ref widthUnscaled, 390f, 300f, maxListUnscaled, scale, () =>
        {
            config.ListPaneWidth = widthUnscaled;
            config.Save();
        });
        config.ListPaneWidth = widthUnscaled;

        ImGui.SameLine(0f, 0f);
        DrawInstalledDetail(list, scale, currentApiLevel);

        DrawUninstallConfirmModal(scale);
    }
}
