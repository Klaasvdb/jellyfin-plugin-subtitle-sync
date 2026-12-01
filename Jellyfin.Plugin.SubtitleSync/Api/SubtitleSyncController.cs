using System;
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
    /// Requests a subtitle sync for one movie or episode. Any signed-in user may call this.
    /// The sync runs in the background; see the history for the result.
    /// </summary>
    /// <param name="itemId">Jellyfin item id.</param>
    /// <returns>202 when queued.</returns>
    [HttpPost("Items/{itemId}")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult RequestSync([FromRoute] Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return NotFound();
        }

        var userName = CurrentUserName();
        _ = Task.Run(() => _syncService.SyncItemAsync(item, userName, CancellationToken.None), CancellationToken.None);
        return Accepted();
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
