using System.IO;
using System.Text;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace Winamplay;

/// <summary>Format-neutral track metadata.</summary>
public sealed class TrackInfo
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public byte[]? Picture { get; set; }
    public TimeSpan? Duration { get; set; }
    public int Bitrate { get; set; }      // kbps
    public int SampleRate { get; set; }   // Hz
    public int Channels { get; set; }
    public bool IsVbr { get; set; }

    /// <summary>Short codec label for the info line, e.g. "MP3", "FLAC".</summary>
    public string Codec { get; set; } = "";
}

/// <summary>Reads <see cref="TrackInfo"/> for any supported audio file.</summary>
public static class TrackInfoReader
{
    public static readonly string[] SupportedExtensions =
        { ".mp3", ".wav", ".aac", ".m4a", ".flac", ".ogg", ".oga", ".wma" };

    public static TrackInfo Read(string path, bool includePicture)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        TrackInfo info;
        try
        {
            info = ext switch
            {
                ".mp3" => FromMp3(path, includePicture),
                ".ogg" or ".oga" => FromOgg(path, includePicture),
                ".flac" => FromFlac(path, includePicture),
                _ => FromWindows(path, includePicture),
            };
        }
        catch
        {
            info = new TrackInfo();
        }

        // .aac / .wav files sometimes carry ID3 tags that Windows doesn't expose.
        if (ext is ".aac" or ".wav" && (info.Title == null || (includePicture && info.Picture == null)))
        {
            var id3 = Mp3Info.Read(path, includePicture);
            info.Title ??= id3.Title;
            info.Artist ??= id3.Artist;
            info.Album ??= id3.Album;
            if (includePicture) info.Picture ??= id3.Picture;
        }

        if (string.IsNullOrEmpty(info.Codec)) info.Codec = ext.TrimStart('.').ToUpperInvariant();
        return info;
    }

    // ---------------- MP3 ----------------

    static TrackInfo FromMp3(string path, bool includePicture)
    {
        var m = Mp3Info.Read(path, includePicture);
        return new TrackInfo
        {
            Title = m.Title, Artist = m.Artist, Album = m.Album, Picture = m.Picture,
            Duration = m.Duration, Bitrate = m.Bitrate, SampleRate = m.SampleRate,
            Channels = m.SampleRate > 0 ? (m.IsMono ? 1 : 2) : 0, IsVbr = m.IsVbr, Codec = "MP3",
        };
    }

    // ---------------- OGG Vorbis ----------------

    static TrackInfo FromOgg(string path, bool includePicture)
    {
        using var vr = new NVorbis.VorbisReader(path);
        var tags = vr.Tags;
        var info = new TrackInfo
        {
            Title = NullIfEmpty(tags.Title),
            Artist = NullIfEmpty(tags.Artist),
            Album = NullIfEmpty(tags.Album),
            Duration = vr.TotalTime,
            SampleRate = vr.SampleRate,
            Channels = vr.Channels,
            Bitrate = vr.NominalBitrate > 0 ? vr.NominalBitrate / 1000 : 0,
            IsVbr = true,
            Codec = "OGG",
        };
        if (includePicture)
        {
            // Cover art is stored as a base64 FLAC picture block in METADATA_BLOCK_PICTURE.
            foreach (var b64 in tags.GetTagMulti("METADATA_BLOCK_PICTURE") ?? (IReadOnlyList<string>)Array.Empty<string>())
            {
                try
                {
                    var (type, data) = ParseFlacPicture(Convert.FromBase64String(b64), 0);
                    if (data != null && (info.Picture == null || type == 3)) info.Picture = data;
                }
                catch { }
            }
        }
        return info;
    }

    // ---------------- FLAC ----------------

    static TrackInfo FromFlac(string path, bool includePicture)
    {
        var info = new TrackInfo { Codec = "FLAC" };
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var hdr = new byte[4];
        if (fs.Read(hdr, 0, 4) != 4) return info;
        if (hdr[0] == 'I' && hdr[1] == 'D' && hdr[2] == '3')
        {
            // Skip a (non-standard) leading ID3 tag.
            var id3 = new byte[6];
            fs.ReadExactly(id3);
            int size = ((id3[2] & 0x7F) << 21) | ((id3[3] & 0x7F) << 14) | ((id3[4] & 0x7F) << 7) | (id3[5] & 0x7F);
            fs.Seek(10 + size, SeekOrigin.Begin);
            if (fs.Read(hdr, 0, 4) != 4) return info;
        }
        if (Encoding.ASCII.GetString(hdr) != "fLaC") return info;

        bool last = false;
        while (!last)
        {
            var bh = new byte[4];
            if (fs.Read(bh, 0, 4) != 4) break;
            last = (bh[0] & 0x80) != 0;
            int type = bh[0] & 0x7F;
            int len = (bh[1] << 16) | (bh[2] << 8) | bh[3];
            bool wanted = type == 0 || type == 4 || (type == 6 && includePicture);
            if (!wanted || len > 32 * 1024 * 1024) { fs.Seek(len, SeekOrigin.Current); continue; }

            var block = new byte[len];
            fs.ReadExactly(block);
            switch (type)
            {
                case 0 when len >= 18: // STREAMINFO
                    int sr = (block[10] << 12) | (block[11] << 4) | (block[12] >> 4);
                    int ch = ((block[12] >> 1) & 7) + 1;
                    long samples = ((long)(block[13] & 0x0F) << 32) | ((long)block[14] << 24) | ((long)block[15] << 16) | ((long)block[16] << 8) | block[17];
                    info.SampleRate = sr;
                    info.Channels = ch;
                    if (sr > 0 && samples > 0) info.Duration = TimeSpan.FromSeconds((double)samples / sr);
                    break;
                case 4: // VORBIS_COMMENT (little-endian lengths)
                    ParseVorbisComments(block, info);
                    break;
                case 6: // PICTURE
                    var (ptype, data) = ParseFlacPicture(block, 0);
                    if (data != null && (info.Picture == null || ptype == 3)) info.Picture = data;
                    break;
            }
        }

        if (info.Duration is { } d && d.TotalSeconds > 0)
            info.Bitrate = (int)Math.Round(new FileInfo(path).Length * 8 / d.TotalSeconds / 1000);
        return info;
    }

    static void ParseVorbisComments(byte[] b, TrackInfo info)
    {
        int p = 0;
        int vendorLen = BitConverter.ToInt32(b, p); p += 4 + vendorLen;
        if (p + 4 > b.Length) return;
        int count = BitConverter.ToInt32(b, p); p += 4;
        string? albumArtist = null;
        for (int i = 0; i < count && p + 4 <= b.Length; i++)
        {
            int len = BitConverter.ToInt32(b, p); p += 4;
            if (len < 0 || p + len > b.Length) break;
            var s = Encoding.UTF8.GetString(b, p, len); p += len;
            int eq = s.IndexOf('=');
            if (eq <= 0) continue;
            var key = s[..eq].ToUpperInvariant();
            var val = NullIfEmpty(s[(eq + 1)..].Trim());
            switch (key)
            {
                case "TITLE": info.Title ??= val; break;
                case "ARTIST": info.Artist ??= val; break;
                case "ALBUMARTIST": albumArtist ??= val; break;
                case "ALBUM": info.Album ??= val; break;
            }
        }
        info.Artist ??= albumArtist;
    }

    /// <summary>FLAC PICTURE block (also used base64-encoded in Ogg). Big-endian fields.</summary>
    static (int type, byte[]? data) ParseFlacPicture(byte[] b, int p)
    {
        int BE(int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];
        int type = BE(p); p += 4;
        int mimeLen = BE(p); p += 4 + mimeLen;
        int descLen = BE(p); p += 4 + descLen;
        p += 16; // width, height, depth, colours
        int dataLen = BE(p); p += 4;
        if (dataLen <= 0 || p + dataLen > b.Length) return (type, null);
        return (type, b.AsSpan(p, dataLen).ToArray());
    }

    // ---------------- Windows property system (M4A, AAC, WAV, WMA) ----------------

    static TrackInfo FromWindows(string path, bool includePicture) =>
        // Run off the caller's thread: blocking on WinRT async from the UI thread can deadlock.
        Task.Run(() => FromWindowsAsync(path, includePicture)).GetAwaiter().GetResult();

    static async Task<TrackInfo> FromWindowsAsync(string path, bool includePicture)
    {
        var info = new TrackInfo();
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        var music = await file.Properties.GetMusicPropertiesAsync();
        info.Title = NullIfEmpty(music.Title);
        info.Artist = NullIfEmpty(music.Artist) ?? NullIfEmpty(music.AlbumArtist);
        info.Album = NullIfEmpty(music.Album);
        if (music.Duration > TimeSpan.Zero) info.Duration = music.Duration;
        if (music.Bitrate > 0) info.Bitrate = (int)Math.Round(music.Bitrate / 1000.0);

        var extra = await file.Properties.RetrievePropertiesAsync(new[] { "System.Audio.SampleRate", "System.Audio.ChannelCount" });
        if (extra.TryGetValue("System.Audio.SampleRate", out var sr) && sr is uint srv) info.SampleRate = (int)srv;
        if (extra.TryGetValue("System.Audio.ChannelCount", out var ch) && ch is uint chv) info.Channels = (int)chv;

        if (includePicture)
        {
            // MusicView thumbnails are the embedded cover art; Type == Icon means "no art, generic icon".
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.MusicView, 320);
            if (thumb != null && thumb.Type == ThumbnailType.Image && thumb.Size > 0)
            {
                using var s = thumb.AsStreamForRead();
                using var ms = new MemoryStream();
                await s.CopyToAsync(ms);
                info.Picture = ms.ToArray();
            }
        }
        return info;
    }

    static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
