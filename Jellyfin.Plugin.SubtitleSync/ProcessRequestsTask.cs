using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Playlists;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleSync;

/// <summary>
/// Scheduled task: syncs the subtitles of every item users put in their request playlist.
/// </summary>
public class ProcessRequestsTask : IScheduledTask
{
    private readonly IUserManager _userManager;
    private readonly IPlaylistManager _playlistManager;
    private readonly SubtitleSyncService _syncService;
    private readonly ILogger<ProcessRequestsTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProcessRequestsTask"/> class.
    /// </summary>
    /// <param name="userManager">User manager.</param>
    /// <param name="playlistManager">Playlist manager.</param>
    /// <param name="syncService">Sync service.</param>
    /// <param name="logger">Logger.</param>
    public ProcessRequestsTask(IUserManager userManager, IPlaylistManager playlistManager, SubtitleSyncService syncService, ILogger<ProcessRequestsTask> logger)
    {
        _userManager = userManager;
        _playlistManager = playlistManager;
        _syncService = syncService;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Process subtitle sync requests";

    /// <inheritdoc />
    public string Key => "SubtitleSyncProcessRequests";

    /// <inheritdoc />
    public string Description => "Asks Bazarr to re-sync the subtitles of every item in the users' request playlist.";

    /// <inheritdoc />
    public string Category => "Subtitle Sync";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromMinutes(5).Ticks
        };
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.EnablePlaylistRequests || string.IsNullOrWhiteSpace(config.BazarrApiKey) || string.IsNullOrWhiteSpace(config.PlaylistName))
        {
            _logger.LogDebug("Subtitle Sync is not configured yet");
            return;
        }

        var users = _userManager.GetUsers().ToList();
        var seenPlaylists = new HashSet<Guid>();
        var work = new List<(Guid PlaylistId, string EntryId, MediaBrowser.Controller.Entities.BaseItem Item, string User)>();

        foreach (var user in users)
        {
            var playlists = _playlistManager.GetPlaylists(user.Id)
                .Where(p => string.Equals(p.Name, config.PlaylistName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (playlists.Count == 0 && config.CreatePlaylistsForUsers)
            {
                await _playlistManager.CreatePlaylist(new PlaylistCreationRequest
                {
                    Name = config.PlaylistName,
                    UserId = user.Id,
                    MediaType = MediaType.Video
                }).ConfigureAwait(false);
                _logger.LogInformation("Created playlist '{Playlist}' for {User}", config.PlaylistName, user.Username);
                continue;
            }

            foreach (var playlist in playlists.Where(p => seenPlaylists.Add(p.Id)))
            {
                foreach (var (child, item) in playlist.GetManageableItems())
                {
                    if (item is null || child.ItemId is null)
                    {
                        continue;
                    }

                    var owner = _userManager.GetUserById(playlist.OwnerUserId)?.Username ?? user.Username;
                    work.Add((playlist.Id, child.ItemId.Value.ToString("N", CultureInfo.InvariantCulture), item, owner));
                }
            }
        }

        for (var i = 0; i < work.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (playlistId, entryId, item, userName) = work[i];

            await _syncService.SyncAndWaitAsync(item, userName, cancellationToken).ConfigureAwait(false);

            if (config.RemoveFromPlaylistWhenDone)
            {
                try
                {
                    await _playlistManager.RemoveItemFromPlaylistAsync(playlistId.ToString("N", CultureInfo.InvariantCulture), [entryId]).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not remove {Item} from the request playlist", item.Name);
                }
            }

            progress.Report(100.0 * (i + 1) / work.Count);
        }

        progress.Report(100);
    }
}
