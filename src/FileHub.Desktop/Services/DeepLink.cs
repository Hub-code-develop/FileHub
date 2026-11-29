using System;

namespace FileHub.Desktop.Services;

/// <summary>
/// Parsing for the <c>filehub://</c> scheme. Both the cold path (a URL in argv, as Linux and
/// Windows pass it) and the warm path (macOS delivers it as a GURL Apple event) go through here,
/// so a link behaves the same however it arrived.
/// </summary>
internal static class DeepLink
{
    public const string Scheme = "filehub";

    public static bool IsLink(string value)
        => value.StartsWith(Scheme + "://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Extracts the file system target from a link. Accepts
    /// <c>filehub://open?path=&lt;encoded&gt;</c>, <c>filehub:///&lt;encoded path&gt;</c> and
    /// <c>filehub://&lt;encoded path&gt;</c>. Returns null when the link carries no path.
    /// </summary>
    public static string? Target(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri)) return null;

        if (uri.Host.Equals("open", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length == 2 && parts[0].Equals("path", StringComparison.OrdinalIgnoreCase))
                    return Unescape(parts[1]);
            }
            return null;
        }

        var combined = uri.Host + uri.AbsolutePath;
        return combined.Length > 0 ? Unescape(combined) : null;
    }

    /// <summary>Target of a link or of a plain file:// URL, whichever the caller has.</summary>
    public static string? Target(Uri uri)
    {
        if (uri.IsFile) return uri.LocalPath;
        return uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) ? Target(uri.OriginalString) : null;
    }

    private static string? Unescape(string value)
    {
        // Uri.UnescapeDataString throws on malformed input; a broken link is not worth a crash.
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }
}
