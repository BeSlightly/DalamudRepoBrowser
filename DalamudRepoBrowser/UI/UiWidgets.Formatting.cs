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
    public static string GetLanguageLabel(string code) =>
        LanguageDisplayNames.TryGetValue(code, out var name) ? name : code.ToUpperInvariant();

    public static string GetLanguagePreview(IReadOnlyCollection<string> selected, IReadOnlyList<string> available)
    {
        if (selected.Count == 0) return "All Languages";
        if (selected.Count == 1) return GetLanguageLabel(selected.First());

        var ordered = available
            .Where(selected.Contains)
            .Select(c => c.ToUpperInvariant())
            .ToList();

        if (ordered.Count == 0)
        {
            ordered = selected.Select(c => c.ToUpperInvariant()).OrderBy(x => x).ToList();
        }

        return ordered.Count <= 3
            ? string.Join(", ", ordered)
            : $"{string.Join(", ", ordered.Take(2))} +{ordered.Count - 2}";
    }

    public static string GetExternalLinkLabel(string? url, bool isClosedSource)
    {
        if (string.IsNullOrWhiteSpace(url)) return "Website";
        if (url.Contains("discord.gg", StringComparison.OrdinalIgnoreCase)
            || url.Contains("discord.com", StringComparison.OrdinalIgnoreCase))
        {
            return "Discord";
        }

        if (isClosedSource) return "Website";

        if (url.Contains("github.com", StringComparison.OrdinalIgnoreCase)
            || url.Contains("gitlab.com", StringComparison.OrdinalIgnoreCase)
            || url.Contains("codeberg.org", StringComparison.OrdinalIgnoreCase)
            || url.Contains("gitea", StringComparison.OrdinalIgnoreCase))
        {
            return "Source";
        }

        return "Website";
    }

    public static FontAwesomeIcon GetExternalLinkIcon(string? url, bool isClosedSource)
    {
        var label = GetExternalLinkLabel(url, isClosedSource);
        return label switch
        {
            "Source" => FontAwesomeIcon.Code,
            "Discord" => FontAwesomeIcon.Comments,
            _ => FontAwesomeIcon.ExternalLinkAlt,
        };
    }

    /// <summary>
    /// Truncates a long description cleanly at a word boundary for a collapsed "Read more" preview.
    /// </summary>
    public static string TruncatePreview(string text, int maxChars, out bool wasTruncated)
    {
        wasTruncated = false;
        if (string.IsNullOrEmpty(text) || text.Length <= maxChars)
        {
            return text;
        }

        var cut = maxChars;
        while (cut > maxChars - 35 && cut > 0 && !char.IsWhiteSpace(text[cut]))
        {
            cut--;
        }

        if (cut <= maxChars - 35)
        {
            cut = maxChars;
        }

        wasTruncated = true;
        return text[..cut].TrimEnd() + "...";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        return $"{bytes / 1024.0:0.#} KB";
    }

    public static string FormatRelativeTime(long unixSeconds, DateTimeOffset? reference = null)
    {
        if (unixSeconds <= 0) return "Unknown";
        if (unixSeconds > 9_999_999_999L) unixSeconds /= 1000L;

        var ts = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime();
        var now = reference ?? DateTimeOffset.Now;
        var delta = now - ts;

        if (delta.TotalSeconds < 60) return "just now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 30) return $"{(int)delta.TotalDays}d ago";
        return ts.ToString("MMM dd, yyyy");
    }

    public static string FormatNextUpdate(long updatedUnix, long nextUnix)
    {
        if (updatedUnix <= 0) return "Not synced yet";

        var updated = DateTimeOffset.FromUnixTimeSeconds(updatedUnix).ToLocalTime();
        var next = nextUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(nextUnix).ToLocalTime()
            : updated.AddHours(6);
        var rem = next - DateTimeOffset.Now;

        if (rem.TotalSeconds <= 0) return $"Catalog built {FormatRelativeTime(updatedUnix)} · New build due soon";
        if (rem.TotalHours >= 1) return $"Catalog built {FormatRelativeTime(updatedUnix)} · Next build in ~{(int)rem.TotalHours}h {rem.Minutes}m";
        return $"Catalog built {FormatRelativeTime(updatedUnix)} · Next build in ~{Math.Max(1, (int)Math.Ceiling(rem.TotalMinutes))}m";
    }

    public static void CopyToClipboard(string text, string label = "URL")
    {
        ImGui.SetClipboardText(text);
        Plugin.NotificationManager.AddNotification(new Notification
        {
            Title = "Aetherfeed Browser",
            Content = $"Copied {label} to clipboard:\n{text}",
            Type = NotificationType.Success,
        });
    }

    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }

    /// <summary>
    /// Formats a consistent short source label for an installed plugin ("Dev", "Official", or "Owner/Repo").
    /// </summary>
    public static string GetInstalledSourceShortLabel(InstalledPluginSnapshot p, CatalogService catalog)
    {
        if (p.IsDev)
        {
            return "Dev";
        }

        if (p.IsThirdParty && !string.IsNullOrEmpty(p.InstalledFromUrl))
        {
            if (catalog.TryGetRepo(p.InstalledFromUrl, out var catRepo)
                && catRepo is not null
                && !string.IsNullOrEmpty(catRepo.FullName))
            {
                return catRepo.FullName;
            }

            return RepoUrlHelper.GetDisplayLabel(p.InstalledFromUrl);
        }

        return "Official";
    }
}
