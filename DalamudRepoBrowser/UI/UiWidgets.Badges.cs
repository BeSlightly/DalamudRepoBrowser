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
    public static bool IsPunishTier(string? tier) =>
        tier is "core" or "partner" or "community";

    public static (string CompactLabel, string FullLabel, Vector4 Bg, Vector4 Border, Vector4 Text, bool IsPunish) GetTierStyle(string? tier)
    {
        return tier switch
        {
            "core" => (
                "Core",
                "Puni.sh Core",
                Theme.PunishCoreBg,
                new Vector4(Theme.PunishBrand.X, Theme.PunishBrand.Y, Theme.PunishBrand.Z, 0.48f),
                Theme.PunishBrand,
                true),
            "partner" => (
                "Partner",
                "Puni.sh Partner",
                Theme.SurfaceElevated,
                new Vector4(Theme.PunishBrand.X, Theme.PunishBrand.Y, Theme.PunishBrand.Z, 0.30f),
                Theme.PunishPartnerText,
                true),
            "community" => (
                "Community",
                "Puni.sh Community",
                Theme.SurfaceElevated,
                new Vector4(Theme.PunishBrand.X, Theme.PunishBrand.Y, Theme.PunishBrand.Z, 0.18f),
                Theme.TextSecondary,
                true),
            _ => (string.Empty, string.Empty, Vector4.Zero, Vector4.Zero, Vector4.Zero, false),
        };
    }

    /// <summary>
    /// Measures the width of a compact Puni.sh tier badge for right-aligned list rows (including logo width).
    /// </summary>
    public static float MeasureCompactTierBadgeWidth(string? tier, float scale)
    {
        var style = GetTierStyle(tier);
        if (string.IsNullOrEmpty(style.CompactLabel)) return 0f;

        var hasLogo = style.IsPunish && punishLogoTexture?.GetWrapOrDefault() is not null;
        var padL = (hasLogo ? 4.5f : 5.5f) * scale;
        var padR = 6f * scale;
        var logoSpace = hasLogo ? (12f + 4f) * scale : 0f;
        return padL + logoSpace + ImGui.CalcTextSize(style.CompactLabel).X + padR;
    }

    /// <summary>
    /// Draws a compact Puni.sh tier badge at an exact screen position (for right-aligned master list rows).
    /// </summary>
    public static void DrawCompactTierBadgeAt(ImDrawListPtr drawList, Vector2 min, string? tier, float scale)
    {
        var style = GetTierStyle(tier);
        if (string.IsNullOrEmpty(style.CompactLabel)) return;

        var wrap = style.IsPunish ? punishLogoTexture?.GetWrapOrDefault() : null;
        var hasLogo = wrap is not null;
        var padL = (hasLogo ? 4.5f : 5.5f) * scale;
        var padR = 6f * scale;
        var padY = 1.5f * scale;
        var logoDim = 12f * scale;
        var logoGap = 4f * scale;
        var textSize = ImGui.CalcTextSize(style.CompactLabel);
        var w = padL + (hasLogo ? logoDim + logoGap : 0f) + textSize.X + padR;
        var h = MathF.Max(textSize.Y + (padY * 2f), hasLogo ? logoDim + (padY * 2f) : 0f);
        var max = new Vector2(min.X + w, min.Y + h);

        drawList.AddRectFilled(min, max, Theme.Col32(style.Bg), 3.5f * scale);
        drawList.AddRect(min, max, Theme.Col32(style.Border), 3.5f * scale);

        var curX = min.X + padL;
        if (wrap is not null)
        {
            var imgMin = new Vector2(MathF.Round(curX), MathF.Round(min.Y + ((h - logoDim) * 0.5f)));
            drawList.AddImage(wrap.Handle, imgMin, new Vector2(imgMin.X + MathF.Round(logoDim), imgMin.Y + MathF.Round(logoDim)));
            curX += logoDim + logoGap;
        }

        drawList.AddText(new Vector2(curX, min.Y + ((h - textSize.Y) * 0.5f)), Theme.Col32(style.Text), style.CompactLabel);
    }

    /// <summary>
    /// Draws a full inline Puni.sh tier badge (with logo &amp; clickable link to puni.sh directory) for detail headers.
    /// </summary>
    public static bool DrawInlineTierBadge(string? tier, float scale)
    {
        var style = GetTierStyle(tier);
        if (string.IsNullOrEmpty(style.FullLabel)) return false;

        var wrap = style.IsPunish ? punishLogoTexture?.GetWrapOrDefault() : null;
        var hasLogo = wrap is not null;
        var padL = (hasLogo ? 6f : 7f) * scale;
        var padR = 8f * scale;
        var padY = 2f * scale;
        var logoDim = 15f * scale;
        var logoGap = 5f * scale;
        var textSize = ImGui.CalcTextSize(style.FullLabel);
        var size = new Vector2(
            padL + (hasLogo ? logoDim + logoGap : 0f) + textSize.X + padR,
            MathF.Max(textSize.Y + (padY * 2f), hasLogo ? logoDim + (padY * 2f) : 0f));

        ImGui.InvisibleButton($"##PunishTier_{tier}", size);

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var hovered = ImGui.IsItemHovered();
        var drawList = ImGui.GetWindowDrawList();

        drawList.AddRectFilled(min, max, Theme.Col32(hovered ? Theme.SurfaceHoverBg : style.Bg), 4f * scale);
        drawList.AddRect(min, max, Theme.Col32(style.Border), 4f * scale);

        var curX = min.X + padL;
        if (wrap is not null)
        {
            var imgMin = new Vector2(MathF.Round(curX), MathF.Round(min.Y + ((size.Y - logoDim) * 0.5f)));
            drawList.AddImage(wrap.Handle, imgMin, new Vector2(imgMin.X + MathF.Round(logoDim), imgMin.Y + MathF.Round(logoDim)));
            curX += logoDim + logoGap;
        }

        drawList.AddText(new Vector2(curX, min.Y + ((size.Y - textSize.Y) * 0.5f)), Theme.Col32(style.Text), style.FullLabel);

        if (hovered)
        {
            ImGui.SetTooltip($"Listed in Puni.sh directory ({style.FullLabel}).\nClick to open puni.sh/directory/repositories");
            if (ImGui.IsItemClicked())
            {
                OpenUrl("https://puni.sh/directory/repositories");
            }
        }

        return true;
    }

    public static void DrawTag(string text, Vector4 bgColor, Vector4 fgColor, float scale, string? tooltip = null)
    {
        var drawList = ImGui.GetWindowDrawList();
        var pad = new Vector2(6f * scale, 1.5f * scale);
        var textSize = ImGui.CalcTextSize(text);
        var tagSize = new Vector2(textSize.X + (pad.X * 2f), textSize.Y + (pad.Y * 2f));

        ImGui.Dummy(tagSize);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();

        drawList.AddRectFilled(min, max, Theme.Col32(bgColor), 4f * scale);
        drawList.AddText(min + pad, Theme.Col32(fgColor), text);

        if (!string.IsNullOrEmpty(tooltip) && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(tooltip);
        }
    }

    public static void DrawStatusDot(string label, Vector4 dotColor, float scale, Vector4? textColor = null, string? tooltip = null)
    {
        var drawList = ImGui.GetWindowDrawList();
        var textSize = ImGui.CalcTextSize(label);
        var dotR = 3.2f * scale;
        var gap = 6f * scale;
        var totalSize = new Vector2((dotR * 2f) + gap + textSize.X, textSize.Y);

        ImGui.Dummy(totalSize);
        var min = ImGui.GetItemRectMin();

        drawList.AddCircleFilled(
            new Vector2(min.X + dotR, min.Y + (textSize.Y * 0.5f)),
            dotR,
            Theme.Col32(dotColor));
        drawList.AddText(
            new Vector2(min.X + (dotR * 2f) + gap, min.Y),
            Theme.Col32(textColor ?? Theme.TextSecondary),
            label);

        if (!string.IsNullOrEmpty(tooltip) && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(tooltip);
        }
    }

    /// <summary>
    /// Draws a crisp rounded plugin icon from the tiny cache, falling back to a vibrant monogram tile.
    /// </summary>
    public static void DrawPluginIcon(
        PluginIconCache iconCache,
        string? iconUrl,
        string fallbackName,
        Vector2 min,
        float pixelSize,
        float rounding)
    {
        var drawList = ImGui.GetWindowDrawList();
        var max = new Vector2(min.X + pixelSize, min.Y + pixelSize);

        if (iconCache.TryGetIcon(iconUrl, out var wrap) && wrap is not null)
        {
            drawList.AddRectFilled(min, max, Theme.Col32(Theme.InputBg), rounding);
            drawList.AddImageRounded(wrap.Handle, min, max, Vector2.Zero, Vector2.One, 0xFFFFFFFFu, rounding);
            drawList.AddRect(min, max, Theme.Col32(Theme.Border), rounding);
            return;
        }

        var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(fallbackName ?? string.Empty);
        var (bg, fg) = MonogramPalette[Math.Abs(hash) % MonogramPalette.Length];
        drawList.AddRectFilled(min, max, Theme.Col32(bg), rounding);
        drawList.AddRect(min, max, Theme.Col32(new Vector4(fg.X, fg.Y, fg.Z, 0.25f)), rounding);

        var letter = !string.IsNullOrWhiteSpace(fallbackName)
            ? char.ToUpperInvariant(fallbackName.Trim()[0]).ToString()
            : "?";
        var textSize = ImGui.CalcTextSize(letter);
        drawList.AddText(
            new Vector2(min.X + ((pixelSize - textSize.X) * 0.5f), min.Y + ((pixelSize - textSize.Y) * 0.5f)),
            Theme.Col32(fg),
            letter);
    }

    /// <summary>
    /// Draws a representative icon tile for a repository (using its first plugin's icon, else monogram).
    /// </summary>
    public static void DrawRepoIconTile(
        PluginIconCache iconCache,
        RepoInfo repo,
        Vector2 min,
        float pixelSize,
        float rounding)
    {
        string? firstIcon = null;
        foreach (var p in repo.Plugins)
        {
            if (!string.IsNullOrEmpty(p.IconUrl))
            {
                firstIcon = p.IconUrl;
                break;
            }
        }

        var fallback = PickSmartRepoMonogramSource(repo.Owner, repo.Name);
        DrawPluginIcon(iconCache, firstIcon, fallback, min, pixelSize, rounding);
    }

    public static string PickSmartRepoMonogramSource(string? owner, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            var trimmed = name.Trim();
            var isGeneric = GenericRepoPrefixes.Any(p => trimmed.StartsWith(p, StringComparison.OrdinalIgnoreCase));
            if (!isGeneric)
            {
                return trimmed;
            }
        }

        return !string.IsNullOrWhiteSpace(owner) ? owner.Trim() : (name ?? "?");
    }
}
