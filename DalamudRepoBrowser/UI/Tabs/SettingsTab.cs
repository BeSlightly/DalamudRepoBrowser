using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using DalamudRepoBrowser.Config;
using DalamudRepoBrowser.Services;

namespace DalamudRepoBrowser.UI.Tabs;

/// <summary>
/// Clean, aligned settings view with full-width header bar, 2-column aligned controls,
/// high-contrast checkboxes, and bounded card section dividers.
/// </summary>
internal sealed class SettingsTab
{
    private readonly Configuration config;
    private readonly CatalogService catalog;
    private readonly DalamudBridge bridge;
    private readonly PluginIconCache iconCache;
    private readonly IFontHandle headerFont;

    private (Vector2 TopLeft, float Width) sectionState;

    public SettingsTab(
        Configuration config,
        CatalogService catalog,
        DalamudBridge bridge,
        PluginIconCache iconCache,
        IFontHandle headerFont)
    {
        this.config = config;
        this.catalog = catalog;
        this.bridge = bridge;
        this.iconCache = iconCache;
        this.headerFont = headerFont;
    }

    public void Draw(int currentApiLevel)
    {
        var scale = ImGuiHelpers.GlobalScale;

        // Unified top header bar matching all other views
        using (ImRaii.PushColor(ImGuiCol.ChildBg, Theme.FeedBg))
        using (ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(20f * scale, 10f * scale)))
        using (var topBar = ImRaii.Child("##SettingsHeaderBar", new Vector2(-1f, 48f * scale), false, ImGuiWindowFlags.AlwaysUseWindowPadding | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (topBar)
            {
                var pos = ImGui.GetWindowPos();
                var sz = ImGui.GetWindowSize();
                ImGui.GetWindowDrawList().AddLine(
                    new Vector2(pos.X, pos.Y + sz.Y - 1f),
                    new Vector2(pos.X + sz.X, pos.Y + sz.Y - 1f),
                    Theme.Col32(Theme.Divider));

                var textY = MathF.Max(0f, ((48f * scale) - ImGui.GetTextLineHeight()) * 0.5f);
                ImGui.SetCursorPosY(textY);
                ImGui.TextColored(Theme.TextPrimary, "Settings");
            }
        }

        using var pad = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(20f * scale, 18f * scale));
        using var child = ImRaii.Child("##SettingsScroll", Vector2.Zero, false, ImGuiWindowFlags.AlwaysUseWindowPadding);
        if (!child)
        {
            return;
        }

        var maxWidth = MathF.Min(ImGui.GetContentRegionAvail().X, 920f * scale);

        DrawCatalogSection(maxWidth, scale, currentApiLevel);
        ImGui.Dummy(new Vector2(0f, 14f * scale));
        DrawAppearanceSection(maxWidth, scale);
        ImGui.Dummy(new Vector2(0f, 14f * scale));
        DrawFiltersSection(maxWidth, scale);
        ImGui.Dummy(new Vector2(0f, 14f * scale));
        DrawNoticesSection(maxWidth, scale);
        ImGui.Dummy(new Vector2(0f, 14f * scale));
    }

    private void DrawCatalogSection(float width, float scale, int currentApiLevel)
    {
        BeginSection("Aetherfeed Catalog & Sync", width, scale);

        var installedCustom = bridge.InstalledPlugins.Count(p => p.IsThirdParty || p.IsDev);
        var enabledRepos = bridge.ConfiguredRepos.Count(r => r.IsEnabled);

        var tableWidth = MathF.Max(240f * scale, width - (32f * scale));
        if (ImGui.BeginTable("##StatsGrid", 5, ImGuiTableFlags.SizingStretchSame, new Vector2(tableWidth, 0f)))
        {
            ImGui.TableNextRow();
            DrawStatCell("Catalog Repos", catalog.Repos.Count.ToString("N0"), Theme.TextPrimary);
            DrawStatCell("Catalog Plugins", catalog.AllPlugins.Count.ToString("N0"), Theme.TextPrimary);
            DrawStatCell("Dalamud API", currentApiLevel > 0 ? $"API {currentApiLevel}" : "Unknown", Theme.Accent);
            DrawStatCell("Enabled Repos", enabledRepos.ToString(), Theme.TextPrimary);
            DrawStatCell("Custom Installed", installedCustom.ToString(), Theme.TextPrimary);
            ImGui.EndTable();
        }

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        ImGui.TextColored(
            Theme.TextMuted,
            UiWidgets.FormatNextUpdate(config.LastRemoteRepoListUpdatedUtc, config.NextRemoteRepoListUpdatedUtc));

        if (!string.IsNullOrEmpty(catalog.LastError))
        {
            ImGui.Dummy(new Vector2(0f, 4f * scale));
            ImGui.TextColored(Theme.Danger, catalog.LastError);
        }

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        if (UiWidgets.DrawPrimaryButton(
                catalog.IsLoading ? "Refreshing...##ForceRefresh" : "Refresh Catalog##ForceRefresh",
                scale,
                disabled: catalog.IsLoading))
        {
            catalog.Load(forceRefresh: true);
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Reload Dalamud##SettingsReloadDalamud", scale, disabled: bridge.IsBusy))
        {
            _ = Task.Run(() => bridge.ReloadAllReposAsync());
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("Aetherfeed Website##OpenAetherfeed", scale))
        {
            UiWidgets.OpenUrl(UiWidgets.AetherfeedUrl);
        }

        ImGui.SameLine(0f, 8f * scale);
        if (UiWidgets.DrawSecondaryButton("GitHub##OpenGitHub", scale))
        {
            UiWidgets.OpenUrl(UiWidgets.GitHubRepoUrl);
        }

        EndSection(scale);
    }

    private void DrawAppearanceSection(float width, float scale)
    {
        BeginSection("Display & Icons", width, scale);

        var (usedBytes, fileCount, maxBytes) = iconCache.GetCacheStats();
        var tableW = MathF.Max(200f * scale, width - (32f * scale));

        if (ImGui.BeginTable("##IconCacheTable", 2, ImGuiTableFlags.None, new Vector2(tableW, 0f)))
        {
            ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, 170f * scale);
            ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextSecondary, "Plugin icons");
            ImGui.TableNextColumn();
            var showIcons = config.ShowPluginIcons;
            if (UiWidgets.DrawCheckbox("Show plugin icons##SetShowIcons", ref showIcons))
            {
                config.ShowPluginIcons = showIcons;
                config.Save();
            }

            UiWidgets.DrawHelpMarker("Icons load on demand as you browse and are stored as compact 48x48 thumbnails (up to 16 MB).");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextSecondary, "Icon cache");
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextMuted, $"{fileCount} cached ({UiWidgets.FormatBytes(usedBytes)})");
            ImGui.SameLine(0f, 12f * scale);
            if (UiWidgets.DrawSecondaryButton("Clear Cache##ClearIconCache", scale, disabled: fileCount == 0 && usedBytes == 0))
            {
                iconCache.ClearCache();
            }

            ImGui.EndTable();
        }

        EndSection(scale);
    }

    private void DrawFiltersSection(float width, float scale)
    {
        BeginSection("Catalog Filters", width, scale);

        var tableW = MathF.Max(200f * scale, width - (32f * scale));
        using (ImRaii.PushStyle(ImGuiStyleVar.CellPadding, new Vector2(4f * scale, 6f * scale)))
        if (ImGui.BeginTable("##FilterFormTable", 2, ImGuiTableFlags.None, new Vector2(tableW, 0f)))
        {
            ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, 170f * scale);
            ImGui.TableSetupColumn("Control", ImGuiTableColumnFlags.WidthStretch);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextSecondary, "Languages");
            ImGui.TableNextColumn();
            UiWidgets.DrawLanguageFilterCombo("##SettingsLanguageCombo", config, catalog.AvailableLanguages, 236f * scale);

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextSecondary, "Mega-repo limit");
            ImGui.TableNextColumn();
            var limitRepos = config.LimitPluginsPerRepo;
            if (UiWidgets.DrawCheckbox("Hide repos exceeding##LimitRepoChk", ref limitRepos))
            {
                config.LimitPluginsPerRepo = limitRepos;
                config.Save();
            }

            ImGui.SameLine(0f, 8f * scale);
            using (ImRaii.Disabled(!config.LimitPluginsPerRepo))
            {
                var maxPlugins = Math.Clamp(config.MaxPlugins, 5, 200);
                ImGui.SetNextItemWidth(54f * scale);
                using (ImRaii.PushColor(ImGuiCol.Border, Theme.BorderStrong))
                using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 1f)
                           .Push(ImGuiStyleVar.FrameRounding, 5f * scale)
                           .Push(ImGuiStyleVar.FramePadding, new Vector2(8f * scale, 4f * scale)))
                {
                    if (ImGui.InputInt("##MaxPluginsInput", ref maxPlugins, 0, 0))
                    {
                        config.MaxPlugins = Math.Clamp(maxPlugins, 5, 200);
                        config.Save();
                    }
                }

                ImGui.SameLine(0f, 6f * scale);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Theme.TextMuted, "plugins");
            }

            UiWidgets.DrawHelpMarker("Hides repositories with more than this many plugins from the Repositories tab. Curated priority repositories are exempt.");

            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.TextSecondary, "Visibility");
            ImGui.TableNextColumn();

            using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(8f * scale, 6f * scale)))
            {
                var showOutdated = config.ShowOutdatedPlugins;
                if (UiWidgets.DrawCheckbox("Include outdated API plugins##SetOutdated", ref showOutdated))
                {
                    config.ShowOutdatedPlugins = showOutdated;
                    config.Save();
                }

                var hideClosed = config.HideClosedSourcePlugins;
                if (UiWidgets.DrawCheckbox("Hide closed-source plugins##SetClosed", ref hideClosed))
                {
                    config.HideClosedSourcePlugins = hideClosed;
                    config.Save();
                }

                var hideAi = config.HideAiPlugins;
                if (UiWidgets.DrawCheckbox("Hide AI-attributed plugins##SetAi", ref hideAi))
                {
                    config.HideAiPlugins = hideAi;
                    config.Save();
                }

                var hideEnabled = config.HideEnabledRepos;
                if (UiWidgets.DrawCheckbox("Hide already-enabled repos##SetHideEnabled", ref hideEnabled))
                {
                    config.HideEnabledRepos = hideEnabled;
                    config.Save();
                }
            }

            ImGui.EndTable();
        }

        EndSection(scale);
    }

    private void DrawNoticesSection(float width, float scale)
    {
        BeginSection("Notes", width, scale);

        ImGui.TextColored(Theme.TextPrimary, "AI Development Disclosure");
        ImGui.TextColored(Theme.TextSecondary, UiWidgets.AiDevelopmentDisclosureText);

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        ImGui.TextColored(Theme.TextPrimary, "AI Attribution Labels");
        ImGui.TextColored(Theme.TextSecondary, UiWidgets.AiDisclaimerText);

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        ImGui.TextColored(Theme.TextPrimary, "Third-Party Repositories");
        ImGui.TextColored(Theme.TextSecondary, UiWidgets.SafetyDisclaimerText);

        ImGui.Dummy(new Vector2(0f, 10f * scale));
        if (UiWidgets.DrawSecondaryButton("Reset Dismissed Safety Banner##ResetBanners", scale, disabled: !config.DismissedModernWarning))
        {
            config.DismissedModernWarning = false;
            config.Save();
        }

        EndSection(scale);
    }

    private static void DrawStatCell(string label, string value, Vector4 valueColor)
    {
        ImGui.TableNextColumn();
        ImGui.TextColored(Theme.TextMuted, label);
        ImGui.TextColored(valueColor, value);
    }

    private void BeginSection(string title, float width, float scale)
    {
        var pad = 16f * scale;
        var topLeft = ImGui.GetCursorScreenPos();
        sectionState = (topLeft, width);

        var drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        ImGui.SetCursorScreenPos(new Vector2(topLeft.X + pad, topLeft.Y + (14f * scale)));
        ImGui.BeginGroup();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - (pad * 2f));

        // Explicitly bound section header hairline strictly inside the card width!
        UiWidgets.DrawSectionHeader(title, scale, maxWidth: width - (pad * 2f));
    }

    private void EndSection(float scale)
    {
        var pad = 16f * scale;
        ImGui.PopTextWrapPos();
        ImGui.EndGroup();

        var (topLeft, width) = sectionState;
        var bottomY = ImGui.GetItemRectMax().Y + pad;
        var bottomRight = new Vector2(topLeft.X + width, bottomY);

        var drawList = ImGui.GetWindowDrawList();
        drawList.ChannelsSetCurrent(0);
        drawList.AddRectFilled(topLeft, bottomRight, Theme.Col32(Theme.SurfaceBg), 7f * scale);
        drawList.AddRect(topLeft, bottomRight, Theme.Col32(Theme.Border), 7f * scale);
        drawList.ChannelsMerge();

        ImGui.SetCursorScreenPos(new Vector2(topLeft.X, bottomY));
        ImGui.Dummy(Vector2.Zero);
    }
}
