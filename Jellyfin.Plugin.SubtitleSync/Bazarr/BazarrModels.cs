using System.Collections.Generic;

namespace Jellyfin.Plugin.SubtitleSync.Bazarr;

/// <summary>
/// A movie or episode as known by Bazarr.
/// </summary>
/// <param name="Type">"movie" or "episode".</param>
/// <param name="Id">radarrId or sonarrEpisodeId.</param>
/// <param name="Title">Display title.</param>
/// <param name="VideoPath">Video path as seen by Bazarr.</param>
/// <param name="Subtitles">External subtitle files.</param>
public record BazarrMedia(string Type, int Id, string Title, string? VideoPath, IReadOnlyList<BazarrSubtitle> Subtitles);

/// <summary>
/// An external subtitle file known by Bazarr.
/// </summary>
/// <param name="Language">ISO 639-1 code.</param>
/// <param name="Language3">ISO 639-2 code.</param>
/// <param name="Path">Path as seen by Bazarr.</param>
/// <param name="Forced">Forced flag.</param>
/// <param name="HearingImpaired">Hearing impaired flag.</param>
public record BazarrSubtitle(string Language, string? Language3, string Path, bool Forced, bool HearingImpaired);

/// <summary>
/// A Bazarr background job.
/// </summary>
/// <param name="Id">Job id.</param>
/// <param name="Name">Job name, e.g. "Syncing /path/file.srt".</param>
/// <param name="Status">pending, running, completed, failed.</param>
/// <param name="ProgressValue">Progress value (may be null).</param>
/// <param name="ProgressMax">Progress maximum (may be null).</param>
public record BazarrJob(int Id, string Name, string Status, double? ProgressValue, double? ProgressMax);
