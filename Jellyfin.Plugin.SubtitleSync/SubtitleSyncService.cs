using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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
/// One processed request.
/// </summary>
/// <param name="Time">When it finished (UTC).</param>
/// <param name="User">Who asked.</param>
/// <param name="Item">Item name.</param>
/// <param name="Success">Whether at least one subtitle was synced.</param>
/// <param name="Message">Details.</param>
public record SyncHistoryEntry(DateTime Time, string User, string Item, bool Success, string Message);

/// <summary>
/// Resolves Jellyfin items in Bazarr and asks Bazarr to sync their subtitles.
/// </summary>
public class SubtitleSyncService
{
    private const int MaxHistory = 200;

    private readonly BazarrClient _bazarr;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<SubtitleSyncService> _logger;
    private readonly ConcurrentQueue<SyncHistoryEntry> _history = new();
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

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
    /// Gets the most recent requests, newest first.
    /// </summary>
    public IReadOnlyList<SyncHistoryEntry> History => _history.Reverse().ToList();

    /// <summary>
    /// Gets the Bazarr client.
    /// </summary>
    public BazarrClient Bazarr => _bazarr;

    /// <summary>
    /// Syncs all (configured) external subtitles of a movie or episode. Runs one request at a time.
    /// </summary>
    /// <param name="item">Movie or episode.</param>
    /// <param name="userName">Who asked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The history entry.</returns>
    public async Task<SyncHistoryEntry> SyncItemAsync(BaseItem item, string userName, CancellationToken cancellationToken)
    {
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (success, message) = await SyncInternalAsync(item, cancellationToken).ConfigureAwait(false);
            var entry = new SyncHistoryEntry(DateTime.UtcNow, userName, DisplayName(item), success, message);
            _history.Enqueue(entry);
            while (_history.Count > MaxHistory && _history.TryDequeue(out _))
            {
            }

            _logger.Log(success ? LogLevel.Information : LogLevel.Warning, "Subtitle sync for {Item} (requested by {User}): {Message}", entry.Item, userName, message);
            return entry;
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private static string DisplayName(BaseItem item)
    {
        if (item is Episode ep)
        {
            return $"{ep.SeriesName} S{ep.ParentIndexNumber ?? 0:00}E{ep.IndexNumber ?? 0:00} - {ep.Name}";
        }

        return item.ProductionYear.HasValue ? $"{item.Name} ({item.ProductionYear})" : item.Name;
    }

    private async Task<(bool Success, string Message)> SyncInternalAsync(BaseItem item, CancellationToken cancellationToken)
    {
        BazarrMedia? media;
        try
        {
            media = item switch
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
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not query Bazarr");
            return (false, "Bazarr unreachable: " + ex.Message);
        }

        if (item is not Movie && item is not Episode)
        {
            return (false, "Only movies and episodes are supported.");
        }

        if (media is null)
        {
            return (false, "Not found in Bazarr.");
        }

        var wanted = (Plugin.Instance?.Configuration.Languages ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.ToLowerInvariant())
            .ToHashSet();

        var subtitles = media.Subtitles.Where(s => wanted.Count == 0 || wanted.Contains(s.Language.ToLowerInvariant())).ToList();
        if (subtitles.Count == 0)
        {
            return (false, "No external subtitles to sync.");
        }

        var done = new List<string>();
        var failed = new List<string>();
        foreach (var subtitle in subtitles)
        {
            try
            {
                await _bazarr.SyncAsync(media, subtitle, cancellationToken).ConfigureAwait(false);
                done.Add(subtitle.Language);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Sync of {Path} failed", subtitle.Path);
                failed.Add(subtitle.Language + " (" + ex.Message + ")");
            }
        }

        if (done.Count > 0)
        {
            // Let Jellyfin re-read the external subtitle files.
            _providerManager.QueueRefresh(
                item.Id,
                new MetadataRefreshOptions(new DirectoryService(_fileSystem)) { MetadataRefreshMode = MetadataRefreshMode.Default },
                RefreshPriority.High);
        }

        var message = done.Count > 0 ? "Synced: " + string.Join(", ", done) + "." : string.Empty;
        if (failed.Count > 0)
        {
            message += " Failed: " + string.Join(", ", failed) + ".";
        }

        return (done.Count > 0, message.Trim());
    }
}
