# Subtitle Sync for Jellyfin

Let **any Jellyfin user** ask for a subtitle re-sync, from **any Jellyfin app** (web, Android, TV, …), without giving them access to Bazarr.

Subtitles that run a few seconds early or late are annoying, but syncing *every* subtitle automatically is slow and sometimes makes things worse (silent films, foreign-language audio…). This plugin syncs **only what people actually report**:

1. A user notices the subtitles are off and adds the movie or episode to their playlist **"Subtitles out of sync"**.
2. Every 5 minutes the plugin picks up those items, finds them in [Bazarr](https://www.bazarr.media/) and asks Bazarr to re-time the external subtitle files (Bazarr uses [ffsubsync](https://github.com/smacke/ffsubsync)).
3. The item is removed from the playlist, Jellyfin re-reads the subtitles, and the result shows up in the plugin's settings page.

## Requirements

- Jellyfin **12.4+**
- Bazarr (tested with 1.6.2) with your movies/series coming from Radarr/Sonarr
- Subtitles stored as **external files** next to the video (embedded subtitles can't be synced)

## Installation

1. Jellyfin → **Dashboard → Plugins → Repositories → +** and add:
   ```
   https://raw.githubusercontent.com/Klaasvdb/jellyfin-plugin-subtitle-sync/main/manifest.json
   ```
2. **Catalog → Subtitle Sync → Install**, then restart Jellyfin.
3. **Dashboard → Plugins → Subtitle Sync**: fill in the Bazarr URL and API key, click *Save*, then *Test Bazarr connection*.

The playlist is created for every user the first time the task runs (you can turn that off and let users create it themselves; the name just has to match).

## Settings

| Setting | Default | |
|---|---|---|
| Bazarr URL / API key | – | URL as seen from the Jellyfin server |
| Playlist name | `Subtitles out of sync` | Translate it for your users if you like |
| Create this playlist for every user | on | |
| Remove items after processing | on | Otherwise the item would be synced again every 5 minutes |
| Languages | *(all)* | e.g. `nl,en` to only sync those |
| Maximum offset | 60 s | Passed to ffsubsync |
| Don't fix framerate / Golden-section search | on / off | ffsubsync options |

The check interval can be changed under **Dashboard → Scheduled Tasks → Subtitle Sync → Process subtitle sync requests**.

## How items are matched

- **Movies**: by video file name, then by IMDb id.
- **Episodes**: series by TVDB id, IMDb id or folder name; episode by file name, then season/episode number.

Paths don't need to be the same in Jellyfin and Bazarr (different Docker mounts are fine).

## API

| Endpoint | Who | |
|---|---|---|
| `POST /SubtitleSync/Items/{itemId}` | any signed-in user | Sync one item now (runs in the background) |
| `GET /SubtitleSync/History` | admins | Last 200 requests |
| `POST /SubtitleSync/Test` | admins | Test the Bazarr connection |

## Building

```
dotnet publish Jellyfin.Plugin.SubtitleSync/Jellyfin.Plugin.SubtitleSync.csproj -c Release -o out
```

Copy `out/Jellyfin.Plugin.SubtitleSync.dll` into `<jellyfin config>/plugins/SubtitleSync/` and restart Jellyfin.
Releases are built by GitHub Actions when a tag `v*` (e.g. `v1.0.0.0`) is pushed; `manifest.json` is updated automatically.

## License

MIT
