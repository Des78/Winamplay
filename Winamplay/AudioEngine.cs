using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Winamplay;

/// <summary>
/// Playback engine built on NAudio. Decoders:
///  - .ogg  : NVorbis (managed, no codec install needed)
///  - .wav  : NAudio's WAV reader (PCM / float), falling back to Media Foundation
///  - others: Windows Media Foundation, which handles MP3, AAC, M4A (AAC/ALAC), FLAC and WMA.
/// Must be created and used on the UI thread; events are raised on it.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    WaveOutEvent? _output;
    WaveStream? _reader;
    Stream? _sourceStream; // owned stream for readers created from a stream
    VolumeSampleProvider? _volumeProvider;
    float _volume = 0.7f;
    bool _stopRequested;

    /// <summary>Raised when the track plays to the end.</summary>
    public event EventHandler? MediaEnded;

    /// <summary>Raised when playback fails after a successful <see cref="Open"/>.</summary>
    public event EventHandler<Exception>? MediaFailed;

    public bool IsOpen => _reader != null;
    public TimeSpan? Duration => _reader?.TotalTime;
    public WaveFormat? Format => _reader?.WaveFormat;

    public double Volume
    {
        get => _volume;
        set
        {
            _volume = (float)Math.Clamp(value, 0, 1);
            if (_volumeProvider != null) _volumeProvider.Volume = _volume;
        }
    }

    public TimeSpan Position
    {
        get => _reader?.CurrentTime ?? TimeSpan.Zero;
        set
        {
            if (_reader == null) return;
            var max = _reader.TotalTime;
            if (value < TimeSpan.Zero) value = TimeSpan.Zero;
            if (max > TimeSpan.Zero && value > max) value = max;
            try { _reader.CurrentTime = value; } catch { /* some streams can't seek */ }
        }
    }

    /// <summary>Opens a file for playback. Returns false (with an error message) if it can't be decoded.</summary>
    public bool Open(string path, out string? error)
    {
        Close();
        error = null;
        try
        {
            _reader = CreateReader(path);
            _volumeProvider = new VolumeSampleProvider(_reader.ToSampleProvider()) { Volume = _volume };
            _output = new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 3 };
            _output.PlaybackStopped += Output_PlaybackStopped;
            _output.Init(_volumeProvider);
            return true;
        }
        catch (Exception ex)
        {
            Close();
            error = ex.Message;
            return false;
        }
    }

    WaveStream CreateReader(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".ogg" or ".oga")
            return new VorbisWaveReader(path);

        // Media Foundation rejects raw ADTS .aac files that start with an ID3 tag (common in
        // the wild), so hand it a view of the file that begins after the tag.
        if (ext == ".aac" && Id3TagSize(path) is > 0 and var tagSize)
        {
            _sourceStream = new OffsetStream(File.OpenRead(path), tagSize);
            return new StreamMediaFoundationReader(_sourceStream);
        }

        if (ext == ".wav")
        {
            var wav = new WaveFileReader(path);
            if (wav.WaveFormat.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible)
                return wav;
            wav.Dispose(); // ADPCM, μ-law, …: let Media Foundation decode it
        }

        // MP3, AAC, M4A (AAC/ALAC), FLAC, WMA, and unusual WAVs
        return new MediaFoundationReader(path);
    }

    public void Play()
    {
        if (_output == null) return;
        if (_output.PlaybackState == PlaybackState.Stopped && _reader != null && _reader.CurrentTime >= _reader.TotalTime)
            _reader.CurrentTime = TimeSpan.Zero; // replay after the end
        _output.Play();
    }

    public void Pause()
    {
        if (_output?.PlaybackState == PlaybackState.Playing) _output.Pause();
    }

    public void Stop()
    {
        if (_output == null) return;
        if (_output.PlaybackState != PlaybackState.Stopped)
        {
            _stopRequested = true; // PlaybackStopped arrives later; don't treat it as "ended"
            _output.Stop();
        }
        if (_reader != null) Position = TimeSpan.Zero;
    }

    public void Close()
    {
        if (_output != null)
        {
            _output.PlaybackStopped -= Output_PlaybackStopped;
            try { _output.Stop(); } catch { }
            _output.Dispose();
            _output = null;
        }
        _reader?.Dispose();
        _reader = null;
        _sourceStream?.Dispose();
        _sourceStream = null;
        _volumeProvider = null;
        _stopRequested = false;
    }

    /// <summary>Total size of a leading ID3v2 tag (header + body + optional footer), or 0.</summary>
    static long Id3TagSize(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var h = new byte[10];
            if (fs.Read(h, 0, 10) != 10 || h[0] != 'I' || h[1] != 'D' || h[2] != '3') return 0;
            long size = ((h[6] & 0x7F) << 21) | ((h[7] & 0x7F) << 14) | ((h[8] & 0x7F) << 7) | (h[9] & 0x7F);
            return 10 + size + ((h[5] & 0x10) != 0 ? 10 : 0);
        }
        catch { return 0; }
    }

    /// <summary>Read-only view of a stream that starts at a fixed offset.</summary>
    sealed class OffsetStream : Stream
    {
        readonly Stream _inner;
        readonly long _offset;

        public OffsetStream(Stream inner, long offset)
        {
            _inner = inner;
            _offset = offset;
            _inner.Position = offset;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _inner.Length - _offset;
        public override long Position { get => _inner.Position - _offset; set => _inner.Position = value + _offset; }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => origin switch
        {
            SeekOrigin.Begin => _inner.Seek(offset + _offset, SeekOrigin.Begin) - _offset,
            SeekOrigin.Current => _inner.Seek(offset, SeekOrigin.Current) - _offset,
            _ => _inner.Seek(offset, SeekOrigin.End) - _offset,
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    }

    void Output_PlaybackStopped(object? sender, StoppedEventArgs e)
    {
        bool requested = _stopRequested;
        _stopRequested = false;
        if (e.Exception != null) MediaFailed?.Invoke(this, e.Exception);
        else if (!requested) MediaEnded?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => Close();
}
