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
    private void DrawAddRepoPopup(Vector2 anchorBtnMax, IReadOnlyList<ConfiguredRepoSnapshot> configured, float scale)
    {
        UiWidgets.AnchorPopupBelowButton(anchorBtnMax, scale);
        ImGui.SetNextWindowSize(new Vector2(410f * scale, 0f), ImGuiCond.Appearing);
        using var popStyle = UiWidgets.PushPopoverStyle(scale);
        using var popup = ImRaii.Popup("##AddRepoPopup");
        if (!popup)
        {
            return;
        }

        ImGui.TextColored(Theme.TextPrimary, "Add Custom Repository");
        ImGui.Dummy(new Vector2(0f, 6f * scale));

        ImGui.SetNextItemWidth(-1f);
        if (ImGui.IsWindowAppearing())
        {
            ImGui.SetKeyboardFocusHere();
        }

        var submitted = false;
        using (ImRaii.PushColor(ImGuiCol.Border, Theme.BorderStrong))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 1f).Push(ImGuiStyleVar.FramePadding, new Vector2(9f * scale, 6f * scale)))
        {
            submitted = ImGui.InputTextWithHint(
                "##AddCustomRepoUrl",
                "https://.../repo.json",
                ref addUrlInput,
                512,
                ImGuiInputTextFlags.EnterReturnsTrue);
        }

        if (!string.IsNullOrEmpty(addUrlError))
        {
            ImGui.Dummy(new Vector2(0f, 4f * scale));
            ImGui.TextColored(Theme.Danger, addUrlError);
        }

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        if (UiWidgets.DrawPrimaryButton("Add & Enable##DoAddRepoPopup", scale, disabled: bridge.IsBusy) || submitted)
        {
            if (TrySubmitAddRepo())
            {
                ImGui.CloseCurrentPopup();
            }
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Import from Clipboard...##PopupImportClip", scale, disabled: bridge.IsBusy, tooltip: "Parse one or more repo URLs from your clipboard"))
        {
            ImGui.CloseCurrentPopup();
            PrepareClipboardImport(configured);
        }
    }

    private void DrawOverflowPopup(
        Vector2 anchorBtnMax,
        IReadOnlyList<ConfiguredRepoSnapshot> configured,
        List<ConfiguredRepoSnapshot> unusedRepos,
        List<ConfiguredRepoSnapshot> brokenRepos,
        float scale,
        int currentApiLevel)
    {
        UiWidgets.AnchorPopupBelowButton(anchorBtnMax, scale);
        using var style = UiWidgets.PushPopupMenuStyle(scale);
        using var popup = ImRaii.Popup("##MyReposOverflowPopup");
        if (!popup)
        {
            return;
        }

        if (UiWidgets.DrawContextMenuItem("Reload All in Dalamud", scale, !bridge.IsBusy))
        {
            _ = Task.Run(() => bridge.ReloadAllReposAsync());
        }

        UiWidgets.DrawContextMenuSeparator(scale);

        if (UiWidgets.DrawContextMenuItem($"Clean Up Unused Repos ({unusedRepos.Count})...", scale, unusedRepos.Count > 0 && !bridge.IsBusy))
        {
            OpenUnusedCleanupModal(unusedRepos);
        }

        if (UiWidgets.DrawContextMenuItem($"Remove Broken ({brokenRepos.Count})...", scale, brokenRepos.Count > 0 && !bridge.IsBusy, brokenRepos.Count > 0 ? Theme.Danger : null))
        {
            pendingRemoveBroken = brokenRepos;
            openRemoveBrokenModal = true;
        }

        UiWidgets.DrawContextMenuSeparator(scale);

        if (UiWidgets.DrawContextMenuItem("Export All URLs to Clipboard", scale, configured.Count > 0))
        {
            var dump = string.Join(Environment.NewLine, configured.Select(r => r.Url));
            UiWidgets.CopyToClipboard(dump, $"{configured.Count} repository URLs");
        }
    }

    private void PrepareClipboardImport(IReadOnlyList<ConfiguredRepoSnapshot> configured)
    {
        var clip = ImGui.GetClipboardText() ?? string.Empty;
        var existingNorms = new HashSet<string>(configured.Select(r => r.NormalizedUrl), StringComparer.OrdinalIgnoreCase);
        var seenNorms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var newUrls = new List<string>();
        var alreadyCount = 0;

        var tokens = clip.Split(['\r', '\n', ' ', '\t', ',', ';'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var raw in tokens)
        {
            var trimmed = raw.Trim().Trim('"', '\'', '<', '>');
            if (!RepoUrlHelper.IsValidHttpUrl(trimmed))
            {
                continue;
            }

            var norm = RepoUrlHelper.NormalizeForCompare(trimmed);
            if (!seenNorms.Add(norm))
            {
                continue;
            }

            if (existingNorms.Contains(norm)) alreadyCount++;
            else newUrls.Add(trimmed);
        }

        pendingImportNewUrls = newUrls;
        pendingImportAlreadyConfigured = alreadyCount;
        openImportModal = true;
    }

    private void OpenUnusedCleanupModal(List<ConfiguredRepoSnapshot> unusedRepos)
    {
        pendingUnusedRepos = unusedRepos;
        selectedUnusedUrls = new HashSet<string>(unusedRepos.Select(r => r.Url), StringComparer.OrdinalIgnoreCase);
        confirmRemoveUnused = false;
        openUnusedModal = true;
    }

    private void DrawImportClipboardModal(float scale)
    {
        if (openImportModal)
        {
            openImportModal = false;
            ImGui.OpenPopup("Import Repositories from Clipboard##ImportClipModal");
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(520f * scale, 0f), ImGuiCond.Appearing);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(18f * scale, 16f * scale));
        using var popup = ImRaii.PopupModal("Import Repositories from Clipboard##ImportClipModal", ref open, ImGuiWindowFlags.AlwaysAutoResize);
        if (!open)
        {
            pendingImportNewUrls.Clear();
        }

        if (!popup)
        {
            return;
        }

        if (pendingImportNewUrls.Count == 0)
        {
            var msg = pendingImportAlreadyConfigured > 0
                ? $"All {pendingImportAlreadyConfigured} valid repository URL(s) in your clipboard are already configured."
                : "No valid http:// or https:// repository URLs were found in your clipboard.";
            ImGui.TextWrapped(msg);
            ImGui.Dummy(new Vector2(0f, 12f * scale));
            if (UiWidgets.DrawSecondaryButton("Close##CloseEmptyImport", scale))
            {
                ImGui.CloseCurrentPopup();
            }

            return;
        }

        var summary = pendingImportAlreadyConfigured > 0
            ? $"Found {pendingImportNewUrls.Count} new repositor{(pendingImportNewUrls.Count == 1 ? "y" : "ies")} ({pendingImportAlreadyConfigured} already configured)."
            : $"Found {pendingImportNewUrls.Count} new repositor{(pendingImportNewUrls.Count == 1 ? "y" : "ies")} in your clipboard.";
        ImGui.TextWrapped(summary);
        ImGui.Dummy(new Vector2(0f, 8f * scale));

        using (var listChild = ImRaii.Child("##ImportPreviewList", new Vector2(480f * scale, MathF.Min(200f * scale, (pendingImportNewUrls.Count * 24f + 16f) * scale)), true))
        {
            if (listChild)
            {
                foreach (var url in pendingImportNewUrls)
                {
                    UiWidgets.DrawStatusDot(url, Theme.Accent, scale, Theme.TextSecondary);
                }
            }
        }

        ImGui.Dummy(new Vector2(0f, 12f * scale));
        if (UiWidgets.DrawPrimaryButton($"Add {pendingImportNewUrls.Count} Repositories##DoImportClip", scale, disabled: bridge.IsBusy))
        {
            var toAdd = pendingImportNewUrls.ToList();
            pendingImportNewUrls.Clear();
            ImGui.CloseCurrentPopup();
            _ = Task.Run(() => bridge.AddMultipleReposAsync(toAdd, enabled: true));
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Cancel##CancelImportClip", scale))
        {
            pendingImportNewUrls.Clear();
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawUnusedCleanupModal(float scale)
    {
        if (openUnusedModal)
        {
            openUnusedModal = false;
            ImGui.OpenPopup("Clean Up Unused Repositories##UnusedModal");
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(520f * scale, 0f), ImGuiCond.Appearing);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(18f * scale, 16f * scale));
        using var popup = ImRaii.PopupModal("Clean Up Unused Repositories##UnusedModal", ref open, ImGuiWindowFlags.AlwaysAutoResize);
        if (!open)
        {
            pendingUnusedRepos.Clear();
            selectedUnusedUrls.Clear();
            confirmRemoveUnused = false;
        }

        if (!popup || pendingUnusedRepos.Count == 0)
        {
            return;
        }

        ImGui.TextWrapped("These enabled repositories currently have 0 installed plugins. Disabling unused repos speeds up Dalamud startup and plugin list refreshes (dev plugins are not counted here).");
        ImGui.Dummy(new Vector2(0f, 6f * scale));

        ImGui.TextColored(Theme.TextMuted, $"{selectedUnusedUrls.Count} of {pendingUnusedRepos.Count} selected");
        ImGui.SameLine(0f, 12f * scale);
        if (UiWidgets.DrawTextLink("Select All", Theme.Accent))
        {
            selectedUnusedUrls = new HashSet<string>(pendingUnusedRepos.Select(r => r.Url), StringComparer.OrdinalIgnoreCase);
            confirmRemoveUnused = false;
        }

        ImGui.SameLine(0f, 8f * scale);
        ImGui.TextColored(Theme.TextMuted, "·");
        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawTextLink("Select None", Theme.Accent))
        {
            selectedUnusedUrls.Clear();
            confirmRemoveUnused = false;
        }

        ImGui.Dummy(new Vector2(0f, 6f * scale));

        using (var listChild = ImRaii.Child("##UnusedList", new Vector2(480f * scale, MathF.Min(230f * scale, (pendingUnusedRepos.Count * 26f + 16f) * scale)), true))
        {
            if (listChild)
            {
                for (var ui = 0; ui < pendingUnusedRepos.Count; ui++)
                {
                    var repo = pendingUnusedRepos[ui];
                    var isChecked = selectedUnusedUrls.Contains(repo.Url);
                    catalog.TryGetRepo(repo.Url, out var known);
                    var label = known is not null && !string.IsNullOrEmpty(known.FullName)
                        ? known.FullName
                        : RepoUrlHelper.GetDisplayLabel(repo.Url);
                    if (UiWidgets.DrawCheckbox($"{label}##UnusedChk_{ui}_{repo.Url}", ref isChecked))
                    {
                        if (isChecked) selectedUnusedUrls.Add(repo.Url);
                        else selectedUnusedUrls.Remove(repo.Url);
                        confirmRemoveUnused = false;
                    }
                }
            }
        }

        ImGui.Dummy(new Vector2(0f, 12f * scale));
        var selCount = selectedUnusedUrls.Count;
        if (UiWidgets.DrawPrimaryButton($"Disable Selected ({selCount})##DoDisableUnused", scale, disabled: selCount == 0 || bridge.IsBusy))
        {
            var urls = selectedUnusedUrls.ToList();
            pendingUnusedRepos.Clear();
            selectedUnusedUrls.Clear();
            confirmRemoveUnused = false;
            ImGui.CloseCurrentPopup();
            _ = Task.Run(() => bridge.DisableMultipleReposAsync(urls));
        }

        ImGui.SameLine(0f, 8f * scale);
        if (confirmRemoveUnused)
        {
            if (UiWidgets.DrawDangerButton($"Confirm Remove ({selCount})##ConfirmRemoveUnused", scale, disabled: selCount == 0 || bridge.IsBusy))
            {
                var urls = selectedUnusedUrls.ToList();
                pendingUnusedRepos.Clear();
                selectedUnusedUrls.Clear();
                confirmRemoveUnused = false;
                ImGui.CloseCurrentPopup();
                _ = Task.Run(() => bridge.RemoveMultipleReposAsync(urls));
            }
        }
        else
        {
            if (UiWidgets.DrawSecondaryButton(
                    $"Remove Selected ({selCount})...##AskRemoveUnused",
                    scale,
                    disabled: selCount == 0 || bridge.IsBusy,
                    textColor: Theme.Danger,
                    tooltip: "Permanently remove the selected URLs from Dalamud (click again to confirm)"))
            {
                confirmRemoveUnused = true;
            }
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Cancel##CancelUnused", scale))
        {
            pendingUnusedRepos.Clear();
            selectedUnusedUrls.Clear();
            confirmRemoveUnused = false;
            ImGui.CloseCurrentPopup();
        }
    }

    private bool TrySubmitAddRepo()
    {
        var trimmed = addUrlInput.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            addUrlError = "Enter a repository JSON URL first.";
            return false;
        }

        if (!RepoUrlHelper.IsValidHttpUrl(trimmed))
        {
            addUrlError = "URL must start with http:// or https://.";
            return false;
        }

        addUrlError = string.Empty;
        addUrlInput = string.Empty;
        if (filter is RepoFilter.Disabled or RepoFilter.Issues or RepoFilter.InUse)
        {
            filter = RepoFilter.All;
        }

        selectedRepoUrl = trimmed;
        pendingSelectRepoNormUrl = RepoUrlHelper.NormalizeForCompare(trimmed);
        scrollToSelected = true;
        _ = Task.Run(() => bridge.AddRepoAsync(trimmed, enabled: true));
        return true;
    }

    private void DrawRemoveRepoModal(float scale)
    {
        if (openRemoveRepoModal)
        {
            openRemoveRepoModal = false;
            ImGui.OpenPopup("Remove Repository##ConfirmRemoveRepoModal");
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(440f * scale, 0f), ImGuiCond.Appearing);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(18f * scale, 16f * scale));
        using var popup = ImRaii.PopupModal("Remove Repository##ConfirmRemoveRepoModal", ref open, ImGuiWindowFlags.AlwaysAutoResize);
        if (!open)
        {
            pendingRemoveRepo = null;
        }

        if (!popup || pendingRemoveRepo is null)
        {
            return;
        }

        var snap = pendingRemoveRepo;
        catalog.TryGetRepo(snap.Url, out var known);
        var label = known is not null && !string.IsNullOrEmpty(known.FullName)
            ? known.FullName
            : RepoUrlHelper.GetDisplayLabel(snap.Url);

        ImGui.TextWrapped($"Remove \"{label}\" from your Dalamud custom repository list?");
        ImGui.Dummy(new Vector2(0f, 4f * scale));
        ImGui.TextColored(Theme.TextMuted, snap.Url);

        if (snap.InstalledPluginCount > 0)
        {
            ImGui.Dummy(new Vector2(0f, 8f * scale));
            ImGui.TextColored(
                Theme.Warning,
                $"Warning: {snap.InstalledPluginCount} installed plugin(s) came from this repository and won't receive updates until it is re-added.");
        }

        ImGui.Dummy(new Vector2(0f, 12f * scale));
        if (UiWidgets.DrawDangerButton("Remove##DoRemoveRepo", scale))
        {
            var targetUrl = snap.Url;
            pendingRemoveRepo = null;
            ImGui.CloseCurrentPopup();
            _ = Task.Run(() => bridge.RemoveRepoAsync(targetUrl));
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Cancel##CancelRemoveRepo", scale))
        {
            pendingRemoveRepo = null;
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawRemoveBrokenModal(float scale)
    {
        if (openRemoveBrokenModal)
        {
            openRemoveBrokenModal = false;
            ImGui.OpenPopup("Remove Broken Repositories##ConfirmRemoveBrokenModal");
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(500f * scale, 0f), ImGuiCond.Appearing);
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(18f * scale, 16f * scale));
        using var popup = ImRaii.PopupModal("Remove Broken Repositories##ConfirmRemoveBrokenModal", ref open, ImGuiWindowFlags.AlwaysAutoResize);
        if (!open)
        {
            pendingRemoveBroken = null;
        }

        if (!popup || pendingRemoveBroken is null || pendingRemoveBroken.Count == 0)
        {
            return;
        }

        var totalInstalled = pendingRemoveBroken.Sum(r => r.InstalledPluginCount);
        ImGui.TextWrapped($"Remove {pendingRemoveBroken.Count} broken repositor{(pendingRemoveBroken.Count == 1 ? "y" : "ies")} that failed health check?");

        if (totalInstalled > 0)
        {
            ImGui.Dummy(new Vector2(0f, 6f * scale));
            ImGui.TextColored(
                Theme.Warning,
                $"Warning: {totalInstalled} installed plugin(s) reference one or more of these repositories.");
        }

        ImGui.Dummy(new Vector2(0f, 8f * scale));
        using (var listChild = ImRaii.Child("##BrokenRepoPreview", new Vector2(464f * scale, MathF.Min(170f * scale, (pendingRemoveBroken.Count * 24f + 16f) * scale)), true))
        {
            if (listChild)
            {
                foreach (var repo in pendingRemoveBroken)
                {
                    healthChecker.TryGetResult(repo.Url, out var health);
                    var reason = health?.Summary ?? "Error";
                    UiWidgets.DrawStatusDot($"{RepoUrlHelper.GetDisplayLabel(repo.Url)} ({reason})", Theme.Danger, scale, Theme.TextSecondary);
                }
            }
        }

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        if (UiWidgets.DrawDangerButton($"Remove All ({pendingRemoveBroken.Count})##DoRemoveBroken", scale))
        {
            var urls = pendingRemoveBroken.Select(r => r.Url).ToList();
            pendingRemoveBroken = null;
            ImGui.CloseCurrentPopup();
            _ = Task.Run(() => bridge.RemoveMultipleReposAsync(urls));
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Cancel##CancelRemoveBroken", scale))
        {
            pendingRemoveBroken = null;
            ImGui.CloseCurrentPopup();
        }
    }
}
