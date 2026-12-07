using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using DalamudRepoBrowser.Config;
using DalamudRepoBrowser.Services;
using DalamudRepoBrowser.UI.Tabs;

namespace DalamudRepoBrowser.UI;

/// <summary>
/// Main sidebar-driven window with categorized navigation, real crisp heading typography,
/// full cross-tab navigation, and unified dark theme overrides.
/// </summary>
internal sealed class MainWindow : Window, IDisposable
{
    private enum NavSection
    {
        Repositories = 0,
        Plugins = 1,
        InstalledPlugins = 2,
        MyRepos = 3,
        Settings = 4,
    }

    private readonly Configuration config;
    private readonly CatalogService catalog;
    private readonly DalamudBridge bridge;
    private readonly RepoHealthChecker healthChecker;
    private readonly PluginIconCache iconCache;
    private readonly IFontHandle headerFont;

    private readonly DiscoverTab repositoriesTab;
    private readonly PluginsTab pluginsTab;
    private readonly MyReposTab myReposTab;
    private readonly SettingsTab settingsTab;

    private NavSection activeSection;
    private int lastMarkedCatalogVersion = -1;

    public MainWindow(
        Configuration config,
        CatalogService catalog,
        DalamudBridge bridge,
        RepoHealthChecker healthChecker,
        PluginIconCache iconCache,
        IFontHandle headerFont)
        : base("Aetherfeed Browser###DalamudRepoBrowserMain")
    {
        this.config = config;
        this.catalog = catalog;
        this.bridge = bridge;
        this.healthChecker = healthChecker;
        this.iconCache = iconCache;
        this.headerFont = headerFont;

        var prevSeenRepos = new HashSet<string>(config.SeenRepos, StringComparer.OrdinalIgnoreCase);

        pluginsTab = new PluginsTab(config, catalog, bridge, iconCache, headerFont, OpenRepoInDiscover, OpenRepoInMyRepos, OpenPluginInInstalled);
        repositoriesTab = new DiscoverTab(config, catalog, bridge, iconCache, headerFont, prevSeenRepos, OpenPluginInCatalog);
        myReposTab = new MyReposTab(config, catalog, bridge, healthChecker, iconCache, headerFont, OpenRepoInDiscover, OpenPluginInInstalled);
        settingsTab = new SettingsTab(config, catalog, bridge, iconCache, headerFont);

        activeSection = Enum.IsDefined(typeof(NavSection), config.LastSelectedTab)
            ? (NavSection)config.LastSelectedTab
            : NavSection.Repositories;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(960, 600),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };

        Size = new Vector2(1200, 760);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenSettings()
    {
        SelectSection(NavSection.Settings);
        IsOpen = true;
    }

    public void OpenTabByName(string tabArg)
    {
        var arg = tabArg.Trim().ToLowerInvariant();
        var section = arg switch
        {
            "repos" or "repositories" or "discover" => NavSection.Repositories,
            "plugins" or "browse" or "catalog" => NavSection.Plugins,
            "myplugins" or "installed" => NavSection.InstalledPlugins,
            "myrepos" or "configured" => NavSection.MyRepos,
            "unused" => NavSection.MyRepos,
            "settings" or "config" => NavSection.Settings,
            _ => activeSection,
        };

        if (arg == "unused")
        {
            myReposTab.SelectUnusedFilter();
        }
        else if (arg == "myplugins-all")
        {
            section = NavSection.InstalledPlugins;
            pluginsTab.SelectInstalledAllScope();
        }
        else if (arg == "myplugins-issues")
        {
            section = NavSection.InstalledPlugins;
            pluginsTab.SelectInstalledIssuesScope();
        }

        SelectSection(section);
        IsOpen = true;
    }

    public override void OnOpen()
    {
        bridge.RefreshSnapshots(force: true);
        if (!catalog.IsLoading && catalog.NeedsRefresh())
        {
            catalog.Load(forceRefresh: false);
        }
    }

    public override void PreDraw()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarSize, 9f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 6f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 6f * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 1f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5f * scale);

        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.WindowBg);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Theme.SurfaceElevated);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        ImGui.PushStyleColor(ImGuiCol.Separator, Theme.Divider);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.InputBg);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Theme.SurfaceElevated);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Theme.SurfaceHoverBg);
        ImGui.PushStyleColor(ImGuiCol.Button, Theme.SurfaceElevated);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Theme.SurfaceHoverBg);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Theme.SelectionBg);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, Theme.Accent);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, Theme.AccentSolid);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, Theme.AccentSolidHover);
        ImGui.PushStyleColor(ImGuiCol.Header, Theme.SelectionBg);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Theme.SubtleHoverBg);
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, Theme.SurfaceHoverBg);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, new Vector4(1f, 1f, 1f, 0.14f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, new Vector4(1f, 1f, 1f, 0.24f));
        ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, new Vector4(1f, 1f, 1f, 0.34f));
    }

    public override void PostDraw()
    {
        ImGui.PopStyleColor(20);
        ImGui.PopStyleVar(6);
    }

    public override void Draw()
    {
        bridge.RefreshSnapshots(force: false);

        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        UiWidgets.RootWindowFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        UiWidgets.MainWindowMin = winPos;
        UiWidgets.MainWindowMax = winPos + winSize;

        var version = catalog.Version;
        if (version > 0 && version != lastMarkedCatalogVersion)
        {
            catalog.MarkAllReposSeen();
            lastMarkedCatalogVersion = version;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var currentApiLevel = bridge.CurrentApiLevel > 0 ? bridge.CurrentApiLevel : catalog.CatalogApiLevel;
        var sidebarW = 176f * scale;

        DrawSidebar(sidebarW, scale, currentApiLevel);
        ImGui.SameLine(0f, 0f);
        DrawContentPane(scale, currentApiLevel);
    }

    public void Dispose()
    {
    }

    private void OpenRepoInDiscover(string repoUrl)
    {
        repositoriesTab.SelectRepoByUrl(repoUrl);
        SelectSection(NavSection.Repositories);
    }

    private void OpenPluginInCatalog(string internalName, string repoNormUrl)
    {
        pluginsTab.SelectCatalogPlugin(internalName, repoNormUrl);
        SelectSection(NavSection.Plugins);
    }

    private void OpenPluginInInstalled(string keyOrInternalName)
    {
        pluginsTab.SelectInstalledPlugin(keyOrInternalName);
        SelectSection(NavSection.InstalledPlugins);
    }

    private void OpenRepoInMyRepos(string repoUrl)
    {
        myReposTab.SelectRepoByUrl(repoUrl);
        SelectSection(NavSection.MyRepos);
    }

    private void SelectSection(NavSection section)
    {
        if (activeSection == section)
        {
            return;
        }

        activeSection = section;
        config.LastSelectedTab = (int)section;
        config.Save();
    }

    private void DrawSidebar(float width, float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.SidebarBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(14f * scale, 16f * scale));
        using var sidebar = ImRaii.Child(
            "##SidebarPane",
            new Vector2(width, -1f),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!sidebar)
        {
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var winPos = ImGui.GetWindowPos();
        var winSize = ImGui.GetWindowSize();
        drawList.AddLine(
            new Vector2(winPos.X + winSize.X - 1f, winPos.Y),
            new Vector2(winPos.X + winSize.X - 1f, winPos.Y + winSize.Y),
            Theme.Col32(Theme.Divider));

        // Brand header with crisp header font
        using (headerFont.Push())
        {
            ImGui.TextColored(Theme.Accent, "Aetherfeed");
        }

        if (currentApiLevel > 0)
        {
            ImGui.SameLine(0f, 8f * scale);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (3f * scale));
            UiWidgets.DrawTag($"API {currentApiLevel}", Theme.SubtleBg, Theme.TextMuted, scale);
        }

        ImGui.Dummy(new Vector2(0f, 16f * scale));

        // Category: BROWSE (no conflicting raw counts; live filtered counts live inside each pane)
        DrawSidebarCategory("BROWSE", scale);
        DrawNavItem(NavSection.Repositories, FontAwesomeIcon.BookOpen, "Repositories", null, false, scale);
        DrawNavItem(NavSection.Plugins, FontAwesomeIcon.Search, "Plugins", null, false, scale);

        ImGui.Dummy(new Vector2(0f, 14f * scale));

        // Category: INSTALLED (actionable counts + issue warning badges matching default custom+dev scope)
        var installedCustom = bridge.InstalledPlugins.Count(p => p.IsThirdParty || p.IsDev);
        var pluginIssues = bridge.InstalledPlugins.Count(p => (p.IsThirdParty || p.IsDev) && PluginsTab.HasPluginIssue(p));
        var repoCount = bridge.ConfiguredRepos.Count;
        var repoIssues = healthChecker.CountIssues(bridge.ConfiguredRepos);

        DrawSidebarCategory("INSTALLED", scale);
        DrawNavItem(
            NavSection.InstalledPlugins,
            FontAwesomeIcon.PuzzlePiece,
            "My Plugins",
            pluginIssues > 0 ? $"{pluginIssues}!" : (installedCustom > 0 ? installedCustom.ToString() : null),
            pluginIssues > 0,
            scale);

        DrawNavItem(
            NavSection.MyRepos,
            FontAwesomeIcon.Server,
            "My Repos",
            repoIssues > 0 ? $"{repoIssues}!" : (repoCount > 0 ? repoCount.ToString() : null),
            repoIssues > 0,
            scale);

        ImGui.Dummy(new Vector2(0f, 14f * scale));

        DrawSidebarCategory("SYSTEM", scale);
        DrawNavItem(NavSection.Settings, FontAwesomeIcon.SlidersH, "Settings", null, false, scale);

        // Footer pinned cleanly
        var isBusy = bridge.IsBusy || healthChecker.IsRunning || catalog.IsLoading;
        var footerH = (isBusy ? 92f : 66f) * scale;
        var footerY = MathF.Max(ImGui.GetCursorPosY() + (12f * scale), winSize.Y - footerH - (14f * scale));
        ImGui.SetCursorPosY(footerY);

        var sepY = ImGui.GetCursorScreenPos().Y;
        drawList.AddLine(
            new Vector2(winPos.X + (14f * scale), sepY),
            new Vector2(winPos.X + winSize.X - (14f * scale), sepY),
            Theme.Col32(Theme.Divider));
        ImGui.Dummy(new Vector2(0f, 10f * scale));

        if (bridge.IsBusy)
        {
            UiWidgets.DrawStatusDot(bridge.ActiveOperation, Theme.Accent, scale, Theme.TextSecondary);
            ImGui.Dummy(new Vector2(0f, 4f * scale));
        }
        else if (healthChecker.IsRunning)
        {
            UiWidgets.DrawStatusDot($"Checking {healthChecker.CheckedCount}/{healthChecker.TotalCount}", Theme.Teal, scale, Theme.TextSecondary);
            ImGui.Dummy(new Vector2(0f, 4f * scale));
        }
        else if (catalog.IsLoading)
        {
            UiWidgets.DrawStatusDot("Syncing catalog...", Theme.Accent, scale, Theme.TextSecondary);
            ImGui.Dummy(new Vector2(0f, 4f * scale));
        }

        var syncUtc = config.LastUpdatedRepoList > 0
            ? config.LastUpdatedRepoList
            : config.LastRemoteRepoListUpdatedUtc;
        var syncText = catalog.IsUsingStaleCache
            ? "Offline (cached)"
            : (syncUtc > 0 ? $"Synced {UiWidgets.FormatRelativeTime(syncUtc)}" : "Not synced yet");
        ImGui.TextColored(catalog.IsUsingStaleCache ? Theme.Warning : Theme.TextMuted, syncText);
        if (ImGui.IsItemHovered() && (config.LastUpdatedRepoList > 0 || config.LastRemoteRepoListUpdatedUtc > 0 || catalog.IsUsingStaleCache))
        {
            var tipLines = new List<string>(3);
            if (catalog.IsUsingStaleCache && !string.IsNullOrEmpty(catalog.LastError))
            {
                tipLines.Add(catalog.LastError);
            }

            if (config.LastUpdatedRepoList > 0)
            {
                tipLines.Add($"Last fetched: {UiWidgets.FormatRelativeTime(config.LastUpdatedRepoList)}");
            }

            if (config.LastRemoteRepoListUpdatedUtc > 0)
            {
                tipLines.Add($"Aetherfeed catalog built: {UiWidgets.FormatRelativeTime(config.LastRemoteRepoListUpdatedUtc)}");
            }

            ImGui.SetTooltip(string.Join("\n", tipLines));
        }

        ImGui.Dummy(new Vector2(0f, 5f * scale));
        if (UiWidgets.DrawGhostIconButton(
                FontAwesomeIcon.Sync,
                "SidebarRefresh",
                scale,
                tooltip: "Force refresh Aetherfeed catalog",
                disabled: catalog.IsLoading))
        {
            catalog.Load(forceRefresh: true);
        }

        ImGui.SameLine(0f, 4f * scale);
        if (UiWidgets.DrawGhostIconButton(
                FontAwesomeIcon.Globe,
                "SidebarWebsite",
                scale,
                tooltip: "Open Aetherfeed website"))
        {
            UiWidgets.OpenUrl(UiWidgets.AetherfeedUrl);
        }

        ImGui.SameLine(0f, 4f * scale);
        if (UiWidgets.DrawGhostIconButton(
                FontAwesomeIcon.CodeBranch,
                "SidebarGitHub",
                scale,
                tooltip: "Open GitHub repository"))
        {
            UiWidgets.OpenUrl(UiWidgets.GitHubRepoUrl);
        }
    }

    private static void DrawSidebarCategory(string title, float scale)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (4f * scale));
        ImGui.TextColored(Theme.TextMuted, title);
        ImGui.Dummy(new Vector2(0f, 4f * scale));
    }

    private void DrawNavItem(
        NavSection section,
        FontAwesomeIcon icon,
        string label,
        string? countText,
        bool isWarning,
        float scale)
    {
        var isActive = activeSection == section;
        var availW = ImGui.GetContentRegionAvail().X;
        var itemH = 34f * scale;
        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + availW, start.Y + itemH);
        var drawList = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton($"##Nav_{section}", new Vector2(availW, itemH));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
        {
            SelectSection(section);
        }

        if (isActive)
        {
            drawList.AddRectFilled(start, end, Theme.Col32(Theme.SurfaceElevated), 6f * scale);
            drawList.AddRectFilled(
                new Vector2(start.X, start.Y + (7f * scale)),
                new Vector2(start.X + (2.5f * scale), end.Y - (7f * scale)),
                Theme.Col32(Theme.Accent),
                1.5f * scale);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(start, end, Theme.Col32(Theme.SubtleBg), 6f * scale);
        }

        var iconColor = isActive ? Theme.TextPrimary : (hovered ? Theme.TextPrimary : Theme.TextMuted);
        var textColor = isActive ? Theme.TextPrimary : (hovered ? Theme.TextPrimary : Theme.TextSecondary);

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconStr = icon.ToIconString();
            var iconSize = ImGui.CalcTextSize(iconStr);
            drawList.AddText(
                new Vector2(start.X + (11f * scale), start.Y + ((itemH - iconSize.Y) * 0.5f)),
                Theme.Col32(iconColor),
                iconStr);
        }

        var labelSize = ImGui.CalcTextSize(label);
        drawList.AddText(
            new Vector2(start.X + (36f * scale), start.Y + ((itemH - labelSize.Y) * 0.5f)),
            Theme.Col32(textColor),
            label);

        if (!string.IsNullOrEmpty(countText))
        {
            var countSize = ImGui.CalcTextSize(countText);
            drawList.AddText(
                new Vector2(end.X - countSize.X - (10f * scale), start.Y + ((itemH - countSize.Y) * 0.5f)),
                Theme.Col32(isWarning ? Theme.Warning : Theme.TextMuted),
                countText);
        }

        ImGui.Dummy(new Vector2(0f, 2f * scale));
    }

    private void DrawContentPane(float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.PanelBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        using var content = ImRaii.Child(
            "##ContentPane",
            Vector2.Zero,
            false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!content)
        {
            return;
        }

        if (bridge.IsUnavailable)
        {
            var drawList = ImGui.GetWindowDrawList();
            var availW = ImGui.GetContentRegionAvail().X;
            var bannerH = 34f * scale;
            var start = ImGui.GetCursorScreenPos();
            var end = new Vector2(start.X + availW, start.Y + bannerH);
            drawList.AddRectFilled(start, end, Theme.Col32(Theme.DangerBg));
            drawList.AddLine(new Vector2(start.X, end.Y - 1f), new Vector2(end.X, end.Y - 1f), Theme.Col32(new Vector4(Theme.Danger.X, Theme.Danger.Y, Theme.Danger.Z, 0.35f)));
            ImGui.SetCursorScreenPos(new Vector2(start.X + (16f * scale), start.Y + ((bannerH - ImGui.GetTextLineHeight()) * 0.5f)));
            ImGui.TextColored(Theme.Danger, "Dalamud internal repo & plugin management is unavailable on this Dalamud version. Catalog browsing remains available.");
            ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y));
            ImGui.Dummy(Vector2.Zero);
        }

        switch (activeSection)
        {
            case NavSection.Repositories:
                repositoriesTab.Draw(currentApiLevel);
                break;
            case NavSection.Plugins:
                pluginsTab.DrawCatalog(currentApiLevel);
                break;
            case NavSection.InstalledPlugins:
                pluginsTab.DrawInstalled();
                break;
            case NavSection.MyRepos:
                myReposTab.Draw(currentApiLevel);
                break;
            case NavSection.Settings:
                settingsTab.Draw(currentApiLevel);
                break;
        }
    }
}
