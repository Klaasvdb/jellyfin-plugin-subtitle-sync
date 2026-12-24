using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.SubtitleSync.Api;

/// <summary>
/// REST endpoints of the Subtitle Sync plugin.
/// </summary>
[ApiController]
[Route("SubtitleSync")]
[Authorize]
public class SubtitleSyncController : ControllerBase
{
    private readonly SubtitleSyncService _syncService;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;

    private static bool UndoEnabled => Plugin.Instance?.Configuration.ShowUndoButton != false;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtitleSyncController"/> class.
    /// </summary>
    /// <param name="syncService">Sync service.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userManager">User manager.</param>
    public SubtitleSyncController(SubtitleSyncService syncService, ILibraryManager libraryManager, IUserManager userManager)
    {
        _syncService = syncService;
        _libraryManager = libraryManager;
        _userManager = userManager;
    }

    /// <summary>
    /// Starts a subtitle sync for one movie or episode. Any signed-in user may call this.
    /// </summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <param name="subtitleStreamIndex">Index of the subtitle stream being watched (optional; all external subtitles if omitted).</param>
    /// <returns>The job to poll.</returns>
    [HttpPost("Items/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<SyncJob> RequestSync([FromRoute] Guid itemId, [FromQuery] int? subtitleStreamIndex)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return NotFound();
        }

        return Ok(_syncService.StartSync(item, subtitleStreamIndex, CurrentUserName()));
    }

    /// <summary>
    /// Tells whether the last sync of a subtitle can be undone.
    /// </summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <param name="subtitleStreamIndex">Subtitle stream index.</param>
    /// <returns>{ available, offsetSeconds }.</returns>
    [HttpGet("Items/{itemId}/Undo")]
    public ActionResult GetUndo([FromRoute] Guid itemId, [FromQuery] int subtitleStreamIndex)
    {
        var item = _libraryManager.GetItemById(itemId);
        var last = item is null || !UndoEnabled ? null : _syncService.GetUndoInfo(item, subtitleStreamIndex);
        return Ok(new { available = last is not null && Math.Abs(last.Scale - 1.0) < 0.001, offsetSeconds = last?.OffsetSeconds });
    }

    /// <summary>
    /// Undoes the last sync of a subtitle.
    /// </summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <param name="subtitleStreamIndex">Subtitle stream index.</param>
    /// <returns>The job to poll.</returns>
    [HttpPost("Items/{itemId}/Undo")]
    public ActionResult<SyncJob> Undo([FromRoute] Guid itemId, [FromQuery] int subtitleStreamIndex)
    {
        if (!UndoEnabled)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return NotFound();
        }

        return Ok(_syncService.StartUndo(item, subtitleStreamIndex, CurrentUserName()));
    }

    /// <summary>
    /// Gets the state of a sync job.
    /// </summary>
    /// <param name="jobId">Job id.</param>
    /// <returns>The job.</returns>
    [HttpGet("Jobs/{jobId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<SyncJob> GetJob([FromRoute] Guid jobId)
    {
        var job = _syncService.GetJob(jobId);
        return job is null ? NotFound() : Ok(job);
    }

    /// <summary>
    /// Gets the recent requests (admins only).
    /// </summary>
    /// <returns>The history.</returns>
    [HttpGet("History")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult History() => Ok(_syncService.History);

    /// <summary>
    /// Tests the Bazarr connection with the saved settings (admins only).
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Bazarr version or error.</returns>
    [HttpPost("Test")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult> Test(CancellationToken cancellationToken)
    {
        try
        {
            _syncService.Bazarr.ClearCache();
            var version = await _syncService.Bazarr.TestAsync(cancellationToken).ConfigureAwait(false);
            return Ok(new { ok = true, message = "Connected to Bazarr " + version });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Ok(new { ok = false, message = ex.Message });
        }
    }

    /// <summary>
    /// The script that adds the sync button to the web player.
    /// </summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("ClientScript")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult ClientScript()
    {
        if (Plugin.Instance?.Configuration.ShowPlayerButton == false)
        {
            return Content("/* Subtitle Sync: player button disabled */", "application/javascript");
        }

        var stream = typeof(Plugin).Assembly.GetManifestResourceStream("Jellyfin.Plugin.SubtitleSync.Web.subtitleSync.js");
        if (stream is null)
        {
            return NotFound();
        }

        using var reader = new StreamReader(stream);
        return Content(reader.ReadToEnd(), "application/javascript");
    }

    private string CurrentUserName()
    {
        var claim = User.Claims.FirstOrDefault(c => c.Type == "Jellyfin-UserId")?.Value;
        if (Guid.TryParse(claim, out var id))
        {
            return _userManager.GetUserById(id)?.Username ?? "?";
        }

        return "?";
    }
}
