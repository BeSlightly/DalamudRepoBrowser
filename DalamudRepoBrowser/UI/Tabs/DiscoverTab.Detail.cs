using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using DalamudRepoBrowser.Models;
using DalamudRepoBrowser.Services;

namespace DalamudRepoBrowser.UI.Tabs;

internal sealed partial class DiscoverTab
{
    private void DrawDetailInspector(float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.PanelBg);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(24f * scale, 20f * scale));
        using var pane = ImRaii.Child(
            "##RepoDetailPane",
            Vector2.Zero,
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!pane)
        {
            return;
        }

        var entry = visibleRepos.FirstOrDefault(e => string.Equals(e.Repo.NormalizedUrl, selectedRepoNormUrl, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            UiWidgets.DrawEmptyInspector(FontAwesomeIcon.BookOpen, "Select a repository", "Choose any repository on the left to inspect its plugins.", scale);
            return;
        }

        var repo = entry.Repo;
        var isEnabled = bridge.IsRepoEnabled(repo.Url);
        var isBusy = bridge.IsRepoBusy(repo.Url);
        var title = !string.IsNullOrEmpty(repo.FullName) ? repo.FullName : RepoUrlHelper.GetDisplayLabel(repo.Url);
        var installedInRepo = repo.Plugins.Count(p => bridge.GetInstalledPluginFromRepo(p.InternalName, repo.Url) is not null);

        // Clean header with 46x46 icon + HeaderFont title + compact metadata subtitle + inline badges
        if (config.ShowPluginIcons)
        {
            var iconDim = 46f * scale;
            var iconPos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(iconDim, iconDim));
            UiWidgets.DrawRepoIconTile(iconCache, repo, iconPos, iconDim, 8f * scale);
            ImGui.SameLine(0f, 14f * scale);
            ImGui.BeginGroup();
        }

        using (headerFont.Push())
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(Theme.TextPrimary, title);
        }

        var subParts = new List<string>(4);
        if (!string.IsNullOrEmpty(repo.Owner)) subParts.Add($"by {repo.Owner}");
        subParts.Add(repo.ApiLevel > 0 ? $"API {repo.ApiLevel}" : "Any API");
        if (repo.LastUpdated > 0) subParts.Add($"Updated {UiWidgets.FormatRelativeTime(repo.LastUpdated)}");
        if (installedInRepo > 0) subParts.Add($"{installedInRepo}/{repo.Plugins.Count} installed");
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(Theme.TextSecondary, string.Join(" · ", subParts));
        }

        var drewTier = UiWidgets.DrawInlineTierBadge(repo.Tier, scale);
        if (isEnabled)
        {
            if (drewTier) ImGui.SameLine(0f, 6f * scale);
            UiWidgets.DrawTag("Enabled", Theme.SuccessBg, Theme.Success, scale);
        }

        if (config.ShowPluginIcons)
        {
            ImGui.EndGroup();
        }

        ImGui.Dummy(new Vector2(0f, 12f * scale));
        UiWidgets.DrawCopyableUrlBar("##RepoDetailUrlBar", repo.Url, scale, "repository URL");

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        var flow = new UiWidgets.FlowRow(scale);
        var primaryLabel = isEnabled ? "Disable Repository" : "Add & Enable Repository";
        flow.Place(UiWidgets.MeasureButtonWidth(primaryLabel, scale));
        if (isEnabled)
        {
            if (UiWidgets.DrawSecondaryButton("Disable Repository##DetDisRepo", scale, disabled: isBusy || bridge.IsBusy))
            {
                _ = Task.Run(() => bridge.ToggleRepoAsync(repo.Url));
            }
        }
        else
        {
            if (UiWidgets.DrawPrimaryButton("Add & Enable Repository##DetAddRepo", scale, disabled: isBusy || bridge.IsBusy))
            {
                _ = Task.Run(() => bridge.ToggleRepoAsync(repo.Url));
            }
        }

        if (!string.IsNullOrEmpty(repo.GitRepoUrl))
        {
            var linkLabel = $"Open {UiWidgets.GetExternalLinkLabel(repo.GitRepoUrl, false)}";
            flow.Place(UiWidgets.MeasureButtonWidth(linkLabel, scale));
            if (UiWidgets.DrawSecondaryButton($"{linkLabel}##DetWeb", scale, tooltip: repo.GitRepoUrl))
            {
                UiWidgets.OpenUrl(repo.GitRepoUrl);
            }
        }

        if (!string.IsNullOrEmpty(repo.DiscordUrl)
            && !string.Equals(repo.DiscordUrl, repo.GitRepoUrl, StringComparison.OrdinalIgnoreCase))
        {
            flow.Place(UiWidgets.MeasureButtonWidth("Discord", scale));
            if (UiWidgets.DrawSecondaryButton("Discord##DetDiscord", scale, tooltip: repo.DiscordUrl))
            {
                UiWidgets.OpenUrl(repo.DiscordUrl);
            }
        }

        ImGui.Dummy(new Vector2(0f, 20f * scale));
        UiWidgets.DrawSectionHeader($"Plugins ({entry.MatchingPlugins.Count})", scale);

        var cardW = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();
        for (var i = 0; i < entry.MatchingPlugins.Count; i++)
        {
            DrawRepoPluginCard(entry.MatchingPlugins[i], i, cardW, isEnabled, scale, currentApiLevel, drawList);
            if (i + 1 < entry.MatchingPlugins.Count)
            {
                ImGui.Dummy(new Vector2(0f, 8f * scale));
            }
        }
    }

    private void DrawRepoPluginCard(
        PluginInfo plugin,
        int index,
        float width,
        bool repoEnabled,
        float scale,
        int currentApiLevel,
        ImDrawListPtr drawList)
    {
        var repoUrl = plugin.ParentRepo?.Url ?? string.Empty;
        var exactInstalled = bridge.GetInstalledPluginFromRepo(plugin.InternalName, repoUrl);
        var otherInstalled = exactInstalled is null ? bridge.GetOtherInstalledInstances(plugin.InternalName, repoUrl) : Array.Empty<InstalledPluginSnapshot>();
        var isOutdated = currentApiLevel > 0 && !plugin.SupportsApiLevel(currentApiLevel);
        var isBusy = exactInstalled is not null ? bridge.IsPluginBusy(exactInstalled) : bridge.IsPluginBusy(plugin.InternalName, repoUrl);
        var descKey = $"{repoUrl}|{plugin.InternalName}";

        var pad = 14f * scale;
        var topLeft = ImGui.GetCursorScreenPos();

        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        using var id = ImRaii.PushId($"RepoPlgCard_{index}_{plugin.InternalName}");

        var btnW = 86f * scale;
        var hasGit = !string.IsNullOrEmpty(plugin.RepoUrl);
        var hasDiscord = !string.IsNullOrEmpty(plugin.DiscordUrl)
                         && !string.Equals(plugin.DiscordUrl, plugin.RepoUrl, StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(plugin.DiscordUrl, plugin.ParentRepo?.DiscordUrl, StringComparison.OrdinalIgnoreCase);
        var extraIconCount = (hasGit ? 1 : 0) + (hasDiscord ? 1 : 0);
        var actionsW = btnW + (extraIconCount > 0 ? (extraIconCount * 28f * scale) + (4f * scale) + ((extraIconCount - 1) * 2f * scale) : 0f);

        var leftX = topLeft.X + pad;
        var headerY = topLeft.Y + (11f * scale);

        // Top-left icon + title/tags row
        var titleX = leftX;
        if (config.ShowPluginIcons)
        {
            var iconDim = 28f * scale;
            UiWidgets.DrawPluginIcon(iconCache, plugin.IconUrl, plugin.Name, new Vector2(leftX, headerY), iconDim, 5.5f * scale);
            titleX += iconDim + (10f * scale);
        }

        var actionX = topLeft.X + width - pad - actionsW;

        // Top-right anchored action controls (aligned with title row so description gets FULL card width!)
        ImGui.SetCursorScreenPos(new Vector2(actionX, headerY));
        if (exactInstalled is null)
        {
            var label = isBusy ? "Working..." : "Install";
            var tip = repoEnabled
                ? $"Install {plugin.Name} from {plugin.ParentRepo?.FullName ?? "this repository"}"
                : $"Install {plugin.Name} (also adds & enables {plugin.ParentRepo?.FullName ?? "this repository"} in Dalamud)";
            if (otherInstalled.Count > 0)
            {
                var otherSrc = UiWidgets.GetInstalledSourceShortLabel(otherInstalled[0], catalog);
                tip += $"\nNote: another copy is already installed from {otherSrc}.";
            }

            if (UiWidgets.DrawPrimaryButton($"{label}##InstFromRepo", scale, new Vector2(btnW, 0f), disabled: isBusy || bridge.IsBusy, tooltip: tip))
            {
                _ = Task.Run(() => bridge.InstallPluginAsync(repoUrl, plugin.InternalName, plugin.Name));
            }
        }
        else if (exactInstalled.IsLoaded)
        {
            if (UiWidgets.DrawSecondaryButton("Disable##DisFromRepo", scale, new Vector2(btnW, 0f), disabled: exactInstalled.IsSelf || isBusy || bridge.IsBusy))
            {
                _ = Task.Run(() => bridge.DisablePluginAsync(exactInstalled));
            }
        }
        else
        {
            if (UiWidgets.DrawSuccessButton("Enable##EnFromRepo", scale, new Vector2(btnW, 0f), disabled: isBusy || bridge.IsBusy))
            {
                _ = Task.Run(() => bridge.EnablePluginAsync(exactInstalled));
            }
        }

        if (hasGit)
        {
            ImGui.SameLine(0f, 4f * scale);
            var extLabel = UiWidgets.GetExternalLinkLabel(plugin.RepoUrl, plugin.IsClosedSource);
            var extIcon = UiWidgets.GetExternalLinkIcon(plugin.RepoUrl, plugin.IsClosedSource);
            if (UiWidgets.DrawGhostIconButton(extIcon, "SrcFromRepo", scale, $"Open {extLabel}\n{plugin.RepoUrl}", Theme.TextMuted))
            {
                UiWidgets.OpenUrl(plugin.RepoUrl);
            }
        }

        if (hasDiscord)
        {
            ImGui.SameLine(0f, 2f * scale);
            if (UiWidgets.DrawGhostIconButton(FontAwesomeIcon.Comments, "DiscFromRepo", scale, $"Open Discord\n{plugin.DiscordUrl}", Theme.TextMuted))
            {
                UiWidgets.OpenUrl(plugin.DiscordUrl);
            }
        }

        // Title + version + tags on header row: measure badges first so ONLY the title ellipsizes (tags never slice!)
        var titleRowH = MathF.Max(28f * scale, ImGui.GetFrameHeight());
        var availHeaderW = MathF.Max(80f * scale, actionX - (10f * scale) - titleX);

        var verStr = !string.IsNullOrEmpty(plugin.Version) ? $"v{plugin.Version}" : string.Empty;
        var tags = new List<(string Text, Vector4 Bg, Vector4 Fg, string? Tip)>(4);
        if (exactInstalled is not null)
        {
            var stLabel = exactInstalled.IsLoaded
                ? "Loaded"
                : (string.Equals(exactInstalled.State, "Unloaded", StringComparison.OrdinalIgnoreCase) ? "Disabled" : exactInstalled.State);
            tags.Add((stLabel, exactInstalled.IsLoaded ? Theme.SuccessBg : Theme.SubtleBg, exactInstalled.IsLoaded ? Theme.Success : Theme.TextMuted, null));
        }
        else if (otherInstalled.Count > 0)
        {
            var otherSrc = UiWidgets.GetInstalledSourceShortLabel(otherInstalled[0], catalog);
            tags.Add(("Other source", Theme.AccentBg, Theme.Accent, $"Installed from {otherSrc}"));
        }

        if (isOutdated) tags.Add(($"API {plugin.ApiLevel}", Theme.WarningBg, Theme.Warning, "Targets an older Dalamud API level"));
        if (plugin.IsClosedSource) tags.Add(("Closed Source", Theme.WarningBg, Theme.Warning, null));
        if (plugin.IsAiAttributed) tags.Add(("AI", Theme.VioletBg, Theme.Violet, null));

        var metaW = 0f;
        if (!string.IsNullOrEmpty(verStr))
        {
            metaW += (8f * scale) + ImGui.CalcTextSize(verStr).X;
        }

        var tagsW = 0f;
        foreach (var t in tags)
        {
            tagsW += (6f * scale) + ImGui.CalcTextSize(t.Text).X + (14f * scale);
        }

        var minTitleW = MathF.Min(ImGui.CalcTextSize(plugin.Name).X, 110f * scale);
        var tagsInline = (availHeaderW - metaW - tagsW) >= minTitleW;
        var titleMaxW = MathF.Max(60f * scale, availHeaderW - metaW - (tagsInline ? tagsW : 0f));

        ImGui.SetCursorScreenPos(new Vector2(titleX, headerY + ((titleRowH - ImGui.GetTextLineHeight()) * 0.5f)));
        if (UiWidgets.DrawTextLinkEllipsis(plugin.Name, titleMaxW, isOutdated ? Theme.TextMuted : Theme.TextPrimary, "Inspect plugin details"))
        {
            openPluginInCatalog(plugin.InternalName, plugin.ParentRepo?.NormalizedUrl ?? string.Empty);
        }

        if (!string.IsNullOrEmpty(verStr))
        {
            ImGui.SameLine(0f, 8f * scale);
            ImGui.TextColored(Theme.TextMuted, verStr);
        }

        if (tagsInline)
        {
            foreach (var t in tags)
            {
                ImGui.SameLine(0f, 6f * scale);
                UiWidgets.DrawTag(t.Text, t.Bg, t.Fg, scale, t.Tip);
            }
        }

        // Full-width description underneath (plus wrapped tag row if header was too narrow for inline tags)
        var descY = headerY + titleRowH + (6f * scale);
        if (!tagsInline && tags.Count > 0)
        {
            ImGui.SetCursorScreenPos(new Vector2(leftX, descY));
            for (var ti = 0; ti < tags.Count; ti++)
            {
                if (ti > 0) ImGui.SameLine(0f, 6f * scale);
                UiWidgets.DrawTag(tags[ti].Text, tags[ti].Bg, tags[ti].Fg, scale, tags[ti].Tip);
            }

            descY = ImGui.GetItemRectMax().Y + (6f * scale);
        }
        var fullDescW = MathF.Max(140f * scale, width - (pad * 2f));
        ImGui.SetCursorScreenPos(new Vector2(leftX, descY));
        ImGui.BeginGroup();

        var rawDesc = string.IsNullOrWhiteSpace(plugin.Description)
            ? (string.IsNullOrEmpty(plugin.Author) ? "No description provided." : $"by {plugin.Author}")
            : plugin.Description.Replace('\r', ' ').Replace('\n', ' ');

        var isExpanded = expandedDescriptions.Contains(descKey);
        var displayDesc = isExpanded
            ? rawDesc
            : UiWidgets.TruncatePreview(rawDesc, 220, out var wasTruncated);
        var showToggle = isExpanded || rawDesc.Length > 220;

        using (ImRaii.TextWrapPos(ImGui.GetCursorPosX() + fullDescW))
        {
            ImGui.TextColored(Theme.TextSecondary, displayDesc);
        }

        if (showToggle)
        {
            ImGui.Dummy(new Vector2(0f, 3f * scale));
            if (UiWidgets.DrawTextLink(isExpanded ? "Show less" : "Read more", Theme.Accent))
            {
                if (isExpanded) expandedDescriptions.Remove(descKey);
                else expandedDescriptions.Add(descKey);
            }
        }

        ImGui.EndGroup();
        var bottomY = ImGui.GetItemRectMax().Y + (12f * scale);

        drawList.ChannelsSetCurrent(0);
        var cardHovered = ImGui.IsMouseHoveringRect(topLeft, new Vector2(topLeft.X + width, bottomY));
        drawList.AddRectFilled(topLeft, new Vector2(topLeft.X + width, bottomY), Theme.Col32(cardHovered ? Theme.SurfaceElevated : Theme.SurfaceBg), 6f * scale);
        drawList.AddRect(topLeft, new Vector2(topLeft.X + width, bottomY), Theme.Col32(cardHovered ? Theme.BorderStrong : Theme.Border), 6f * scale);
        drawList.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(topLeft.X, bottomY));
        ImGui.Dummy(Vector2.Zero);
    }

    private void DrawFiltersPopup(Vector2 anchorBtnMax, float scale)
    {
        UiWidgets.AnchorPopupBelowButton(anchorBtnMax, scale);
        using var popStyle = UiWidgets.PushPopoverStyle(scale);
        using var popup = ImRaii.Popup("##RepoFiltersPopup");
        if (!popup)
        {
            return;
        }

        ImGui.TextColored(Theme.TextPrimary, "Filter Repositories");
        ImGui.Dummy(new Vector2(0f, 6f * scale));

        ImGui.TextColored(Theme.TextMuted, "Languages");
        UiWidgets.DrawLanguageFilterCombo("##RepoLangCombo", config, catalog.AvailableLanguages, 236f * scale);

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        var showOutdated = config.ShowOutdatedPlugins;
        if (UiWidgets.DrawCheckbox("Include outdated API plugins##PopOutdated", ref showOutdated))
        {
            config.ShowOutdatedPlugins = showOutdated;
            config.Save();
        }

        var hideClosed = config.HideClosedSourcePlugins;
        if (UiWidgets.DrawCheckbox("Hide closed-source plugins##PopClosed", ref hideClosed))
        {
            config.HideClosedSourcePlugins = hideClosed;
            config.Save();
        }

        var hideAi = config.HideAiPlugins;
        if (UiWidgets.DrawCheckbox("Hide AI-attributed plugins##PopAi", ref hideAi))
        {
            config.HideAiPlugins = hideAi;
            config.Save();
        }

        var hideEnabled = config.HideEnabledRepos;
        if (UiWidgets.DrawCheckbox("Hide already-enabled repos##PopEnabled", ref hideEnabled))
        {
            config.HideEnabledRepos = hideEnabled;
            config.Save();
        }

        var limitMega = config.LimitPluginsPerRepo;
        var maxPlg = Math.Clamp(config.MaxPlugins, 5, 200);
        if (UiWidgets.DrawCheckbox($"Hide repos with >{maxPlg} plugins##PopMegaLimit", ref limitMega))
        {
            config.LimitPluginsPerRepo = limitMega;
            config.Save();
        }

        if (CountActiveFilters() > 0)
        {
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            if (UiWidgets.DrawSecondaryButton("Reset Filters##ResetRepoFlt", scale))
            {
                ResetFilters();
            }
        }
    }

    private void ResetFilters()
    {
        searchText = string.Empty;
        bypassFiltersForSearch = false;
        config.SelectedLanguages.Clear();
        config.HideNonEnglishPlugins = false;
        config.HideClosedSourcePlugins = false;
        config.HideAiPlugins = false;
        config.HideEnabledRepos = false;
        config.LimitPluginsPerRepo = false;
        config.ShowOutdatedPlugins = false;
        config.Save();
    }

    private int CountActiveFilters()
    {
        var count = 0;
        if (config.SelectedLanguages.Count > 0) count++;
        if (config.ShowOutdatedPlugins) count++;
        if (config.HideClosedSourcePlugins) count++;
        if (config.HideAiPlugins) count++;
        if (config.HideEnabledRepos) count++;
        if (config.LimitPluginsPerRepo) count++;
        return count;
    }
}
