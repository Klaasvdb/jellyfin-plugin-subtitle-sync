using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SubtitleSync.Bazarr;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleSync;

/// <summary>
/// State of one sync request, polled by the web client.
/// </summary>
public class SyncJob
{
    /// <summary>Gets or sets the job id.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets the Jellyfin item id.</summary>
    public Guid ItemId { get; set; }

    /// <summary>Gets or sets the item display name.</summary>
    public string Item { get; set; } = string.Empty;

    /// <summary>Gets or sets who asked.</summary>
    public string User { get; set; } = string.Empty;

    /// <summary>Gets or sets the state: queued, preparing, syncing, done, failed.</summary>
    public string State { get; set; } = "queued";

    /// <summary>Gets or sets the progress, 0–100.</summary>
    public double Progress { get; set; }

    /// <summary>Gets or sets a human readable message.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Gets or sets when the request was made (UTC).</summary>
    public DateTime Started { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets when the request finished (UTC).</summary>
    public DateTime? Finished { get; set; }

    /// <summary>Gets a value indicating whether the job has finished.</summary>
    public bool IsFinished => State is "done" or "failed";
}

/// <summary>
/// Resolves Jellyfin items in Bazarr, asks Bazarr to sync their subtitles and tracks progress.
/// </summary>
public partial class SubtitleSyncService
{
    private const int MaxJobs = 200;
    private static readonly TimeSpan JobTimeout = TimeSpan.FromMinutes(30);

    private readonly BazarrClient _bazarr;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<SubtitleSyncService> _logger;
    private readonly ConcurrentDictionary<Guid, SyncJob> _jobs = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitleSyncService"/> class.
    /// </summary>
    /// <param name="bazarr">Bazarr client.</param>
    /// <param name="providerManager">Provider manager.</param>
    /// <param name="fileSystem">File system.</param>
    /// <param name="logger">Logger.</param>
    public SubtitleSyncService(BazarrClient bazarr, IProviderManager providerManager, IFileSystem fileSystem, ILogger<SubtitleSyncService> logger)
    {
        _bazarr = bazarr;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Gets the Bazarr client.
    /// </summary>
    public BazarrClient Bazarr => _bazarr;

    /// <summary>
    /// Gets the most recent jobs, newest first.
    /// </summary>
    public IReadOnlyList<SyncJob> History => _jobs.Values.OrderByDescending(j => j.Started).ToList();

    /// <summary>
    /// Gets a job by id.
    /// </summary>
    /// <param name="id">Job id.</param>
    /// <returns>The job or null.</returns>
    public SyncJob? GetJob(Guid id) => _jobs.TryGetValue(id, out var job) ? job : null;

    /// <summary>
    /// Starts syncing in the background and returns immediately.
    /// </summary>
    /// <param name="item">Movie or episode.</param>
    /// <param name="subtitleStreamIndex">Jellyfin index of the subtitle stream to sync, or null for all external subtitles.</param>
    /// <param name="userName">Who asked.</param>
    /// <returns>The job to poll.</returns>
    public SyncJob StartSync(BaseItem item, int? subtitleStreamIndex, string userName)
    {
        var running = _jobs.Values.FirstOrDefault(j => j.ItemId == item.Id && !j.IsFinished);
        if (running is not null)
        {
            return running;
        }

        var job = new SyncJob { ItemId = item.Id, Item = DisplayName(item), User = userName };
        _jobs[job.Id] = job;
        Prune();
        _ = Task.Run(() => RunAsync(job, item, subtitleStreamIndex, CancellationToken.None));
        return job;
    }

    /// <summary>
    /// Syncs and waits until finished (used by the playlist task).
    /// </summary>
    /// <param name="item">Movie or episode.</param>
    /// <param name="userName">Who asked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The finished job.</returns>
    public async Task<SyncJob> SyncAndWaitAsync(BaseItem item, string userName, CancellationToken cancellationToken)
    {
        var job = new SyncJob { ItemId = item.Id, Item = DisplayName(item), User = userName };
        _jobs[job.Id] = job;
        Prune();
        await RunAsync(job, item, null, cancellationToken).ConfigureAwait(false);
        return job;
    }

    private static string DisplayName(BaseItem item)
    {
        if (item is Episode ep)
        {
            return $"{ep.SeriesName} S{ep.ParentIndexNumber ?? 0:00}E{ep.IndexNumber ?? 0:00} - {ep.Name}";
        }

        return item.ProductionYear.HasValue ? $"{item.Name} ({item.ProductionYear})" : item.Name;
    }

    private static string? FileName(string? path)
        => string.IsNullOrEmpty(path) ? null : path.Replace('\\', '/').Split('/').Last();

    private static string? TwoLetter(string? language)
    {
        if (string.IsNullOrEmpty(language))
        {
            return null;
        }

        if (language.Length == 2)
        {
            return language.ToLowerInvariant();
        }

        // Jellyfin uses ISO 639-2 (eng, nld/dut, fre/fra …).
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["dut"] = "nl", ["fre"] = "fr", ["ger"] = "de", ["chi"] = "zh", ["cze"] = "cs", ["gre"] = "el" };
        if (aliases.TryGetValue(language, out var alias))
        {
            return alias;
        }

        var culture = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
            .FirstOrDefault(c => string.Equals(c.ThreeLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase));
        return culture?.TwoLetterISOLanguageName;
    }

    [GeneratedRegex(@"offset of (-?[0-9.]+) seconds")]
    private static partial Regex OffsetRegex();

    private void Prune()
    {
        foreach (var old in _jobs.Values.Where(j => j.IsFinished).OrderByDescending(j => j.Started).Skip(MaxJobs).ToList())
        {
            _jobs.TryRemove(old.Id, out _);
        }
    }

    private async Task RunAsync(SyncJob job, BaseItem item, int? subtitleStreamIndex, CancellationToken cancellationToken)
    {
        try
        {
            await RunInternalAsync(job, item, subtitleStreamIndex, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subtitle sync for {Item} failed", job.Item);
            Fail(job, ex.Message);
        }
        finally
        {
            job.Finished ??= DateTime.UtcNow;
            _logger.Log(job.State == "done" ? LogLevel.Information : LogLevel.Warning, "Subtitle sync for {Item} (requested by {User}): {Message}", job.Item, job.User, job.Message);
        }
    }

    private void Fail(SyncJob job, string message)
    {
        job.State = "failed";
        job.Message = message;
        job.Finished = DateTime.UtcNow;
    }

    private async Task RunInternalAsync(SyncJob job, BaseItem item, int? subtitleStreamIndex, CancellationToken cancellationToken)
    {
        job.State = "preparing";
        job.Message = "Looking up the item in Bazarr…";

        if (item is not Movie && item is not Episode)
        {
            Fail(job, "Only movies and episodes are supported.");
            return;
        }

        // Which subtitle file is the user watching?
        MediaStream? stream = null;
        if (subtitleStreamIndex is >= 0)
        {
            stream = item.GetMediaStreams().FirstOrDefault(s => s.Type == MediaStreamType.Subtitle && s.Index == subtitleStreamIndex);
            if (stream is null)
            {
                Fail(job, "Subtitle track not found.");
                return;
            }

            if (!stream.IsExternal || string.IsNullOrEmpty(stream.Path))
            {
                Fail(job, "This subtitle is embedded in the video file and can't be synced. Choose an external subtitle.");
                return;
            }
        }

        BazarrMedia? media = item switch
        {
            Movie movie => await _bazarr.FindMovieAsync(movie.GetProviderId(MetadataProvider.Imdb), movie.Path, cancellationToken).ConfigureAwait(false),
            Episode ep => await _bazarr.FindEpisodeAsync(
                ep.Series?.GetProviderId(MetadataProvider.Tvdb),
                ep.Series?.GetProviderId(MetadataProvider.Imdb),
                ep.Series?.Path,
                ep.ParentIndexNumber,
                ep.IndexNumber,
                ep.Path,
                cancellationToken).ConfigureAwait(false),
            _ => null
        };

        if (media is null)
        {
            Fail(job, "Not found in Bazarr.");
            return;
        }

        List<BazarrSubtitle> subtitles;
        if (stream is not null)
        {
            // Use the file Jellyfin actually plays: Bazarr's database may still list an older name
            // (e.g. after a script renamed "x.en.srt" to "x.en.default.srt"). Bazarr sees the same folder
            // as the video, possibly under a different mount, so combine Bazarr's video folder with our file name.
            var name = FileName(stream.Path)!;
            var known = media.Subtitles.FirstOrDefault(s => string.Equals(FileName(s.Path), name, StringComparison.OrdinalIgnoreCase))
                ?? media.Subtitles.FirstOrDefault(s => !string.IsNullOrEmpty(stream.Language)
                    && (string.Equals(s.Language3, stream.Language, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Language, stream.Language, StringComparison.OrdinalIgnoreCase)));
            var language = known?.Language ?? TwoLetter(stream.Language);
            if (string.IsNullOrEmpty(language) || string.IsNullOrEmpty(media.VideoPath))
            {
                Fail(job, "Could not determine the subtitle language or location for Bazarr.");
                return;
            }

            var bazarrVideo = media.VideoPath.Replace('\\', '/');
            var bazarrPath = bazarrVideo[..(bazarrVideo.LastIndexOf('/') + 1)] + name;
            subtitles = [new BazarrSubtitle(language, known?.Language3, bazarrPath, stream.IsForced, stream.IsHearingImpaired)];
        }
        else
        {
            var wanted = (Plugin.Instance?.Configuration.Languages ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l.ToLowerInvariant())
                .ToHashSet();
            subtitles = media.Subtitles.Where(s => wanted.Count == 0 || wanted.Contains(s.Language.ToLowerInvariant())).ToList();
        }

        if (subtitles.Count == 0)
        {
            Fail(job, "Bazarr doesn't know this subtitle file (only subtitles managed by Bazarr can be synced).");
            return;
        }

        var results = new List<string>();
        for (var i = 0; i < subtitles.Count; i++)
        {
            var subtitle = subtitles[i];
            var result = await SyncOneAsync(job, media, subtitle, i, subtitles.Count, cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                return; // job already failed
            }

            results.Add(result);
        }

        // Let Jellyfin re-read the external subtitle files.
        _providerManager.QueueRefresh(
            item.Id,
            new MetadataRefreshOptions(new DirectoryService(_fileSystem)) { MetadataRefreshMode = MetadataRefreshMode.Default },
            RefreshPriority.High);

        job.Progress = 100;
        job.State = "done";
        job.Message = string.Join(" ", results);
        job.Finished = DateTime.UtcNow;
    }

    private async Task<string?> SyncOneAsync(SyncJob job, BazarrMedia media, BazarrSubtitle subtitle, int index, int count, CancellationToken cancellationToken)
    {
        var fileName = FileName(subtitle.Path) ?? subtitle.Path;
        var lastKnownJob = (await _bazarr.GetJobsAsync(cancellationToken).ConfigureAwait(false)).Select(j => j.Id).DefaultIfEmpty(0).Max();

        job.State = "syncing";
        job.Message = $"Waiting for Bazarr ({subtitle.Language})…";
        await _bazarr.SyncAsync(media, subtitle, cancellationToken).ConfigureAwait(false);

        var started = DateTime.UtcNow;
        var seen = false;
        while (DateTime.UtcNow - started < JobTimeout)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);

            var bazarrJob = (await _bazarr.GetJobsAsync(cancellationToken).ConfigureAwait(false))
                .Where(j => j.Id > lastKnownJob && j.Name.Contains(fileName, StringComparison.Ordinal))
                .OrderBy(j => j.Id)
                .FirstOrDefault();

            if (bazarrJob is null)
            {
                if (!seen && DateTime.UtcNow - started > TimeSpan.FromMinutes(2))
                {
                    Fail(job, "Bazarr did not start the sync.");
                    return null;
                }

                continue;
            }

            seen = true;
            double fraction = 0;
            if (bazarrJob.ProgressValue is { } v && bazarrJob.ProgressMax is { } m && m > 0)
            {
                fraction = Math.Clamp(v / m, 0, 1);
            }

            job.Progress = Math.Round(100.0 * (index + fraction) / count, 1);
            job.Message = bazarrJob.Status == "pending"
                ? $"Waiting in Bazarr's queue ({subtitle.Language})…"
                : $"Syncing {subtitle.Language} subtitles…";

            if (bazarrJob.Status == "failed")
            {
                Fail(job, "Bazarr reported an error while syncing.");
                return null;
            }

            if (bazarrJob.Status == "completed")
            {
                var description = await _bazarr.GetLastSyncDescriptionAsync(media, subtitle.Language, cancellationToken).ConfigureAwait(false);
                var offset = description is null ? null : OffsetRegex().Match(description);
                if (offset is { Success: true } && double.TryParse(offset.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                {
                    return string.Format(CultureInfo.InvariantCulture, "{0}: shifted {1:+0.0;-0.0;0.0} s.", subtitle.Language.ToUpperInvariant(), seconds);
                }

                return subtitle.Language.ToUpperInvariant() + ": synced.";
            }
        }

        Fail(job, "Timed out waiting for Bazarr.");
        return null;
    }
}
