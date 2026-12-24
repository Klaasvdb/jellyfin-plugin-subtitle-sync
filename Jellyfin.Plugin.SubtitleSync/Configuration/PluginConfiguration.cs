using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.SubtitleSync.Configuration;

/// <summary>
/// Plugin configuration.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the Bazarr base URL, e.g. http://192.168.1.10:6767.
    /// </summary>
    public string BazarrUrl { get; set; } = "http://localhost:6767";

    /// <summary>
    /// Gets or sets the Bazarr API key (Bazarr → Settings → General → Security).
    /// </summary>
    public string BazarrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the sync button is added to the web player.
    /// </summary>
    public bool ShowPlayerButton { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether viewers can undo the last sync of a subtitle.
    /// </summary>
    public bool ShowUndoButton { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the playlist workflow (for apps without the button) is enabled.
    /// </summary>
    public bool EnablePlaylistRequests { get; set; }

    /// <summary>
    /// Gets or sets the name of the playlist users add items to.
    /// </summary>
    public string PlaylistName { get; set; } = "Subtitles out of sync";

    /// <summary>
    /// Gets or sets a value indicating whether an empty request playlist is created for every user.
    /// </summary>
    public bool CreatePlaylistsForUsers { get; set; }

    /// <summary>
    /// Gets or sets a comma separated list of ISO 639-1 codes to sync (e.g. "nl,en"). Empty = all external subtitles.
    /// </summary>
    public string Languages { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the maximum offset (seconds) ffsubsync may apply.
    /// </summary>
    public int MaxOffsetSeconds { get; set; } = 60;

    /// <summary>
    /// Gets or sets a value indicating whether golden-section search is used (slower, sometimes better).
    /// </summary>
    public bool GoldenSectionSearch { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether framerate correction is disabled.
    /// </summary>
    public bool NoFixFramerate { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether items are removed from the playlist after processing.
    /// </summary>
    public bool RemoveFromPlaylistWhenDone { get; set; } = true;
}
