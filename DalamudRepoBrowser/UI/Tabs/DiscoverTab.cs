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
/// Unified flush Master-Detail Aetherfeed v2 repository browser with a full-width top toolbar,
/// draggable splitter, jitter-free 56px clipper rows, Puni.sh logo badges, and expandable plugin cards.
/// </summary>
internal sealed partial class DiscoverTab
{
    private static readonly string[] SortLabels =
    [
        "Recently Updated",
        "Name",
        "Plugin Count",
        "Owner",
    ];

    private readonly Configuration config;
    private readonly CatalogService catalog;
    private readonly DalamudBridge bridge;
    private readonly PluginIconCache iconCache;
    private readonly IFontHandle headerFont;
    private readonly HashSet<string> prevSeenRepos;
    private readonly Action<string, string> openPluginInCatalog;

    private readonly HashSet<string> expandedDescriptions = new(StringComparer.OrdinalIgnoreCase);

    private string searchText = string.Empty;
    private string selectedRepoNormUrl = string.Empty;
    private string pinnedRepoNormUrl = string.Empty;
    private bool scrollToSelected;
    private bool bypassFiltersForSearch;

    private int cachedCatalogVersion = -1;
    private int cachedSort = -1;
    private int cachedMaxPlugins = -1;
    private bool cachedLimitPlugins;
    private int cachedApiLevel = -1;
    private bool cachedShowOutdated;
    private bool cachedHideClosed;
    private bool cachedHideAi;
    private bool cachedHideEnabled;
    private bool cachedBypass;
    private string cachedSearch = string.Empty;
    private string cachedLangSig = string.Empty;
    private string cachedPinned = string.Empty;
    private int cachedEnabledHash;

    private List<RepoEntry> visibleRepos = [];
    private int hiddenSearchMatches;
    private int hiddenByOutdated;
    private int hiddenByOtherFilters;

    private sealed class RepoEntry
    {
        public required RepoInfo Repo { get; init; }
        public required List<PluginInfo> MatchingPlugins { get; init; }
        public required bool IsNew { get; init; }
    }

    public DiscoverTab(
        Configuration config,
        CatalogService catalog,
        DalamudBridge bridge,
        PluginIconCache iconCache,
        IFontHandle headerFont,
        HashSet<string> prevSeenRepos,
        Action<string, string> openPluginInCatalog)
    {
        this.config = config;
        this.catalog = catalog;
        this.bridge = bridge;
        this.iconCache = iconCache;
        this.headerFont = headerFont;
        this.prevSeenRepos = prevSeenRepos;
        this.openPluginInCatalog = openPluginInCatalog;
    }

    public void SelectRepoByUrl(string repoUrl)
    {
        var norm = RepoUrlHelper.NormalizeForCompare(repoUrl);
        if (string.IsNullOrEmpty(norm))
        {
            return;
        }

        searchText = string.Empty;
        bypassFiltersForSearch = false;
        selectedRepoNormUrl = norm;
        pinnedRepoNormUrl = norm;
        scrollToSelected = true;
    }

    public void Draw(int currentApiLevel)
    {
        var scale = ImGuiHelpers.GlobalScale;

        if (string.IsNullOrWhiteSpace(searchText) && bypassFiltersForSearch)
        {
            bypassFiltersForSearch = false;
        }

        EnsureReposFresh(currentApiLevel);

        DrawTopBar(scale);
        DrawSafetyBanner(scale);

        if (catalog.IsLoading && catalog.Repos.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(20f * scale, ImGui.GetCursorPosY() + (14f * scale)));
            UiWidgets.DrawStatusDot("Loading Aetherfeed v2 catalog...", Theme.Accent, scale, Theme.TextSecondary);
            return;
        }

        if (!string.IsNullOrEmpty(catalog.LastError) && catalog.Repos.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(20f * scale, ImGui.GetCursorPosY() + (14f * scale)));
            ImGui.TextColored(Theme.Danger, catalog.LastError);
            ImGui.SetCursorPosX(20f * scale);
            if (UiWidgets.DrawPrimaryButton("Retry##RetryCatalog", scale))
            {
                catalog.Load(forceRefresh: true);
            }

            return;
        }

        var avail = ImGui.GetContentRegionAvail();
        var maxListUnscaled = MathF.Max(310f, (avail.X / scale) - 420f);
        var listW = Math.Clamp(config.ListPaneWidth, 300f, maxListUnscaled) * scale;

        DrawMasterFeed(listW, scale);
        ImGui.SameLine(0f, 0f);
        var widthUnscaled = config.ListPaneWidth;
        UiWidgets.DrawVerticalSplitter("##RepoSplitter", ref widthUnscaled, 390f, 300f, maxListUnscaled, scale, () =>
        {
            config.ListPaneWidth = widthUnscaled;
            config.Save();
        });
        config.ListPaneWidth = widthUnscaled;

        ImGui.SameLine(0f, 0f);
        DrawDetailInspector(scale, currentApiLevel);
    }

    private void DrawTopBar(float scale)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(16f * scale, 10f * scale));
        using var bar = ImRaii.Child(
            "##RepoTopBar",
            new Vector2(-1f, 48f * scale),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!bar)
        {
            return;
        }

        var pos = ImGui.GetWindowPos();
        var sz = ImGui.GetWindowSize();
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(pos.X, pos.Y + sz.Y - 1f),
            new Vector2(pos.X + sz.X, pos.Y + sz.Y - 1f),
            Theme.Col32(Theme.Divider));

        var rowY = ImGui.GetCursorPosY();
        var controlH = 28f * scale;
        var textY = rowY + MathF.Max(0f, (controlH - ImGui.GetTextLineHeight()) * 0.5f);

        // Left: Page title + subtle live count + Reset link if filtered
        ImGui.SetCursorPosY(textY);
        ImGui.TextColored(Theme.TextPrimary, "Repositories");

        var activeFilters = CountActiveFilters();
        var hasResettableFilters = activeFilters > 0 || bypassFiltersForSearch;
        var countStr = visibleRepos.Count < catalog.Repos.Count
            ? $"{visibleRepos.Count:N0} of {catalog.Repos.Count:N0}"
            : $"{visibleRepos.Count:N0}";

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(textY);
        ImGui.TextColored(Theme.TextMuted, countStr);
        if (ImGui.IsItemHovered() && visibleRepos.Count < catalog.Repos.Count)
        {
            var hidden = catalog.Repos.Count - visibleRepos.Count;
            var reason = activeFilters == 0 && string.IsNullOrWhiteSpace(searchText)
                ? $"Showing current-API compatible repositories ({hidden:N0} older-API repos hidden by default). Toggle in Filters to include older API levels."
                : $"{hidden:N0} repositories hidden by current search/filters.";
            ImGui.SetTooltip(reason);
        }

        if (hasResettableFilters)
        {
            ImGui.SameLine(0f, 8f * scale);
            ImGui.SetCursorPosY(textY);
            if (UiWidgets.DrawTextLink("Reset", Theme.Accent, "Reset active filters"))
            {
                ResetFilters();
            }
        }

        // Right/Center: Wide Search + Filters + Sort (aligned cleanly to right window padding)
        var filterLabel = activeFilters > 0 ? $"Filters ({activeFilters})##RepoFlt" : "Filters##RepoFlt";
        var filterW = (activeFilters > 0 ? 96f : 72f) * scale;
        var sortW = 152f * scale;
        var rightControlsW = filterW + sortW + (16f * scale);

        ImGui.SameLine(0f, 16f * scale);
        ImGui.SetCursorPosY(rowY);
        var searchW = MathF.Max(150f * scale, ImGui.GetContentRegionAvail().X - rightControlsW);
        UiWidgets.DrawSearchInput("##RepoSearch", "Search repositories, plugins, or authors...", ref searchText, searchW, scale);

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var filterPopupOpen = ImGui.IsPopupOpen("##RepoFiltersPopup");
        if (UiWidgets.DrawSecondaryButton(filterLabel, scale, new Vector2(filterW, 0f), active: activeFilters > 0 || filterPopupOpen))
        {
            ImGui.OpenPopup("##RepoFiltersPopup");
        }

        var filterBtnMax = ImGui.GetItemRectMax();
        DrawFiltersPopup(filterBtnMax, scale);

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var sortIdx = Math.Clamp(config.RepoSort, 0, SortLabels.Length - 1);
        if (UiWidgets.DrawSortCombo("##RepoSort", ref sortIdx, SortLabels, sortW, scale))
        {
            config.RepoSort = sortIdx;
            config.Save();
            scrollToSelected = true;
        }
    }

    private void DrawSafetyBanner(float scale)
    {
        if (config.DismissedModernWarning)
        {
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var availW = ImGui.GetContentRegionAvail().X;
        var padX = 16f * scale;
        var padY = 8f * scale;
        var dismissW = 22f * scale;
        var textW = MathF.Max(140f * scale, availW - (padX * 2f) - dismissW - (10f * scale));
        var textSize = ImGui.CalcTextSize(UiWidgets.SafetyDisclaimerText, false, textW);
        var bannerH = MathF.Max(32f * scale, textSize.Y + (padY * 2f));
        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + availW, start.Y + bannerH);

        drawList.AddRectFilled(start, end, Theme.Col32(Theme.WarningBg));
        drawList.AddLine(new Vector2(start.X, end.Y - 1f), new Vector2(end.X, end.Y - 1f), Theme.Col32(new Vector4(Theme.Warning.X, Theme.Warning.Y, Theme.Warning.Z, 0.25f)));

        ImGui.SetCursorScreenPos(new Vector2(start.X + padX, start.Y + ((bannerH - textSize.Y) * 0.5f)));
        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + textW))
        {
            ImGui.TextColored(Theme.TextSecondary, UiWidgets.SafetyDisclaimerText);
        }

        ImGui.SetCursorScreenPos(new Vector2(end.X - dismissW - (10f * scale), start.Y + ((bannerH - dismissW) * 0.5f)));
        if (UiWidgets.DrawGhostIconButton(FontAwesomeIcon.Times, "DismissSafety", scale, "Dismiss notice", Theme.TextMuted, buttonSize: 20f))
        {
            config.DismissedModernWarning = true;
            config.Save();
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawMasterFeed(float width, float scale)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(0f, 6f * scale));
        using var listChild = ImRaii.Child(
            "##RepoListScroll",
            new Vector2(width, -1f),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!listChild)
        {
            return;
        }

        if (visibleRepos.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(16f * scale, 16f * scale));
            ImGui.TextColored(Theme.TextMuted, "No repositories match your search.");
            DrawHiddenMatchesNotice(scale);
            return;
        }

        var selectedIndex = visibleRepos.FindIndex(e => string.Equals(e.Repo.NormalizedUrl, selectedRepoNormUrl, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            selectedIndex = 0;
            selectedRepoNormUrl = visibleRepos[0].Repo.NormalizedUrl;
        }

        var arrowNext = UiWidgets.HandleListArrowNavigation(selectedIndex, visibleRepos.Count);
        if (arrowNext >= 0)
        {
            selectedIndex = arrowNext;
            selectedRepoNormUrl = visibleRepos[selectedIndex].Repo.NormalizedUrl;
            pinnedRepoNormUrl = string.Empty;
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

        // Zero ItemSpacing guarantees InvisibleButton advances by EXACTLY rowH (zero clipper scroll jitter!)
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        {
            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(visibleRepos.Count, rowH);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    DrawMasterRepoRow(visibleRepos[i], i, i == selectedIndex, rowW, rowH, scale, drawList);
                }
            }

            clipper.End();
        }

        DrawHiddenMatchesNotice(scale);
    }

    private void DrawHiddenMatchesNotice(float scale)
    {
        if (hiddenSearchMatches <= 0 || bypassFiltersForSearch || string.IsNullOrWhiteSpace(searchText))
        {
            return;
        }

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        ImGui.SetCursorPosX(14f * scale);

        var reason = hiddenByOutdated > 0 && hiddenByOtherFilters > 0
            ? $"{hiddenByOutdated} outdated, {hiddenByOtherFilters} filtered"
            : (hiddenByOutdated > 0 ? "older API" : "active filters");
        ImGui.TextColored(Theme.TextMuted, $"{hiddenSearchMatches} more hidden ({reason})");
        ImGui.SameLine(0f, 6f * scale);
        if (UiWidgets.DrawTextLink("Show", Theme.Accent, "Temporarily include hidden matches for this search"))
        {
            bypassFiltersForSearch = true;
        }

        ImGui.Dummy(new Vector2(0f, 8f * scale));
    }

    private void DrawMasterRepoRow(RepoEntry entry, int index, bool isSelected, float width, float rowH, float scale, ImDrawListPtr drawList)
    {
        var repo = entry.Repo;
        var isEnabled = bridge.IsRepoEnabled(repo.Url);
        var isBusy = bridge.IsRepoBusy(repo.Url);

        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + width, start.Y + rowH);
        var fillMin = new Vector2(start.X + (6f * scale), start.Y + (2f * scale));
        var fillMax = new Vector2(end.X - (6f * scale), end.Y - (2f * scale));

        ImGui.InvisibleButton($"##MasterRepo_{index}", new Vector2(width, rowH));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
        {
            selectedRepoNormUrl = repo.NormalizedUrl;
            pinnedRepoNormUrl = string.Empty;
        }

        using (UiWidgets.PushPopupMenuStyle(scale))
        using (var ctx = ImRaii.ContextPopupItem($"##MasterRepoCtx_{index}"))
        {
            if (ctx)
            {
                var ctxTitle = !string.IsNullOrEmpty(repo.FullName) ? repo.FullName : RepoUrlHelper.GetDisplayLabel(repo.Url);
                var ctxSub = $"{entry.MatchingPlugins.Count} plugin{(entry.MatchingPlugins.Count == 1 ? string.Empty : "s")} · {(isEnabled ? "Enabled" : "Not enabled")}";
                UiWidgets.DrawContextMenuHeader(ctxTitle, ctxSub, scale);

                if (UiWidgets.DrawContextMenuItem(isEnabled ? "Disable Repository" : "Add & Enable Repository", scale, !isBusy && !bridge.IsBusy))
                {
                    _ = Task.Run(() => bridge.ToggleRepoAsync(repo.Url));
                }

                if (UiWidgets.DrawContextMenuItem("Copy Manifest URL", scale))
                {
                    UiWidgets.CopyToClipboard(repo.Url, "repository URL");
                }

                if (!string.IsNullOrEmpty(repo.GitRepoUrl) || !string.IsNullOrEmpty(repo.DiscordUrl))
                {
                    UiWidgets.DrawContextMenuSeparator(scale);
                }

                if (!string.IsNullOrEmpty(repo.GitRepoUrl)
                    && UiWidgets.DrawContextMenuItem($"Open {UiWidgets.GetExternalLinkLabel(repo.GitRepoUrl, false)}", scale))
                {
                    UiWidgets.OpenUrl(repo.GitRepoUrl);
                }

                if (!string.IsNullOrEmpty(repo.DiscordUrl) && UiWidgets.DrawContextMenuItem("Open Discord", scale))
                {
                    UiWidgets.OpenUrl(repo.DiscordUrl);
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
            var iconDim = 32f * scale;
            UiWidgets.DrawRepoIconTile(iconCache, repo, new Vector2(leftX, start.Y + ((rowH - iconDim) * 0.5f)), iconDim, 6f * scale);
            leftX += iconDim + (11f * scale);
        }

        var badgeW = UiWidgets.MeasureCompactTierBadgeWidth(repo.Tier, scale);
        var rightReserve = (14f * scale) + (badgeW > 0f ? badgeW + (8f * scale) : 0f);
        var titleMaxW = MathF.Max(60f * scale, end.X - rightReserve - leftX);
        var titleY = start.Y + (9f * scale);

        var ownerColor = isSelected ? Theme.TextSecondary : Theme.TextMuted;
        var titleTruncated = false;
        if (!string.IsNullOrEmpty(repo.Owner) && !string.IsNullOrEmpty(repo.Name)
            && !string.Equals(repo.Owner, repo.Name, StringComparison.OrdinalIgnoreCase))
        {
            var ownerPrefix = repo.Owner + "/";
            var ownerW = ImGui.CalcTextSize(ownerPrefix).X;
            if (ownerW < titleMaxW * 0.58f)
            {
                drawList.AddText(new Vector2(leftX, titleY), Theme.Col32(ownerColor), ownerPrefix);
                titleTruncated = UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX + ownerW, titleY), titleMaxW - ownerW, Theme.Col32(Theme.TextPrimary), repo.Name);
            }
            else
            {
                titleTruncated = UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, titleY), titleMaxW, Theme.Col32(Theme.TextPrimary), repo.FullName);
            }
        }
        else
        {
            var label = !string.IsNullOrEmpty(repo.FullName) ? repo.FullName : RepoUrlHelper.GetDisplayLabel(repo.Url);
            titleTruncated = UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, titleY), titleMaxW, Theme.Col32(Theme.TextPrimary), label);
        }

        if (badgeW > 0f)
        {
            var badgeMin = new Vector2(end.X - (12f * scale) - badgeW, titleY - (1f * scale));
            UiWidgets.DrawCompactTierBadgeAt(drawList, badgeMin, repo.Tier, scale);
            if (hovered && ImGui.IsMouseHoveringRect(badgeMin, new Vector2(badgeMin.X + badgeW, badgeMin.Y + (18f * scale))))
            {
                var st = UiWidgets.GetTierStyle(repo.Tier);
                ImGui.SetTooltip($"Rated {st.CompactLabel} in Puni.sh directory");
            }
            else if (titleTruncated && hovered)
            {
                ImGui.SetTooltip(!string.IsNullOrEmpty(repo.FullName) ? repo.FullName : repo.Url);
            }
        }
        else if (titleTruncated && hovered)
        {
            ImGui.SetTooltip(!string.IsNullOrEmpty(repo.FullName) ? repo.FullName : repo.Url);
        }

        var subX = leftX;
        var subY = start.Y + (30f * scale);
        if (isEnabled)
        {
            var dotR = 3f * scale;
            drawList.AddCircleFilled(new Vector2(subX + dotR, subY + (ImGui.GetTextLineHeight() * 0.5f)), dotR, Theme.Col32(Theme.Success));
            subX += (dotR * 2f) + (5f * scale);
            drawList.AddText(new Vector2(subX, subY), Theme.Col32(Theme.Success), "Enabled");
            subX += ImGui.CalcTextSize("Enabled").X;
            const string sep = " · ";
            drawList.AddText(new Vector2(subX, subY), Theme.Col32(Theme.TextMuted), sep);
            subX += ImGui.CalcTextSize(sep).X;
        }

        var updated = repo.LastUpdated > 0 ? $" · {UiWidgets.FormatRelativeTime(repo.LastUpdated)}" : string.Empty;
        var subMeta = $"{entry.MatchingPlugins.Count} plugin{(entry.MatchingPlugins.Count == 1 ? string.Empty : "s")}{updated}";
        if (entry.IsNew)
        {
            subMeta = "New · " + subMeta;
        }

        var subMaxW = MathF.Max(40f * scale, end.X - (12f * scale) - subX);
        UiWidgets.DrawTextEllipsis(drawList, new Vector2(subX, subY), subMaxW, Theme.Col32(entry.IsNew ? Theme.Accent : Theme.TextMuted), subMeta);
    }

    private void EnsureReposFresh(int currentApiLevel)
    {
        var langSig = string.Join(",", config.SelectedLanguages.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        var enabledHash = ComputeEnabledHash();

        if (cachedCatalogVersion == catalog.Version
            && cachedSort == config.RepoSort
            && cachedMaxPlugins == config.MaxPlugins
            && cachedLimitPlugins == config.LimitPluginsPerRepo
            && cachedApiLevel == currentApiLevel
            && cachedShowOutdated == config.ShowOutdatedPlugins
            && cachedHideClosed == config.HideClosedSourcePlugins
            && cachedHideAi == config.HideAiPlugins
            && cachedHideEnabled == config.HideEnabledRepos
            && cachedBypass == bypassFiltersForSearch
            && string.Equals(cachedSearch, searchText, StringComparison.Ordinal)
            && string.Equals(cachedLangSig, langSig, StringComparison.Ordinal)
            && string.Equals(cachedPinned, pinnedRepoNormUrl, StringComparison.OrdinalIgnoreCase)
            && cachedEnabledHash == enabledHash)
        {
            return;
        }

        cachedCatalogVersion = catalog.Version;
        cachedSort = config.RepoSort;
        cachedMaxPlugins = config.MaxPlugins;
        cachedLimitPlugins = config.LimitPluginsPerRepo;
        cachedApiLevel = currentApiLevel;
        cachedShowOutdated = config.ShowOutdatedPlugins;
        cachedHideClosed = config.HideClosedSourcePlugins;
        cachedHideAi = config.HideAiPlugins;
        cachedHideEnabled = config.HideEnabledRepos;
        cachedBypass = bypassFiltersForSearch;
        cachedSearch = searchText;
        cachedLangSig = langSig;
        cachedPinned = pinnedRepoNormUrl;
        cachedEnabledHash = enabledHash;

        var query = searchText.Trim();
        var hasQuery = !string.IsNullOrEmpty(query);
        var maxPerRepo = config.LimitPluginsPerRepo ? Math.Clamp(config.MaxPlugins, 5, 200) : int.MaxValue;
        var built = new List<RepoEntry>(catalog.Repos.Count);
        var hiddenTotal = 0;
        var hiddenOut = 0;
        var hiddenOther = 0;

        foreach (var repo in catalog.Repos)
        {
            var isPinned = !string.IsNullOrEmpty(pinnedRepoNormUrl)
                           && string.Equals(repo.NormalizedUrl, pinnedRepoNormUrl, StringComparison.OrdinalIgnoreCase);
            var ignoreFilters = isPinned || (bypassFiltersForSearch && hasQuery);

            var repoMatchesQuery = !hasQuery
                                   || repo.FullName.Contains(query, StringComparison.OrdinalIgnoreCase)
                                   || repo.Owner.Contains(query, StringComparison.OrdinalIgnoreCase)
                                   || repo.Url.Contains(query, StringComparison.OrdinalIgnoreCase);

            var excludedRepoByFilter = !ignoreFilters
                                       && ((config.HideEnabledRepos && bridge.IsRepoEnabled(repo.Url))
                                           || (repo.Plugins.Count > maxPerRepo && !catalog.IsPriorityRepo(repo)));

            var matchingPlugins = new List<PluginInfo>(repo.Plugins.Count);
            var rawQueryMatchCount = 0;
            var rawOutdatedMatchCount = 0;

            foreach (var plugin in repo.Plugins)
            {
                var matchesText = repoMatchesQuery
                                  || plugin.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                  || plugin.InternalName.Contains(query, StringComparison.OrdinalIgnoreCase)
                                  || plugin.Author.Contains(query, StringComparison.OrdinalIgnoreCase)
                                  || plugin.Description.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!matchesText)
                {
                    continue;
                }

                rawQueryMatchCount++;
                var isOutdated = !config.ShowOutdatedPlugins && currentApiLevel > 0 && !plugin.SupportsApiLevel(currentApiLevel);
                if (isOutdated) rawOutdatedMatchCount++;

                if (excludedRepoByFilter)
                {
                    continue;
                }

                if (!ignoreFilters)
                {
                    if (isOutdated) continue;
                    if (config.HideClosedSourcePlugins && plugin.IsClosedSource) continue;
                    if (config.HideAiPlugins && plugin.IsAiAttributed) continue;
                    if (!plugin.MatchesLanguageFilter(config.SelectedLanguages)) continue;
                }

                matchingPlugins.Add(plugin);
            }

            if (matchingPlugins.Count == 0)
            {
                if (hasQuery && rawQueryMatchCount > 0)
                {
                    hiddenTotal++;
                    if (rawOutdatedMatchCount == rawQueryMatchCount && !excludedRepoByFilter) hiddenOut++;
                    else hiddenOther++;
                }

                continue;
            }

            built.Add(new RepoEntry
            {
                Repo = repo,
                MatchingPlugins = matchingPlugins,
                IsNew = prevSeenRepos.Count > 0 && !prevSeenRepos.Contains(repo.Url),
            });
        }

        built.Sort((a, b) => config.RepoSort switch
        {
            1 => string.Compare(a.Repo.FullName, b.Repo.FullName, StringComparison.OrdinalIgnoreCase),
            2 => b.MatchingPlugins.Count.CompareTo(a.MatchingPlugins.Count),
            3 => string.Compare(a.Repo.Owner, b.Repo.Owner, StringComparison.OrdinalIgnoreCase),
            _ => b.Repo.LastUpdated.CompareTo(a.Repo.LastUpdated),
        });

        visibleRepos = built;
        hiddenSearchMatches = hiddenTotal;
        hiddenByOutdated = hiddenOut;
        hiddenByOtherFilters = hiddenOther;
    }

    private int ComputeEnabledHash()
    {
        var hash = 17;
        foreach (var r in bridge.ConfiguredRepos)
        {
            if (r.IsEnabled)
            {
                hash = (hash * 31) + StringComparer.OrdinalIgnoreCase.GetHashCode(r.NormalizedUrl);
            }
        }

        return hash;
    }
}
