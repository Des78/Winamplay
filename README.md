# <img src="Winamplay/Assets/icon-256.png" width="40" align="top"> Winamplay

A compact, Winamp-style music player for Windows, built with WPF on .NET 9.
Supported formats: MP3, WAV, WMA, AAC/M4A, FLAC.

## Features

- **Now-playing display**: album art (embedded in the file, or `cover.jpg` / `folder.jpg` from the track's folder), large LCD-style time (click to toggle elapsed / remaining), scrolling title, artist and album, and bitrate, sample rate, channels, VBR and codec info
- **Transport controls**: previous, play, pause, stop, next, open, click/drag seek bar, volume with mute, shuffle, repeat (off / all / one)
- **Compact mode** (hide the playlist) and **always on top**
- **Playlist**: add files or whole folders (recursive), double-click or Enter to play, Delete to remove, load/save M3U/M3U8, per-track and total durations, drag & drop
- **ID3 tag editor** (MP3): View and Edit Mp3 ID3 tags and embedded cover art.
- **Library organization**: simple file-based media libray. Configure main folders and collections from the Library settings button. Main folders represent the main location of the music file (e.g. folders per Genre/Artist); collections are additional groupings (e.g. Moods, Best Songs, etc) that can be added on-top for each track, generating m3u playlist files, with the option of making a copy of the music file in the collection location.
- **Track assignment to Library**: use Assign for selected playlist tracks, `Alt+2`, or click the current track's location label. Choose a main folder, and assign collection memberships. 
- **Global media keys**: Play/Pause, Stop, Next and Previous work while the player is in the background. The player also appears in the Windows media flyout with title, artist and cover art
- **Keyboard**: `Z` `X` `C` `V` `B` = prev / play / pause / stop / next, `Space` play/pause, `←` `→` seek 5 s, `+` `−` volume, `S` shuffle, `R` repeat, `Ctrl+O` open, `Alt+2` assign selected tracks, `Alt+3` edit selected track tags
- **Mouse wheel** over the player changes the volume
- Remembers playlist, library locations, volume, modes and window position (`%APPDATA%\Winamplay`)

## Build & run

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download) on Windows 10/11.

```powershell
dotnet run --project Winamplay -c Release
```

## Standalone exe

```powershell
.\publish.ps1
```

This produces a self-contained, single-file `publish\Winamplay.exe` (~66 MB) that runs on any 64-bit Windows 10/11 PC without installing .NET.

## Project layout

| File | Purpose |
|---|---|
| `Winamplay/MainWindow.xaml(.cs)` | UI, playback control, playlist, settings |
| `Winamplay/AudioEngine.cs` | Playback engine on WPF's `MediaPlayer` (open, seek, volume, end/error events) |
| `Winamplay/TrackInfo.cs` | Format-neutral metadata (tags, cover art, duration, bitrate) for every supported format |
| `Winamplay/Mp3Info.cs` | Dependency-free ID3v1/v2 tag, cover-art and MPEG header reader |
| `Winamplay/Id3TagDocument.cs` | ID3 tag and embedded artwork reader/writer for the editor |
| `Winamplay/Id3TagEditorWindow.xaml(.cs)` | ID3 tag editor window and artwork controls |
| `Winamplay/LibraryLocationsWindow.cs` | Main-folder and collection configuration UI |
| `Winamplay/TrackAssignmentWindow.cs` | Per-track and multi-track location assignment UI |
| `Winamplay/LibraryLocation.cs` | Main-folder and collection settings model |
| `Winamplay/CollectionIndex.cs` | Reads/writes collection M3U membership files |
| `Winamplay/MediaKeys.cs` | Global media keys (hotkeys, keyboard-hook fallback, Windows media session) |
| `Winamplay/PlaylistItem.cs` | Playlist entry model |
| `Winamplay/PlaylistDragDrop.cs` | Playlist reordering and drop-at-position |
| `Winamplay/Assets/` | App icon. Regenerate with `tools/make-icon.ps1` |

