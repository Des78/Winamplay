# <img src="Winamplay/Assets/icon-256.png" width="40" align="top"> Winamplay

A compact, Winamp-style music player for Windows, built with WPF on .NET 9.

## Supported formats

| Format | Extensions | Decoder | Tags & cover art |
|---|---|---|---|
| MP3 | `.mp3` | NAudio | Built-in ID3v1/v2 reader |
| FLAC | `.flac` | Windows Media Foundation | Built-in Vorbis comment / PICTURE reader |
| Ogg Vorbis | `.ogg`, `.oga` | NVorbis (no codec install needed) | Vorbis comments, `METADATA_BLOCK_PICTURE` |
| AAC / ALAC in MP4 | `.m4a` | Windows Media Foundation | Windows property system |
| AAC (ADTS) | `.aac` | Windows Media Foundation | Windows property system, leading ID3 tag |
| WAV | `.wav` | NAudio | Windows property system, ID3 chunk |
| WMA | `.wma` | Windows Media Foundation | Windows property system |

Files that can't be decoded are skipped, with a note in the status bar.

## Features

- **Now-playing display**: album art (embedded in the file, or `cover.jpg` / `folder.jpg` from the track's folder), large LCD-style time (click to toggle elapsed / remaining), scrolling title, artist and album, and bitrate, sample rate, channels, VBR and codec info
- **Transport controls**: previous, play, pause, stop, next, open, click/drag seek bar, volume with mute, shuffle, repeat (off / all / one)
- **Playlist**: add files or whole folders (recursive), double-click or Enter to play, Delete to remove, load/save M3U/M3U8, per-track and total durations
- **Playlist drag & drop**: drag tracks up/down to reorder (multi-selection with Ctrl/Shift works too), and drop files or folders from Explorer at the exact position you want. A green line marks where they'll land
- **Compact mode** (hide the playlist) and **always on top**
- **Global media keys**: Play/Pause, Stop, Next and Previous work while the player is in the background. The player also appears in the Windows media flyout with title, artist and cover art
- **Mouse wheel** over the player changes the volume
- **Keyboard**: `Z` `X` `C` `V` `B` = prev / play / pause / stop / next, `Space` play/pause, `←` `→` seek 5 s, `+` `−` volume, `S` shuffle, `R` repeat, `Ctrl+O` open
- Remembers playlist, volume, modes and window position (`%APPDATA%\Winamplay`)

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
| `Winamplay/AudioEngine.cs` | NAudio-based playback engine (decoder selection, seek, volume, end/error events) |
| `Winamplay/TrackInfo.cs` | Format-neutral metadata (tags, cover art, duration, bitrate) for every supported format |
| `Winamplay/Mp3Info.cs` | Dependency-free ID3v1/v2 tag, cover-art and MPEG header reader |
| `Winamplay/MediaKeys.cs` | Global media keys (hotkeys, keyboard-hook fallback, Windows media session) |
| `Winamplay/PlaylistItem.cs` | Playlist entry model |
| `Winamplay/PlaylistDragDrop.cs` | Playlist reordering and drop-at-position |
| `Winamplay/Assets/` | App icon. Regenerate with `tools/make-icon.ps1` |

## Third-party libraries

- [NAudio](https://github.com/naudio/NAudio) (MIT): audio output and decoding
- [NAudio.Vorbis](https://github.com/naudio/Vorbis) / [NVorbis](https://github.com/NVorbis/NVorbis) (MIT): Ogg Vorbis decoding
