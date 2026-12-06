using System.IO;
using System.Windows.Media;

namespace Winamplay;

/// <summary>
/// Playback engine on top of WPF's <see cref="MediaPlayer"/>, which decodes through Windows
/// itself (Media Foundation). That covers MP3, AAC, M4A (AAC/ALAC), FLAC, WAV and WMA on
/// Windows 10/11 with no extra libraries or codec installs.
/// Opening is asynchronous: a file that can't be decoded is reported through
/// <see cref="MediaFailed"/> shortly after <see cref="Open"/>.
/// Must be created and used on the UI thread; events are raised on it.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    readonly MediaPlayer _player = new();
    bool _hasMedia;
    bool _ended;
    string? _tempCopy; // tag-stripped copy of an .aac file, deleted on Close

    /// <summary>Raised once the file is decoded and its duration is known.</summary>
    public event EventHandler? MediaOpened;

    /// <summary>Raised when the track plays to the end.</summary>
    public event EventHandler? MediaEnded;

    /// <summary>Raised when the file can't be opened or decoded.</summary>
    public event EventHandler<Exception>? MediaFailed;

    public AudioEngine()
    {
        _player.MediaOpened += (_, _) => MediaOpened?.Invoke(this, EventArgs.Empty);
        _player.MediaEnded += (_, _) => { _ended = true; MediaEnded?.Invoke(this, EventArgs.Empty); };
        _player.MediaFailed += (_, e) => MediaFailed?.Invoke(this, e.ErrorException ?? new Exception("Unknown playback error"));
    }

    public bool IsOpen => _hasMedia;

    /// <summary>Track length, or null until the file has been opened.</summary>
    public TimeSpan? Duration => _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : null;

    public double Volume
    {
        get => _player.Volume;
        set => _player.Volume = Math.Clamp(value, 0, 1);
    }

    public TimeSpan Position
    {
        get => _hasMedia ? _player.Position : TimeSpan.Zero;
        set
        {
            if (!_hasMedia) return;
            if (value < TimeSpan.Zero) value = TimeSpan.Zero;
            if (Duration is { } max && value > max) value = max;
            _player.Position = value;
            _ended = false;
        }
    }

    /// <summary>Starts opening a file. Returns false (with an error message) only if it can't even be started.</summary>
    public bool Open(string path, out string? error)
    {
        Close();
        error = null;
        try
        {
            // Windows rejects raw ADTS .aac files that start with an ID3 tag (common in the
            // wild), so play a temporary copy without the tag.
            if (Path.GetExtension(path).Equals(".aac", StringComparison.OrdinalIgnoreCase) && Id3TagSize(path) is > 0 and var tagSize)
                path = _tempCopy = CopyWithoutPrefix(path, tagSize);

            _player.Open(new Uri(path));
            _hasMedia = true;
            _ended = false;
            return true;
        }
        catch (Exception ex)
        {
            Close();
            error = ex.Message;
            return false;
        }
    }

    public void Play()
    {
        if (!_hasMedia) return;
        if (_ended) { _player.Position = TimeSpan.Zero; _ended = false; } // replay after the end
        _player.Play();
    }

    public void Pause()
    {
        if (_hasMedia) _player.Pause();
    }

    public void Stop()
    {
        if (!_hasMedia) return;
        _player.Stop(); // also rewinds to the start
        _ended = false;
    }

    public void Close()
    {
        _player.Close();
        _hasMedia = false;
        _ended = false;
        if (_tempCopy != null)
        {
            try { File.Delete(_tempCopy); } catch { /* still locked: cleaned up at next start */ }
            _tempCopy = null;
        }
    }

    static string TempDir => Path.Combine(Path.GetTempPath(), "Winamplay");

    /// <summary>Removes temporary copies that are no longer in use (locked ones are skipped).</summary>
    public static void CleanUpTempFiles()
    {
        try
        {
            if (Directory.Exists(TempDir))
                foreach (var f in Directory.GetFiles(TempDir, "*.aac"))
                    try { File.Delete(f); } catch { }
        }
        catch { }
    }

    static string CopyWithoutPrefix(string path, long skip)
    {
        CleanUpTempFiles(); // earlier copies the player has released by now
        Directory.CreateDirectory(TempDir);
        var target = Path.Combine(TempDir, Guid.NewGuid().ToString("N") + ".aac");
        using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var dst = File.Create(target);
        src.Seek(skip, SeekOrigin.Begin);
        src.CopyTo(dst);
        return target;
    }

    /// <summary>Total size of a leading ID3v2 tag (header + body + optional footer), or 0.</summary>
    static long Id3TagSize(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var h = new byte[10];
            if (fs.Read(h, 0, 10) != 10 || h[0] != 'I' || h[1] != 'D' || h[2] != '3') return 0;
            long size = ((h[6] & 0x7F) << 21) | ((h[7] & 0x7F) << 14) | ((h[8] & 0x7F) << 7) | (h[9] & 0x7F);
            return 10 + size + ((h[5] & 0x10) != 0 ? 10 : 0);
        }
        catch { return 0; }
    }

    public void Dispose() => Close();
}
