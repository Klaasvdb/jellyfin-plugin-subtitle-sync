# Subtitle Sync for Jellyfin

A **sync option in the Jellyfin player**: when the subtitles run early or late, the viewer picks *Sync subtitles* in the player's settings menu and the subtitle they are watching gets re-timed on the spot by [Bazarr](https://www.bazarr.media/) ([ffsubsync](https://github.com/smacke/ffsubsync)), with a **progress bar** in the player. No Bazarr access needed for your users.

Syncing *every* subtitle automatically is slow and sometimes makes things worse (silent films, foreign-language audio…). This plugin only syncs what people actually notice.

How it works:

1. The plugin adds **Sync subtitles** (🔄) to the player's settings menu (the gear ⚙️ button) in the web player.
2. The viewer opens the gear menu and picks it. The plugin finds the movie/episode in Bazarr and asks Bazarr to sync **the subtitle that is currently selected**.
3. A progress bar shows Bazarr's real progress; when it's done the player reloads the subtitle and shows how much it was shifted (e.g. `NL: shifted -2.4 s`).

Safety nets:

- **Undo**: after a sync, the gear menu also shows **Undo subtitle sync**, which shifts the subtitle back by the same amount (via Bazarr's `shift_offset`). Only offset-only syncs can be undone (not ones where ffsubsync also changed the framerate).
- **Incomplete subtitles are refused**: a subtitle with far fewer lines than the runtime needs (e.g. a "forced"/signs-only file with 48 lines for a 2.5 h film) can't be aligned – ffsubsync would return a random offset – so the plugin says so instead of syncing.
- If ffsubsync fails, the file is left untouched and the viewer is told.

Note: ffsubsync applies **one offset to the whole file** (plus an optional framerate correction). It can't fix a subtitle made for a different cut of the film.

For apps that don't use the web player (e.g. Android TV), there is an optional **playlist mode**: users add the item to a playlist (default *"Subtitles out of sync"*) and a scheduled task syncs it within 5 minutes.

## Requirements

- Jellyfin **12.4+**
- Bazarr (tested with 1.6.2) with your movies/series coming from Radarr/Sonarr
- Subtitles stored as **external files** next to the video (embedded subtitles can't be synced)
- The [File Transformation](https://github.com/IAmParadox27/jellyfin-plugin-file-transformation) plugin, for the player button
- The button works in clients that use the Jellyfin web player (browser, Jellyfin Media Player, Android/iOS app). Native TV apps can use playlist mode.

## Installation

1. Jellyfin → **Dashboard → Plugins → Repositories → +** and add:
   ```
   https://raw.githubusercontent.com/Klaasvdb/jellyfin-plugin-subtitle-sync/main/manifest.json
   ```
2. **Catalog → Subtitle Sync → Install**, then restart Jellyfin.
3. **Dashboard → Plugins → Subtitle Sync**: fill in the Bazarr URL and API key, click *Save*, then *Test Bazarr connection*.

Reload Jellyfin in your browser: open a video, click the gear ⚙️ and you'll find **Sync subtitles** at the bottom of the menu.

## Settings

| Setting | Default | |
|---|---|---|
| Bazarr URL / API key | – | URL as seen from the Jellyfin server |
| Show the sync button in the web player | on | |
| Show "Undo subtitle sync" after a sync | on | Undo shifts the whole subtitle back by the offset of the last sync. Turn off if Bazarr syncs with a tool that can shift parts by different amounts, such as LAPSE |
| Playlist requests | off | Playlist mode for apps without the button |
| Playlist name | `Subtitles out of sync` | Translate it for your users if you like |
| Create this playlist for every user | off | |
| Remove items after processing | on | Otherwise the item would be synced again every 5 minutes |
| Languages | *(all)* | e.g. `nl,en` to only sync those |
| Maximum offset | 60 s | Passed to ffsubsync |
| Don't fix framerate / Golden-section search | off / off | ffsubsync options (framerate correction fixes subtitles that drift, e.g. 25 vs 23.976 fps) |

The check interval can be changed under **Dashboard → Scheduled Tasks → Subtitle Sync → Process subtitle sync requests**.

## How items are matched

- **Movies**: by video file name, then by IMDb id.
- **Episodes**: series by TVDB id, IMDb id or folder name; episode by file name, then season/episode number.

Paths don't need to be the same in Jellyfin and Bazarr (different Docker mounts are fine).

## API

| Endpoint | Who | |
|---|---|---|
| `POST /SubtitleSync/Items/{itemId}?subtitleStreamIndex=N` | any signed-in user | Start a sync (one subtitle, or all external ones if no index); returns a job |
| `GET`/`POST /SubtitleSync/Items/{itemId}/Undo?subtitleStreamIndex=N` | any signed-in user | Can the last sync be undone? / Undo it |
| `GET /SubtitleSync/Jobs/{jobId}` | any signed-in user | Job state and progress (0–100) |
| `GET /SubtitleSync/ClientScript` | anyone | The player script |
| `GET /SubtitleSync/History` | admins | Recent requests |
| `POST /SubtitleSync/Test` | admins | Test the Bazarr connection |

## Building

```
dotnet publish Jellyfin.Plugin.SubtitleSync/Jellyfin.Plugin.SubtitleSync.csproj -c Release -o out
```

Copy `out/Jellyfin.Plugin.SubtitleSync.dll` into `<jellyfin config>/plugins/SubtitleSync/` and restart Jellyfin.
Releases are built by GitHub Actions when a tag `v*` (e.g. `v1.0.0.0`) is pushed; `manifest.json` is updated automatically.

## License

MIT
