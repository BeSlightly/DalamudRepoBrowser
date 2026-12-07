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

internal static partial class UiWidgets
{
    /// <summary>
    /// Draws a unified full-width clickable URL bar with ellipsis truncation and 2-second green checkmark copy feedback.
    /// </summary>
    public static void DrawCopyableUrlBar(string id, string url, float scale, string copyLabel = "repository URL")
    {
        var availW = ImGui.GetContentRegionAvail().X;
        var barH = ImGui.GetTextLineHeight() + (10f * scale);
        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + availW, start.Y + barH);
        var drawList = ImGui.GetWindowDrawList();

        ImGui.InvisibleButton(id, new Vector2(availW, barH));
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();

        drawList.AddRectFilled(start, end, Theme.Col32(hovered ? Theme.SurfaceElevated : Theme.InputBg), 5f * scale);
        drawList.AddRect(start, end, Theme.Col32(hovered ? Theme.BorderStrong : Theme.Border), 5f * scale);

        var padX = 9f * scale;
        var textMaxW = MathF.Max(60f * scale, availW - (padX * 2f) - (18f * scale));
        DrawTextEllipsis(
            drawList,
            new Vector2(start.X + padX, start.Y + ((barH - ImGui.GetTextLineHeight()) * 0.5f)),
            textMaxW,
            Theme.Col32(hovered ? Theme.TextPrimary : Theme.TextMuted),
            url);

        var copied = string.Equals(lastCopiedBarUrl, url, StringComparison.OrdinalIgnoreCase)
                     && (DateTime.UtcNow - lastCopiedBarAt).TotalSeconds < 2.0;
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var icon = (copied ? FontAwesomeIcon.Check : FontAwesomeIcon.Copy).ToIconString();
            var isz = ImGui.CalcTextSize(icon);
            drawList.AddText(
                new Vector2(end.X - padX - isz.X, start.Y + ((barH - isz.Y) * 0.5f)),
                Theme.Col32(copied ? Theme.Success : (hovered ? Theme.Accent : Theme.TextMuted)),
                icon);
        }

        if (hovered)
        {
            using var tt = ImRaii.Tooltip();
            using (ImRaii.TextWrapPos(420f * scale))
            {
                ImGui.TextUnformatted(copied ? "Copied!" : $"Click to copy {copyLabel}\n{url}");
            }
        }

        if (clicked)
        {
            CopyToClipboard(url, copyLabel);
            lastCopiedBarUrl = url;
            lastCopiedBarAt = DateTime.UtcNow;
        }
    }

    public static bool DrawLanguageFilterCombo(
        string id,
        Configuration config,
        IReadOnlyList<string> availableLanguages,
        float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var changed = false;
        var preview = GetLanguagePreview(config.SelectedLanguages, availableLanguages);

        var parentDrawList = ImGui.GetWindowDrawList();
        var comboMin = ImGui.GetCursorScreenPos();

        ImGui.SetNextItemWidth(width);
        using var styles = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 5f * scale)
            .Push(ImGuiStyleVar.FrameBorderSize, 1f)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(9f * scale, 5.5f * scale))
            .Push(ImGuiStyleVar.WindowPadding, new Vector2(8f * scale, 8f * scale))
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(8f * scale, 5f * scale))
            .Push(ImGuiStyleVar.PopupBorderSize, 1f);
        using var colors = ImRaii.PushColor(ImGuiCol.Border, Theme.BorderStrong);
        var comboMax = new Vector2(comboMin.X + width, comboMin.Y + ImGui.GetFrameHeight());
        using var combo = ImRaii.Combo(id, preview, ImGuiComboFlags.NoArrowButton);
        DrawComboChevron(parentDrawList, comboMin, comboMax, scale, combo.Success);

        if (combo)
        {
            var allSelected = config.SelectedLanguages.Count == 0;
            if (ImGui.Selectable("All Languages", allSelected) && !allSelected)
            {
                config.SelectedLanguages.Clear();
                changed = true;
            }

            ImGui.Separator();

            foreach (var code in availableLanguages)
            {
                var isSelected = config.SelectedLanguages.Contains(code);
                var label = $"{GetLanguageLabel(code)} ({code.ToUpperInvariant()})##Lang_{code}";
                if (DrawCheckbox(label, ref isSelected))
                {
                    if (isSelected) config.SelectedLanguages.Add(code);
                    else config.SelectedLanguages.Remove(code);
                    changed = true;
                }
            }
        }

        if (changed)
        {
            config.HideNonEnglishPlugins = config.SelectedLanguages.Count == 1
                                           && config.SelectedLanguages.Contains("en");
            config.Save();
        }

        return changed;
    }

    /// <summary>
    /// Draws a themed sort combo with a custom crisp chevron instead of ImGui's unstyled arrow button.
    /// </summary>
    public static bool DrawSortCombo(string id, ref int selectedIndex, string[] labels, float width, float scale)
    {
        selectedIndex = Math.Clamp(selectedIndex, 0, labels.Length - 1);
        var preview = labels[selectedIndex];
        var changed = false;

        var parentDrawList = ImGui.GetWindowDrawList();
        var comboMin = ImGui.GetCursorScreenPos();

        ImGui.SetNextItemWidth(width);
        using var styles = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 5f * scale)
            .Push(ImGuiStyleVar.FrameBorderSize, 1f)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(9f * scale, 5.5f * scale))
            .Push(ImGuiStyleVar.WindowPadding, new Vector2(6f * scale, 6f * scale))
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 4f * scale))
            .Push(ImGuiStyleVar.PopupBorderSize, 1f);
        using var colors = ImRaii.PushColor(ImGuiCol.Border, Theme.BorderStrong);
        var comboMax = new Vector2(comboMin.X + width, comboMin.Y + ImGui.GetFrameHeight());
        using var combo = ImRaii.Combo(id, preview, ImGuiComboFlags.NoArrowButton);
        DrawComboChevron(parentDrawList, comboMin, comboMax, scale, combo.Success);

        if (combo)
        {
            for (var i = 0; i < labels.Length; i++)
            {
                var isSelected = i == selectedIndex;
                if (ImGui.Selectable(labels[i], isSelected))
                {
                    selectedIndex = i;
                    changed = true;
                }

                if (isSelected)
                {
                    ImGui.SetItemDefaultFocus();
                }
            }
        }

        return changed;
    }

    private static void DrawComboChevron(ImDrawListPtr drawList, Vector2 min, Vector2 max, float scale, bool isOpen)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var chevron = (isOpen ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.ChevronDown).ToIconString();
            var sz = ImGui.CalcTextSize(chevron);
            drawList.AddText(
                new Vector2(max.X - sz.X - (9f * scale), min.Y + ((max.Y - min.Y - sz.Y) * 0.5f)),
                Theme.Col32(isOpen ? Theme.TextSecondary : Theme.TextMuted),
                chevron);
        }
    }

    /// <summary>
    /// Draws a clean search input inside a unified constant-width visual frame with a magnifying glass icon
    /// and a non-overlapping, reliably clickable right-edge clear (×) button (zero layout shift).
    /// </summary>
    public static void DrawSearchInput(string id, string hint, ref string value, float width, float scale, bool allowCtrlF = true)
    {
        if (allowCtrlF && (RootWindowFocused || ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            && ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.F))
        {
            ImGui.SetKeyboardFocusHere();
        }

        var iconLeftPad = 30f * scale;
        var hasText = !string.IsNullOrEmpty(value);
        var clearBtnDim = 22f * scale;
        var rightReserve = hasText ? clearBtnDim + (6f * scale) : 0f;
        var inputW = MathF.Max(60f * scale, width - rightReserve);

        var frameMin = ImGui.GetCursorScreenPos();
        var padY = 6f * scale;
        var frameH = ImGui.GetTextLineHeight() + (padY * 2f);
        var frameMax = new Vector2(frameMin.X + width, frameMin.Y + frameH);
        var drawList = ImGui.GetWindowDrawList();

        // Draw constant-width outer search box chrome so typing/clearing never shifts layout
        drawList.AddRectFilled(frameMin, frameMax, Theme.Col32(Theme.InputBg), 5f * scale);

        ImGui.BeginGroup();
        ImGui.SetNextItemWidth(inputW);
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f)
                   .Push(ImGuiStyleVar.FrameRounding, 5f * scale)
                   .Push(ImGuiStyleVar.FramePadding, new Vector2(iconLeftPad, padY)))
        using (ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero)
                   .Push(ImGuiCol.FrameBgHovered, Vector4.Zero)
                   .Push(ImGuiCol.FrameBgActive, Vector4.Zero))
        {
            ImGui.InputTextWithHint(id, hint, ref value, 256);
        }

        var inputFocused = ImGui.IsItemFocused();
        var inputHovered = ImGui.IsItemHovered();
        if (inputFocused && hasText && ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            value = string.Empty;
            hasText = false;
        }

        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            var iconStr = FontAwesomeIcon.Search.ToIconString();
            var iconSize = ImGui.CalcTextSize(iconStr);
            drawList.AddText(
                new Vector2(frameMin.X + (10f * scale), frameMin.Y + ((frameH - iconSize.Y) * 0.5f)),
                Theme.Col32(Theme.TextMuted),
                iconStr);
        }

        if (hasText)
        {
            ImGui.SetCursorScreenPos(new Vector2(
                frameMax.X - clearBtnDim - (4f * scale),
                frameMin.Y + ((frameH - clearBtnDim) * 0.5f)));
            if (DrawGhostIconButton(FontAwesomeIcon.Times, $"{id}_Clear", scale, "Clear search (Esc)", Theme.TextMuted, buttonSize: 22f))
            {
                value = string.Empty;
            }
        }
        else
        {
            // Keep group footprint exact width when clear button is hidden
            ImGui.SetCursorScreenPos(new Vector2(frameMax.X, frameMin.Y));
            ImGui.Dummy(new Vector2(0f, frameH));
        }

        ImGui.EndGroup();

        var borderCol = inputFocused ? Theme.Accent : (inputHovered ? Theme.BorderStrong : Theme.Border);
        drawList.AddRect(frameMin, frameMax, Theme.Col32(borderCol), 5f * scale);
    }

    /// <summary>
    /// Draws single-line text truncated cleanly with "..." when wider than <paramref name="maxWidth"/>.
    /// Returns true if the text was truncated.
    /// </summary>
    public static bool DrawTextEllipsis(ImDrawListPtr drawList, Vector2 pos, float maxWidth, uint color, string text)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 4f)
        {
            return false;
        }

        if (ImGui.CalcTextSize(text).X <= maxWidth)
        {
            drawList.AddText(pos, color, text);
            return false;
        }

        var bucket = Math.Max(1, (int)(maxWidth / 4f));
        var key = (text, bucket);
        if (!EllipsisCache.TryGetValue(key, out var truncated))
        {
            if (EllipsisCache.Count > 4096)
            {
                EllipsisCache.Clear();
            }

            const string ellipsis = "...";
            var ellipsisW = ImGui.CalcTextSize(ellipsis).X;
            var targetW = maxWidth - ellipsisW;
            if (targetW <= 0f)
            {
                truncated = ellipsis;
            }
            else
            {
                var lo = 0;
                var hi = text.Length;
                while (lo < hi)
                {
                    var mid = (lo + hi + 1) / 2;
                    if (ImGui.CalcTextSize(text.AsSpan(0, mid)).X <= targetW)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                var cut = lo;
                while (cut > 0 && char.IsWhiteSpace(text[cut - 1]))
                {
                    cut--;
                }

                truncated = cut > 0 ? string.Concat(text.AsSpan(0, cut), ellipsis) : ellipsis;
            }

            EllipsisCache[key] = truncated;
        }

        drawList.AddText(pos, color, truncated);
        return true;
    }

    /// <summary>
    /// Draws a clearly visible themed checkbox (bright border + visible unchecked box fill).
    /// </summary>
    public static bool DrawCheckbox(string label, ref bool value)
    {
        using var col = ImRaii.PushColor(ImGuiCol.FrameBg, Theme.ControlBg)
            .Push(ImGuiCol.FrameBgHovered, Theme.SurfaceHoverBg)
            .Push(ImGuiCol.FrameBgActive, Theme.SelectionBg)
            .Push(ImGuiCol.Border, Theme.BorderStrong);
        using var st = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 1f);
        return ImGui.Checkbox(label, ref value);
    }

    public static int DrawSegmentedControl(
        string id,
        ReadOnlySpan<string> labels,
        int selectedIndex,
        float scale,
        float fullWidth = 0f,
        ReadOnlySpan<string?> tooltips = default)
    {
        var drawList = ImGui.GetWindowDrawList();
        var padX = 10f * scale;
        var padY = 4.5f * scale;
        var innerPad = 3f * scale;
        var itemH = ImGui.GetTextLineHeight() + (padY * 2f);
        var totalH = itemH + (innerPad * 2f);

        Span<float> widths = stackalloc float[labels.Length];
        var totalW = innerPad * 2f;
        if (fullWidth > 0f && labels.Length > 0)
        {
            // Size proportionally to label text so longer labels like "Issues (3)" never get squeezed
            var textSum = 0f;
            for (var i = 0; i < labels.Length; i++)
            {
                widths[i] = ImGui.CalcTextSize(labels[i]).X + (12f * scale);
                textSum += widths[i];
            }

            var usable = MathF.Max(textSum, fullWidth - (innerPad * 2f));
            var extraPerItem = (usable - textSum) / labels.Length;
            for (var i = 0; i < labels.Length; i++)
            {
                widths[i] += extraPerItem;
            }

            totalW = usable + (innerPad * 2f);
        }
        else
        {
            for (var i = 0; i < labels.Length; i++)
            {
                widths[i] = ImGui.CalcTextSize(labels[i]).X + (padX * 2f);
                totalW += widths[i];
            }
        }

        var origin = ImGui.GetCursorScreenPos();
        drawList.AddRectFilled(origin, new Vector2(origin.X + totalW, origin.Y + totalH), Theme.Col32(Theme.InputBg), 6f * scale);
        drawList.AddRect(origin, new Vector2(origin.X + totalW, origin.Y + totalH), Theme.Col32(Theme.Border), 6f * scale);

        var next = selectedIndex;
        var x = origin.X + innerPad;
        var y = origin.Y + innerPad;

        for (var i = 0; i < labels.Length; i++)
        {
            var w = widths[i];
            var min = new Vector2(x, y);
            var max = new Vector2(x + w, y + itemH);
            ImGui.SetCursorScreenPos(min);
            ImGui.InvisibleButton($"##{id}_{i}", new Vector2(w, itemH));
            var hovered = ImGui.IsItemHovered();
            if (ImGui.IsItemClicked())
            {
                next = i;
            }

            if (hovered && i < tooltips.Length && !string.IsNullOrEmpty(tooltips[i]))
            {
                ImGui.SetTooltip(tooltips[i]!);
            }

            var active = i == selectedIndex;
            if (active)
            {
                drawList.AddRectFilled(min, max, Theme.Col32(Theme.SurfaceElevated), 4.5f * scale);
                drawList.AddRect(min, max, Theme.Col32(Theme.BorderStrong), 4.5f * scale);
            }
            else if (hovered)
            {
                drawList.AddRectFilled(min, max, Theme.Col32(Theme.SubtleBg), 4.5f * scale);
            }

            var textSize = ImGui.CalcTextSize(labels[i]);
            drawList.AddText(
                new Vector2(min.X + ((w - textSize.X) * 0.5f), min.Y + ((itemH - textSize.Y) * 0.5f)),
                Theme.Col32(active ? Theme.TextPrimary : (hovered ? Theme.TextPrimary : Theme.TextSecondary)),
                labels[i]);

            x += w;
        }

        ImGui.SetCursorScreenPos(origin);
        ImGui.Dummy(new Vector2(totalW, totalH));
        return next;
    }

    public static bool DrawPrimaryButton(
        string label,
        float scale,
        Vector2 size = default,
        bool disabled = false,
        string? tooltip = null)
    {
        return DrawStyledButton(
            label,
            Theme.AccentSolid,
            Theme.AccentSolidHover,
            Theme.AccentSolidHover,
            Vector4.Zero,
            Theme.TextPrimary,
            scale,
            size,
            disabled,
            tooltip,
            borderSize: 0f);
    }

    public static bool DrawSuccessButton(
        string label,
        float scale,
        Vector2 size = default,
        bool disabled = false,
        string? tooltip = null)
    {
        return DrawStyledButton(
            label,
            Theme.SuccessSolid,
            Theme.SuccessSolidHover,
            Theme.SuccessSolidHover,
            Vector4.Zero,
            Theme.TextPrimary,
            scale,
            size,
            disabled,
            tooltip,
            borderSize: 0f);
    }

    public static bool DrawDangerButton(
        string label,
        float scale,
        Vector2 size = default,
        bool disabled = false,
        string? tooltip = null)
    {
        return DrawStyledButton(
            label,
            Theme.DangerSolid,
            Theme.DangerSolidHover,
            Theme.DangerSolidHover,
            Vector4.Zero,
            Theme.TextPrimary,
            scale,
            size,
            disabled,
            tooltip,
            borderSize: 0f);
    }

    public static bool DrawSecondaryButton(
        string label,
        float scale,
        Vector2 size = default,
        bool active = false,
        bool disabled = false,
        string? tooltip = null,
        Vector4? textColor = null)
    {
        var bg = active ? Theme.AccentBg : Theme.SurfaceElevated;
        var hover = active ? new Vector4(Theme.Accent.X, Theme.Accent.Y, Theme.Accent.Z, 0.24f) : Theme.SurfaceHoverBg;
        var border = active ? new Vector4(Theme.Accent.X, Theme.Accent.Y, Theme.Accent.Z, 0.45f) : Theme.Border;
        var fg = textColor ?? (active ? Theme.Accent : Theme.TextPrimary);

        return DrawStyledButton(label, bg, hover, hover, border, fg, scale, size, disabled, tooltip, borderSize: 1f);
    }

    public static bool DrawGhostIconButton(
        FontAwesomeIcon icon,
        string id,
        float scale,
        string? tooltip = null,
        Vector4? iconColor = null,
        bool disabled = false,
        float buttonSize = 26f)
    {
        var size = new Vector2(buttonSize * scale, buttonSize * scale);
        bool pressed;
        bool hovered;
        using (ImRaii.Disabled(disabled))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 5f * scale)
                   .Push(ImGuiStyleVar.FrameBorderSize, 0f)
                   .Push(ImGuiStyleVar.FramePadding, Vector2.Zero))
        using (ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
                   .Push(ImGuiCol.ButtonHovered, Theme.SubtleHoverBg)
                   .Push(ImGuiCol.ButtonActive, Theme.SurfaceHoverBg)
                   .Push(ImGuiCol.Text, iconColor ?? Theme.TextSecondary))
        using (ImRaii.PushFont(UiBuilder.IconFont))
        {
            pressed = ImGui.Button($"{icon.ToIconString()}##{id}", size);
            hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        }

        if (!string.IsNullOrEmpty(tooltip) && hovered)
        {
            ImGui.SetTooltip(tooltip);
        }

        return pressed && !disabled;
    }

    public static bool DrawTextLink(string label, Vector4 color, string? tooltip = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = ImGui.CalcTextSize(label);
        ImGui.InvisibleButton($"##Link_{label}", size);
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddText(pos, Theme.Col32(hovered ? Theme.TextPrimary : color), label);
        if (hovered)
        {
            drawList.AddLine(new Vector2(pos.X, pos.Y + size.Y), new Vector2(pos.X + size.X, pos.Y + size.Y), Theme.Col32(color));
            if (!string.IsNullOrEmpty(tooltip))
            {
                ImGui.SetTooltip(tooltip);
            }
        }

        return clicked;
    }

    /// <summary>
    /// Draws a clickable single-line link that truncates cleanly with "..." when exceeding <paramref name="maxWidth"/>
    /// instead of hard-clipping adjacent pills or badges.
    /// </summary>
    public static bool DrawTextLinkEllipsis(string label, float maxWidth, Vector4 color, string? tooltip = null)
    {
        var pos = ImGui.GetCursorScreenPos();
        var fullSize = ImGui.CalcTextSize(label);
        var drawW = MathF.Min(fullSize.X, MathF.Max(20f, maxWidth));
        ImGui.InvisibleButton($"##LinkEl_{label}", new Vector2(drawW, fullSize.Y));
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked();
        var drawList = ImGui.GetWindowDrawList();
        var truncated = DrawTextEllipsis(drawList, pos, drawW, Theme.Col32(hovered ? Theme.TextPrimary : color), label);
        if (hovered)
        {
            drawList.AddLine(new Vector2(pos.X, pos.Y + fullSize.Y), new Vector2(pos.X + drawW, pos.Y + fullSize.Y), Theme.Col32(color));
            var tipText = truncated
                ? (!string.IsNullOrEmpty(tooltip) ? $"{label}\n{tooltip}" : label)
                : tooltip;
            if (!string.IsNullOrEmpty(tipText))
            {
                ImGui.SetTooltip(tipText);
            }
        }

        return clicked;
    }

    public static void DrawHelpMarker(string tooltip)
    {
        ImGui.SameLine();
        ImGui.TextColored(Theme.TextMuted, "(?)");
        if (ImGui.IsItemHovered())
        {
            using var tt = ImRaii.Tooltip();
            using (ImRaii.TextWrapPos(ImGui.GetFontSize() * 24))
            {
                ImGui.TextUnformatted(tooltip);
            }
        }
    }

    private static bool DrawStyledButton(
        string label,
        Vector4 bg,
        Vector4 bgHover,
        Vector4 bgActive,
        Vector4 border,
        Vector4 text,
        float scale,
        Vector2 size,
        bool disabled,
        string? tooltip,
        float borderSize)
    {
        bool pressed;
        bool hovered;
        using (ImRaii.Disabled(disabled))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 5f * scale)
                   .Push(ImGuiStyleVar.FrameBorderSize, borderSize)
                   .Push(ImGuiStyleVar.FramePadding, new Vector2(11f * scale, 5.5f * scale)))
        using (ImRaii.PushColor(ImGuiCol.Button, bg)
                   .Push(ImGuiCol.ButtonHovered, bgHover)
                   .Push(ImGuiCol.ButtonActive, bgActive)
                   .Push(ImGuiCol.Border, border)
                   .Push(ImGuiCol.Text, text))
        {
            pressed = ImGui.Button(label, size);
            hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        }

        if (!string.IsNullOrEmpty(tooltip) && hovered)
        {
            ImGui.SetTooltip(tooltip);
        }

        return pressed && !disabled;
    }

    /// <summary>
    /// Measures the rendered width of a primary/secondary button given its ImGui label (ignoring any ##id suffix).
    /// </summary>
    public static float MeasureButtonWidth(string label, float scale, float fixedWidth = 0f)
    {
        if (fixedWidth > 0f)
        {
            return fixedWidth;
        }

        var idIdx = label.IndexOf("##", StringComparison.Ordinal);
        var visible = idIdx >= 0 ? label[..idIdx] : label;
        return ImGui.CalcTextSize(visible).X + (22f * scale);
    }
}
