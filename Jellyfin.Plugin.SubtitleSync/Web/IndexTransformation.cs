using System;
using System.Globalization;

namespace Jellyfin.Plugin.SubtitleSync.Web;

/// <summary>
/// Payload the File Transformation plugin passes to our callback.
/// </summary>
public class TransformationPayload
{
    /// <summary>
    /// Gets or sets the current file contents.
    /// </summary>
    public string? Contents { get; set; }
}

/// <summary>
/// Adds the Subtitle Sync script to jellyfin-web's index.html (called by the File Transformation plugin).
/// </summary>
public static class IndexTransformation
{
    private const string Marker = "data-plugin=\"subtitle-sync\"";

    /// <summary>
    /// Transformation callback.
    /// </summary>
    /// <param name="payload">The file contents.</param>
    /// <returns>The patched contents.</returns>
    public static string Transform(TransformationPayload payload)
    {
        var html = payload.Contents ?? string.Empty;
        var at = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);

        // Only touch a real HTML document, never anything else that happens to match the pattern.
        var isHtmlDocument = html.TrimStart().StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase);
        if (!isHtmlDocument || at < 0 || html.Contains(Marker, StringComparison.Ordinal))
        {
            return html;
        }

        var version = typeof(IndexTransformation).Assembly.GetName().Version?.ToString() ?? "0";
        var tag = string.Format(CultureInfo.InvariantCulture, "<script {0} defer src=\"../SubtitleSync/ClientScript?v={1}\"></script>", Marker, version);
        return html.Insert(at, tag);
    }
}
