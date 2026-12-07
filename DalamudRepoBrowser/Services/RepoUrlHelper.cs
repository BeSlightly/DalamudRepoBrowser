using System;
using System.Text.RegularExpressions;

namespace DalamudRepoBrowser.Services;

/// <summary>
/// URL normalization and comparison helpers for custom Dalamud repository manifests.
/// </summary>
internal static class RepoUrlHelper
{
    private static readonly Regex GitHubRegex = new("github\\.com", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RawSegmentRegex = new("/raw(?=/|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RefsHeadsRegex = new("/refs/heads/", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Converts a GitHub web raw URL into its <c>raw.githubusercontent.com</c> equivalent.
    /// </summary>
    public static string GetRawUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith("https://raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (trimmed.Contains("github.com/", StringComparison.OrdinalIgnoreCase)
            && RawSegmentRegex.IsMatch(trimmed))
        {
            return GitHubRegex.Replace(RawSegmentRegex.Replace(trimmed, string.Empty, 1), "raw.githubusercontent.com", 1);
        }

        return trimmed;
    }

    /// <summary>
    /// Produces a canonical lowercase key for deduplicating and comparing repository URLs
    /// (treating raw GitHub forms, <c>/refs/heads/</c>, and trailing slashes as equivalent).
    /// </summary>
    public static string NormalizeForCompare(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        var raw = GetRawUrl(url);
        raw = RefsHeadsRegex.Replace(raw, "/");
        return raw.Trim().TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>
    /// Validates that a URL is a well-formed HTTP or HTTPS address.
    /// </summary>
    public static bool IsValidHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
               && !string.IsNullOrEmpty(uri.Host);
    }

    /// <summary>
    /// Returns a compact display label for an unknown repository URL (host + shortened path).
    /// </summary>
    public static string GetDisplayLabel(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if ((uri.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
             || uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            && segments.Length >= 2)
        {
            return $"{segments[0]}/{segments[1]}";
        }

        if (segments.Length > 0)
        {
            return $"{uri.Host}/{string.Join("/", segments)}";
        }

        return uri.Host;
    }
}
