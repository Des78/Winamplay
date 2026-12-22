using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Winamplay;

public enum RepeatMode { Off, All, One }

public partial class MainWindow : Window
{
    static readonly string[] AudioExtensions = TrackInfoReader.SupportedExtensions;
    static readonly string AudioPattern = string.Join(";", AudioExtensions.Select(e => "*" + e));
    static readonly string[] PlaylistExtensions = { ".m3u", ".m3u8" };
    static readonly string[] CoverNames = { "cover", "folder", "front", "album", "albumart" };
    static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png" };

    static readonly string DataDir =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Winamplay");
    static readonly string StatePlaylist = System.IO.Path.Combine(DataDir, "playlist.m3u8");
    static readonly string SettingsFile = System.IO.Path.Combine(DataDir, "settings.ini");

    readonly AudioEngine _player = new();
    readonly ObservableCollection<PlaylistItem> _playlist = new();
    readonly DispatcherTimer _positionTimer;
    readonly DispatcherTimer _marqueeTimer;
    readonly Random _rng = new();
    readonly DispatcherTimer _statusNoteTimer;

    PlaylistItem? _current;
    bool _isPlaying;
    bool _isPaused;
    bool _seekDragging;
    bool _updatingSeek;
    bool _showRemaining;
    bool _shuffle;
    RepeatMode _repeat = RepeatMode.All;
    double _expandedHeight = 580;
    double _volumeBeforeMute = 70;
    double _marqueeOffset;
    bool _marqueeScrolling;
    int _consecutiveFailures;
    int _blinkTick;
    TimeSpan? _resumePositionAfterMove;
    TimeSpan? _tagEditorResumePosition;
    bool _tagEditorResumePaused;

    public MainWindow()
    {
        InitializeComponent();

        PlaylistBox.ItemsSource = _playlist;
        _playlist.CollectionChanged += Playlist_CollectionChanged;

        _player.MediaOpened += Player_MediaOpened;
        _player.MediaEnded += Player_MediaEnded;

        _statusNoteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _statusNoteTimer.Tick += (_, _) => { _statusNoteTimer.Stop(); UpdateStatus(); };
        _player.MediaFailed += Player_MediaFailed;

        _positionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _positionTimer.Tick += PositionTimer_Tick;
        _positionTimer.Start();

        _marqueeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _marqueeTimer.Tick += MarqueeTimer_Tick;

        _osdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _osdTimer.Tick += (_, _) => { _osdTimer.Stop(); LayoutMarquee(); };

        SourceInitialized += (_, _) =>
        {
            _mediaKeys = new MediaKeys(new WindowInteropHelper(this).Handle, OnMediaKey);
            StatusText.ToolTip = "Media keys:\n" + _mediaKeys.Diagnostics;
        };
    }

    readonly DispatcherTimer _osdTimer;
    MediaKeys? _mediaKeys;
    List<LibraryLocation> _mainFolders = new();
    List<LibraryLocation> _collections = new();
    readonly Dictionary<string, HashSet<string>> _collectionMembers = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _dirtyCollectionIndexes = new(StringComparer.OrdinalIgnoreCase);

    void Library_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new LibraryLocationsWindow(_mainFolders, _collections) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            _mainFolders = dialog.MainFolders;
            _collections = dialog.Collections.Select(x => { x.IsCollection = true; return x; }).ToList();
            LoadCollectionIndexes(); SaveSettings();
        }
    }

    void LoadCollectionIndexes()
    {
        _collectionMembers.Clear();
        foreach (var c in _collections) try { _collectionMembers[c.Folder] = CollectionIndex.Read(c); } catch { _collectionMembers[c.Folder] = new(StringComparer.OrdinalIgnoreCase); }
    }

    async void Assign_Click(object sender, RoutedEventArgs e)
    {
        var items = PlaylistBox.SelectedItems.Cast<PlaylistItem>().ToList();
        if (items.Count == 0) { MessageBox.Show(this, "Select a track first."); return; }
        var win = CreateAssignmentWindow(items[0], items);
        if (win.ShowDialog() != true) return;
        foreach (var item in items) await ApplyAssignmentAsync(item, win);
        FlushCollectionIndexes();
    }

    async void AssignCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) { MessageBox.Show(this, "No track is playing."); return; }
        var win = CreateAssignmentWindow(_current);
        if (win.ShowDialog() == true) { await ApplyAssignmentAsync(_current, win); FlushCollectionIndexes(); }
    }

    async void PlaylistMenu_Assign_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PlaylistItem item }) return;
        var items = PlaylistBox.SelectedItems.Cast<PlaylistItem>().ToList();
        if (!items.Contains(item))
        {
            PlaylistBox.SelectedItems.Clear();
            PlaylistBox.SelectedItem = item;
            items = new List<PlaylistItem> { item };
        }
        var win = CreateAssignmentWindow(item, items);
        if (win.ShowDialog() != true) return;
        foreach (var selected in items) await ApplyAssignmentAsync(selected, win);
        FlushCollectionIndexes();
    }

    TrackAssignmentWindow CreateAssignmentWindow(PlaylistItem item, IReadOnlyList<PlaylistItem>? batch = null)
    {
        LoadCollectionIndexes();
        bool Has(PlaylistItem track, LibraryLocation c) => _collectionMembers.GetValueOrDefault(c.Folder)?.Any(p => SamePath(p, track.Path) || SamePath(p, CollectionCopyPath(c, track.Path, ArtistForFolder(track)))) == true;
        var tracks = batch ?? new[] { item };
        var known = _collections.Where(c => tracks.All(t => Has(t, c))).Select(c => c.Folder).ToList();
        var mixed = _collections.Where(c => tracks.Any(t => Has(t, c)) && tracks.Any(t => !Has(t, c))).Select(c => c.Folder).ToList();
        var currentMain = _mainFolders.Where(x => IsUnder(item.Path, x.Folder)).OrderByDescending(x => x.Folder.Length).FirstOrDefault()?.Folder ?? "";
        var fromLocationName = _mainFolders.Where(x => IsUnder(item.Path, x.Folder)).OrderByDescending(x => x.Folder.Length).FirstOrDefault()?.Name;
        bool? currentArtistSubfolder = null;
        if (!string.IsNullOrEmpty(currentMain))
        {
            var relative = Path.GetRelativePath(currentMain, item.Path);
            currentArtistSubfolder = !string.IsNullOrEmpty(Path.GetDirectoryName(relative));
        }
        if (currentArtistSubfolder != true && ArtistForFolder(item) is { Length: > 0 } artistName)
        {
            foreach (var folder in _mainFolders)
            {
                if (!string.IsNullOrEmpty(currentMain) && SamePath(folder.Folder, currentMain)) continue;
                var existingMode = ExistingArtistFolderMode(folder, artistName);
                if (existingMode == null) continue;
                currentMain = folder.Folder;
                currentArtistSubfolder = existingMode.Value;
                break;
            }
        }
        return new TrackAssignmentWindow(_mainFolders, _collections, currentMain, known, currentArtistSubfolder, mixed, fromLocationName) { Owner = this };
    }

    async Task ApplyAssignmentAsync(PlaylistItem item, TrackAssignmentWindow win)
    {
        try
        {
            var oldPath = item.Path; var wasCurrent = item == _current && (_isPlaying || _isPaused);
            var resumePosition = wasCurrent ? _player.Position : TimeSpan.Zero;
            var main = win.MainLocation!;
            var folderArtist = ArtistForFolder(item);
            var destDir = Path.Combine(main.Folder, win.ArtistSubfolder ? SafeFolder(folderArtist) : "");
            var dest = Path.Combine(destDir, Path.GetFileName(oldPath));
            var mainChanged = !SamePath(oldPath, dest);
            if (mainChanged)
            {
                Directory.CreateDirectory(destDir);
                if (File.Exists(dest) && MessageBox.Show(this, $"Overwrite existing file?\n{dest}", "Confirm overwrite", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                if (wasCurrent) { Stop(); _player.Close(); }
                await Task.Run(() => { if (File.Exists(dest)) File.Delete(dest); try { File.Move(oldPath, dest); } catch (IOException) { File.Copy(oldPath, dest, true); File.Delete(oldPath); } });
                item.UpdatePath(dest);
            }
            var states = win.CollectionStates;
            foreach (var c in _collections)
            {
                var state = states.GetValueOrDefault(c.Folder);
                var members = _collectionMembers.GetValueOrDefault(c.Folder) ?? new(StringComparer.OrdinalIgnoreCase);
                var target = Path.Combine(c.Folder, c.GroupByArtist ? SafeFolder(folderArtist) : "", Path.GetFileName(dest));
                var matching = members.Where(x => SamePath(x, oldPath) || SamePath(x, dest) || SamePath(x, target)).ToList();
                var changed = false;
                if (state == null)
                {
                    // Neutral preserves membership, but a moved main file still needs its index path updated.
                    if (mainChanged && matching.Count > 0 && (matching.Count != 1 || !SamePath(matching[0], dest)))
                    {
                        members.RemoveWhere(x => SamePath(x, oldPath) || SamePath(x, dest) || SamePath(x, target));
                        members.Add(dest); changed = true;
                    }
                    if (changed) { _collectionMembers[c.Folder] = members; _dirtyCollectionIndexes.Add(c.Folder); }
                    continue;
                }
                if (state == true)
                {
                    if (matching.Count > 0)
                    {
                        if (matching.Count != 1 || !SamePath(matching[0], dest))
                        {
                            members.RemoveWhere(x => SamePath(x, oldPath) || SamePath(x, dest) || SamePath(x, target));
                            members.Add(dest); changed = true;
                        }
                    }
                    else
                    {
                        if (c.CopyFiles)
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            if (File.Exists(target) && MessageBox.Show(this, $"Overwrite existing file?\n{target}", "Confirm overwrite", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) continue;
                            await Task.Run(() => File.Copy(dest, target, true));
                        }
                        members.Add(dest); changed = true;
                    }
                }
                else if (matching.Count > 0)
                {
                    if (c.CopyFiles && File.Exists(target)) File.Delete(target);
                    members.RemoveWhere(x => SamePath(x, oldPath) || SamePath(x, dest) || SamePath(x, target)); changed = true;
                }
                if (changed) { _collectionMembers[c.Folder] = members; _dirtyCollectionIndexes.Add(c.Folder); }
            }
            if (wasCurrent && mainChanged) { _resumePositionAfterMove = resumePosition; PlayIndex(_playlist.IndexOf(item)); }
            StatusText.Text = "Track locations updated";
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Assign track", MessageBoxButton.OK, MessageBoxImage.Error); }
    }
    void FlushCollectionIndexes()
    {
        foreach (var folder in _dirtyCollectionIndexes.ToList())
        {
            var c = _collections.FirstOrDefault(x => SamePath(x.Folder, folder));
            if (c == null) continue;
            try { CollectionIndex.Write(c, _collectionMembers[folder]); _dirtyCollectionIndexes.Remove(folder); }
            catch (Exception ex) { MessageBox.Show(this, $"Could not update {c.Name} playlist: {ex.Message}", "Collection playlist", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }
    static string SafeFolder(string? value) { var s = string.IsNullOrWhiteSpace(value) ? "Unknown Artist" : value.Trim(); foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s; }
    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    void OnMediaKey(MediaKey key)
    {
        switch (key)
        {
            case MediaKey.PlayPause: TogglePlayPause(); break;
            case MediaKey.Play: if (!_isPlaying || _isPaused) Play(); break;
            case MediaKey.Pause: if (_isPlaying && !_isPaused) Pause(); break;
            case MediaKey.Stop: Stop(); break;
            case MediaKey.Next: Next(auto: false); break;
            case MediaKey.Previous: Previous(); break;
        }
    }

    void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Wheel over the playlist scrolls it; anywhere else changes the volume.
        if (PlaylistPanel.IsVisible && PlaylistPanel.IsMouseOver) return;
        VolumeSlider.Value = Math.Clamp(Math.Round(VolumeSlider.Value + e.Delta / 120.0 * 5), 0, 100);
        ShowOsd($"VOLUME {VolumeSlider.Value:0}%");
        e.Handled = true;
    }

    /// <summary>Briefly shows a message in the title scroller, then restores the title.</summary>
    void ShowOsd(string text)
    {
        _marqueeTimer.Stop();
        _marqueeScrolling = false;
        Canvas.SetLeft(MarqueePanel, 0);
        MarqueeA.Text = text;
        MarqueeB.Visibility = Visibility.Collapsed;
        _osdTimer.Stop();
        _osdTimer.Start();
    }

    // ===================================================================
    // Startup / shutdown
    // ===================================================================

    void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AudioEngine.CleanUpTempFiles();
        LoadSettings();

        var args = Environment.GetCommandLineArgs().Skip(1).Where(a => File.Exists(a) || Directory.Exists(a)).ToList();
        if (args.Count > 0)
        {
            int first = _playlist.Count;
            AddPaths(args);
            if (_playlist.Count > first) PlayIndex(first);
        }

        UpdateTransportUi();
        UpdateStatus();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { SaveSettings(); } catch { /* best effort */ }
        _mediaKeys?.Dispose();
        _player.Close();
    }

    void Window_StateChanged(object? sender, EventArgs e)
    {
        // Borderless window: keep it a compact floating player, no maximize.
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
    }

    // ===================================================================
    // Playback
    // ===================================================================

    void PlayIndex(int index)
    {
        if (index < 0 || index >= _playlist.Count) return;
        var item = _playlist[index];

        if (_current != null) _current.IsCurrent = false;
        _current = item;
        item.IsCurrent = true;
        PlaylistBox.SelectedItem = item;
        PlaylistBox.ScrollIntoView(item);

        if (!_player.Open(item.Path, out var error))
        {
            HandlePlaybackFailure(error);
            return;
        }
        _player.Volume = VolumeSlider.Value / 100.0;
        _player.Play();
        _isPlaying = true;
        _isPaused = false;
        UpdateTransportUi();

        // Show what we know right away; tags and cover art (which may need Windows'
        // metadata service) fill in when ready without blocking the UI.
        var basic = new TrackInfo
        {
            Duration = item.Duration,
            Codec = System.IO.Path.GetExtension(item.Path).TrimStart('.').ToUpperInvariant(),
        };
        ShowNowPlaying(item, basic);
        _ = LoadNowPlayingDetailsAsync(item, ++_nowPlayingToken);
    }

    int _nowPlayingToken;

    async Task LoadNowPlayingDetailsAsync(PlaylistItem item, int token)
    {
        var info = await Task.Run(() => TrackInfoReader.Read(item.Path, includePicture: true));
        if (token != _nowPlayingToken || _current != item) return; // another track started meanwhile

        if (_player.Duration is { } d && d > TimeSpan.Zero) info.Duration = d; // the decoder knows best
        item.Apply(info);
        ShowNowPlaying(item, info);
        UpdateStatus();
    }

    void Play()
    {
        if (_isPaused && _current != null)
        {
            _player.Play();
            _isPaused = false;
            _isPlaying = true;
            UpdateTransportUi();
            return;
        }

        if (_playlist.Count == 0)
        {
            OpenFiles(play: true);
            return;
        }

        // Prefer the selected track if it isn't the current one, otherwise (re)start current.
        if (PlaylistBox.SelectedItem is PlaylistItem sel && sel != _current)
            PlayIndex(_playlist.IndexOf(sel));
        else if (_current != null && _playlist.Contains(_current))
            PlayIndex(_playlist.IndexOf(_current));
        else
            PlayIndex(0);
    }

    void Pause()
    {
        if (_isPlaying && !_isPaused)
        {
            _player.Pause();
            _isPaused = true;
        }
        else if (_isPaused)
        {
            _player.Play();
            _isPaused = false;
        }
        UpdateTransportUi();
    }

    void TogglePlayPause()
    {
        if (_isPlaying || _isPaused) Pause();
        else Play();
    }

    void Stop()
    {
        _player.Stop();
        _isPlaying = false;
        _isPaused = false;
        UpdateTransportUi();
        UpdatePositionUi();
    }

    void Next(bool auto)
    {
        if (_playlist.Count == 0) return;
        int cur = _current != null ? _playlist.IndexOf(_current) : -1;
        int idx;

        if (_shuffle && _playlist.Count > 1)
        {
            do idx = _rng.Next(_playlist.Count); while (idx == cur);
        }
        else
        {
            idx = cur + 1;
            if (idx >= _playlist.Count)
            {
                if (auto && _repeat == RepeatMode.Off) { Stop(); _player.Position = TimeSpan.Zero; return; }
                idx = 0;
            }
        }
        PlayIndex(idx);
    }

    void Previous()
    {
        if (_playlist.Count == 0) return;
        if (_current != null && (_isPlaying || _isPaused) && _player.Position.TotalSeconds > 3)
        {
            _player.Position = TimeSpan.Zero;
            return;
        }
        int cur = _current != null ? _playlist.IndexOf(_current) : 0;
        int idx = cur - 1;
        if (idx < 0) idx = _playlist.Count - 1;
        PlayIndex(idx);
    }

    void SeekBy(double seconds)
    {
        if (_current == null || !(_isPlaying || _isPaused)) return;
        var target = _player.Position + TimeSpan.FromSeconds(seconds);
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        var dur = CurrentDuration();
        if (dur > TimeSpan.Zero && target > dur) target = dur - TimeSpan.FromMilliseconds(200);
        _player.Position = target;
        UpdatePositionUi();
    }

    TimeSpan CurrentDuration()
    {
        if (_player.Duration is { } d && d > TimeSpan.Zero) return d;
        return _current?.Duration ?? TimeSpan.Zero;
    }

    void Player_MediaOpened(object? sender, EventArgs e)
    {
        _consecutiveFailures = 0; // a file decoded, so the playlist isn't all unplayable
        if (_tagEditorResumePosition is { } resume)
        {
            _tagEditorResumePosition = null;
            _player.Position = resume;
            if (_tagEditorResumePaused) _player.Pause();
        }
        if (_current != null && _player.Duration is { } d && d > TimeSpan.Zero)
        {
            _current.Duration = d;
            if (_resumePositionAfterMove is { } moveResumePosition)
            {
                _player.Position = moveResumePosition < d ? moveResumePosition : TimeSpan.Zero;
                _resumePositionAfterMove = null;
            }
            UpdatePositionUi();
            UpdateStatus();
        }
    }

    void Player_MediaEnded(object? sender, EventArgs e)
    {
        if (_repeat == RepeatMode.One && _current != null)
        {
            _player.Position = TimeSpan.Zero;
            _player.Play();
            return;
        }
        Next(auto: true);
    }

    void Player_MediaFailed(object? sender, Exception ex)
    {
        _tagEditorResumePosition = null;
        _tagEditorResumePaused = false;
        HandlePlaybackFailure(ex.Message);
    }

    /// <summary>Skips a track that can't be played (unless every track has failed) and says why.</summary>
    void HandlePlaybackFailure(string? reason)
    {
        var name = _current != null ? System.IO.Path.GetFileName(_current.Path) : "file";
        _isPlaying = false;
        _isPaused = false;
        _consecutiveFailures++;
        if (_consecutiveFailures < _playlist.Count)
            Next(auto: true);
        else
            Stop();
        UpdateTransportUi();

        // Shown after Next() so the status refresh of the next track doesn't hide it.
        StatusText.Text = $"Skipped {name} (unsupported or damaged file)";
        System.Diagnostics.Debug.WriteLine($"Playback failed for {name}: {reason}");
        _statusNoteTimer.Stop();
        _statusNoteTimer.Start();
    }

    // ===================================================================
    // Display
    // ===================================================================

    void ShowNowPlaying(PlaylistItem item, TrackInfo info)
    {
        int number = _playlist.IndexOf(item) + 1;
        SetMarquee($"{number}. {item.Display}" + (item.Duration is { } d ? $" ({FormatTime(d)})" : ""));

        AlbumText.Text = string.Join("  ·  ",
            new[] { info.Artist, info.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var root = _mainFolders.FirstOrDefault(x => IsUnder(item.Path, x.Folder));
        var tags = _collections.Where(c => _collectionMembers.GetValueOrDefault(c.Folder)?.Any(p => SamePath(p, item.Path) || SamePath(p, CollectionCopyPath(c, item.Path, ArtistForFolder(item)))) == true).Select(c => c.Name);
        LocationButton.Content = string.Join("  ·  ", new[] { root?.Name }.Where(x => !string.IsNullOrWhiteSpace(x)).Concat(tags));
        if (string.IsNullOrWhiteSpace(LocationButton.Content?.ToString())) LocationButton.Content = "Set locations";

        KbpsText.Text = info.IsVbr ? "VBR" : info.Bitrate > 0 ? info.Bitrate.ToString(CultureInfo.InvariantCulture) : "---";
        KhzText.Text = info.SampleRate > 0 ? (info.SampleRate / 1000).ToString(CultureInfo.InvariantCulture) : "--";
        var channels = info.Channels switch { 0 => "", 1 => "mono", 2 => "stereo", var n => $"{n}ch" };
        ChannelText.Text = string.Join("  ", new[] { channels, info.Codec }.Where(s => s.Length > 0));

        var bytes = info.Picture ?? FindFolderCover(item.Path);
        var img = bytes != null ? LoadImage(bytes) : null;
        _mediaKeys?.UpdateTrack(item.Title, info.Artist, info.Album, bytes);
        AlbumArt.Source = img;
        ArtPlaceholder.Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;

        Title = $"{item.Display} - Winamplay";
    }

    static bool IsUnder(string file, string folder) => !string.IsNullOrWhiteSpace(folder) && Path.GetFullPath(file).StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    static string? ArtistForFolder(PlaylistItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.AlbumArtist)) return item.AlbumArtist.Trim();
        if (!string.IsNullOrWhiteSpace(item.Artist)) return item.Artist.Trim();
        var title = Path.GetFileNameWithoutExtension(item.Path);
        var separator = title.IndexOf('-');
        return separator > 0 ? title[..separator].Trim() : null;
    }
    static bool? ExistingArtistFolderMode(LibraryLocation location, string artist)
    {
        try
        {
            if (Directory.Exists(Path.Combine(location.Folder, SafeFolder(artist)))) return true;
            var foundAtRoot = Directory.EnumerateFiles(location.Folder, "*", SearchOption.TopDirectoryOnly)
                .Where(IsAudioFile)
                .Any(path =>
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    return name.StartsWith(artist, StringComparison.OrdinalIgnoreCase)
                        && (name.Length == artist.Length || name[artist.Length] is ' ' or '-' or '_');
                });
            return foundAtRoot ? false : null;
        }
        catch { return null; }
    }
    static string CollectionCopyPath(LibraryLocation c, string mainPath, string? artist) => Path.Combine(c.Folder, c.GroupByArtist ? SafeFolder(artist) : "", Path.GetFileName(mainPath));

    static byte[]? FindFolderCover(string audioPath)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(audioPath);
            if (dir == null) return null;
            foreach (var name in CoverNames)
                foreach (var ext in ImageExtensions)
                {
                    var p = System.IO.Path.Combine(dir, name + ext);
                    if (File.Exists(p)) return File.ReadAllBytes(p);
                }
        }
        catch { }
        return null;
    }

    static BitmapImage? LoadImage(byte[] bytes)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 320;
            bi.StreamSource = new MemoryStream(bytes);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    void UpdateTransportUi()
    {
        StateGlyph.Text = _isPaused ? "" : _isPlaying ? "" : "";
        TimeText.Opacity = 1;
        _mediaKeys?.UpdateState(_isPlaying, _isPaused, _current != null);

        ShuffleButton.Foreground = _shuffle ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0x6B, 0x70, 0x7C));
        RepeatButton.Content = _repeat == RepeatMode.One ? "" : "";
        RepeatButton.Foreground = _repeat == RepeatMode.Off ? new SolidColorBrush(Color.FromRgb(0x6B, 0x70, 0x7C)) : (Brush)FindResource("Accent");
        RepeatButton.ToolTip = _repeat switch
        {
            RepeatMode.Off => "Repeat: off (R)",
            RepeatMode.All => "Repeat: all (R)",
            _ => "Repeat: one track (R)",
        };
        ShuffleButton.ToolTip = _shuffle ? "Shuffle: on (S)" : "Shuffle: off (S)";
        PinButton.Foreground = Topmost ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0x9A, 0x9E, 0xA8));
    }

    void PositionTimer_Tick(object? sender, EventArgs e)
    {
        UpdatePositionUi();

        // Winamp-style blinking time while paused.
        if (_isPaused)
        {
            _blinkTick++;
            TimeText.Opacity = (_blinkTick / 2) % 2 == 0 ? 1 : 0.15;
        }
    }

    void UpdatePositionUi()
    {
        var dur = CurrentDuration();
        var pos = (_isPlaying || _isPaused) ? _player.Position : TimeSpan.Zero;

        if (!_seekDragging)
        {
            _updatingSeek = true;
            SeekSlider.Maximum = Math.Max(1, dur.TotalSeconds);
            SeekSlider.Value = Math.Min(pos.TotalSeconds, SeekSlider.Maximum);
            _updatingSeek = false;
        }

        var shown = _seekDragging ? TimeSpan.FromSeconds(SeekSlider.Value) : pos;
        TimeText.Text = _showRemaining && dur > TimeSpan.Zero
            ? "-" + FormatTime(dur - shown)
            : FormatTime(shown);
    }

    public static string FormatTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
    }

    // ----- scrolling title (marquee) -----

    void SetMarquee(string text)
    {
        _marqueeText = text;
        LayoutMarquee();
    }

    string _marqueeText = "";

    void LayoutMarquee()
    {
        MarqueeA.Text = _marqueeText;
        MarqueeA.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double avail = MarqueeCanvas.ActualWidth;
        _marqueeScrolling = avail > 0 && MarqueeA.DesiredSize.Width > avail;
        _marqueeOffset = 0;
        Canvas.SetLeft(MarqueePanel, 0);

        if (_marqueeScrolling)
        {
            var padded = _marqueeText + "   ***   ";
            MarqueeA.Text = padded;
            MarqueeB.Text = padded;
            MarqueeB.Visibility = Visibility.Visible;
            _marqueeTimer.Start();
        }
        else
        {
            MarqueeB.Visibility = Visibility.Collapsed;
            _marqueeTimer.Stop();
        }
    }

    void MarqueeTimer_Tick(object? sender, EventArgs e)
    {
        if (!_marqueeScrolling) return;
        double w = MarqueeA.ActualWidth;
        if (w <= 0) return;
        _marqueeOffset += 1;
        if (_marqueeOffset >= w) _marqueeOffset -= w;
        Canvas.SetLeft(MarqueePanel, -_marqueeOffset);
    }

    void MarqueeCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && _marqueeText.Length > 0) LayoutMarquee();
    }

    void SongTitle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (_current == null) return;
        OpenTagEditor(_current);
        e.Handled = true;
    }

    void OpenTagEditor(PlaylistItem item)
    {
        if (!string.Equals(System.IO.Path.GetExtension(item.Path), ".mp3", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "ID3 tags can be edited for MP3 files.", "Edit song tags",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!File.Exists(item.Path))
        {
            MessageBox.Show(this, $"The audio file could not be found:\n{item.Path}", "Edit song tags",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool wasOpen = _current == item && _player.IsOpen;
        bool wasPlaying = _isPlaying;
        bool wasPaused = _isPaused;
        TimeSpan position = _player.Position;
        void ReleasePlayerForSave()
        {
            if (wasOpen) _player.Close();
        }
        void RestorePlayerAfterSave()
        {
            if (!wasOpen || _current != item) return;
            if (!_player.Open(item.Path, out var error))
            {
                _isPlaying = _isPaused = false;
                UpdateTransportUi();
                StatusText.Text = $"Could not reopen {System.IO.Path.GetFileName(item.Path)}: {error}";
                return;
            }
            _player.Volume = VolumeSlider.Value / 100.0;
            _tagEditorResumePosition = position;
            _tagEditorResumePaused = wasPaused;
            if (wasPlaying || wasPaused) _player.Play();
        }

        Id3TagEditorWindow editor;
        try
        {
            editor = new Id3TagEditorWindow(item.Path, ReleasePlayerForSave, RestorePlayerAfterSave) { Owner = this };
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"The tags could not be loaded from this file:\n{item.Path}\n\n{ex.Message}",
                "Edit song tags", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (editor.ShowDialog() == true)
        {
            try
            {
                var info = TrackInfoReader.Read(item.Path, includePicture: true);
                item.Apply(info);
                if (_current == item) ShowNowPlaying(item, info);
                UpdateStatus();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"The tags were saved, but the updated metadata could not be reloaded.\n\n{ex.Message}",
                    "Edit song tags", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    // ===================================================================
    // Playlist management
    // ===================================================================

    /// <summary>
    /// Adds files, folders (recursively) and M3U playlists. Items are inserted at
    /// <paramref name="insertIndex"/> (in order), or appended when it is negative.
    /// </summary>
    List<PlaylistItem> AddPaths(IEnumerable<string> paths, int insertIndex = -1)
    {
        var files = new List<string>();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                {
                    files.AddRange(Directory.EnumerateFiles(p, "*.*", SearchOption.AllDirectories)
                        .Where(IsAudioFile)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
                }
                else if (File.Exists(p))
                {
                    var ext = System.IO.Path.GetExtension(p).ToLowerInvariant();
                    if (PlaylistExtensions.Contains(ext)) files.AddRange(ReadM3u(p));
                    else if (IsAudioFile(p)) files.Add(p);
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = $"Could not read {p}: {ex.Message}";
            }
        }

        var added = files.Select(f => new PlaylistItem(f)).ToList();
        if (insertIndex < 0 || insertIndex > _playlist.Count) insertIndex = _playlist.Count;
        foreach (var item in added) _playlist.Insert(insertIndex++, item);
        LoadMetadataInBackground(added);
        return added;
    }

    static bool IsAudioFile(string path) =>
        AudioExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    void LoadMetadataInBackground(IReadOnlyList<PlaylistItem> items)
    {
        if (items.Count == 0) return;
        Task.Run(() =>
        {
            foreach (var item in items)
            {
                var info = TrackInfoReader.Read(item.Path, includePicture: false);
                Dispatcher.InvokeAsync(() =>
                {
                    if (!item.MetadataLoaded) item.Apply(info);
                }, DispatcherPriority.Background);
            }
            Dispatcher.InvokeAsync(UpdateStatus, DispatcherPriority.Background);
        });
    }

    void Playlist_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        for (int i = 0; i < _playlist.Count; i++) _playlist[i].Number = i + 1;
        UpdateStatus();
    }

    void UpdateStatus()
    {
        EmptyHint.Visibility = _playlist.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_statusNoteTimer.IsEnabled) // keep a "Can't play …" note visible until it times out
            StatusText.Text = _playlist.Count == 1 ? "1 track" : $"{_playlist.Count} tracks";
        var total = TimeSpan.FromTicks(_playlist.Sum(i => i.Duration?.Ticks ?? 0));
        TotalText.Text = total > TimeSpan.Zero ? FormatTime(total) : "";
    }

    void RemoveSelected()
    {
        var selected = PlaylistBox.SelectedItems.Cast<PlaylistItem>().ToList();
        if (selected.Count == 0) return;
        int firstIndex = selected.Min(s => _playlist.IndexOf(s));
        foreach (var item in selected)
        {
            if (item == _current) { Stop(); _player.Close(); _current = null; ClearNowPlaying(); }
            _playlist.Remove(item);
        }
        if (_playlist.Count > 0)
            PlaylistBox.SelectedIndex = Math.Min(firstIndex, _playlist.Count - 1);
    }

    void ClearNowPlaying()
    {
        SetMarquee("Winamplay — drop music here");
        AlbumText.Text = "";
        KbpsText.Text = "---";
        KhzText.Text = "--";
        ChannelText.Text = "";
        AlbumArt.Source = null;
        ArtPlaceholder.Visibility = Visibility.Visible;
        Title = "Winamplay";
        _mediaKeys?.ClearTrack();
    }

    static IEnumerable<string> ReadM3u(string m3uPath)
    {
        var baseDir = System.IO.Path.GetDirectoryName(m3uPath) ?? "";
        foreach (var raw in File.ReadAllLines(m3uPath, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var full = System.IO.Path.IsPathRooted(line) ? line : System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, line));
            if (File.Exists(full) && IsAudioFile(full)) yield return full;
        }
    }

    void WriteM3u(string m3uPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#EXTM3U");
        foreach (var item in _playlist)
        {
            int secs = item.Duration is { } d ? (int)d.TotalSeconds : -1;
            sb.AppendLine($"#EXTINF:{secs},{item.Display}");
            sb.AppendLine(item.Path);
        }
        File.WriteAllText(m3uPath, sb.ToString(), new UTF8Encoding(false));
    }

    void OpenFiles(bool play)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Add audio files",
            Filter = $"Audio files ({AudioPattern})|{AudioPattern}|Playlists (*.m3u;*.m3u8)|*.m3u;*.m3u8|All files (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        int first = _playlist.Count;
        AddPaths(dlg.FileNames);
        if (play && _playlist.Count > first) PlayIndex(first);
    }

    // ===================================================================
    // Settings persistence
    // ===================================================================

    /// <summary>One-time copy of settings saved under the app's previous name (WinPlay).</summary>
    static void MigrateLegacySettings()
    {
        try
        {
            var legacy = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinPlay");
            if (Directory.Exists(DataDir) || !Directory.Exists(legacy)) return;
            Directory.CreateDirectory(DataDir);
            foreach (var file in Directory.GetFiles(legacy))
                File.Copy(file, System.IO.Path.Combine(DataDir, System.IO.Path.GetFileName(file)));
        }
        catch
        {
            // Not critical: start with default settings.
        }
    }

    void LoadSettings()
    {
        MigrateLegacySettings();
        try
        {
            if (File.Exists(SettingsFile))
            {
                var map = File.ReadAllLines(SettingsFile)
                    .Select(l => l.Split('=', 2))
                    .Where(p => p.Length == 2)
                    .ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);

                double D(string k, double def) =>
                    map.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : def;
                bool B(string k) => map.TryGetValue(k, out var v) && v == "1";
                List<LibraryLocation> ReadLocations(string prefix, bool collection)
                {
                    var result = new List<LibraryLocation>();
                    foreach (var pair in map.Where(x => x.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                                 .OrderBy(x => int.TryParse(x.Key[prefix.Length..], out var n) ? n : int.MaxValue))
                    try { var a = Encoding.UTF8.GetString(Convert.FromBase64String(pair.Value)).Split('\n'); if (a.Length >= 3) result.Add(new LibraryLocation { Name = a[0], Folder = a[1], GroupByArtist = a[2] == "1", IsCollection = collection, CopyFiles = a.Length < 4 || a[3] == "1" }); } catch { }
                    return result;
                }
                _mainFolders = ReadLocations("MainFolder", false); _collections = ReadLocations("Collection", true);
                LoadCollectionIndexes();

                VolumeSlider.Value = Math.Clamp(D("Volume", 70), 0, 100);
                _shuffle = B("Shuffle");
                _repeat = (RepeatMode)Math.Clamp((int)D("Repeat", 1), 0, 2);
                Topmost = B("Topmost");
                _showRemaining = B("ShowRemaining");

                double left = D("Left", double.NaN), top = D("Top", double.NaN);
                double width = D("Width", Width), height = D("Height", Height);
                _expandedHeight = Math.Max(MinHeight, height);
                Width = Math.Max(MinWidth, width);
                Height = _expandedHeight;
                if (!double.IsNaN(left) && !double.IsNaN(top)
                    && left >= SystemParameters.VirtualScreenLeft - 50
                    && top >= SystemParameters.VirtualScreenTop - 10
                    && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 80
                    && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40)
                {
                    Left = left;
                    Top = top;
                }

                if (B("Compact")) SetCompact(true);

                if (File.Exists(StatePlaylist))
                {
                    AddPaths(new[] { StatePlaylist });
                    int idx = (int)D("Index", -1);
                    if (idx >= 0 && idx < _playlist.Count)
                    {
                        PlaylistBox.SelectedIndex = idx;
                        PlaylistBox.ScrollIntoView(_playlist[idx]);
                    }
                }
            }
        }
        catch
        {
            // Corrupt settings: start fresh.
        }
    }

    void SaveSettings()
    {
        Directory.CreateDirectory(DataDir);
        WriteM3u(StatePlaylist);
        int index = _current != null ? _playlist.IndexOf(_current) : PlaylistBox.SelectedIndex;
        bool compact = PlaylistPanel.Visibility != Visibility.Visible;
        var inv = CultureInfo.InvariantCulture;
        var lines = new[]
        {
            $"Volume={VolumeSlider.Value.ToString(inv)}",
            $"Shuffle={(_shuffle ? 1 : 0)}",
            $"Repeat={(int)_repeat}",
            $"Topmost={(Topmost ? 1 : 0)}",
            $"ShowRemaining={(_showRemaining ? 1 : 0)}",
            $"Compact={(compact ? 1 : 0)}",
            $"Index={index}",
            $"Left={Left.ToString(inv)}",
            $"Top={Top.ToString(inv)}",
            $"Width={ActualWidth.ToString(inv)}",
            $"Height={(compact ? _expandedHeight : ActualHeight).ToString(inv)}",
        }.Concat(_mainFolders.Select((x, i) => $"MainFolder{i}={Convert.ToBase64String(Encoding.UTF8.GetBytes($"{x.Name}\n{x.Folder}\n{(x.GroupByArtist ? 1 : 0)}"))}"))
         .Concat(_collections.Select((x, i) => $"Collection{i}={Convert.ToBase64String(Encoding.UTF8.GetBytes($"{x.Name}\n{x.Folder}\n{(x.GroupByArtist ? 1 : 0)}\n{(x.CopyFiles ? 1 : 0)}"))}"));
        File.WriteAllLines(SettingsFile, lines);
    }

    // ===================================================================
    // Compact mode
    // ===================================================================

    void SetCompact(bool compact)
    {
        if (compact)
        {
            if (PlaylistPanel.Visibility == Visibility.Visible && ActualHeight > 0) _expandedHeight = ActualHeight;
            PlaylistPanel.Visibility = Visibility.Collapsed;
            SizeToContent = SizeToContent.Height;
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
            PlaylistPanel.Visibility = Visibility.Visible;
            Height = Math.Max(_expandedHeight, 320);
        }
        CompactButton.Foreground = compact ? (Brush)FindResource("Accent") : new SolidColorBrush(Color.FromRgb(0x9A, 0x9E, 0xA8));
    }

    // ===================================================================
    // Event handlers
    // ===================================================================

    void Play_Click(object sender, RoutedEventArgs e) => Play();
    void Pause_Click(object sender, RoutedEventArgs e) => Pause();
    void Stop_Click(object sender, RoutedEventArgs e) => Stop();
    void Next_Click(object sender, RoutedEventArgs e) => Next(auto: false);
    void Prev_Click(object sender, RoutedEventArgs e) => Previous();
    void Open_Click(object sender, RoutedEventArgs e) => OpenFiles(play: true);

    void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        _shuffle = !_shuffle;
        UpdateTransportUi();
    }

    void Repeat_Click(object sender, RoutedEventArgs e)
    {
        _repeat = (RepeatMode)(((int)_repeat + 1) % 3);
        UpdateTransportUi();
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdateTransportUi();
    }

    void Compact_Click(object sender, RoutedEventArgs e) =>
        SetCompact(PlaylistPanel.Visibility == Visibility.Visible);

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void TimeText_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _showRemaining = !_showRemaining;
        UpdatePositionUi();
        e.Handled = true;
    }

    void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        _player.Volume = e.NewValue / 100.0;
        if (VolumeGlyph != null)
        {
            VolumeGlyph.Text = e.NewValue <= 0 ? "" : e.NewValue < 34 ? "" : e.NewValue < 67 ? "" : "";
            VolumeSlider.ToolTip = $"Volume {e.NewValue:0}%";
        }
    }

    void VolumeGlyph_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (VolumeSlider.Value > 0)
        {
            _volumeBeforeMute = VolumeSlider.Value;
            VolumeSlider.Value = 0;
        }
        else
        {
            VolumeSlider.Value = _volumeBeforeMute > 0 ? _volumeBeforeMute : 70;
        }
        e.Handled = true;
    }

    void SeekSlider_DragStarted(object sender, DragStartedEventArgs e) => _seekDragging = true;

    void SeekSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _seekDragging = false;
        if (_current != null && (_isPlaying || _isPaused))
            _player.Position = TimeSpan.FromSeconds(SeekSlider.Value);
        UpdatePositionUi();
    }

    void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSeek) return;
        if (_seekDragging)
        {
            UpdatePositionUi(); // preview time while dragging
            return;
        }
        // Click-to-seek.
        if (_current != null && (_isPlaying || _isPaused))
            _player.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    void PlaylistItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: PlaylistItem item })
            PlayIndex(_playlist.IndexOf(item));
    }

    void PlaylistBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && PlaylistBox.SelectedItem is PlaylistItem item)
        {
            PlayIndex(_playlist.IndexOf(item));
            e.Handled = true;
        }
    }

    void AddFiles_Click(object sender, RoutedEventArgs e) => OpenFiles(play: false);

    void Info_Click(object sender, RoutedEventArgs e)
    {
        if (PlaylistBox.SelectedItem is not PlaylistItem item) return;
        OpenTagEditor(item);
    }

    // Context menu on a playlist row. The menu's DataContext is the row's PlaylistItem.
    void PlaylistMenu_Play_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlaylistItem item })
            PlayIndex(_playlist.IndexOf(item));
    }

    void PlaylistMenu_Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PlaylistItem item }) return;
        // Right-clicking a selected row keeps the multi-selection, so remove all of it;
        // otherwise remove just the clicked row.
        if (!PlaylistBox.SelectedItems.Contains(item))
            PlaylistBox.SelectedItem = item;
        RemoveSelected();
    }

    void PlaylistMenu_Info_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlaylistItem item })
            OpenTagEditor(item);
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Add folder (audio files are added recursively)", Multiselect = true };
        if (dlg.ShowDialog(this) == true) AddPaths(dlg.FolderNames);
    }

    void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected();

    void Clear_Click(object sender, RoutedEventArgs e)
    {
        Stop();
        _player.Close();
        _current = null;
        _playlist.Clear();
        ClearNowPlaying();
    }

    void LoadList_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Load playlist", Filter = "Playlists (*.m3u;*.m3u8)|*.m3u;*.m3u8" };
        if (dlg.ShowDialog(this) != true) return;
        Clear_Click(sender, e);
        AddPaths(new[] { dlg.FileName });
    }

    void SaveList_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Title = "Save playlist", Filter = "M3U8 playlist (*.m3u8)|*.m3u8|M3U playlist (*.m3u)|*.m3u", FileName = "playlist.m3u8" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            WriteM3u(dlg.FileName);
            StatusText.Text = $"Saved {System.IO.Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save playlist", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        int first = _playlist.Count;
        AddPaths(paths);
        if (!_isPlaying && !_isPaused && _playlist.Count > first) PlayIndex(first);
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Hardware volume controls belong to Windows. Leave them unhandled so they
        // adjust master volume without changing Winamplay's independent player volume.
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.VolumeUp or Key.VolumeDown or Key.VolumeMute) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (ctrl && e.Key == Key.O) { OpenFiles(play: true); e.Handled = true; return; }
        if (ctrl && e.Key == Key.A) { PlaylistBox.SelectAll(); e.Handled = true; return; }
        if (alt && key == Key.D2) { Assign_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (alt && key == Key.D3 && PlaylistBox.SelectedItem is PlaylistItem selectedTrack)
        { OpenTagEditor(selectedTrack); e.Handled = true; return; }
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        switch (key)
        {
            case Key.Z: Previous(); break;
            case Key.X: Play(); break;
            case Key.C: Pause(); break;
            case Key.V: Stop(); break;
            case Key.B: Next(auto: false); break;
            case Key.S: Shuffle_Click(this, e); break;
            case Key.R: Repeat_Click(this, e); break;
            case Key.Space: TogglePlayPause(); break;
            case Key.Left: SeekBy(-5); break;
            case Key.Right: SeekBy(5); break;
            case Key.Delete: RemoveSelected(); break;
            case Key.Add: case Key.OemPlus: VolumeSlider.Value = Math.Min(100, VolumeSlider.Value + 5); break;
            case Key.Subtract: case Key.OemMinus: VolumeSlider.Value = Math.Max(0, VolumeSlider.Value - 5); break;
            default: return;
        }
        e.Handled = true;
    }
}

