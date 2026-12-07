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
    private void DrawMultiRepoSourcesSection(
        string internalName,
        string? currentRepoNormUrl,
        string? installedVersion,
        int currentApiLevel,
        float scale)
    {
        var allSources = catalog.GetPluginsByInternalName(internalName);
        if (allSources.Count <= 1)
        {
            return;
        }

        var others = allSources
            .Where(s => s.ParentRepo is not null
                        && !string.Equals(s.ParentRepo.NormalizedUrl, currentRepoNormUrl, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (others.Count == 0)
        {
            return;
        }

        ImGui.Dummy(new Vector2(0f, 22f * scale));
        UiWidgets.DrawSectionHeader($"Also available in {others.Count} other repositor{(others.Count == 1 ? "y" : "ies")}", scale);

        if (!string.IsNullOrEmpty(installedVersion))
        {
            var newerFork = others.FirstOrDefault(o =>
                o.SupportsApiLevel(currentApiLevel)
                && !string.IsNullOrEmpty(o.Version)
                && CompareVersionStrings(o.Version, installedVersion) > 0);
            if (newerFork is not null)
            {
                UiWidgets.DrawStatusDot(
                    $"Newer compatible build v{newerFork.Version} exists in {newerFork.ParentRepo!.FullName}",
                    Theme.Warning,
                    scale,
                    Theme.Warning);
                ImGui.Dummy(new Vector2(0f, 6f * scale));
            }
        }

        if (ImGui.BeginTable("##MultiRepoSources", 4, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
        {
            ImGui.TableSetupColumn("Repository", ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn("Version", ImGuiTableColumnFlags.WidthFixed, 84f * scale);
            ImGui.TableSetupColumn("API", ImGuiTableColumnFlags.WidthFixed, 54f * scale);
            ImGui.TableSetupColumn("Updated", ImGuiTableColumnFlags.WidthFixed, 76f * scale);

            ImGui.TableNextRow();
            ImGui.TableNextColumn(); ImGui.TextColored(Theme.TextMuted, "Repository");
            ImGui.TableNextColumn(); ImGui.TextColored(Theme.TextMuted, "Version");
            ImGui.TableNextColumn(); ImGui.TextColored(Theme.TextMuted, "API");
            ImGui.TableNextColumn(); ImGui.TextColored(Theme.TextMuted, "Updated");

            foreach (var src in others.Take(6))
            {
                var r = src.ParentRepo!;
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                var rName = !string.IsNullOrEmpty(r.FullName) ? r.FullName : RepoUrlHelper.GetDisplayLabel(r.Url);
                if (UiWidgets.DrawTextLink(rName, Theme.Accent, $"Inspect {src.Name} in {rName}"))
                {
                    SelectCatalogPlugin(src.InternalName, r.NormalizedUrl);
                }

                ImGui.TableNextColumn();
                ImGui.TextColored(Theme.TextSecondary, string.IsNullOrEmpty(src.Version) ? "-" : $"v{src.Version}");

                ImGui.TableNextColumn();
                var apiOk = src.SupportsApiLevel(currentApiLevel);
                ImGui.TextColored(apiOk ? Theme.TextSecondary : Theme.Warning, $"API {src.ApiLevel}");

                ImGui.TableNextColumn();
                ImGui.TextColored(Theme.TextMuted, src.LastUpdate > 0 ? UiWidgets.FormatRelativeTime(src.LastUpdate) : "-");
            }

            ImGui.EndTable();
        }
    }

    private static int CompareVersionStrings(string a, string b)
    {
        if (Version.TryParse(a, out var va) && Version.TryParse(b, out var vb))
        {
            return va.CompareTo(vb);
        }

        return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private void DrawSiblingGrid(List<PluginInfo> siblings, float scale)
    {
        var availW = ImGui.GetContentRegionAvail().X;
        var cols = availW >= 780f * scale ? 3 : (availW >= 440f * scale ? 2 : 1);
        var gap = 8f * scale;
        var cellW = (availW - (gap * (cols - 1))) / cols;
        var cellH = 44f * scale;
        var drawList = ImGui.GetWindowDrawList();

        for (var i = 0; i < siblings.Count; i++)
        {
            var sib = siblings[i];
            if (i % cols != 0)
            {
                ImGui.SameLine(0f, gap);
            }

            var start = ImGui.GetCursorScreenPos();
            var end = new Vector2(start.X + cellW, start.Y + cellH);
            ImGui.InvisibleButton($"##Sibling_{i}_{sib.InternalName}", new Vector2(cellW, cellH));
            var hovered = ImGui.IsItemHovered();
            if (ImGui.IsItemClicked())
            {
                SelectCatalogPlugin(sib.InternalName, sib.ParentRepo?.NormalizedUrl ?? string.Empty);
            }

            drawList.AddRectFilled(start, end, Theme.Col32(hovered ? Theme.SurfaceElevated : Theme.SurfaceBg), 5f * scale);
            drawList.AddRect(start, end, Theme.Col32(hovered ? Theme.BorderStrong : Theme.Border), 5f * scale);

            var lx = start.X + (9f * scale);
            if (config.ShowPluginIcons)
            {
                var iconDim = 26f * scale;
                UiWidgets.DrawPluginIcon(iconCache, sib.IconUrl, sib.Name, new Vector2(lx, start.Y + ((cellH - iconDim) * 0.5f)), iconDim, 5f * scale);
                lx += iconDim + (9f * scale);
            }

            var maxW = MathF.Max(40f * scale, end.X - (9f * scale) - lx);
            UiWidgets.DrawTextEllipsis(drawList, new Vector2(lx, start.Y + (6f * scale)), maxW, Theme.Col32(Theme.TextPrimary), sib.Name);
            var sub = !string.IsNullOrEmpty(sib.Version) ? $"v{sib.Version}" : sib.InternalName;
            UiWidgets.DrawTextEllipsis(drawList, new Vector2(lx, start.Y + (23f * scale)), maxW, Theme.Col32(Theme.TextMuted), sub);

            if (i % cols == cols - 1 || i == siblings.Count - 1)
            {
                ImGui.Dummy(new Vector2(0f, 4f * scale));
            }
        }
    }

    private void DrawUninstallConfirmModal(float scale)
    {
        if (openUninstallModal)
        {
            openUninstallModal = false;
            ImGui.OpenPopup("Confirm Uninstall##PluginsTab");
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(430f * scale, 0f), ImGuiCond.Appearing);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(18f * scale, 16f * scale));
        using var modal = ImRaii.PopupModal("Confirm Uninstall##PluginsTab", ref open, ImGuiWindowFlags.AlwaysAutoResize);
        if (!open)
        {
            pendingUninstallPlugin = null;
        }

        if (!modal || pendingUninstallPlugin is null)
        {
            return;
        }

        var sourceLabel = UiWidgets.GetInstalledSourceShortLabel(pendingUninstallPlugin, catalog);
        ImGui.TextColored(Theme.TextPrimary, $"Uninstall {pendingUninstallPlugin.Name}?");
        ImGui.TextColored(Theme.TextMuted, $"Source: {sourceLabel}");
        ImGui.Dummy(new Vector2(0f, 6f * scale));
        ImGui.TextWrapped("The plugin will be unloaded and removed from Dalamud. Its configuration file will be kept intact.");
        ImGui.Dummy(new Vector2(0f, 12f * scale));

        if (UiWidgets.DrawDangerButton("Uninstall##ConfirmUninstBtn", scale, new Vector2(104f * scale, 0f)))
        {
            var target = pendingUninstallPlugin;
            pendingUninstallPlugin = null;
            ImGui.CloseCurrentPopup();
            _ = Task.Run(() => bridge.UninstallPluginAsync(target));
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Cancel##CancelUninstBtn", scale))
        {
            pendingUninstallPlugin = null;
            ImGui.CloseCurrentPopup();
        }
    }
}
