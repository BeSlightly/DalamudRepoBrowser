using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using DalamudRepoBrowser.Models;

namespace DalamudRepoBrowser.UI.Tabs;

internal sealed partial class PluginsTab
{
    private void DrawCatalogTopBar(float scale)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(16f * scale, 10f * scale));
        using var bar = ImRaii.Child(
            "##PlgTopBar",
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

        ImGui.SetCursorPosY(textY);
        ImGui.TextColored(Theme.TextPrimary, "Plugins");

        var activeFilters = CountBrowseFilters();
        var hasResettableFilters = activeFilters > 0 || bypassFiltersForSearch;
        var countStr = filteredCatalogPlugins.Count < catalog.AllPlugins.Count
            ? $"{filteredCatalogPlugins.Count:N0} of {catalog.AllPlugins.Count:N0}"
            : $"{filteredCatalogPlugins.Count:N0}";

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(textY);
        ImGui.TextColored(Theme.TextMuted, countStr);
        if (ImGui.IsItemHovered() && filteredCatalogPlugins.Count < catalog.AllPlugins.Count)
        {
            var hidden = catalog.AllPlugins.Count - filteredCatalogPlugins.Count;
            var reason = activeFilters == 0 && string.IsNullOrWhiteSpace(browseSearch)
                ? $"Showing current-API compatible plugins ({hidden:N0} older-API plugins hidden by default). Toggle in Filters to include older API levels."
                : $"{hidden:N0} plugins hidden by current search/filters.";
            ImGui.SetTooltip(reason);
        }

        if (hasResettableFilters)
        {
            ImGui.SameLine(0f, 8f * scale);
            ImGui.SetCursorPosY(textY);
            if (UiWidgets.DrawTextLink("Reset", Theme.Accent, "Reset active filters"))
            {
                ResetBrowseFilters();
            }
        }

        var filterLabel = activeFilters > 0 ? $"Filters ({activeFilters})##PlgFlt" : "Filters##PlgFlt";
        var filterW = (activeFilters > 0 ? 96f : 72f) * scale;
        var sortW = 152f * scale;
        var rightW = filterW + sortW + (16f * scale);

        ImGui.SameLine(0f, 16f * scale);
        ImGui.SetCursorPosY(rowY);
        var searchW = MathF.Max(150f * scale, ImGui.GetContentRegionAvail().X - rightW);
        UiWidgets.DrawSearchInput("##PlgBrowseSearch", "Search plugins, authors, descriptions...", ref browseSearch, searchW, scale);

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var filterPopupOpen = ImGui.IsPopupOpen("##PluginsFiltersPopup");
        if (UiWidgets.DrawSecondaryButton(filterLabel, scale, new Vector2(filterW, 0f), active: activeFilters > 0 || filterPopupOpen))
        {
            ImGui.OpenPopup("##PluginsFiltersPopup");
        }

        var filterBtnMax = ImGui.GetItemRectMax();
        DrawBrowseFiltersPopup(filterBtnMax, scale);

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var sortIdx = Math.Clamp(config.PluginsBrowseSort, 0, BrowseSortLabels.Length - 1);
        if (UiWidgets.DrawSortCombo("##PlgSort", ref sortIdx, BrowseSortLabels, sortW, scale))
        {
            config.PluginsBrowseSort = sortIdx;
            config.Save();
            scrollCatalogToSelected = true;
        }
    }

    private void DrawCatalogMaster(float width, float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(0f, 6f * scale));
        using var scroll = ImRaii.Child(
            "##CatalogPlgScroll",
            new Vector2(width, -1f),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!scroll)
        {
            return;
        }

        if (filteredCatalogPlugins.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(16f * scale, 16f * scale));
            ImGui.TextColored(Theme.TextMuted, "No plugins match your search.");
            DrawHiddenMatchesNotice(scale);
            return;
        }

        var selectedIndex = filteredCatalogPlugins.FindIndex(p => string.Equals(GetPluginKey(p), selectedCatalogKey, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            selectedIndex = 0;
            selectedCatalogKey = GetPluginKey(filteredCatalogPlugins[0]);
        }

        var arrowNext = UiWidgets.HandleListArrowNavigation(selectedIndex, filteredCatalogPlugins.Count);
        if (arrowNext >= 0)
        {
            selectedIndex = arrowNext;
            selectedCatalogKey = GetPluginKey(filteredCatalogPlugins[selectedIndex]);
            pinnedCatalogKey = string.Empty;
            scrollCatalogToSelected = true;
        }

        var rowH = 56f * scale;
        if (scrollCatalogToSelected)
        {
            var targetY = MathF.Max(0f, (selectedIndex * rowH) - (ImGui.GetWindowHeight() * 0.30f));
            ImGui.SetScrollY(targetY);
            scrollCatalogToSelected = false;
        }

        var rowW = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();

        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        {
            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(filteredCatalogPlugins.Count, rowH);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    DrawCatalogMasterRow(filteredCatalogPlugins[i], i, i == selectedIndex, rowW, rowH, scale, currentApiLevel, drawList);
                }
            }

            clipper.End();
        }

        DrawHiddenMatchesNotice(scale);
    }

    private void DrawHiddenMatchesNotice(float scale)
    {
        if (hiddenSearchMatches <= 0 || bypassFiltersForSearch || string.IsNullOrWhiteSpace(browseSearch))
        {
            return;
        }

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        ImGui.SetCursorPosX(14f * scale);
        var reason = hiddenByOutdated > 0 && hiddenByOther > 0
            ? $"{hiddenByOutdated} outdated, {hiddenByOther} filtered"
            : (hiddenByOutdated > 0 ? "older API" : "active filters");
        ImGui.TextColored(Theme.TextMuted, $"{hiddenSearchMatches} more hidden ({reason})");
        ImGui.SameLine(0f, 6f * scale);
        if (UiWidgets.DrawTextLink("Show", Theme.Accent, "Temporarily include hidden matches for this search"))
        {
            bypassFiltersForSearch = true;
        }

        ImGui.Dummy(new Vector2(0f, 8f * scale));
    }

    private void DrawCatalogMasterRow(
        PluginInfo p,
        int index,
        bool isSelected,
        float rowW,
        float rowH,
        float scale,
        int currentApiLevel,
        ImDrawListPtr drawList)
    {
        var key = GetPluginKey(p);
        var repoUrl = p.ParentRepo?.Url ?? string.Empty;
        var exactInstalled = bridge.GetInstalledPluginFromRepo(p.InternalName, repoUrl);
        var otherInstalled = exactInstalled is null ? bridge.GetOtherInstalledInstances(p.InternalName, repoUrl) : Array.Empty<InstalledPluginSnapshot>();
        var isOutdated = currentApiLevel > 0 && !p.SupportsApiLevel(currentApiLevel);
        var isBusy = exactInstalled is not null ? bridge.IsPluginBusy(exactInstalled) : bridge.IsPluginBusy(p.InternalName, repoUrl);

        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + rowW, start.Y + rowH);
        var fillMin = new Vector2(start.X + (6f * scale), start.Y + (2f * scale));
        var fillMax = new Vector2(end.X - (6f * scale), end.Y - (2f * scale));

        ImGui.InvisibleButton($"##CatPlgRow_{index}", new Vector2(rowW, rowH));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
        {
            selectedCatalogKey = key;
            pinnedCatalogKey = string.Empty;
        }

        using (UiWidgets.PushPopupMenuStyle(scale))
        using (var ctx = ImRaii.ContextPopupItem($"##CatPlgCtx_{index}"))
        {
            if (ctx)
            {
                UiWidgets.DrawContextMenuHeader(p.Name, p.ParentRepo?.FullName, scale);
                if (exactInstalled is null)
                {
                    if (UiWidgets.DrawContextMenuItem("Install from This Repo", scale, !isBusy && !bridge.IsBusy))
                    {
                        _ = Task.Run(() => bridge.InstallPluginAsync(repoUrl, p.InternalName, p.Name));
                    }

                    if (otherInstalled.Count > 0)
                    {
                        var otherSrc = UiWidgets.GetInstalledSourceShortLabel(otherInstalled[0], catalog);
                        if (UiWidgets.DrawContextMenuItem($"Manage Installed Copy ({otherSrc})", scale))
                        {
                            openPluginInInstalled(otherInstalled[0].InstanceKey);
                        }
                    }
                }
                else
                {
                    if (exactInstalled.IsLoaded)
                    {
                        if (UiWidgets.DrawContextMenuItem("Disable Plugin", scale, !exactInstalled.IsSelf && !isBusy && !bridge.IsBusy))
                        {
                            _ = Task.Run(() => bridge.DisablePluginAsync(exactInstalled));
                        }
                    }
                    else
                    {
                        if (UiWidgets.DrawContextMenuItem("Enable Plugin", scale, !isBusy && !bridge.IsBusy))
                        {
                            _ = Task.Run(() => bridge.EnablePluginAsync(exactInstalled));
                        }
                    }

                    if (UiWidgets.DrawContextMenuItem("Uninstall...", scale, !exactInstalled.IsSelf && !exactInstalled.IsDev && !isBusy && !bridge.IsBusy, Theme.Danger))
                    {
                        pendingUninstallPlugin = exactInstalled;
                        openUninstallModal = true;
                    }
                }

                if (p.ParentRepo is not null)
                {
                    UiWidgets.DrawContextMenuSeparator(scale);
                    if (UiWidgets.DrawContextMenuItem("View Repository", scale))
                    {
                        openRepoInDiscover(p.ParentRepo.Url);
                    }

                    if (UiWidgets.DrawContextMenuItem("Copy Manifest URL", scale))
                    {
                        UiWidgets.CopyToClipboard(p.ParentRepo.Url, "manifest URL");
                    }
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
            UiWidgets.DrawPluginIcon(iconCache, p.IconUrl, p.Name, new Vector2(leftX, start.Y + ((rowH - iconDim) * 0.5f)), iconDim, 6f * scale);
            leftX += iconDim + (11f * scale);
        }

        var instBadge = exactInstalled is not null
            ? (exactInstalled.IsLoaded ? "Loaded" : "Installed")
            : (otherInstalled.Count > 0 ? "Other" : string.Empty);
        var titleRightReserve = (14f * scale) + (string.IsNullOrEmpty(instBadge) ? 0f : ImGui.CalcTextSize(instBadge).X + (18f * scale));
        var titleMaxW = MathF.Max(60f * scale, end.X - titleRightReserve - leftX);
        var subMaxW = MathF.Max(60f * scale, end.X - (14f * scale) - leftX);
        var titleY = start.Y + (9f * scale);

        var nameTrunc = UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, titleY), titleMaxW, Theme.Col32(isOutdated ? Theme.TextMuted : Theme.TextPrimary), p.Name);

        var sub = !string.IsNullOrEmpty(p.Author)
            ? (string.IsNullOrEmpty(p.Version) ? p.Author : $"{p.Author} · v{p.Version}")
            : (p.ParentRepo?.FullName ?? p.InternalName);
        UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, start.Y + (30f * scale)), subMaxW, Theme.Col32(isSelected ? Theme.TextSecondary : Theme.TextMuted), sub);

        if (nameTrunc && hovered)
        {
            ImGui.SetTooltip(p.Name);
        }

        // Top-right badge pinned to titleY so subtitle gets full width
        if (!string.IsNullOrEmpty(instBadge))
        {
            var ts = ImGui.CalcTextSize(instBadge);
            var tagW = ts.X + (10f * scale);
            var tagH = ts.Y + (2f * scale);
            var tMin = new Vector2(end.X - (12f * scale) - tagW, titleY - (1f * scale));
            var tBg = exactInstalled is not null
                ? (exactInstalled.IsLoaded ? Theme.SuccessBg : Theme.SurfaceElevated)
                : Theme.SubtleBg;
            var tFg = exactInstalled is not null
                ? (exactInstalled.IsLoaded ? Theme.Success : Theme.TextSecondary)
                : Theme.TextMuted;
            drawList.AddRectFilled(tMin, new Vector2(tMin.X + tagW, tMin.Y + tagH), Theme.Col32(tBg), 3.5f * scale);
            drawList.AddText(new Vector2(tMin.X + (5f * scale), tMin.Y + (1f * scale)), Theme.Col32(tFg), instBadge);
        }
    }

    private void DrawBrowseFiltersPopup(Vector2 anchorBtnMax, float scale)
    {
        UiWidgets.AnchorPopupBelowButton(anchorBtnMax, scale);
        using var popStyle = UiWidgets.PushPopoverStyle(scale);
        using var popup = ImRaii.Popup("##PluginsFiltersPopup");
        if (!popup)
        {
            return;
        }

        ImGui.TextColored(Theme.TextPrimary, "Filter Plugins");
        ImGui.Dummy(new Vector2(0f, 6f * scale));

        ImGui.TextColored(Theme.TextMuted, "Status");
        ReadOnlySpan<string> statusLabels = ["All", "Not Installed", "Installed"];
        browseInstallFilter = (InstallFilter)UiWidgets.DrawSegmentedControl("BrowseInstFilter", statusLabels, (int)browseInstallFilter, scale);

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        ImGui.TextColored(Theme.TextMuted, "Languages");
        UiWidgets.DrawLanguageFilterCombo("##PluginsLangCombo", config, catalog.AvailableLanguages, 236f * scale);

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        UiWidgets.DrawCheckbox("Only from my enabled repos##PlgEnabledReposOnly", ref fromEnabledReposOnly);

        var showOutdated = config.ShowOutdatedPlugins;
        if (UiWidgets.DrawCheckbox("Include outdated API plugins##PlgOutdated", ref showOutdated))
        {
            config.ShowOutdatedPlugins = showOutdated;
            config.Save();
        }

        var hideClosed = config.HideClosedSourcePlugins;
        if (UiWidgets.DrawCheckbox("Hide closed-source plugins##PlgClosed", ref hideClosed))
        {
            config.HideClosedSourcePlugins = hideClosed;
            config.Save();
        }

        var hideAi = config.HideAiPlugins;
        if (UiWidgets.DrawCheckbox("Hide AI-attributed plugins##PlgAi", ref hideAi))
        {
            config.HideAiPlugins = hideAi;
            config.Save();
        }

        if (CountBrowseFilters() > 0)
        {
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            if (UiWidgets.DrawSecondaryButton("Reset Filters##ResetPlgFlt", scale))
            {
                ResetBrowseFilters();
            }
        }
    }

    private void ResetBrowseFilters()
    {
        browseSearch = string.Empty;
        bypassFiltersForSearch = false;
        browseInstallFilter = InstallFilter.All;
        fromEnabledReposOnly = false;
        config.SelectedLanguages.Clear();
        config.HideNonEnglishPlugins = false;
        config.HideClosedSourcePlugins = false;
        config.HideAiPlugins = false;
        config.ShowOutdatedPlugins = false;
        config.Save();
    }

    private int CountBrowseFilters()
    {
        var count = 0;
        if (browseInstallFilter != InstallFilter.All) count++;
        if (fromEnabledReposOnly) count++;
        if (config.SelectedLanguages.Count > 0) count++;
        if (config.ShowOutdatedPlugins) count++;
        if (config.HideClosedSourcePlugins) count++;
        if (config.HideAiPlugins) count++;
        return count;
    }

    private void EnsureBrowseListFresh(int currentApiLevel)
    {
        var langSig = string.Join(",", config.SelectedLanguages.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        var instHash = ComputeInstalledHash();
        var enabledRepoHash = ComputeEnabledRepoHash();
        var sort = Math.Clamp(config.PluginsBrowseSort, 0, BrowseSortLabels.Length - 1);

        if (cachedCatalogVersion == catalog.Version
            && cachedApiLevel == currentApiLevel
            && cachedSort == sort
            && cachedInstallFilter == browseInstallFilter
            && cachedFromEnabledOnly == fromEnabledReposOnly
            && cachedBypass == bypassFiltersForSearch
            && cachedShowOutdated == config.ShowOutdatedPlugins
            && cachedHideClosed == config.HideClosedSourcePlugins
            && cachedHideAi == config.HideAiPlugins
            && string.Equals(cachedSearch, browseSearch, StringComparison.Ordinal)
            && string.Equals(cachedLangSig, langSig, StringComparison.Ordinal)
            && string.Equals(cachedPinnedKey, pinnedCatalogKey, StringComparison.OrdinalIgnoreCase)
            && cachedInstalledHash == instHash
            && cachedEnabledRepoHash == enabledRepoHash)
        {
            return;
        }

        cachedCatalogVersion = catalog.Version;
        cachedApiLevel = currentApiLevel;
        cachedSort = sort;
        cachedInstallFilter = browseInstallFilter;
        cachedFromEnabledOnly = fromEnabledReposOnly;
        cachedBypass = bypassFiltersForSearch;
        cachedShowOutdated = config.ShowOutdatedPlugins;
        cachedHideClosed = config.HideClosedSourcePlugins;
        cachedHideAi = config.HideAiPlugins;
        cachedSearch = browseSearch;
        cachedLangSig = langSig;
        cachedPinnedKey = pinnedCatalogKey;
        cachedInstalledHash = instHash;
        cachedEnabledRepoHash = enabledRepoHash;

        var query = browseSearch.Trim();
        var hasQuery = !string.IsNullOrEmpty(query);
        var list = new List<PluginInfo>(catalog.AllPlugins.Count);
        var hiddenTotal = 0;
        var hiddenOut = 0;
        var hiddenOtherCnt = 0;

        foreach (var plugin in catalog.AllPlugins)
        {
            var isPinned = !string.IsNullOrEmpty(pinnedCatalogKey)
                           && string.Equals(GetPluginKey(plugin), pinnedCatalogKey, StringComparison.OrdinalIgnoreCase);
            var ignoreFilters = isPinned || (bypassFiltersForSearch && hasQuery);

            var matchesText = !hasQuery
                              || plugin.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || plugin.InternalName.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || plugin.Author.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || plugin.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                              || (plugin.ParentRepo?.FullName.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
            if (!isPinned && !matchesText)
            {
                continue;
            }

            if (!ignoreFilters)
            {
                var isOutdated = !config.ShowOutdatedPlugins && currentApiLevel > 0 && !plugin.SupportsApiLevel(currentApiLevel);
                var filteredOther = (config.HideClosedSourcePlugins && plugin.IsClosedSource)
                                    || (config.HideAiPlugins && plugin.IsAiAttributed)
                                    || !plugin.MatchesLanguageFilter(config.SelectedLanguages)
                                    || (fromEnabledReposOnly && (plugin.ParentRepo is null || !bridge.IsRepoEnabled(plugin.ParentRepo.Url)));

                if (!filteredOther && browseInstallFilter != InstallFilter.All)
                {
                    var isInstalledFromThisRepo = bridge.GetInstalledPluginFromRepo(plugin.InternalName, plugin.ParentRepo?.Url) is not null;
                    if (browseInstallFilter == InstallFilter.NotInstalled && isInstalledFromThisRepo) filteredOther = true;
                    if (browseInstallFilter == InstallFilter.InstalledOnly && !isInstalledFromThisRepo) filteredOther = true;
                }

                if (isOutdated || filteredOther)
                {
                    if (hasQuery)
                    {
                        hiddenTotal++;
                        if (isOutdated && !filteredOther) hiddenOut++;
                        else hiddenOtherCnt++;
                    }

                    continue;
                }
            }

            list.Add(plugin);
        }

        list.Sort((a, b) => sort switch
        {
            1 => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            2 => string.Compare(a.Author, b.Author, StringComparison.OrdinalIgnoreCase),
            _ => b.LastUpdate.CompareTo(a.LastUpdate),
        });

        filteredCatalogPlugins = list;
        hiddenSearchMatches = hiddenTotal;
        hiddenByOutdated = hiddenOut;
        hiddenByOther = hiddenOtherCnt;
    }

    private int ComputeEnabledRepoHash()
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

    private int ComputeInstalledHash()
    {
        var hash = 17;
        foreach (var p in bridge.InstalledPlugins)
        {
            hash = (hash * 31) + StringComparer.OrdinalIgnoreCase.GetHashCode(p.InstanceKey);
        }

        return hash;
    }

    private static string GetPluginKey(PluginInfo p) => $"{p.InternalName}|{p.ParentRepo?.NormalizedUrl ?? string.Empty}";
}
