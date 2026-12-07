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
using DalamudRepoBrowser.Services;

namespace DalamudRepoBrowser.UI.Tabs;

internal sealed partial class PluginsTab
{
    private void DrawInstalledTopBar(List<InstalledPluginSnapshot> scoped, float scale)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(16f * scale, 10f * scale));
        using var bar = ImRaii.Child(
            "##InstTopBar",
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
        var loadedCount = scoped.Count(p => p.IsLoaded);
        var offCount = scoped.Count - loadedCount;
        var issueCount = scoped.Count(HasPluginIssue);

        ReadOnlySpan<string> scopes =
        [
            "All",
            "Loaded",
            offCount > 0 ? $"Off ({offCount})" : "Off",
            issueCount > 0 ? $"Issues ({issueCount})" : "Issues",
        ];
        ReadOnlySpan<string?> scopeTips =
        [
            showOfficialPlugins
                ? $"All installed plugins ({loadedCount}/{scoped.Count} loaded)"
                : $"All custom & local dev plugins ({loadedCount}/{scoped.Count} loaded)",
            $"Currently loaded plugins ({loadedCount})",
            $"Disabled / unloaded plugins ({offCount})",
            "Plugins with load/unload errors, outdated API, orphaned repo, decommissioned, or banned status",
        ];
        installedScope = (InstalledScope)UiWidgets.DrawSegmentedControl("InstScopeSeg", scopes, (int)installedScope, scale, tooltips: scopeTips);

        var officialCheckW = ImGui.GetFrameHeight() + ImGui.CalcTextSize("Official").X + (8f * scale);
        var sortW = 148f * scale;
        var rightW = officialCheckW + sortW + (16f * scale);

        ImGui.SameLine(0f, 12f * scale);
        ImGui.SetCursorPosY(rowY);
        var searchW = MathF.Max(120f * scale, ImGui.GetContentRegionAvail().X - rightW);
        UiWidgets.DrawSearchInput("##InstalledSearch", "Filter installed...", ref installedSearch, searchW, scale);

        ImGui.SameLine(0f, 10f * scale);
        var chkY = rowY + MathF.Max(0f, ((28f * scale) - ImGui.GetFrameHeight()) * 0.5f);
        ImGui.SetCursorPosY(chkY);
        var officialCount = bridge.InstalledPlugins.Count(p => !p.IsThirdParty && !p.IsDev);
        UiWidgets.DrawCheckbox("Official##ToggleOfficialPlg", ref showOfficialPlugins);
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(showOfficialPlugins
                ? $"Including {officialCount} official Dalamud plugins (uncheck to hide)"
                : $"Include {officialCount} official Dalamud plugins in this list");
        }

        ImGui.SameLine(0f, 8f * scale);
        ImGui.SetCursorPosY(rowY);
        var instSortIdx = Math.Clamp(config.InstalledPluginsSort, 0, InstalledSortLabels.Length - 1);
        if (UiWidgets.DrawSortCombo("##InstSort", ref instSortIdx, InstalledSortLabels, sortW, scale))
        {
            config.InstalledPluginsSort = instSortIdx;
            config.Save();
            scrollInstalledToSelected = true;
        }
    }

    private int CompareInstalled(InstalledPluginSnapshot a, InstalledPluginSnapshot b, int sortMode)
    {
        long UpdatedOf(InstalledPluginSnapshot p) =>
            catalog.TryGetPlugin(p.InternalName, p.NormalizedSourceUrl, out var cp, allowFallback: false) && cp is not null
                ? cp.LastUpdate
                : 0;

        string RepoLabelOf(InstalledPluginSnapshot p)
        {
            if (p.IsDev) return "Local Dev";
            if (!p.IsThirdParty) return "Official Dalamud";
            if (catalog.TryGetRepo(p.InstalledFromUrl, out var r) && r is not null && !string.IsNullOrEmpty(r.FullName))
            {
                return r.FullName;
            }

            return RepoUrlHelper.GetDisplayLabel(p.InstalledFromUrl);
        }

        return sortMode switch
        {
            1 => UpdatedOf(b).CompareTo(UpdatedOf(a)) is int u and not 0
                ? u
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            2 => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            3 => string.Compare(RepoLabelOf(a), RepoLabelOf(b), StringComparison.OrdinalIgnoreCase) is int rc and not 0
                ? rc
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            _ => a.IsLoaded != b.IsLoaded
                ? b.IsLoaded.CompareTo(a.IsLoaded)
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
        };
    }

    private void DrawInstalledMaster(List<InstalledPluginSnapshot> list, float width, float scale)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(0f, 6f * scale));
        using var scroll = ImRaii.Child(
            "##InstalledListScroll",
            new Vector2(width, -1f),
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!scroll)
        {
            return;
        }

        if (list.Count == 0)
        {
            ImGui.SetCursorPos(new Vector2(16f * scale, 16f * scale));
            ImGui.TextColored(Theme.TextMuted, "No installed plugins match.");
            return;
        }

        var selectedIndex = list.FindIndex(p => string.Equals(p.InstanceKey, selectedInstalledKey, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            selectedIndex = 0;
            selectedInstalledKey = list[0].InstanceKey;
        }

        var arrowNext = UiWidgets.HandleListArrowNavigation(selectedIndex, list.Count);
        if (arrowNext >= 0)
        {
            selectedIndex = arrowNext;
            selectedInstalledKey = list[selectedIndex].InstanceKey;
            scrollInstalledToSelected = true;
        }

        var rowH = 54f * scale;
        if (scrollInstalledToSelected)
        {
            var targetY = MathF.Max(0f, (selectedIndex * rowH) - (ImGui.GetWindowHeight() * 0.30f));
            ImGui.SetScrollY(targetY);
            scrollInstalledToSelected = false;
        }

        var rowW = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();

        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, Vector2.Zero))
        {
            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(list.Count, rowH);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    DrawInstalledMasterRow(list[i], i, i == selectedIndex, rowW, rowH, scale, drawList);
                }
            }

            clipper.End();
        }
    }

    private void DrawInstalledMasterRow(
        InstalledPluginSnapshot p,
        int index,
        bool isSelected,
        float rowW,
        float rowH,
        float scale,
        ImDrawListPtr drawList)
    {
        catalog.TryGetPlugin(p.InternalName, p.IsThirdParty && !p.IsDev ? p.NormalizedSourceUrl : null, out var catPlugin, allowFallback: !p.IsDev && p.IsThirdParty);
        var iconUrl = !string.IsNullOrEmpty(p.LocalIconUrl) ? p.LocalIconUrl : catPlugin?.IconUrl;
        var sourceShort = UiWidgets.GetInstalledSourceShortLabel(p, catalog);
        var isBusy = bridge.IsPluginBusy(p);

        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + rowW, start.Y + rowH);
        var fillMin = new Vector2(start.X + (6f * scale), start.Y + (2f * scale));
        var fillMax = new Vector2(end.X - (6f * scale), end.Y - (2f * scale));

        ImGui.InvisibleButton($"##InstRow_{index}", new Vector2(rowW, rowH));
        var hovered = ImGui.IsItemHovered();
        if (ImGui.IsItemClicked())
        {
            selectedInstalledKey = p.InstanceKey;
        }

        using (UiWidgets.PushPopupMenuStyle(scale))
        using (var ctx = ImRaii.ContextPopupItem($"##InstRowCtx_{index}"))
        {
            if (ctx)
            {
                var ctxSub = !string.IsNullOrEmpty(p.Version) ? $"v{p.Version} · {sourceShort}" : sourceShort;
                UiWidgets.DrawContextMenuHeader(p.Name, ctxSub, scale);

                if (p.IsLoaded)
                {
                    if (UiWidgets.DrawContextMenuItem("Disable Plugin", scale, !p.IsSelf && !isBusy && !bridge.IsBusy))
                    {
                        _ = Task.Run(() => bridge.DisablePluginAsync(p));
                    }
                }
                else
                {
                    if (UiWidgets.DrawContextMenuItem("Enable Plugin", scale, !isBusy && !bridge.IsBusy))
                    {
                        _ = Task.Run(() => bridge.EnablePluginAsync(p));
                    }
                }

                if (!p.IsDev)
                {
                    if (UiWidgets.DrawContextMenuItem("Uninstall...", scale, !p.IsSelf && !isBusy && !bridge.IsBusy, Theme.Danger))
                    {
                        pendingUninstallPlugin = p;
                        openUninstallModal = true;
                    }
                }

                if (p.IsThirdParty && !p.IsDev && !string.IsNullOrEmpty(p.InstalledFromUrl))
                {
                    UiWidgets.DrawContextMenuSeparator(scale);
                    if (UiWidgets.DrawContextMenuItem("View in My Repos", scale))
                    {
                        openRepoInMyRepos(p.InstalledFromUrl);
                    }

                    if (UiWidgets.DrawContextMenuItem("Copy Repository URL", scale))
                    {
                        UiWidgets.CopyToClipboard(p.InstalledFromUrl, "repository URL");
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
            var iconDim = 30f * scale;
            UiWidgets.DrawPluginIcon(iconCache, iconUrl, p.Name, new Vector2(leftX, start.Y + ((rowH - iconDim) * 0.5f)), iconDim, 6f * scale);
            leftX += iconDim + (11f * scale);
        }

        var textMaxW = MathF.Max(60f * scale, end.X - (26f * scale) - leftX);
        var nameTrunc = UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, start.Y + (8f * scale)), textMaxW, Theme.Col32(p.IsLoaded ? Theme.TextPrimary : Theme.TextSecondary), p.Name);

        var verPart = !string.IsNullOrEmpty(p.Version) ? $"v{p.Version}" : p.InternalName;
        var sub = $"{verPart} · {sourceShort}";

        UiWidgets.DrawTextEllipsis(drawList, new Vector2(leftX, start.Y + (29f * scale)), textMaxW, Theme.Col32(isSelected ? Theme.TextSecondary : Theme.TextMuted), sub);

        if (nameTrunc && hovered)
        {
            ImGui.SetTooltip(p.Name);
        }

        var isCriticalError = p.IsBanned
                              || p.IsDecommissioned
                              || p.State.Contains("Error", StringComparison.OrdinalIgnoreCase)
                              || p.State.Contains("Failed", StringComparison.OrdinalIgnoreCase);
        var dotColor = HasPluginIssue(p)
            ? (isCriticalError ? Theme.Danger : Theme.Warning)
            : (p.IsLoaded ? Theme.Success : Theme.TextMuted);
        var dotR = 3.5f * scale;
        drawList.AddCircleFilled(
            new Vector2(end.X - (14f * scale) - dotR, start.Y + (rowH * 0.5f)),
            dotR,
            Theme.Col32(dotColor));
    }

    private void DrawInstalledDetail(List<InstalledPluginSnapshot> list, float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.PanelBg);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(24f * scale, 20f * scale));
        using var pane = ImRaii.Child(
            "##InstalledDetail",
            Vector2.Zero,
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!pane)
        {
            return;
        }

        var inst = list.FirstOrDefault(p => string.Equals(p.InstanceKey, selectedInstalledKey, StringComparison.OrdinalIgnoreCase));
        if (inst is null)
        {
            UiWidgets.DrawEmptyInspector(FontAwesomeIcon.PuzzlePiece, "Select an installed plugin", "Choose any plugin on the left to enable, disable, or uninstall it.", scale);
            return;
        }

        catalog.TryGetPlugin(inst.InternalName, inst.IsThirdParty && !inst.IsDev ? inst.NormalizedSourceUrl : null, out var catPlugin, allowFallback: !inst.IsDev && inst.IsThirdParty);
        RepoInfo? catRepo = null;
        if (inst.IsThirdParty && !inst.IsDev && !string.IsNullOrEmpty(inst.InstalledFromUrl))
        {
            catalog.TryGetRepo(inst.InstalledFromUrl, out catRepo);
        }

        var iconUrl = !string.IsNullOrEmpty(inst.LocalIconUrl) ? inst.LocalIconUrl : catPlugin?.IconUrl;
        var description = !string.IsNullOrWhiteSpace(inst.LocalDescription) ? inst.LocalDescription : (catPlugin?.Description ?? string.Empty);
        var sourceRepoUrl = !string.IsNullOrWhiteSpace(inst.LocalRepoUrl) ? inst.LocalRepoUrl : (catPlugin?.RepoUrl ?? string.Empty);
        var discordUrl = catPlugin?.DiscordUrl ?? string.Empty;
        var isClosedSource = catPlugin?.IsClosedSource ?? false;
        var isBusy = bridge.IsPluginBusy(inst);

        if (config.ShowPluginIcons)
        {
            var iconDim = 48f * scale;
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(iconDim, iconDim));
            UiWidgets.DrawPluginIcon(iconCache, iconUrl, inst.Name, pos, iconDim, 8f * scale);
            ImGui.SameLine(0f, 14f * scale);
            ImGui.BeginGroup();
        }

        using (headerFont.Push())
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(Theme.TextPrimary, inst.Name);
        }

        var hasVer = !string.IsNullOrEmpty(inst.Version);
        if (hasVer)
        {
            ImGui.TextColored(Theme.TextSecondary, $"v{inst.Version}");
        }

        var needSameLine = hasVer;
        void AddTag(string text, Vector4 bgCol, Vector4 fgCol, string? tip = null)
        {
            if (needSameLine) ImGui.SameLine(0f, 8f * scale);
            UiWidgets.DrawTag(text, bgCol, fgCol, scale, tip);
            needSameLine = true;
        }

        if (inst.IsLoaded) AddTag("Loaded", Theme.SuccessBg, Theme.Success);
        else if (inst.State.Contains("Error", StringComparison.OrdinalIgnoreCase)
                 || inst.State.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            AddTag(inst.State, Theme.DangerBg, Theme.Danger, $"Dalamud reported plugin state: {inst.State}");
        }
        else AddTag("Disabled", Theme.SurfaceElevated, Theme.TextSecondary);

        if (inst.IsDev) AddTag("Dev", Theme.AccentBg, Theme.Accent, "Loaded from your local Dalamud dev plugins folder");
        if (inst.IsTesting) AddTag("Testing", Theme.VioletBg, Theme.Violet, "Running a testing branch build");
        if (inst.IsOutdated) AddTag("Outdated", Theme.WarningBg, Theme.Warning, "Targets an older Dalamud API level");
        if (inst.IsOrphaned) AddTag("Orphaned", Theme.WarningBg, Theme.Warning, "Source repository is missing or disabled");
        if (inst.IsDecommissioned) AddTag("Decommissioned", Theme.DangerBg, Theme.Danger, "Decommissioned by its repository");
        if (inst.IsBanned) AddTag("Banned", Theme.DangerBg, Theme.Danger, "Blocked by Dalamud");

        if (config.ShowPluginIcons)
        {
            ImGui.EndGroup();
        }

        // Auto-wrapping action bar so buttons NEVER clip off-screen
        ImGui.Dummy(new Vector2(0f, 12f * scale));
        var flow = new UiWidgets.FlowRow(scale);
        var toggleW = 96f * scale;
        flow.Place(toggleW);
        if (inst.IsLoaded)
        {
            if (UiWidgets.DrawSecondaryButton(
                    "Disable##InstDetDis",
                    scale,
                    new Vector2(toggleW, 0f),
                    disabled: inst.IsSelf || isBusy || bridge.IsBusy,
                    tooltip: inst.IsSelf ? "Cannot disable DalamudRepoBrowser from inside itself" : null))
            {
                _ = Task.Run(() => bridge.DisablePluginAsync(inst));
            }
        }
        else
        {
            if (UiWidgets.DrawSuccessButton("Enable##InstDetEn", scale, new Vector2(toggleW, 0f), disabled: isBusy || bridge.IsBusy))
            {
                _ = Task.Run(() => bridge.EnablePluginAsync(inst));
            }
        }

        if (!inst.IsDev)
        {
            var uninstW = UiWidgets.MeasureButtonWidth("Uninstall", scale);
            flow.Place(uninstW);
            if (UiWidgets.DrawSecondaryButton(
                    "Uninstall##InstDetUninst",
                    scale,
                    disabled: inst.IsSelf || isBusy || bridge.IsBusy,
                    textColor: Theme.Danger,
                    tooltip: inst.IsSelf ? "Cannot uninstall DalamudRepoBrowser from inside itself" : "Unload and remove plugin (keeps config)"))
            {
                pendingUninstallPlugin = inst;
                openUninstallModal = true;
            }
        }

        if (!string.IsNullOrEmpty(sourceRepoUrl))
        {
            var extLabel = $"Open {UiWidgets.GetExternalLinkLabel(sourceRepoUrl, isClosedSource)}";
            flow.Place(UiWidgets.MeasureButtonWidth(extLabel, scale));
            if (UiWidgets.DrawSecondaryButton($"{extLabel}##InstDetSrc", scale, tooltip: sourceRepoUrl))
            {
                UiWidgets.OpenUrl(sourceRepoUrl);
            }
        }

        if (!string.IsNullOrEmpty(discordUrl)
            && !string.Equals(discordUrl, sourceRepoUrl, StringComparison.OrdinalIgnoreCase))
        {
            flow.Place(UiWidgets.MeasureButtonWidth("Discord", scale));
            if (UiWidgets.DrawSecondaryButton("Discord##InstDetDisc", scale, tooltip: discordUrl))
            {
                UiWidgets.OpenUrl(discordUrl);
            }
        }

        if (inst.IsThirdParty && !inst.IsDev && !string.IsNullOrEmpty(inst.InstalledFromUrl))
        {
            flow.Place(UiWidgets.MeasureButtonWidth("View in My Repos", scale));
            if (UiWidgets.DrawSecondaryButton("View in My Repos##InstDetMyRepo", scale, tooltip: "Inspect source repository in My Repos"))
            {
                openRepoInMyRepos(inst.InstalledFromUrl);
            }
        }

        if (catRepo is not null)
        {
            flow.Place(UiWidgets.MeasureButtonWidth("View in Repositories", scale));
            if (UiWidgets.DrawSecondaryButton("View in Repositories##InstDetRepo", scale, tooltip: "Open repository in Repositories catalog"))
            {
                openRepoInDiscover(catRepo.Url);
            }
        }

        if (HasPluginIssue(inst))
        {
            var isErr = inst.IsBanned
                        || inst.IsDecommissioned
                        || inst.State.Contains("Error", StringComparison.OrdinalIgnoreCase)
                        || inst.State.Contains("Failed", StringComparison.OrdinalIgnoreCase);
            ImGui.Dummy(new Vector2(0f, 10f * scale));
            UiWidgets.DrawStatusDot(
                GetPluginIssueSummary(inst),
                isErr ? Theme.Danger : Theme.Warning,
                scale,
                isErr ? Theme.Danger : Theme.Warning);
        }

        // Duplicate installed copies awareness (e.g., Dev + Repo or Official + Repo)
        var siblings = bridge.GetInstalledPlugins(inst.InternalName);
        if (siblings.Count > 1)
        {
            var otherCopies = siblings.Where(s => !string.Equals(s.InstanceKey, inst.InstanceKey, StringComparison.OrdinalIgnoreCase)).ToList();
            if (otherCopies.Count > 0)
            {
                ImGui.Dummy(new Vector2(0f, 8f * scale));
                for (var oi = 0; oi < otherCopies.Count; oi++)
                {
                    var other = otherCopies[oi];
                    var otherSrc = UiWidgets.GetInstalledSourceShortLabel(other, catalog);
                    var otherVer = !string.IsNullOrEmpty(other.Version) ? $" v{other.Version}" : string.Empty;
                    var otherState = other.IsLoaded ? "Loaded" : "Disabled";
                    var prefix = oi == 0 ? "Another installed copy:" : "Also installed:";
                    ImGui.TextColored(Theme.TextMuted, $"{prefix} {otherSrc}{otherVer} ({otherState}).");
                    ImGui.SameLine(0f, 8f * scale);
                    using (ImRaii.PushId($"SwitchDup_{oi}"))
                    {
                        if (UiWidgets.DrawTextLink("Switch", Theme.Accent, $"Select {other.Name} ({otherSrc})"))
                        {
                            SelectInstalledPlugin(other.InstanceKey);
                        }
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            ImGui.Dummy(new Vector2(0f, 20f * scale));
            UiWidgets.DrawSectionHeader("Description", scale);
            using (ImRaii.TextWrapPos(0f))
            {
                ImGui.TextColored(Theme.TextSecondary, description);
            }
        }

        ImGui.Dummy(new Vector2(0f, 22f * scale));
        UiWidgets.DrawSectionHeader("Installation Details", scale);

        if (ImGui.BeginTable("##InstDetailsGrid", 2, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Theme.TextMuted, "State");
            ImGui.TextColored(Theme.TextPrimary, inst.State);

            ImGui.TableNextColumn();
            ImGui.TextColored(Theme.TextMuted, "Source Type");
            var sourceTypeLabel = inst.IsDev
                ? "Local Dev Plugin"
                : (inst.IsThirdParty ? "Third-Party Repository" : "Official Dalamud");
            ImGui.TextColored(Theme.TextPrimary, sourceTypeLabel);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.TextColored(Theme.TextMuted, "Internal Name");
            ImGui.TextColored(Theme.TextSecondary, inst.InternalName);

            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.TextColored(Theme.TextMuted, inst.IsDev ? "Dev Path" : "Repository");
            if (inst.IsDev)
            {
                var devDir = !string.IsNullOrEmpty(inst.ManifestPath)
                    ? (System.IO.Path.GetDirectoryName(inst.ManifestPath) ?? inst.ManifestPath)
                    : "Local dev plugins folder";
                var displayDir = devDir;
                if (!string.IsNullOrEmpty(inst.ManifestPath))
                {
                    var parts = devDir.Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 3)
                    {
                        displayDir = string.Join(System.IO.Path.DirectorySeparatorChar, parts[^3..]);
                    }
                }

                ImGui.TextColored(Theme.TextSecondary, displayDir);
                if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(inst.ManifestPath))
                {
                    ImGui.SetTooltip(inst.ManifestPath);
                }
            }
            else if (inst.IsThirdParty && !string.IsNullOrEmpty(inst.InstalledFromUrl))
            {
                var repoName = catRepo is not null && !string.IsNullOrEmpty(catRepo.FullName)
                    ? catRepo.FullName
                    : RepoUrlHelper.GetDisplayLabel(inst.InstalledFromUrl);
                if (UiWidgets.DrawTextLink(repoName, Theme.Accent, "Open in My Repos"))
                {
                    openRepoInMyRepos(inst.InstalledFromUrl);
                }
            }
            else
            {
                ImGui.TextColored(Theme.TextSecondary, "Official Dalamud");
            }

            ImGui.EndTable();
        }

        if (inst.IsDev && !string.IsNullOrEmpty(inst.ManifestPath))
        {
            ImGui.Dummy(new Vector2(0f, 10f * scale));
            UiWidgets.DrawCopyableUrlBar("##InstDevPathBar", inst.ManifestPath, scale, "plugin path");
        }
        else if (inst.IsThirdParty && !inst.IsDev && !string.IsNullOrEmpty(inst.InstalledFromUrl))
        {
            ImGui.Dummy(new Vector2(0f, 10f * scale));
            UiWidgets.DrawCopyableUrlBar("##InstRepoUrlBar", inst.InstalledFromUrl, scale, "repository URL");
        }

        DrawMultiRepoSourcesSection(inst.InternalName, inst.IsDev ? null : inst.NormalizedSourceUrl, inst.Version, currentApiLevel, scale);
    }
}
