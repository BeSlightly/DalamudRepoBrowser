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
    private void DrawCatalogDetail(float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.PanelBg);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(24f * scale, 20f * scale));
        using var pane = ImRaii.Child(
            "##CatalogPlgDetail",
            Vector2.Zero,
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!pane)
        {
            return;
        }

        var plugin = filteredCatalogPlugins.FirstOrDefault(p => string.Equals(GetPluginKey(p), selectedCatalogKey, StringComparison.OrdinalIgnoreCase));
        if (plugin is null)
        {
            UiWidgets.DrawEmptyInspector(FontAwesomeIcon.PuzzlePiece, "Select a plugin", "Choose any plugin on the left to inspect and install it.", scale);
            return;
        }

        var repoUrl = plugin.ParentRepo?.Url ?? string.Empty;
        var exactInstalled = bridge.GetInstalledPluginFromRepo(plugin.InternalName, repoUrl);
        var otherInstalled = bridge.GetOtherInstalledInstances(plugin.InternalName, repoUrl);
        var isOutdated = currentApiLevel > 0 && !plugin.SupportsApiLevel(currentApiLevel);
        var isBusy = exactInstalled is not null ? bridge.IsPluginBusy(exactInstalled) : bridge.IsPluginBusy(plugin.InternalName, repoUrl);
        var repoEnabled = !string.IsNullOrEmpty(repoUrl) && bridge.IsRepoEnabled(repoUrl);

        // Crisp 2-line hero header aligned cleanly with 48x48 icon
        if (config.ShowPluginIcons)
        {
            var iconDim = 48f * scale;
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(iconDim, iconDim));
            UiWidgets.DrawPluginIcon(iconCache, plugin.IconUrl, plugin.Name, pos, iconDim, 8f * scale);
            ImGui.SameLine(0f, 14f * scale);
            ImGui.BeginGroup();
        }

        using (headerFont.Push())
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(Theme.TextPrimary, plugin.Name);
        }

        var subParts = new List<string>(2);
        if (!string.IsNullOrEmpty(plugin.Author)) subParts.Add($"by {plugin.Author}");
        if (!string.IsNullOrEmpty(plugin.Version)) subParts.Add($"v{plugin.Version}");
        var hasSub = subParts.Count > 0;
        if (hasSub)
        {
            ImGui.TextColored(Theme.TextSecondary, string.Join(" · ", subParts));
        }

        // Inline tags on the subtitle line so header stays 2 lines tall
        if (exactInstalled is not null || otherInstalled.Count > 0 || isOutdated || plugin.IsClosedSource || plugin.IsAiAttributed)
        {
            var needSameLine = hasSub;
            void AddTag(string text, Vector4 bgCol, Vector4 fgCol, string? tip = null)
            {
                if (needSameLine) ImGui.SameLine(0f, 8f * scale);
                UiWidgets.DrawTag(text, bgCol, fgCol, scale, tip);
                needSameLine = true;
            }

            if (exactInstalled is not null)
            {
                AddTag(
                    exactInstalled.IsLoaded ? "Loaded" : $"Installed ({exactInstalled.State})",
                    exactInstalled.IsLoaded ? Theme.SuccessBg : Theme.SurfaceElevated,
                    exactInstalled.IsLoaded ? Theme.Success : Theme.TextSecondary);
            }
            else if (otherInstalled.Count > 0)
            {
                var otherSrc = UiWidgets.GetInstalledSourceShortLabel(otherInstalled[0], catalog);
                AddTag("Other source", Theme.AccentBg, Theme.Accent, $"Already installed from {otherSrc}");
            }

            if (isOutdated) AddTag($"API {plugin.ApiLevel}", Theme.WarningBg, Theme.Warning, "Targets an older Dalamud API level");
            if (plugin.IsClosedSource) AddTag("Closed Source", Theme.WarningBg, Theme.Warning);
            if (plugin.IsAiAttributed) AddTag("AI-Attributed", Theme.VioletBg, Theme.Violet, UiWidgets.AiDisclaimerText);
        }

        if (config.ShowPluginIcons)
        {
            ImGui.EndGroup();
        }

        // Auto-wrapping action row (never clips off-screen at any pane width)
        ImGui.Dummy(new Vector2(0f, 12f * scale));
        var flow = new UiWidgets.FlowRow(scale);
        if (exactInstalled is null)
        {
            var btnLabel = isBusy ? "Installing..." : "Install";
            var btnW = 112f * scale;
            var tip = repoEnabled
                ? $"Install {plugin.Name} from {plugin.ParentRepo?.FullName ?? "this repository"}"
                : $"Install {plugin.Name} (also adds & enables {plugin.ParentRepo?.FullName ?? "its repository"} in Dalamud)";
            if (otherInstalled.Count > 0)
            {
                var otherSrc = UiWidgets.GetInstalledSourceShortLabel(otherInstalled[0], catalog);
                tip += $"\nNote: another copy is already installed from {otherSrc}.";
            }

            flow.Place(btnW);
            if (UiWidgets.DrawPrimaryButton($"{btnLabel}##CatDetailInst", scale, new Vector2(btnW, 0f), disabled: isBusy || bridge.IsBusy, tooltip: tip))
            {
                _ = Task.Run(() => bridge.InstallPluginAsync(repoUrl, plugin.InternalName, plugin.Name));
            }
        }
        else
        {
            var toggleW = 96f * scale;
            flow.Place(toggleW);
            if (exactInstalled.IsLoaded)
            {
                if (UiWidgets.DrawSecondaryButton("Disable##CatDetailDis", scale, new Vector2(toggleW, 0f), disabled: exactInstalled.IsSelf || isBusy || bridge.IsBusy))
                {
                    _ = Task.Run(() => bridge.DisablePluginAsync(exactInstalled));
                }
            }
            else
            {
                if (UiWidgets.DrawSuccessButton("Enable##CatDetailEn", scale, new Vector2(toggleW, 0f), disabled: isBusy || bridge.IsBusy))
                {
                    _ = Task.Run(() => bridge.EnablePluginAsync(exactInstalled));
                }
            }

            var uninstW = UiWidgets.MeasureButtonWidth("Uninstall", scale);
            flow.Place(uninstW);
            if (UiWidgets.DrawSecondaryButton(
                    "Uninstall##CatDetailUninst",
                    scale,
                    disabled: exactInstalled.IsSelf || exactInstalled.IsDev || isBusy || bridge.IsBusy,
                    textColor: Theme.Danger,
                    tooltip: exactInstalled.IsSelf ? "Cannot uninstall DalamudRepoBrowser from inside itself" : null))
            {
                pendingUninstallPlugin = exactInstalled;
                openUninstallModal = true;
            }
        }

        if (!string.IsNullOrEmpty(plugin.RepoUrl))
        {
            var extLabel = $"Open {UiWidgets.GetExternalLinkLabel(plugin.RepoUrl, plugin.IsClosedSource)}";
            flow.Place(UiWidgets.MeasureButtonWidth(extLabel, scale));
            if (UiWidgets.DrawSecondaryButton($"{extLabel}##CatDetailSrc", scale, tooltip: plugin.RepoUrl))
            {
                UiWidgets.OpenUrl(plugin.RepoUrl);
            }
        }

        if (!string.IsNullOrEmpty(plugin.DiscordUrl)
            && !string.Equals(plugin.DiscordUrl, plugin.RepoUrl, StringComparison.OrdinalIgnoreCase))
        {
            flow.Place(UiWidgets.MeasureButtonWidth("Discord", scale));
            if (UiWidgets.DrawSecondaryButton("Discord##CatDetailDisc", scale, tooltip: plugin.DiscordUrl))
            {
                UiWidgets.OpenUrl(plugin.DiscordUrl);
            }
        }

        if (plugin.ParentRepo is not null)
        {
            flow.Place(UiWidgets.MeasureButtonWidth("View in Repositories", scale));
            if (UiWidgets.DrawSecondaryButton("View in Repositories##CatDetailRepo", scale))
            {
                openRepoInDiscover(plugin.ParentRepo.Url);
            }
        }

        if (otherInstalled.Count > 0)
        {
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            var firstOther = otherInstalled[0];
            var otherSrc = UiWidgets.GetInstalledSourceShortLabel(firstOther, catalog);
            var otherVer = !string.IsNullOrEmpty(firstOther.Version) ? $" v{firstOther.Version}" : string.Empty;
            var otherState = firstOther.IsLoaded ? "Loaded" : "Disabled";
            ImGui.TextColored(Theme.TextMuted, $"Installed from another source: {otherSrc}{otherVer} ({otherState}).");
            ImGui.SameLine(0f, 8f * scale);
            if (UiWidgets.DrawTextLink("Manage in My Plugins", Theme.Accent))
            {
                openPluginInInstalled(firstOther.InstanceKey);
            }
        }

        if (exactInstalled is null && !repoEnabled && plugin.ParentRepo is not null)
        {
            ImGui.Dummy(new Vector2(0f, 4f * scale));
            var repoName = !string.IsNullOrEmpty(plugin.ParentRepo.FullName)
                ? plugin.ParentRepo.FullName
                : RepoUrlHelper.GetDisplayLabel(plugin.ParentRepo.Url);
            using (ImRaii.TextWrapPos(0f))
            {
                ImGui.TextColored(Theme.TextMuted, $"Installing also adds and enables {repoName} in your Dalamud repositories.");
            }
        }

        ImGui.Dummy(new Vector2(0f, 20f * scale));
        UiWidgets.DrawSectionHeader("Description", scale);
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(
                Theme.TextSecondary,
                string.IsNullOrWhiteSpace(plugin.Description) ? "No description provided by the repository manifest." : plugin.Description);
        }

        ImGui.Dummy(new Vector2(0f, 22f * scale));
        UiWidgets.DrawSectionHeader("Details", scale);

        // Crisp 2x2 metadata grid (uses horizontal space cleanly; Internal Name is plain non-copyable text)
        if (ImGui.BeginTable("##PluginDetailsGrid", 2, ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Theme.TextMuted, "Dalamud API");
            ImGui.TextColored(isOutdated ? Theme.Warning : Theme.TextPrimary,
                plugin.ApiLevels.Count > 1 ? $"API {string.Join(", ", plugin.ApiLevels)}" : $"API {plugin.ApiLevel}");

            ImGui.TableNextColumn();
            ImGui.TextColored(Theme.TextMuted, "Languages");
            ImGui.TextColored(Theme.TextPrimary, string.Join(", ", plugin.Languages.Select(UiWidgets.GetLanguageLabel)));

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.TextColored(Theme.TextMuted, "Last Updated");
            ImGui.TextColored(Theme.TextSecondary, plugin.LastUpdate > 0 ? UiWidgets.FormatRelativeTime(plugin.LastUpdate) : "Unknown");

            ImGui.TableNextColumn();
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.TextColored(Theme.TextMuted, "Internal Name");
            ImGui.TextColored(Theme.TextSecondary, plugin.InternalName);

            ImGui.EndTable();
        }

        if (plugin.ParentRepo is not null)
        {
            ImGui.Dummy(new Vector2(0f, 10f * scale));
            ImGui.TextColored(Theme.TextMuted, "Repository");
            ImGui.SameLine(0f, 8f * scale);
            var repoTitle = !string.IsNullOrEmpty(plugin.ParentRepo.FullName)
                ? plugin.ParentRepo.FullName
                : RepoUrlHelper.GetDisplayLabel(plugin.ParentRepo.Url);
            if (UiWidgets.DrawTextLink(repoTitle, Theme.Accent, "Open repository in Repositories tab"))
            {
                openRepoInDiscover(plugin.ParentRepo.Url);
            }

            ImGui.Dummy(new Vector2(0f, 4f * scale));
            UiWidgets.DrawCopyableUrlBar("##PluginManifestBar", plugin.ParentRepo.Url, scale, "manifest URL");
        }

        // Multi-repo fork / duplicate awareness table
        DrawMultiRepoSourcesSection(plugin.InternalName, plugin.ParentRepo?.NormalizedUrl, installedVersion: null, currentApiLevel, scale);

        // Sibling plugins in the same repository (capped at 6 + "View all" link)
        if (plugin.ParentRepo is not null && plugin.ParentRepo.Plugins.Count > 1)
        {
            var allSiblings = plugin.ParentRepo.Plugins
                .Where(p => !string.Equals(p.InternalName, plugin.InternalName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (allSiblings.Count > 0)
            {
                ImGui.Dummy(new Vector2(0f, 22f * scale));
                UiWidgets.DrawSectionHeader("Also in", scale, suffix: plugin.ParentRepo.FullName);
                DrawSiblingGrid(allSiblings.Take(6).ToList(), scale);

                if (allSiblings.Count > 6)
                {
                    ImGui.Dummy(new Vector2(0f, 4f * scale));
                    if (UiWidgets.DrawTextLink($"View all {plugin.ParentRepo.Plugins.Count} plugins in {plugin.ParentRepo.FullName} ->", Theme.Accent))
                    {
                        openRepoInDiscover(plugin.ParentRepo.Url);
                    }
                }
            }
        }
    }
}
