using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using DalamudRepoBrowser.Config;
using DalamudRepoBrowser.Models;
using DalamudRepoBrowser.Services;

namespace DalamudRepoBrowser.UI;

/// <summary>
/// Shared UI primitives for the Master-Detail workspace.
/// All text renders at native crisp rasterized font sizes (no blurry font scaling).
/// </summary>
internal static partial class UiWidgets
{
    public const string AetherfeedUrl = "https://aetherfeed.github.io/";
    public const string GitHubRepoUrl = "https://github.com/BeSlightly/DalamudRepoBrowser";

    public static bool RootWindowFocused { get; set; }
    public static Vector2 MainWindowMin { get; set; }
    public static Vector2 MainWindowMax { get; set; }

    public const string AiDisclaimerText =
        "The AI tag on plugins is a best-effort estimate based on public repository info, not a guarantee. " +
        "Some AI-assisted plugins won't be tagged and some tagged ones may be false positives. " +
        "Always check a plugin's source or README before installing.";

    public const string SafetyDisclaimerText =
        "Third-party repositories are automatically collected and not vetted. They may contain bugs or unsafe code. " +
        "Do not ask for help with third-party plugins in the official XIVLauncher Discord.";

    public const string AiDevelopmentDisclosureText =
        "As of DalamudRepoBrowser 4, AI tools were used to assist with development of this plugin (including UI design, refactoring, and code generation).";

    private static readonly Dictionary<string, string> LanguageDisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English",
        ["zh"] = "Chinese",
        ["ja"] = "Japanese",
        ["ko"] = "Korean",
        ["de"] = "German",
        ["fr"] = "French",
        ["ru"] = "Russian",
        ["es"] = "Spanish",
        ["pt"] = "Portuguese",
        ["th"] = "Thai",
        ["tr"] = "Turkish",
        ["vi"] = "Vietnamese",
    };

    private static readonly (Vector4 Bg, Vector4 Fg)[] MonogramPalette =
    [
        (new(0.24f, 0.44f, 0.72f, 0.24f), new(0.62f, 0.78f, 0.98f, 1.0f)),
        (new(0.22f, 0.56f, 0.44f, 0.24f), new(0.56f, 0.88f, 0.74f, 1.0f)),
        (new(0.48f, 0.34f, 0.72f, 0.24f), new(0.80f, 0.70f, 0.98f, 1.0f)),
        (new(0.68f, 0.46f, 0.22f, 0.24f), new(0.96f, 0.78f, 0.52f, 1.0f)),
        (new(0.20f, 0.52f, 0.58f, 0.24f), new(0.56f, 0.86f, 0.90f, 1.0f)),
        (new(0.64f, 0.30f, 0.42f, 0.24f), new(0.95f, 0.64f, 0.74f, 1.0f)),
    ];

    private static readonly Dictionary<(string Text, int WidthBucket), string> EllipsisCache = new();
    private static readonly string[] GenericRepoPrefixes = ["dalamud", "ffxiv", "xiv", "plugin", "repo", "my"];

    private static ISharedImmediateTexture? punishLogoTexture;
    private static string lastCopiedBarUrl = string.Empty;
    private static DateTime lastCopiedBarAt = DateTime.MinValue;

    public static void InitializeAssets(ISharedImmediateTexture? punishLogo)
    {
        punishLogoTexture = punishLogo;
    }

    /// <summary>
    /// Draws a refined uppercase section header with an optional case-preserved suffix and a trailing hairline divider
    /// constrained to <paramref name="maxWidth"/>.
    /// </summary>
    public static void DrawSectionHeader(string title, float scale, float maxWidth = 0f, string? suffix = null)
    {
        var upper = title.ToUpperInvariant();
        var pos = ImGui.GetCursorScreenPos();
        var availW = maxWidth > 0f ? maxWidth : ImGui.GetContentRegionAvail().X;
        var textSize = ImGui.CalcTextSize(upper);
        var drawList = ImGui.GetWindowDrawList();

        ImGui.TextColored(Theme.TextMuted, upper);

        var labelEndX = pos.X + textSize.X;
        if (!string.IsNullOrEmpty(suffix))
        {
            var gap = 5f * scale;
            var maxSuffixW = MathF.Max(40f * scale, availW - textSize.X - gap - (16f * scale));
            var suffixW = MathF.Min(ImGui.CalcTextSize(suffix).X, maxSuffixW);
            DrawTextEllipsis(drawList, new Vector2(labelEndX + gap, pos.Y), maxSuffixW, Theme.Col32(Theme.TextSecondary), suffix);
            labelEndX += gap + suffixW;
        }

        var lineStartX = labelEndX + (10f * scale);
        var lineEndX = pos.X + availW;
        if (lineEndX > lineStartX + (12f * scale))
        {
            var lineY = pos.Y + (textSize.Y * 0.5f);
            drawList.AddLine(new Vector2(lineStartX, lineY), new Vector2(lineEndX, lineY), Theme.Col32(Theme.Divider));
        }

        ImGui.Dummy(new Vector2(0f, 5f * scale));
    }

    /// <summary>
    /// Draws a crisp 1px vertical splitter with a 6px draggable hit target between Master and Detail panes.
    /// Double-click resets to <paramref name="defaultWidth"/>.
    /// </summary>
    public static void DrawVerticalSplitter(
        string id,
        ref float listPaneWidthUnscaled,
        float defaultWidth,
        float minWidthUnscaled,
        float maxWidthUnscaled,
        float scale,
        Action onSave)
    {
        var hitW = 6f * scale;
        var pos = ImGui.GetCursorScreenPos();
        var height = ImGui.GetContentRegionAvail().Y;

        ImGui.InvisibleButton(id, new Vector2(hitW, MathF.Max(1f, height)));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        if (hovered || active)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        }

        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            listPaneWidthUnscaled = defaultWidth;
            onSave();
        }
        else if (active)
        {
            var delta = ImGui.GetIO().MouseDelta.X / MathF.Max(0.5f, scale);
            listPaneWidthUnscaled = Math.Clamp(listPaneWidthUnscaled + delta, minWidthUnscaled, maxWidthUnscaled);
        }

        if (ImGui.IsItemDeactivated())
        {
            onSave();
        }

        var lineX = MathF.Round(pos.X + (hitW * 0.5f));
        var col = active
            ? Theme.Accent
            : (hovered ? new Vector4(Theme.Accent.X, Theme.Accent.Y, Theme.Accent.Z, 0.55f) : Theme.Divider);
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(lineX, pos.Y),
            new Vector2(lineX, pos.Y + height),
            Theme.Col32(col),
            active || hovered ? 2f : 1f);
    }

    public static void DrawMetaRow(string label, string value, float labelWidth, Vector4? valueColor = null)
    {
        ImGui.TextColored(Theme.TextMuted, label);
        ImGui.SameLine(labelWidth);
        using (ImRaii.TextWrapPos(0f))
        {
            ImGui.TextColored(valueColor ?? Theme.TextPrimary, value);
        }
    }

    /// <summary>
    /// Draws a single-line truncated metadata row that copies its value to clipboard on click.
    /// </summary>
    public static void DrawCopyableMetaRow(string label, string value, float labelWidth, float scale, string copyLabel, Vector4? valueColor = null)
    {
        ImGui.TextColored(Theme.TextMuted, label);
        ImGui.SameLine(labelWidth);

        var start = ImGui.GetCursorScreenPos();
        var availW = MathF.Max(80f * scale, ImGui.GetContentRegionAvail().X);
        var rowH = ImGui.GetTextLineHeight();
        var iconW = 16f * scale;
        var textMaxW = MathF.Max(40f * scale, availW - iconW - (6f * scale));

        ImGui.InvisibleButton($"##CopyMeta_{label}_{value.GetHashCode()}", new Vector2(availW, rowH + (2f * scale)));
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();

        var drawList = ImGui.GetWindowDrawList();
        var fg = hovered ? Theme.Accent : (valueColor ?? Theme.TextSecondary);
        DrawTextEllipsis(drawList, start, textMaxW, Theme.Col32(fg), value);

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconStr = FontAwesomeIcon.Copy.ToIconString();
            var isz = ImGui.CalcTextSize(iconStr);
            drawList.AddText(
                new Vector2(start.X + availW - isz.X, start.Y + ((rowH - isz.Y) * 0.5f)),
                Theme.Col32(hovered ? Theme.Accent : Theme.TextMuted),
                iconStr);
        }

        if (hovered)
        {
            ImGui.SetTooltip($"Click to copy {copyLabel}\n{value}");
        }

        if (clicked)
        {
            CopyToClipboard(value, copyLabel);
        }
    }

    public static void DrawEmptyInspector(FontAwesomeIcon icon, string heading, string subtitle, float scale)
    {
        var avail = ImGui.GetContentRegionAvail();
        var centerY = MathF.Max(40f * scale, avail.Y * 0.38f);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + centerY);

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconStr = icon.ToIconString();
            var iw = ImGui.CalcTextSize(iconStr).X;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail.X - iw) * 0.5f));
            ImGui.TextColored(Theme.TextMuted, iconStr);
        }

        ImGui.Dummy(new Vector2(0f, 6f * scale));
        var hw = ImGui.CalcTextSize(heading).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail.X - hw) * 0.5f));
        ImGui.TextColored(Theme.TextSecondary, heading);

        var sw = ImGui.CalcTextSize(subtitle).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (avail.X - sw) * 0.5f));
        ImGui.TextColored(Theme.TextMuted, subtitle);
    }

    /// <summary>
    /// Handles Up/Down arrow navigation for a master list when this child window has focus.
    /// Returns the newly selected index or -1 if unchanged.
    /// </summary>
    public static int HandleListArrowNavigation(int currentIndex, int count)
    {
        if (count <= 0 || !ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows))
        {
            return -1;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.DownArrow) && currentIndex + 1 < count)
        {
            return currentIndex + 1;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.UpArrow) && currentIndex > 0)
        {
            return currentIndex - 1;
        }

        return -1;
    }

    /// <summary>
    /// Helper for wrapping detail action buttons cleanly onto a second line instead of clipping past the right edge.
    /// </summary>
    public struct FlowRow
    {
        private readonly float startX;
        private readonly float maxX;
        private readonly float gapX;
        private readonly float gapY;
        private float cursorX;
        private bool hasItem;

        public FlowRow(float scale, float gapXUnscaled = 8f, float gapYUnscaled = 6f)
        {
            startX = ImGui.GetCursorPosX();
            maxX = startX + ImGui.GetContentRegionAvail().X;
            gapX = gapXUnscaled * scale;
            gapY = gapYUnscaled * scale;
            cursorX = startX;
            hasItem = false;
        }

        public void Place(float itemWidth)
        {
            if (!hasItem)
            {
                hasItem = true;
                cursorX = startX + itemWidth;
                return;
            }

            if (cursorX + gapX + itemWidth <= maxX + 1f)
            {
                ImGui.SameLine(0f, gapX);
                cursorX += gapX + itemWidth;
            }
            else
            {
                ImGui.Dummy(new Vector2(0f, MathF.Max(0f, gapY - ImGui.GetStyle().ItemSpacing.Y)));
                cursorX = startX + itemWidth;
            }
        }
    }

    private sealed class CompositeDisposable(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            first.Dispose();
            second.Dispose();
        }
    }
}
