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
    /// Pushes crisp padded styling for right-click context menus and overflow popups so they never inherit
    /// the main window's zero padding.
    /// </summary>
    public static IDisposable PushPopupMenuStyle(float scale)
    {
        var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(6f * scale, 6f * scale))
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(6f * scale, 2f * scale))
            .Push(ImGuiStyleVar.PopupRounding, 8f * scale)
            .Push(ImGuiStyleVar.PopupBorderSize, 1f);
        var color = ImRaii.PushColor(ImGuiCol.PopupBg, Theme.SurfaceElevated)
            .Push(ImGuiCol.Border, Theme.BorderStrong)
            .Push(ImGuiCol.Separator, Theme.Divider);
        return new CompositeDisposable(color, style);
    }

    /// <summary>
    /// Pushes crisp padded popover styling (filters / add-repo popovers) matching context menus.
    /// </summary>
    public static IDisposable PushPopoverStyle(float scale)
    {
        var style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, new Vector2(14f * scale, 12f * scale))
            .Push(ImGuiStyleVar.PopupRounding, 8f * scale)
            .Push(ImGuiStyleVar.PopupBorderSize, 1f);
        var color = ImRaii.PushColor(ImGuiCol.PopupBg, Theme.SurfaceElevated)
            .Push(ImGuiCol.Border, Theme.BorderStrong)
            .Push(ImGuiCol.Separator, Theme.Divider);
        return new CompositeDisposable(color, style);
    }

    /// <summary>
    /// Anchors a popup cleanly right-aligned directly below its trigger button, clamped inside the main window.
    /// </summary>
    public static void AnchorPopupBelowButton(Vector2 buttonMax, float scale)
    {
        var rightEdge = MainWindowMax.X > MainWindowMin.X
            ? MathF.Min(buttonMax.X, MainWindowMax.X - (10f * scale))
            : buttonMax.X;
        ImGui.SetNextWindowPos(
            new Vector2(rightEdge, buttonMax.Y + (4f * scale)),
            ImGuiCond.Always,
            new Vector2(1f, 0f));
    }

    /// <summary>
    /// Draws a polished header inside a context menu with title and optional muted subtitle (e.g., plugin source).
    /// </summary>
    public static void DrawContextMenuHeader(string title, string? subtitle, float scale)
    {
        var padX = 8f * scale;
        var minW = 196f * scale;
        var titleW = ImGui.CalcTextSize(title).X + (padX * 2f);
        var subW = !string.IsNullOrEmpty(subtitle) ? ImGui.CalcTextSize(subtitle).X + (padX * 2f) : 0f;
        var neededW = MathF.Max(minW, MathF.Max(titleW, subW));

        // Ensure menu has a comfortable minimum width
        ImGui.Dummy(new Vector2(neededW, 2f * scale));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + padX);
        ImGui.TextColored(Theme.TextPrimary, title);

        if (!string.IsNullOrEmpty(subtitle))
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + padX);
            ImGui.TextColored(Theme.TextMuted, subtitle);
        }

        ImGui.Dummy(new Vector2(0f, 3f * scale));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, 3f * scale));
    }

    /// <summary>
    /// Draws a custom rounded, generously padded menu row inside a context or overflow popup.
    /// </summary>
    public static bool DrawContextMenuItem(
        string label,
        float scale,
        bool enabled = true,
        Vector4? textColor = null)
    {
        var padX = 8f * scale;
        var rowH = ImGui.GetTextLineHeight() + (10f * scale);
        var idIdx = label.IndexOf("##", StringComparison.Ordinal);
        var visible = idIdx >= 0 ? label[..idIdx] : label;
        var neededW = ImGui.CalcTextSize(visible).X + (padX * 2f);
        var availW = MathF.Max(MathF.Max(184f * scale, ImGui.GetContentRegionAvail().X), neededW);

        var start = ImGui.GetCursorScreenPos();
        var end = new Vector2(start.X + availW, start.Y + rowH);
        var drawList = ImGui.GetWindowDrawList();

        bool clicked;
        bool hovered;
        using (ImRaii.Disabled(!enabled))
        {
            ImGui.InvisibleButton($"##CtxItem_{label}", new Vector2(availW, rowH));
            hovered = ImGui.IsItemHovered();
            clicked = enabled && ImGui.IsItemClicked();
        }

        if (hovered && enabled)
        {
            drawList.AddRectFilled(start, end, Theme.Col32(Theme.SelectionBg), 5f * scale);
        }

        var fg = !enabled
            ? Theme.TextMuted
            : (textColor ?? (hovered ? Theme.TextPrimary : Theme.TextSecondary));
        drawList.AddText(
            new Vector2(start.X + padX, start.Y + ((rowH - ImGui.GetTextLineHeight()) * 0.5f)),
            Theme.Col32(fg),
            visible);

        if (clicked)
        {
            ImGui.CloseCurrentPopup();
        }

        return clicked;
    }

    public static void DrawContextMenuSeparator(float scale)
    {
        ImGui.Dummy(new Vector2(0f, 3f * scale));
        ImGui.Separator();
        ImGui.Dummy(new Vector2(0f, 3f * scale));
    }
}
