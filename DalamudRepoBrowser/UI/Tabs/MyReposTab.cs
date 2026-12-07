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
/// Unified flush Master-Detail manager for custom Dalamud repositories configured in <c>ThirdRepoList</c>,
/// with full-width top toolbar, draggable splitter, jitter-free 56px clipper rows, Unused hygiene,
/// multi-URL clipboard import, and parallel health check.
/// </summary>
internal sealed partial class MyReposTab
{
    private enum RepoFilter
    {
        All = 0,
        InUse = 1,
        Unused = 2,
        Disabled = 3,
        Issues = 4,
    }

    private static readonly string[] SortLabels =
    [
        "Dalamud Order",
        "Name",
        "Issues First",
        "Installed Plugins",
        "Enabled First",
        "Latency",
    ];

    private readonly Configuration config;
    private readonly CatalogService catalog;
    private readonly DalamudBridge bridge;
    private readonly RepoHealthChecker healthChecker;
    private readonly PluginIconCache iconCache;
    private readonly IFontHandle headerFont;
    private readonly Action<string> openRepoInDiscover;
    private readonly Action<string> openPluginInInstalled;

    private string addUrlInput = string.Empty;
    private string addUrlError = string.Empty;
    private string searchFilter = string.Empty;
    private RepoFilter filter = RepoFilter.All;
    private string selectedRepoUrl = string.Empty;
    private string pendingSelectRepoNormUrl = string.Empty;
    private bool scrollToSelected;

    private ConfiguredRepoSnapshot? pendingRemoveRepo;
    private bool openRemoveRepoModal;
    private List<ConfiguredRepoSnapshot>? pendingRemoveBroken;
    private bool openRemoveBrokenModal;

    private List<string> pendingImportNewUrls = [];
    private int pendingImportAlreadyConfigured;
    private bool openImportModal;

    private List<ConfiguredRepoSnapshot> pendingUnusedRepos = [];
    private HashSet<string> selectedUnusedUrls = new(StringComparer.OrdinalIgnoreCase);
    private bool openUnusedModal;
    private bool confirmRemoveUnused;

    public MyReposTab(
        Configuration config,
        CatalogService catalog,
        DalamudBridge bridge,
        RepoHealthChecker healthChecker,
        PluginIconCache iconCache,
        IFontHandle headerFont,
        Action<string> openRepoInDiscover,
        Action<string> openPluginInInstalled)
    {
        this.config = config;
        this.catalog = catalog;
        this.bridge = bridge;
        this.healthChecker = healthChecker;
        this.iconCache = iconCache;
        this.headerFont = headerFont;
        this.openRepoInDiscover = openRepoInDiscover;
        this.openPluginInInstalled = openPluginInInstalled;
    }

    public void SelectUnusedFilter()
    {
        searchFilter = string.Empty;
        filter = RepoFilter.Unused;
        scrollToSelected = true;
    }

    public void SelectRepoByUrl(string repoUrl)
    {
        if (string.IsNullOrWhiteSpace(repoUrl))
        {
            return;
        }

        searchFilter = string.Empty;
        filter = RepoFilter.All;
        var norm = RepoUrlHelper.NormalizeForCompare(repoUrl);
        var match = bridge.ConfiguredRepos.FirstOrDefault(r => string.Equals(r.NormalizedUrl, norm, StringComparison.OrdinalIgnoreCase));
        selectedRepoUrl = match?.Url ?? repoUrl.Trim();
        scrollToSelected = true;
    }

    public void Draw(int currentApiLevel)
    {
        var scale = ImGuiHelpers.GlobalScale;

        var configured = bridge.ConfiguredRepos;
        var filtered = BuildFilteredAndSortedList(configured);

        DrawTopBar(configured, filtered, scale, currentApiLevel);

        var avail = ImGui.GetContentRegionAvail();
        var maxListUnscaled = MathF.Max(310f, (avail.X / scale) - 420f);
        var listW = Math.Clamp(config.ListPaneWidth, 300f, maxListUnscaled) * scale;

        DrawMasterFeed(configured, filtered, listW, scale, currentApiLevel);
        ImGui.SameLine(0f, 0f);
        var widthUnscaled = config.ListPaneWidth;
        UiWidgets.DrawVerticalSplitter("##MyReposSplitter", ref widthUnscaled, 390f, 300f, maxListUnscaled, scale, () =>
        {
            config.ListPaneWidth = widthUnscaled;
            config.Save();
        });
        config.ListPaneWidth = widthUnscaled;

        ImGui.SameLine(0f, 0f);
        DrawDetailInspector(filtered, scale, currentApiLevel);

        DrawRemoveRepoModal(scale);
        DrawRemoveBrokenModal(scale);
        DrawImportClipboardModal(scale);
        DrawUnusedCleanupModal(scale);
    }

    private void DrawTopBar(
        IReadOnlyList<ConfiguredRepoSnapshot> configured,
        List<ConfiguredRepoSnapshot> filtered,
        float scale,
        int currentApiLevel)
    {
        var brokenRepos = GetBrokenRepos(configured);
        var unusedRepos = GetUnusedRepos(configured);
        var disabledCount = configured.Count(r => !r.IsEnabled);
        var issueCount = healthChecker.CountIssues(configured);
        var enabledRepos = configured.Where(r => r.IsEnabled).ToList();

        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(16f * scale, 10f * scale));
        using var bar = ImRaii.Child(
            "##MyReposTopBar",
            new Vector2(-1f, 48f * scale),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!bar)
        {
            return;
        }

        var pos = ImGui.GetWindowPos();
        var sz = ImGui.GetWindowSize();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddLine(
            new Vector2(pos.X, pos.Y + sz.Y - 1f),
            new Vector2(pos.X + sz.X, pos.Y + sz.Y - 1f),
            Theme.Col32(Theme.Divider));

        // Thin live progress bar along the bottom edge of the top bar while health check runs
        if (healthChecker.IsRunning && healthChecker.TotalCount > 0)
        {
            var frac = Math.Clamp((float)healthChecker.CheckedCount / healthChecker.TotalCount, 0f, 1f);
            drawList.AddRectFilled(
                new Vector2(pos.X, pos.Y + sz.Y - (2.5f * scale)),
                new Vector2(pos.X + (sz.X * frac), pos.Y + sz.Y),
                Theme.Col32(Theme.Accent));
        }

        var rowY = ImGui.GetCursorPosY();

        // Left: Mutually exclusive partition (In Use + Unused + Disabled = All) + Issues
        ReadOnlySpan<string> tabs =
        [
            "All",
            "In Use",
            unusedRepos.Count > 0 ? $"Unused ({unusedRepos.Count})" : "Unused",
            disabledCount > 0 ? $"Disabled ({disabledCount})" : "Disabled",
            issueCount > 0 ? $"Issues ({issueCount})" : "Issues",
        ];
        ReadOnlySpan<string?> tabTips =
        [
            $"All configured custom repositories ({configured.Count})",
            "Enabled repositories with at least 1 installed plugin",
            "Enabled repositories with 0 installed plugins",
            $"Disabled repositories ({disabledCount})",
            healthChecker.HasResults
                ? "Enabled repositories with load failures, HTTP errors, duplicates, or no compatible plugins"
                : "Enabled repositories with load failures (run Health Check to probe URLs)",
        ];
        filter = (RepoFilter)UiWidgets.DrawSegmentedControl("MyRepoFilterSeg", tabs, (int)filter, scale, tooltips: tabTips);

        // Right: Search + Sort + Add (+) + Health Check + Overflow (⋯)
        var sortW = 136f * scale;
        var iconsW = (28f * 3f * scale) + (14f * scale);
        var rightW = sortW + iconsW + (16f * scale);

        ImGui.SameLine(0f, 12f * scale);
        ImGui.SetCursorPosY(rowY);
        var searchW = MathF.Max(110f * scale, ImGui.GetContentRegionAvail().X - rightW);
        UiWidgets.DrawSearchInput("##MyReposSearch", "Filter repos...", ref searchFilter, searchW, scale);

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var sortIdx = Math.Clamp(config.MyReposSort, 0, SortLabels.Length - 1);
        if (UiWidgets.DrawSortCombo("##MyReposSort", ref sortIdx, SortLabels, sortW, scale))
        {
            config.MyReposSort = sortIdx;
            config.Save();
            scrollToSelected = true;
        }

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var addPopupOpen = ImGui.IsPopupOpen("##AddRepoPopup");
        if (UiWidgets.DrawGhostIconButton(FontAwesomeIcon.Plus, "OpenAddRepo", scale, "Add repository URL or paste list", addPopupOpen ? Theme.Accent : Theme.TextSecondary, disabled: bridge.IsBusy, buttonSize: 28f))
        {
            addUrlError = string.Empty;
            ImGui.OpenPopup("##AddRepoPopup");
        }

        var addBtnMax = ImGui.GetItemRectMax();
        DrawAddRepoPopup(addBtnMax, configured, scale);

        ImGui.SameLine(0f, 3f * scale);
        if (healthChecker.IsRunning)
        {
            if (UiWidgets.DrawGhostIconButton(
                    FontAwesomeIcon.Stop,
                    "CancelHealthIcon",
                    scale,
                    $"Cancel health check ({healthChecker.CheckedCount}/{healthChecker.TotalCount})",
                    Theme.Warning,
                    buttonSize: 28f))
            {
                healthChecker.Cancel();
            }
        }
        else
        {
            if (UiWidgets.DrawGhostIconButton(
                    FontAwesomeIcon.Heartbeat,
                    "RunHealthIcon",
                    scale,
                    "Run Health Check on enabled repos",
                    Theme.TextSecondary,
                    disabled: enabledRepos.Count == 0,
                    buttonSize: 28f))
            {
                healthChecker.StartCheck(enabledRepos, currentApiLevel);
            }
        }

        ImGui.SameLine(0f, 3f * scale);
        var overflowOpen = ImGui.IsPopupOpen("##MyReposOverflowPopup");
        if (UiWidgets.DrawGhostIconButton(FontAwesomeIcon.EllipsisH, "MyReposOverflow", scale, "More repository actions", overflowOpen ? Theme.Accent : Theme.TextSecondary, buttonSize: 28f))
        {
            ImGui.OpenPopup("##MyReposOverflowPopup");
        }

        var overflowBtnMax = ImGui.GetItemRectMax();
        DrawOverflowPopup(overflowBtnMax, configured, unusedRepos, brokenRepos, scale, currentApiLevel);
    }

    private void DrawMasterFeed(
        IReadOnlyList<ConfiguredRepoSnapshot> configured,
        List<ConfiguredRepoSnapshot> filtered,
        float width,
        float scale,
        int currentApiLevel)
    {
        using var outerBg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var outerPad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        using var container = ImRaii.Child(
            "##MyReposFeedContainer",
            new Vector2(width, -1f),
            false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!container)
        {
            return;
        }

        // Clean contextual action bar pinned at the top of the Unused feed (never crowds the main top bar)
        if (filter == RepoFilter.Unused)
        {
            var unusedRepos = GetUnusedRepos(configured);
            if (unusedRepos.Count > 0)
            {
                using (ImRaii.PushColor(ImGuiCol.ChildBg, Theme.SurfaceBg))
                using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(14f * scale, 8f * scale)))
                using (var strip = ImRaii.Child(
                           "##UnusedActionStrip",
                           new Vector2(-1f, 44f * scale),
                           false,
                           ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                {
                    if (strip)
                    {
                        var sp = ImGui.GetWindowPos();
                        var ss = ImGui.GetWindowSize();
                        ImGui.GetWindowDrawList().AddLine(
                            new Vector2(sp.X, sp.Y + ss.Y - 1f),
                            new Vector2(sp.X + ss.X, sp.Y + ss.Y - 1f),
                            Theme.Col32(Theme.Divider));

                        var stripRowY = ImGui.GetCursorPosY();
                        var btnW = UiWidgets.MeasureButtonWidth("Clean Up...", scale);
                        var textY = stripRowY + MathF.Max(0f, ((28f * scale) - ImGui.GetTextLineHeight()) * 0.5f);
                        var availW = ImGui.GetContentRegionAvail().X;

                        ImGui.SetCursorPosY(textY);
                        var labelText = $"{unusedRepos.Count} enabled · 0 installed";
                        ImGui.TextColored(Theme.TextSecondary, labelText);

                        ImGui.SameLine();
                        ImGui.SetCursorPos(new Vector2(ImGui.GetStyle().WindowPadding.X + MathF.Max(0f, availW - btnW), stripRowY));
                        if (UiWidgets.DrawSecondaryButton(
                                "Clean Up...##UnusedStripBtn",
                                scale,
                                new Vector2(btnW, 0f),
                                active: true,
                                disabled: bridge.IsBusy,
                                tooltip: "Disable or remove unused repositories in bulk"))
                        {
                            OpenUnusedCleanupModal(unusedRepos);
                        }
                    }
                }
            }
        }

        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(0f, 6f * scale));
        using var scroll = ImRaii.Child(
            "##MyReposListScroll",
            new Vector2(-1f, -1f),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!scroll)
        {
            return;
        }

        if (filtered.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(16f * scale, 16f * scale));
            if (filter == RepoFilter.Issues && !healthChecker.HasResults && string.IsNullOrWhiteSpace(searchFilter))
            {
                var enabledForCheck = configured.Where(r => r.IsEnabled).ToList();
                using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + MathF.Max(160f * scale, width - (32f * scale))))
                {
                    ImGui.TextColored(Theme.TextMuted, "No load failures detected. Run Health Check to probe enabled repository URLs.");
                }

                ImGui.Dummy(new Vector2(0f, 8f * scale));
                ImGui.SetCursorPosX(16f * scale);
                if (UiWidgets.DrawSecondaryButton(
                        healthChecker.IsRunning ? "Checking...##EmptyRunHealth" : "Run Health Check##EmptyRunHealth",
                        scale,
                        disabled: enabledForCheck.Count == 0 || healthChecker.IsRunning))
                {
                    healthChecker.StartCheck(enabledForCheck, currentApiLevel);
                }
            }
            else
            {
                ImGui.TextColored(Theme.TextMuted, configured.Count == 0 ? "No custom repositories configured." : "No repositories match.");
            }

            return;
        }

        if (!string.IsNullOrEmpty(pendingSelectRepoNormUrl))
        {
            var foundPending = filtered.FirstOrDefault(r => string.Equals(r.NormalizedUrl, pendingSelectRepoNormUrl, StringComparison.OrdinalIgnoreCase));
            if (foundPending is not null)
            {
                selectedRepoUrl = foundPending.Url;
                pendingSelectRepoNormUrl = string.Empty;
                scrollToSelected = true;
            }
        }

        var selectedIndex = filtered.FindIndex(r => string.Equals(r.Url, selectedRepoUrl, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            selectedIndex = 0;
            selectedRepoUrl = filtered[0].Url;
        }

        var arrowNext = UiWidgets.HandleListArrowNavigation(selectedIndex, filtered.Count);
        if (arrowNext >= 0)
        {
            selectedIndex = arrowNext;
            selectedRepoUrl = filtered[selectedIndex].Url;
            scrollToSelected = true;
        }

        var rowH = 56f * scale;
        if (scrollToSelected)
        {
            var targetY = MathF.Max(0f, (selectedIndex * rowH) - (ImGui.GetWindowHeight() * 0.30f));
            ImGui.SetScrollY(targetY);
            scrollToSelected = false;
        }

        var rowW = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();

        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        {
            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(filtered.Count, rowH);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    DrawMasterRow(filtered[i], i, i == selectedIndex, rowW, rowH, scale, currentApiLevel, drawList);
                }
            }

            clipper.End();
        }
    }

    private void DrawMasterRow(
        ConfiguredRepoSnapshot snap,
        int index,
        bool isSelected,
        float width,
        float rowH,
        float scale,
        int currentApiLevel,
        ImDrawListPtr drawList)
    {
        catalog.TryGetRepo(snap.Url, out var known);
        healthChecker.TryGetResult(snap.Url, out var health);
        var isBusy = bridge.IsRepoBusy(snap.Url);

        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + width, start.Y + rowH);
        var fillMin = new Vector2(start.X + (6f * scale), start.Y + (2f * scale));
        var fillMax = new Vector2(end.X - (6f * scale), end.Y - (2f * scale));

        ImGui.InvisibleButton($"##MyRepoRow_{index}", new Vector2(width, rowH));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
        {
            selectedRepoUrl = snap.Url;
        }

        using (UiWidgets.PushPopupMenuStyle(scale))
        using (var ctx = ImRaii.ContextPopupItem($"##MyRepoCtx_{index}"))
        {
            if (ctx)
            {
                var ctxTitle = known is not null && !string.IsNullOrEmpty(known.FullName)
                    ? known.FullName
                    : RepoUrlHelper.GetDisplayLabel(snap.Url);
                var ctxSub = snap.IsEnabled
                    ? $"{snap.InstalledPluginCount} installed · {snap.DalamudPluginCount} available"
                    : "Disabled";
                UiWidgets.DrawContextMenuHeader(ctxTitle, ctxSub, scale);

                if (UiWidgets.DrawContextMenuItem(snap.IsEnabled ? "Disable Repository" : "Enable Repository", scale, !isBusy && !bridge.IsBusy))
                {
                    _ = Task.Run(() => bridge.ToggleRepoAsync(snap.Url));
                }

                if (UiWidgets.DrawContextMenuItem("Check Health", scale, !healthChecker.IsRunning))
                {
                    healthChecker.StartCheck([snap], currentApiLevel);
                }

                if (UiWidgets.DrawContextMenuItem("Copy URL", scale))
                {
                    UiWidgets.CopyToClipboard(snap.Url, "repository URL");
                }

                if (known is not null && UiWidgets.DrawContextMenuItem("View in Repositories", scale))
                {
                    openRepoInDiscover(known.Url);
                }

                UiWidgets.DrawContextMenuSeparator(scale);
                if (UiWidgets.DrawContextMenuItem("Remove...", scale, !isBusy && !bridge.IsBusy, Theme.Danger))
                {
                    pendingRemoveRepo = snap;
                    openRemoveRepoModal = true;
                }
            }
        }

        if (isSelected)
        {
            drawList.AddRectFilled(fillMin, fillMax, Theme.Col32(Theme.SelectionBg), 6f * scale);
            drawList.AddRectFilled(
                new Vector2(fillMin.X, fillMin.Y + (8f * scale)),
                new Vector2(fillMin.X + (2.5f * scale), fillMax.Y - (8f * scale)),
                Theme.Col32(Theme.Accent),
                1.5f * scale);
        }
        else if (hovered)
        {
            drawList.AddRectFilled(fillMin, fillMax, Theme.Col32(Theme.SubtleBg), 6f * scale);
        }

        var leftX = start.X + (14f * scale);
        if (config.ShowPluginIcons)
        {
            var iconDim = 30f * scale;
            var iconPos = new Vector2(leftX, start.Y + ((rowH - iconDim) * 0.5f));
            if (known is not null)
            {
                UiWidgets.DrawRepoIconTile(iconCache, known, iconPos, iconDim, 6f * scale);
            }
            else
            {
                UiWidgets.DrawPluginIcon(iconCache, null, RepoUrlHelper.GetDisplayLabel(snap.Url), iconPos, iconDim, 6f * scale);
            }

            leftX += iconDim + (11f * scale);
        }

        var label = known is not null && !string.IsNullOrEmpty(known.FullName)
            ? known.FullName
            : RepoUrlHelper.GetDisplayLabel(snap.Url);

        var availCount = snap.DalamudPluginCount > 0 ? snap.DalamudPluginCount : (known?.Plugins.Count ?? 0);
        var dotColor = GetRowStatusColor(snap, health);
        var rightText = health is not null
            ? health.Status switch
            {
                RepoHealthStatus.Healthy => $"{health.LatencyMs}ms",
                RepoHealthStatus.Error => health.HttpStatusCode > 0 ? $"{health.HttpStatusCode}" : "Err",
                RepoHealthStatus.Warning => health.IsDuplicate ? "Dup" : "Warn",
                RepoHealthStatus.Checking => "...",
                _ => string.Empty,
            }
            : (availCount > 0 ? $"{availCount} plugin{(availCount == 1 ? string.Empty : "s")}" : string.Empty);

        var rightReserve = (28f * scale) + (string.IsNullOrEmpty(rightText) ? 0f : ImGui.CalcTextSize(rightText).X + (8f * scale));
        var textMaxW = MathF.Max(60f * scale, end.X - rightReserve - leftX);

        var nameTrunc = UiWidgets.DrawTextEllipsis(
            drawList,
            new Vector2(leftX, start.Y + (9f * scale)),
            textMaxW,
            Theme.Col32(snap.IsEnabled ? Theme.TextPrimary : Theme.TextSecondary),
            label);

        var shortHost = RepoUrlHelper.GetDisplayLabel(snap.Url);
        var repeatsTitle = string.Equals(shortHost, label, StringComparison.OrdinalIgnoreCase);
        var secondPart = repeatsTitle
            ? (Uri.TryCreate(snap.Url, UriKind.Absolute, out var hostUri)
                ? (hostUri.Host.EndsWith("github.com", StringComparison.OrdinalIgnoreCase)
                   || hostUri.Host.EndsWith("githubusercontent.com", StringComparison.OrdinalIgnoreCase)
                    ? "GitHub"
                    : hostUri.Host)
                : string.Empty)
            : shortHost;
        var firstPart = snap.InstalledPluginCount > 0
            ? $"{snap.InstalledPluginCount} installed"
            : (snap.IsEnabled ? "0 installed" : "Disabled");
        var sub = !string.IsNullOrEmpty(secondPart) ? $"{firstPart} · {secondPart}" : firstPart;
        UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, start.Y + (30f * scale)), textMaxW, Theme.Col32(isSelected ? Theme.TextSecondary : Theme.TextMuted), sub);

        var dotR = 3.5f * scale;
        var dotX = end.X - (14f * scale) - dotR;
        drawList.AddCircleFilled(new Vector2(dotX, start.Y + (rowH * 0.5f)), dotR, Theme.Col32(dotColor));

        if (!string.IsNullOrEmpty(rightText))
        {
            var rtSize = ImGui.CalcTextSize(rightText);
            var rtColor = health?.Status switch
            {
                RepoHealthStatus.Error => Theme.Danger,
                RepoHealthStatus.Warning => Theme.Warning,
                _ => Theme.TextMuted,
            };
            var rtPos = new Vector2(dotX - dotR - (8f * scale) - rtSize.X, start.Y + ((rowH - rtSize.Y) * 0.5f));
            drawList.AddText(rtPos, Theme.Col32(rtColor), rightText);
            if (hovered && health is null && ImGui.IsMouseHoveringRect(rtPos, new Vector2(end.X, end.Y)))
            {
                ImGui.SetTooltip($"{availCount} plugin{(availCount == 1 ? string.Empty : "s")} available in this repository");
            }
            else if (nameTrunc && hovered)
            {
                ImGui.SetTooltip($"{label}\n{snap.Url}");
            }
        }
        else if (nameTrunc && hovered)
        {
            ImGui.SetTooltip($"{label}\n{snap.Url}");
        }
    }

    private List<ConfiguredRepoSnapshot> BuildFilteredAndSortedList(IReadOnlyList<ConfiguredRepoSnapshot> configured)
    {
        var query = searchFilter.Trim();
        var list = new List<ConfiguredRepoSnapshot>(configured.Count);

        foreach (var repo in configured)
        {
            if (filter == RepoFilter.InUse && (!repo.IsEnabled || repo.InstalledPluginCount == 0)) continue;
            if (filter == RepoFilter.Unused && (!repo.IsEnabled || repo.InstalledPluginCount > 0)) continue;
            if (filter == RepoFilter.Disabled && repo.IsEnabled) continue;
            if (filter == RepoFilter.Issues && !HasIssue(repo)) continue;

            if (!string.IsNullOrEmpty(query))
            {
                catalog.TryGetRepo(repo.Url, out var known);
                var label = known is not null && !string.IsNullOrEmpty(known.FullName)
                    ? known.FullName
                    : RepoUrlHelper.GetDisplayLabel(repo.Url);

                if (!label.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && !repo.Url.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            list.Add(repo);
        }

        var sortMode = Math.Clamp(config.MyReposSort, 0, SortLabels.Length - 1);
        if (sortMode != 0)
        {
            list.Sort((a, b) => CompareConfiguredRepos(a, b, sortMode));
        }

        return list;
    }

    private int CompareConfiguredRepos(ConfiguredRepoSnapshot a, ConfiguredRepoSnapshot b, int sortMode)
    {
        string LabelOf(ConfiguredRepoSnapshot r) =>
            catalog.TryGetRepo(r.Url, out var k) && k is not null && !string.IsNullOrEmpty(k.FullName)
                ? k.FullName
                : RepoUrlHelper.GetDisplayLabel(r.Url);

        int IssueRank(ConfiguredRepoSnapshot r)
        {
            if (healthChecker.TryGetResult(r.Url, out var h) && h is not null)
            {
                if (h.Status == RepoHealthStatus.Error) return 0;
                if (h.Status == RepoHealthStatus.Warning) return 1;
            }

            if (r.IsEnabled && string.Equals(r.DalamudState, "Fail", StringComparison.OrdinalIgnoreCase)) return 0;
            return 2;
        }

        long LatencyOf(ConfiguredRepoSnapshot r) =>
            healthChecker.TryGetResult(r.Url, out var h) && h is { LatencyMs: > 0 } ? h.LatencyMs : long.MaxValue;

        return sortMode switch
        {
            1 => string.Compare(LabelOf(a), LabelOf(b), StringComparison.OrdinalIgnoreCase),
            2 => IssueRank(a) != IssueRank(b)
                ? IssueRank(a).CompareTo(IssueRank(b))
                : string.Compare(LabelOf(a), LabelOf(b), StringComparison.OrdinalIgnoreCase),
            3 => b.InstalledPluginCount != a.InstalledPluginCount
                ? b.InstalledPluginCount.CompareTo(a.InstalledPluginCount)
                : string.Compare(LabelOf(a), LabelOf(b), StringComparison.OrdinalIgnoreCase),
            4 => b.IsEnabled != a.IsEnabled
                ? b.IsEnabled.CompareTo(a.IsEnabled)
                : string.Compare(LabelOf(a), LabelOf(b), StringComparison.OrdinalIgnoreCase),
            5 => LatencyOf(a).CompareTo(LatencyOf(b)),
            _ => 0,
        };
    }

    private static Vector4 GetRowStatusColor(ConfiguredRepoSnapshot snap, RepoHealthResult? health)
    {
        if (health is not null)
        {
            return health.Status switch
            {
                RepoHealthStatus.Error => Theme.Danger,
                RepoHealthStatus.Warning => Theme.Warning,
                RepoHealthStatus.Healthy => Theme.Success,
                RepoHealthStatus.Checking => Theme.Accent,
                _ => Theme.TextMuted,
            };
        }

        if (!snap.IsEnabled) return Theme.TextMuted;
        if (string.Equals(snap.DalamudState, "Fail", StringComparison.OrdinalIgnoreCase)) return Theme.Danger;
        if (string.Equals(snap.DalamudState, "Success", StringComparison.OrdinalIgnoreCase)) return Theme.Success;
        return Theme.TextSecondary;
    }

    private bool HasIssue(ConfiguredRepoSnapshot repo)
    {
        if (!repo.IsEnabled)
        {
            return false;
        }

        if (healthChecker.TryGetResult(repo.Url, out var result)
            && result is { Status: RepoHealthStatus.Error or RepoHealthStatus.Warning })
        {
            return true;
        }

        return string.Equals(repo.DalamudState, "Fail", StringComparison.OrdinalIgnoreCase);
    }

    private static List<ConfiguredRepoSnapshot> GetUnusedRepos(IReadOnlyList<ConfiguredRepoSnapshot> configured) =>
        configured.Where(r => r.IsEnabled && r.InstalledPluginCount == 0).ToList();

    private List<ConfiguredRepoSnapshot> GetBrokenRepos(IReadOnlyList<ConfiguredRepoSnapshot> configured)
    {
        var list = new List<ConfiguredRepoSnapshot>();
        foreach (var repo in configured)
        {
            if (healthChecker.TryGetResult(repo.Url, out var result) && result is { Status: RepoHealthStatus.Error })
            {
                list.Add(repo);
            }
        }

        return list;
    }
}
