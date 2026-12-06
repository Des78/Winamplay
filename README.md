# <img src="Winamplay/Assets/icon-256.png" width="40" align="top"> Winamplay

A compact, Winamp-style MP3 player for Windows, built with WPF on .NET 9. No third-party packages.

## Features

- **Now-playing display**: album art (embedded ID3 picture, or `cover.jpg` / `folder.jpg` from the track's folder), large LCD-style time (click to toggle elapsed / remaining), scrolling title, artist and album, and bitrate, sample rate, stereo/mono and VBR info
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
| `Winamplay/MainWindow.xaml(.cs)` | UI, playback, playlist, settings |
| `Winamplay/Mp3Info.cs` | Dependency-free ID3v1/v2 tag, cover-art and MPEG header reader |
| `Winamplay/MediaKeys.cs` | Global media keys (hotkeys, keyboard-hook fallback, Windows media session) |
| `Winamplay/PlaylistItem.cs` | Playlist entry model |
| `Winamplay/PlaylistDragDrop.cs` | Playlist reordering and drop-at-position |
| `Winamplay/Assets/` | App icon. Regenerate with `tools/make-icon.ps1` |
