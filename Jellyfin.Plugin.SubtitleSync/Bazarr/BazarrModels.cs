using System.Collections.Generic;

namespace Jellyfin.Plugin.SubtitleSync.Bazarr;

/// <summary>
/// A movie or episode as known by Bazarr.
/// </summary>
/// <param name="Type">"movie" or "episode".</param>
/// <param name="Id">radarrId or sonarrEpisodeId.</param>
/// <param name="Title">Display title.</param>
/// <param name="Subtitles">External subtitle files.</param>
public record BazarrMedia(string Type, int Id, string Title, IReadOnlyList<BazarrSubtitle> Subtitles);

/// <summary>
/// An external subtitle file known by Bazarr.
/// </summary>
/// <param name="Language">ISO 639-1 code.</param>
/// <param name="Path">Path as seen by Bazarr.</param>
/// <param name="Forced">Forced flag.</param>
/// <param name="HearingImpaired">Hearing impaired flag.</param>
public record BazarrSubtitle(string Language, string Path, bool Forced, bool HearingImpaired);
