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

internal sealed partial class MyReposTab
{
    private void DrawDetailInspector(List<ConfiguredRepoSnapshot> filtered, float scale, int currentApiLevel)
    {
        using var bg = ImRaii.PushColor(ImGuiCol.ChildBg, Theme.PanelBg);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(24f * scale, 20f * scale));
        using var pane = ImRaii.Child(
            "##MyReposDetail",
            Vector2.Zero,
            false,
            ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!pane)
        {
            return;
        }

        var snap = filtered.FirstOrDefault(r => string.Equals(r.Url, selectedRepoUrl, StringComparison.OrdinalIgnoreCase));
        if (snap is null)
        {
            UiWidgets.DrawEmptyInspector(FontAwesomeIcon.Server, "Select a repository", "Choose any configured repository on the left to inspect its health and installed plugins.", scale);
            return;
        }

        catalog.TryGetRepo(snap.Url, out var known);
        healthChecker.TryGetResult(snap.Url, out var health);
        var isBusy = bridge.IsRepoBusy(snap.Url);
        var displayName = known is not null && !string.IsNullOrEmpty(known.FullName)
            ? known.FullName
            : RepoUrlHelper.GetDisplayLabel(snap.Url);

        if (config.ShowPluginIcons)
        {
            var iconDim = 46f * scale;
            var iconPos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(iconDim, iconDim));
            if (known is not null)
            {
                UiWidgets.DrawRepoIconTile(iconCache, known, iconPos, iconDim, 8f * scale);
            }
            else
            {
                UiWidgets.DrawPluginIcon(iconCache, null, displayName, iconPos, iconDim, 8f * scale);
            }

            ImGui.SameLine(0f, 14f * scale);
            ImGui.BeginGroup();
        }

        using (headerFont.Push())
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(Theme.TextPrimary, displayName);
        }

        var firstTag = true;
        if (known is not null)
        {
            if (UiWidgets.DrawInlineTierBadge(known.Tier, scale))
            {
                firstTag = false;
            }
        }
        else
        {
            UiWidgets.DrawTag("Custom", Theme.SubtleBg, Theme.TextMuted, scale);
            firstTag = false;
        }

        void AddTag(string text, Vector4 bgCol, Vector4 fgCol)
        {
            if (!firstTag) ImGui.SameLine(0f, 6f * scale);
            UiWidgets.DrawTag(text, bgCol, fgCol, scale);
            firstTag = false;
        }

        if (!snap.IsEnabled) AddTag("Disabled", Theme.SurfaceElevated, Theme.TextSecondary);
        else if (string.Equals(snap.DalamudState, "Fail", StringComparison.OrdinalIgnoreCase)) AddTag("Load Failed", Theme.DangerBg, Theme.Danger);
        else if (string.Equals(snap.DalamudState, "Success", StringComparison.OrdinalIgnoreCase)) AddTag($"Enabled · {snap.DalamudPluginCount} plugin{(snap.DalamudPluginCount == 1 ? string.Empty : "s")}", Theme.SuccessBg, Theme.Success);
        else AddTag("Enabled", Theme.AccentBg, Theme.Accent);

        if (snap.IsEnabled && snap.InstalledPluginCount == 0)
        {
            AddTag("Unused", Theme.WarningBg, Theme.Warning);
        }

        if (config.ShowPluginIcons)
        {
            ImGui.EndGroup();
        }

        ImGui.Dummy(new Vector2(0f, 12f * scale));
        UiWidgets.DrawCopyableUrlBar("##MyRepoDetailUrlBar", snap.Url, scale, "repository URL");

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        var flow = new UiWidgets.FlowRow(scale);
        var toggleW = 96f * scale;
        flow.Place(toggleW);
        if (snap.IsEnabled)
        {
            var disableTip = snap.InstalledPluginCount > 0
                ? $"Warning: {snap.InstalledPluginCount} installed plugin{(snap.InstalledPluginCount == 1 ? string.Empty : "s")} from this repository won't receive updates while disabled."
                : null;
            if (UiWidgets.DrawSecondaryButton("Disable##MyRepoDetDis", scale, new Vector2(toggleW, 0f), disabled: isBusy || bridge.IsBusy, tooltip: disableTip))
            {
                _ = Task.Run(() => bridge.ToggleRepoAsync(snap.Url));
            }
        }
        else
        {
            if (UiWidgets.DrawSuccessButton("Enable##MyRepoDetEn", scale, new Vector2(toggleW, 0f), disabled: isBusy || bridge.IsBusy))
            {
                _ = Task.Run(() => bridge.ToggleRepoAsync(snap.Url));
            }
        }

        if (known is not null)
        {
            flow.Place(UiWidgets.MeasureButtonWidth("View in Repositories", scale));
            if (UiWidgets.DrawSecondaryButton("View in Repositories##MyRepoDetCatalog", scale))
            {
                openRepoInDiscover(known.Url);
            }

            if (!string.IsNullOrEmpty(known.GitRepoUrl))
            {
                var extLabel = $"Open {UiWidgets.GetExternalLinkLabel(known.GitRepoUrl, false)}";
                flow.Place(UiWidgets.MeasureButtonWidth(extLabel, scale));
                if (UiWidgets.DrawSecondaryButton($"{extLabel}##MyRepoDetWeb", scale, tooltip: known.GitRepoUrl))
                {
                    UiWidgets.OpenUrl(known.GitRepoUrl);
                }
            }

            if (!string.IsNullOrEmpty(known.DiscordUrl)
                && !string.Equals(known.DiscordUrl, known.GitRepoUrl, StringComparison.OrdinalIgnoreCase))
            {
                flow.Place(UiWidgets.MeasureButtonWidth("Discord", scale));
                if (UiWidgets.DrawSecondaryButton("Discord##MyRepoDetDisc", scale, tooltip: known.DiscordUrl))
                {
                    UiWidgets.OpenUrl(known.DiscordUrl);
                }
            }
        }

        flow.Place(UiWidgets.MeasureButtonWidth("Remove", scale));
        if (UiWidgets.DrawSecondaryButton("Remove##MyRepoDetRem", scale, disabled: isBusy || bridge.IsBusy, textColor: Theme.Danger))
        {
            pendingRemoveRepo = snap;
            openRemoveRepoModal = true;
        }

        ImGui.Dummy(new Vector2(0f, 20f * scale));
        UiWidgets.DrawSectionHeader("Repository Health", scale);

        var labelW = 136f * scale;
        if (health is null)
        {
            ImGui.TextColored(Theme.TextMuted, "Not probed yet. Run a check to test HTTP status, latency, and API compatibility.");
            ImGui.Dummy(new Vector2(0f, 8f * scale));
            if (UiWidgets.DrawSecondaryButton("Check This Repository##ProbeSingle", scale, disabled: healthChecker.IsRunning))
            {
                healthChecker.StartCheck([snap], currentApiLevel);
            }
        }
        else
        {
            var statusColor = health.Status switch
            {
                RepoHealthStatus.Healthy => Theme.Success,
                RepoHealthStatus.Warning => Theme.Warning,
                RepoHealthStatus.Error => Theme.Danger,
                _ => Theme.TextSecondary,
            };
            UiWidgets.DrawMetaRow("Status", health.Summary, labelW, statusColor);
            if (health.HttpStatusCode > 0) UiWidgets.DrawMetaRow("HTTP Status", health.HttpStatusCode.ToString(), labelW, Theme.TextSecondary);
            if (health.LatencyMs > 0) UiWidgets.DrawMetaRow("Response Time", $"{health.LatencyMs} ms", labelW, Theme.TextSecondary);
            if (health.TotalPlugins > 0)
            {
                UiWidgets.DrawMetaRow("Manifest", $"{health.CompatiblePlugins} compatible / {health.TotalPlugins} total (API {currentApiLevel})", labelW, Theme.TextSecondary);
            }

            if (health.IsDuplicate)
            {
                UiWidgets.DrawMetaRow("Duplicate", "Another configured entry points to this same repository", labelW, Theme.Warning);
            }
        }

        var installedFromHere = bridge.InstalledPlugins
            .Where(p => !p.IsDev && p.IsThirdParty && string.Equals(p.NormalizedSourceUrl, snap.NormalizedUrl, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        ImGui.Dummy(new Vector2(0f, 20f * scale));
        UiWidgets.DrawSectionHeader($"Installed Plugins from This Repo ({installedFromHere.Count})", scale);

        if (installedFromHere.Count == 0)
        {
            ImGui.TextColored(Theme.TextMuted, "No plugins are currently installed from this repository.");

            if (known is not null && known.Plugins.Count > 0)
            {
                ImGui.Dummy(new Vector2(0f, 16f * scale));
                UiWidgets.DrawSectionHeader($"Available in This Repo ({known.Plugins.Count})", scale);

                var drawList = ImGui.GetWindowDrawList();
                var cardW = ImGui.GetContentRegionAvail().X;
                var rowH = 38f * scale;
                foreach (var cp in known.Plugins.Take(8))
                {
                    var rStart = ImGui.GetCursorScreenPos();
                    var rEnd = new Vector2(rStart.X + cardW, rStart.Y + rowH);

                    ImGui.InvisibleButton($"##AvailFromRepo_{cp.InternalName}", new Vector2(cardW, rowH));
                    var rHov = ImGui.IsItemHovered();
                    if (ImGui.IsItemClicked())
                    {
                        openRepoInDiscover(known.Url);
                    }

                    drawList.AddRectFilled(rStart, rEnd, Theme.Col32(rHov ? Theme.SurfaceElevated : Theme.SurfaceBg), 5f * scale);
                    drawList.AddRect(rStart, rEnd, Theme.Col32(rHov ? Theme.BorderStrong : Theme.Border), 5f * scale);
                    if (rHov)
                    {
                        ImGui.SetTooltip("Click to inspect in Repositories");
                    }

                    var lx = rStart.X + (10f * scale);
                    if (config.ShowPluginIcons)
                    {
                        var iconDim = 22f * scale;
                        UiWidgets.DrawPluginIcon(iconCache, cp.IconUrl, cp.Name, new Vector2(lx, rStart.Y + ((rowH - iconDim) * 0.5f)), iconDim, 4f * scale);
                        lx += iconDim + (10f * scale);
                    }

                    var verText = !string.IsNullOrEmpty(cp.Version) ? $"v{cp.Version}" : string.Empty;
                    var verW = !string.IsNullOrEmpty(verText) ? ImGui.CalcTextSize(verText).X : 0f;
                    var nameMaxW = MathF.Max(60f * scale, rEnd.X - (12f * scale) - verW - (10f * scale) - lx);
                    var labelY = rStart.Y + ((rowH - ImGui.GetTextLineHeight()) * 0.5f);
                    UiWidgets.DrawTextEllipsis(drawList, new Vector2(lx, labelY), nameMaxW, Theme.Col32(Theme.TextPrimary), cp.Name);
                    if (!string.IsNullOrEmpty(verText))
                    {
                        drawList.AddText(new Vector2(rEnd.X - (12f * scale) - verW, labelY), Theme.Col32(Theme.TextMuted), verText);
                    }

                    ImGui.Dummy(new Vector2(0f, 5f * scale));
                }

                if (known.Plugins.Count > 8)
                {
                    if (UiWidgets.DrawTextLink($"View all {known.Plugins.Count} plugins in Repositories ->", Theme.Accent))
                    {
                        openRepoInDiscover(known.Url);
                    }
                }
            }
        }
        else
        {
            var drawList = ImGui.GetWindowDrawList();
            var cardW = ImGui.GetContentRegionAvail().X;
            var rowH = 40f * scale;

            foreach (var p in installedFromHere)
            {
                catalog.TryGetPlugin(p.InternalName, p.NormalizedSourceUrl, out var catPlg, allowFallback: true);
                var iconUrl = !string.IsNullOrEmpty(p.LocalIconUrl) ? p.LocalIconUrl : catPlg?.IconUrl;
                var rStart = ImGui.GetCursorScreenPos();
                var rEnd = new Vector2(rStart.X + cardW, rStart.Y + rowH);

                ImGui.InvisibleButton($"##FromRepoPlg_{p.InstanceKey}", new Vector2(cardW, rowH));
                var rHov = ImGui.IsItemHovered();
                if (ImGui.IsItemClicked())
                {
                    openPluginInInstalled(p.InstanceKey);
                }

                if (rHov)
                {
                    drawList.AddRectFilled(rStart, rEnd, Theme.Col32(Theme.SurfaceElevated), 5f * scale);
                    ImGui.SetTooltip("Click to manage in My Plugins");
                }
                else
                {
                    drawList.AddRectFilled(rStart, rEnd, Theme.Col32(Theme.SurfaceBg), 5f * scale);
                }

                drawList.AddRect(rStart, rEnd, Theme.Col32(rHov ? Theme.BorderStrong : Theme.Border), 5f * scale);

                var lx = rStart.X + (10f * scale);
                if (config.ShowPluginIcons)
                {
                    var iconDim = 24f * scale;
                    UiWidgets.DrawPluginIcon(iconCache, iconUrl, p.Name, new Vector2(lx, rStart.Y + ((rowH - iconDim) * 0.5f)), iconDim, 4.5f * scale);
                    lx += iconDim + (10f * scale);
                }

                var stateText = p.IsLoaded
                    ? "Loaded"
                    : (string.Equals(p.State, "Unloaded", StringComparison.OrdinalIgnoreCase) ? "Disabled" : p.State);
                var stateW = ImGui.CalcTextSize(stateText).X;
                var dotR = 3f * scale;
                var nameMaxW = MathF.Max(60f * scale, rEnd.X - (12f * scale) - stateW - (18f * scale) - lx);
                var labelY = rStart.Y + ((rowH - ImGui.GetTextLineHeight()) * 0.5f);
                UiWidgets.DrawTextEllipsis(drawList, new Vector2(lx, labelY), nameMaxW, Theme.Col32(p.IsLoaded ? Theme.TextPrimary : Theme.TextSecondary), p.Name);

                drawList.AddText(new Vector2(rEnd.X - (12f * scale) - stateW, labelY), Theme.Col32(p.IsLoaded ? Theme.Success : Theme.TextMuted), stateText);
                drawList.AddCircleFilled(
                    new Vector2(rEnd.X - (12f * scale) - stateW - (8f * scale) - dotR, rStart.Y + (rowH * 0.5f)),
                    dotR,
                    Theme.Col32(p.IsLoaded ? Theme.Success : Theme.TextMuted));

                ImGui.Dummy(new Vector2(0f, 5f * scale));
            }
        }
    }
}
