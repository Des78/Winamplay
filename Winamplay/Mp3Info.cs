using System.IO;
using System.Text;

namespace Winamplay;

/// <summary>
/// Minimal, dependency-free MP3 reader: ID3v2.2/2.3/2.4 + ID3v1 tags, embedded
/// cover art (APIC/PIC) and MPEG frame header info (duration, bitrate, sample rate).
/// </summary>
public sealed class Mp3Info
{
    public string? Title { get; private set; }
    public string? Artist { get; private set; }
    public string? AlbumArtist { get; private set; }
    public string? Album { get; private set; }
    public byte[]? Picture { get; private set; }
    public TimeSpan? Duration { get; private set; }
    public int Bitrate { get; private set; }      // kbps
    public int SampleRate { get; private set; }   // Hz
    public bool IsVbr { get; private set; }
    public bool IsMono { get; private set; }

    static readonly int[] BrV1L1 = { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 };
    static readonly int[] BrV1L2 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 };
    static readonly int[] BrV1L3 = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
    static readonly int[] BrV2L1 = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 };
    static readonly int[] BrV2L23 = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };

    public static Mp3Info Read(string path, bool includePicture)
    {
        var info = new Mp3Info();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
            long fileLen = fs.Length;
            long audioStart = 0;

            var header = new byte[10];
            if (ReadFully(fs, header, 10) == 10 && header[0] == 'I' && header[1] == 'D' && header[2] == '3'
                && header[3] >= 2 && header[3] <= 4)
            {
                int ver = header[3];
                byte flags = header[5];
                int size = Syncsafe(header, 6);
                audioStart = 10L + size + ((ver == 4 && (flags & 0x10) != 0) ? 10 : 0);
                if (size > 0 && size < 128 * 1024 * 1024)
                {
                    var tag = new byte[size];
                    int n = ReadFully(fs, tag, size);
                    if (n < size) Array.Resize(ref tag, n);
                    info.ParseId3v2(tag, ver, flags, includePicture);
                }
            }

            // ID3v1 (fallback for title/artist/album)
            bool hasV1 = false;
            if (fileLen >= 128)
            {
                fs.Seek(-128, SeekOrigin.End);
                var v1 = new byte[128];
                if (ReadFully(fs, v1, 128) == 128 && v1[0] == 'T' && v1[1] == 'A' && v1[2] == 'G')
                {
                    hasV1 = true;
                    info.Title ??= V1String(v1, 3, 30);
                    info.Artist ??= V1String(v1, 33, 30);
                    info.Album ??= V1String(v1, 63, 30);
                }
            }

            // MPEG audio header
            if (audioStart < fileLen)
            {
                fs.Seek(audioStart, SeekOrigin.Begin);
                var buf = new byte[64 * 1024];
                int len = ReadFully(fs, buf, buf.Length);
                long audioBytes = fileLen - audioStart - (hasV1 ? 128 : 0);
                info.ParseMpeg(buf, len, audioBytes);
            }
        }
        catch
        {
            // Unreadable file: return whatever we have.
        }
        return info;
    }

    // ---------------- ID3v2 ----------------

    void ParseId3v2(byte[] tag, int ver, byte flags, bool includePicture)
    {
        if ((flags & 0x80) != 0 && ver < 4)
            tag = RemoveUnsync(tag, 0, tag.Length);

        int pos = 0;
        if ((flags & 0x40) != 0 && tag.Length >= 4)
        {
            if (ver == 3) pos = 4 + BE32(tag, 0);
            else if (ver == 4) pos = Syncsafe(tag, 0);
        }

        int hdr = ver == 2 ? 6 : 10;
        byte[]? bestPic = null;
        int bestType = -1;

        while (pos >= 0 && pos + hdr <= tag.Length)
        {
            if (tag[pos] == 0) break; // padding
            string id;
            int fsize;
            int fflags = 0;
            if (ver == 2)
            {
                id = Encoding.ASCII.GetString(tag, pos, 3);
                fsize = (tag[pos + 3] << 16) | (tag[pos + 4] << 8) | tag[pos + 5];
            }
            else
            {
                id = Encoding.ASCII.GetString(tag, pos, 4);
                fsize = ver == 4 ? Syncsafe(tag, pos + 4) : BE32(tag, pos + 4);
                fflags = tag[pos + 9];
            }
            pos += hdr;
            if (fsize <= 0 || pos + fsize > tag.Length) break;

            byte[] data = tag;
            int s = pos, len = fsize;
            bool skip = false;

            if (ver == 3)
            {
                if ((fflags & 0xC0) != 0) skip = true;           // compressed / encrypted
                if ((fflags & 0x20) != 0) { s += 1; len -= 1; }  // grouping id
            }
            else if (ver == 4)
            {
                if ((fflags & 0x0C) != 0) skip = true;           // compressed / encrypted
                if ((fflags & 0x40) != 0) { s += 1; len -= 1; }  // grouping id
                if ((fflags & 0x01) != 0) { s += 4; len -= 4; }  // data length indicator
                if (!skip && len > 0 && (fflags & 0x02) != 0)     // per-frame unsync
                {
                    data = RemoveUnsync(tag, s, len);
                    s = 0; len = data.Length;
                }
            }

            if (!skip && len > 0)
            {
                switch (id)
                {
                    case "TIT2": case "TT2": Title ??= ReadText(data, s, len); break;
                    case "TPE1": case "TP1": Artist ??= ReadText(data, s, len); break;
                    case "TPE2": case "TP2": AlbumArtist ??= ReadText(data, s, len); break;
                    case "TALB": case "TAL": Album ??= ReadText(data, s, len); break;
                    case "APIC": case "PIC":
                        if (includePicture)
                        {
                            var (type, img) = ReadPicture(data, s, len, ver == 2);
                            if (img != null && (bestPic == null || (type == 3 && bestType != 3)))
                            {
                                bestPic = img;
                                bestType = type;
                            }
                        }
                        break;
                }
            }
            pos += fsize;
        }

        Artist ??= AlbumArtist;
        Picture = bestPic;
    }


    static string? ReadText(byte[] b, int s, int len)
    {
        if (len < 2) return null;
        string text = Decode(b, s + 1, len - 1, b[s]);
        foreach (var part in text.Split('\0'))
        {
            var t = part.Trim();
            if (t.Length > 0) return t;
        }
        return null;
    }

    static string Decode(byte[] b, int s, int len, int enc)
    {
        if (len <= 0) return "";
        switch (enc)
        {
            case 1:
                if (len >= 2 && b[s] == 0xFF && b[s + 1] == 0xFE) return Encoding.Unicode.GetString(b, s + 2, len - 2);
                if (len >= 2 && b[s] == 0xFE && b[s + 1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, s + 2, len - 2);
                return Encoding.Unicode.GetString(b, s, len);
            case 2: return Encoding.BigEndianUnicode.GetString(b, s, len);
            case 3: return Encoding.UTF8.GetString(b, s, len);
            default: return Encoding.Latin1.GetString(b, s, len);
        }
    }

    static (int type, byte[]? img) ReadPicture(byte[] d, int s, int len, bool v22)
    {
        int end = s + len;
        int p = s;
        if (len < 6) return (-1, null);
        int enc = d[p++];
        if (v22) p += 3;                         // 3-char image format
        else { while (p < end && d[p] != 0) p++; p++; } // MIME type
        if (p >= end) return (-1, null);
        int type = d[p++];
        int descStart = p;
        if (enc == 1 || enc == 2)
        {
            while (p + 1 < end && !(d[p] == 0 && d[p + 1] == 0)) p += 2;
            p += 2;
        }
        else
        {
            while (p < end && d[p] != 0) p++;
            p++;
        }

        if (p >= end || !LooksLikeImage(d, p, end))
        {
            // Some taggers write malformed descriptions; search for an image signature.
            p = -1;
            for (int i = descStart; i < Math.Min(end - 4, descStart + 512); i++)
            {
                if (LooksLikeImage(d, i, end)) { p = i; break; }
            }
            if (p < 0) return (-1, null);
        }

        var img = new byte[end - p];
        Array.Copy(d, p, img, 0, img.Length);
        return (type, img);
    }

    static bool LooksLikeImage(byte[] d, int p, int end)
    {
        if (p + 4 > end) return false;
        if (d[p] == 0xFF && d[p + 1] == 0xD8 && d[p + 2] == 0xFF) return true;                  // JPEG
        if (d[p] == 0x89 && d[p + 1] == 0x50 && d[p + 2] == 0x4E && d[p + 3] == 0x47) return true; // PNG
        if (d[p] == 'G' && d[p + 1] == 'I' && d[p + 2] == 'F') return true;                       // GIF
        if (d[p] == 'B' && d[p + 1] == 'M') return true;                                          // BMP
        return false;
    }

    static byte[] RemoveUnsync(byte[] src, int s, int len)
    {
        var dst = new byte[len];
        int j = 0;
        for (int i = 0; i < len; i++)
        {
            byte c = src[s + i];
            dst[j++] = c;
            if (c == 0xFF && i + 1 < len && src[s + i + 1] == 0x00) i++;
        }
        Array.Resize(ref dst, j);
        return dst;
    }

    static string? V1String(byte[] b, int s, int len)
    {
        int end = s;
        while (end < s + len && b[end] != 0) end++;
        var t = Encoding.Latin1.GetString(b, s, end - s).Trim();
        return t.Length > 0 ? t : null;
    }

    // ---------------- MPEG ----------------

    struct FrameHeader
    {
        public int Version;        // 1, 2 or 25 (2.5)
        public int Layer;          // 1, 2, 3
        public int Bitrate;        // kbps
        public int SampleRate;
        public bool Mono;
        public int FrameLength;
        public int SamplesPerFrame;
    }

    static bool TryHeader(byte[] b, int i, out FrameHeader h)
    {
        h = default;
        if (b[i] != 0xFF || (b[i + 1] & 0xE0) != 0xE0) return false;
        int verBits = (b[i + 1] >> 3) & 3;
        int layerBits = (b[i + 1] >> 1) & 3;
        int brIdx = (b[i + 2] >> 4) & 0xF;
        int srIdx = (b[i + 2] >> 2) & 3;
        int pad = (b[i + 2] >> 1) & 1;
        int chan = (b[i + 3] >> 6) & 3;
        if (verBits == 1 || layerBits == 0 || brIdx == 0 || brIdx == 15 || srIdx == 3) return false;

        h.Version = verBits == 3 ? 1 : verBits == 2 ? 2 : 25;
        h.Layer = 4 - layerBits;
        int[] table = h.Version == 1
            ? (h.Layer == 1 ? BrV1L1 : h.Layer == 2 ? BrV1L2 : BrV1L3)
            : (h.Layer == 1 ? BrV2L1 : BrV2L23);
        h.Bitrate = table[brIdx];
        int[] rates = h.Version == 1 ? new[] { 44100, 48000, 32000 }
                    : h.Version == 2 ? new[] { 22050, 24000, 16000 }
                    : new[] { 11025, 12000, 8000 };
        h.SampleRate = rates[srIdx];
        h.Mono = chan == 3;
        h.SamplesPerFrame = h.Layer == 1 ? 384 : (h.Layer == 3 && h.Version != 1) ? 576 : 1152;
        h.FrameLength = h.Layer == 1
            ? (12 * h.Bitrate * 1000 / h.SampleRate + pad) * 4
            : h.SamplesPerFrame / 8 * h.Bitrate * 1000 / h.SampleRate + pad;
        return h.FrameLength > 4;
    }

    void ParseMpeg(byte[] buf, int len, long audioBytes)
    {
        for (int i = 0; i + 4 <= len; i++)
        {
            if (!TryHeader(buf, i, out var h)) continue;
            int next = i + h.FrameLength;
            if (next + 4 <= len && !TryHeader(buf, next, out _)) continue;

            SampleRate = h.SampleRate;
            IsMono = h.Mono;

            int sideInfo = h.Version == 1 ? (h.Mono ? 17 : 32) : (h.Mono ? 9 : 17);
            int xing = i + 4 + sideInfo;
            long frames = -1;
            if (xing + 12 <= len && (Match(buf, xing, "Xing") || Match(buf, xing, "Info")))
            {
                int flags = BE32(buf, xing + 4);
                if ((flags & 1) != 0) frames = (uint)BE32(buf, xing + 8);
                IsVbr = Match(buf, xing, "Xing");
            }
            else
            {
                int v = i + 36;
                if (v + 18 <= len && Match(buf, v, "VBRI"))
                {
                    frames = (uint)BE32(buf, v + 14);
                    IsVbr = true;
                }
            }

            long dataBytes = Math.Max(0, audioBytes - i);
            if (frames > 0)
            {
                double secs = frames * (double)h.SamplesPerFrame / h.SampleRate;
                Duration = TimeSpan.FromSeconds(secs);
                Bitrate = secs > 0 ? (int)Math.Round(dataBytes * 8 / secs / 1000) : h.Bitrate;
            }
            else
            {
                Bitrate = h.Bitrate;
                Duration = TimeSpan.FromSeconds(dataBytes * 8.0 / (h.Bitrate * 1000.0));
            }
            return;
        }
    }

    // ---------------- helpers ----------------

    static bool Match(byte[] b, int i, string s)
    {
        for (int k = 0; k < s.Length; k++)
            if (b[i + k] != s[k]) return false;
        return true;
    }

    static int Syncsafe(byte[] b, int i) =>
        ((b[i] & 0x7F) << 21) | ((b[i + 1] & 0x7F) << 14) | ((b[i + 2] & 0x7F) << 7) | (b[i + 3] & 0x7F);

    static int BE32(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];

    static int ReadFully(Stream s, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = s.Read(buf, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }
}
