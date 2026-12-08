using System.IO;
using System.Text;

namespace Winamplay;

/// <summary>Reads and writes common ID3v2.3 fields while retaining other uncompressed frames.</summary>
public sealed class Id3TagDocument
{
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Year { get; set; } = "";
    public string Track { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Comment { get; set; } = "";
    public byte[]? Artwork { get; set; }
    public string ArtworkMimeType { get; set; } = "image/jpeg";

    readonly List<byte[]> _otherFrames = new();

    public static Id3TagDocument Read(string path)
    {
        var doc = new Id3TagDocument();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var header = new byte[10];
        if (stream.Read(header, 0, header.Length) != header.Length || header[0] != 'I' || header[1] != 'D' || header[2] != '3')
            return doc;
        int version = header[3];
        if (version is < 2 or > 4) return doc;
        int tagSize = Syncsafe(header, 6);
        if (tagSize <= 0 || tagSize > 128 * 1024 * 1024) return doc;
        var tag = new byte[tagSize];
        int read = 0;
        while (read < tag.Length)
        {
            int n = stream.Read(tag, read, tag.Length - read);
            if (n == 0) break;
            read += n;
        }
        if (read != tag.Length) return doc;

        int pos = 0;
        byte flags = header[5];
        if ((flags & 0x40) != 0 && tag.Length >= 4)
        {
            if (version == 3 && tag.Length >= 4) pos = Math.Min(tag.Length, 4 + BigEndian(tag, 0));
            else if (version == 4) pos = Math.Min(tag.Length, Syncsafe(tag, 0));
        }
        int frameHeader = version == 2 ? 6 : 10;
        while (pos + frameHeader <= tag.Length && tag[pos] != 0)
        {
            int frameStart = pos;
            string id = Encoding.ASCII.GetString(tag, pos, version == 2 ? 3 : 4);
            int size = version == 2
                ? (tag[pos + 3] << 16) | (tag[pos + 4] << 8) | tag[pos + 5]
                : version == 4 ? Syncsafe(tag, pos + 4) : BigEndian(tag, pos + 4);
            byte frameFlags = version == 2 ? (byte)0 : tag[pos + 9];
            pos += frameHeader;
            if (size <= 0 || size > tag.Length - pos) break;
            var data = tag.AsSpan(pos, size).ToArray();
            pos += size;
            if (version >= 3 && (frameFlags & (version == 3 ? 0xC0 : 0x0C)) != 0) continue;

            string canonical = id switch { "TT2" => "TIT2", "TP1" => "TPE1", "TAL" => "TALB", "TP2" => "TPE2", "TYE" => "TYER", "TRK" => "TRCK", "TCO" => "TCON", "COM" => "COMM", "PIC" => "APIC", _ => id };
            switch (canonical)
            {
                case "TIT2": doc.Title = ReadText(data); break;
                case "TPE1": doc.Artist = ReadText(data); break;
                case "TALB": doc.Album = ReadText(data); break;
                case "TPE2": doc.AlbumArtist = ReadText(data); break;
                case "TYER": case "TDRC": if (doc.Year.Length == 0) doc.Year = ReadText(data); break;
                case "TRCK": doc.Track = ReadText(data); break;
                case "TCON": doc.Genre = ReadText(data); break;
                case "COMM": doc.Comment = ReadComment(data); break;
                case "APIC":
                    var (mime, picture) = ReadPicture(data, id == "PIC");
                    if (picture != null) { doc.ArtworkMimeType = mime; doc.Artwork = picture; }
                    break;
                default:
                    if (version >= 3 && frameFlags == 0 && id.Length == 4 && id.All(char.IsAsciiLetterOrDigit))
                        doc._otherFrames.Add(BuildFrame(id, data));
                    break;
            }
        }
        return doc;
    }

    public void Save(string path)
    {
        string tempPath = path + ".tagtmp";
        try
        {
            // Close our source handle before replacing it; Windows won't replace a
            // file while one of our handles still has that file open.
            using (var original = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var fileHeader = new byte[10];
                bool hasId3 = original.Read(fileHeader, 0, 10) == 10 && fileHeader[0] == 'I' && fileHeader[1] == 'D' && fileHeader[2] == '3';
                int oldSize = hasId3 ? Syncsafe(fileHeader, 6) : 0;
                if (hasId3 && (fileHeader[5] & 0x10) != 0 && fileHeader[3] == 4) oldSize += 10;
                long audioOffset = hasId3 ? Math.Min(original.Length, 10L + oldSize) : 0;
                byte[]? legacyTag = null;
                if (original.Length - audioOffset >= 128)
                {
                    original.Position = original.Length - 128;
                    var candidate = new byte[128];
                    if (original.Read(candidate, 0, candidate.Length) == candidate.Length &&
                        candidate[0] == 'T' && candidate[1] == 'A' && candidate[2] == 'G')
                        legacyTag = candidate;
                }

                using var payload = new MemoryStream();
                foreach (var frame in _otherFrames) payload.Write(frame);
                AddTextFrame(payload, "TIT2", Title);
                AddTextFrame(payload, "TPE1", Artist);
                AddTextFrame(payload, "TALB", Album);
                AddTextFrame(payload, "TPE2", AlbumArtist);
                AddTextFrame(payload, "TYER", Year);
                AddTextFrame(payload, "TRCK", Track);
                AddTextFrame(payload, "TCON", Genre);
                AddCommentFrame(payload, Comment);
                if (Artwork is { Length: > 0 }) AddPictureFrame(payload, Artwork, ArtworkMimeType);
                if (payload.Length > 0x0FFFFFFF) throw new InvalidDataException("The tag is too large to save as ID3v2.");

                using var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                output.Write(new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0,
                    (byte)((payload.Length >> 21) & 0x7F), (byte)((payload.Length >> 14) & 0x7F),
                    (byte)((payload.Length >> 7) & 0x7F), (byte)(payload.Length & 0x7F) });
                payload.Position = 0;
                payload.CopyTo(output);
                original.Position = audioOffset;
                long audioLength = original.Length - audioOffset - (legacyTag == null ? 0 : 128);
                CopyRange(original, output, audioLength);
                if (legacyTag != null)
                {
                    WriteLegacyField(legacyTag, 3, 30, Title);
                    WriteLegacyField(legacyTag, 33, 30, Artist);
                    WriteLegacyField(legacyTag, 63, 30, Album);
                    WriteLegacyField(legacyTag, 93, 4, Year);
                    int commentLength = legacyTag[125] == 0 && legacyTag[126] != 0 ? 28 : 30;
                    WriteLegacyField(legacyTag, 97, commentLength, Comment);
                    output.Write(legacyTag);
                }
            }

            File.Move(tempPath, path, true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    static void AddTextFrame(Stream output, string id, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        using var data = new MemoryStream();
        data.WriteByte(1); // UTF-16 with BOM, supported by ID3v2.3
        var text = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(value.Trim())).ToArray();
        data.Write(text);
        AddFrame(output, id, data.ToArray());
    }

    static void AddCommentFrame(Stream output, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        using var data = new MemoryStream();
        data.WriteByte(1);
        data.Write(Encoding.ASCII.GetBytes("eng"));
        data.Write(new byte[] { 0xFF, 0xFE, 0, 0 }); // empty UTF-16 description
        data.Write(Encoding.Unicode.GetPreamble());
        data.Write(Encoding.Unicode.GetBytes(value.Trim()));
        AddFrame(output, "COMM", data.ToArray());
    }

    static void AddPictureFrame(Stream output, byte[] image, string mime)
    {
        using var data = new MemoryStream();
        data.WriteByte(1);
        data.Write(Encoding.Latin1.GetBytes(mime));
        data.WriteByte(0);
        data.WriteByte(3); // front cover
        data.Write(new byte[] { 0, 0 }); // empty UTF-16 description
        data.Write(image);
        AddFrame(output, "APIC", data.ToArray());
    }

    static void AddFrame(Stream output, string id, byte[] data)
    {
        output.Write(Encoding.ASCII.GetBytes(id));
        output.Write(new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, (byte)0, (byte)0 });
        output.Write(data);
    }

    static byte[] BuildFrame(string id, byte[] data)
    {
        using var frame = new MemoryStream();
        AddFrame(frame, id, data);
        return frame.ToArray();
    }

    static string ReadText(byte[] data)
    {
        if (data.Length < 2) return "";
        int encoding = data[0];
        Encoding decoder = encoding switch { 1 => Encoding.Unicode, 2 => Encoding.BigEndianUnicode, 3 => Encoding.UTF8, _ => Encoding.Latin1 };
        int start = 1;
        if (encoding == 1 && data.Length >= 3 && data[1] == 0xFF && data[2] == 0xFE) start = 3;
        else if (encoding == 2 && data.Length >= 3 && data[1] == 0xFE && data[2] == 0xFF) start = 3;
        string text = decoder.GetString(data, start, data.Length - start).Trim('\0', ' ', '\r', '\n', '\uFEFF');
        return text.Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
    }

    static string ReadComment(byte[] data)
    {
        if (data.Length < 5) return "";
        int p = 4;
        if (data[0] is 1 or 2)
        {
            while (p + 1 < data.Length && !(data[p] == 0 && data[p + 1] == 0)) p += 2;
            p = Math.Min(data.Length, p + 2);
        }
        else { while (p < data.Length && data[p] != 0) p++; p = Math.Min(data.Length, p + 1); }
        return p < data.Length ? ReadText(new[] { data[0] }.Concat(data.AsSpan(p).ToArray()).ToArray()) : "";
    }

    static (string mime, byte[]? image) ReadPicture(byte[] data, bool v22)
    {
        if (data.Length < 5) return ("image/jpeg", null);
        int encoding = data[0], p = 1;
        string mime;
        if (v22)
        {
            string format = Encoding.ASCII.GetString(data, p, 3).ToUpperInvariant();
            mime = format switch { "PNG" => "image/png", "JPG" => "image/jpeg", _ => "image/jpeg" };
            p += 3;
        }
        else
        {
            while (p < data.Length && data[p] != 0) p++;
            mime = Encoding.Latin1.GetString(data, 1, p - 1);
            p = Math.Min(data.Length, p + 1);
        }
        p = Math.Min(data.Length, p + 1); // picture type
        if (encoding is 1 or 2)
        {
            while (p + 1 < data.Length && !(data[p] == 0 && data[p + 1] == 0)) p += 2;
            p = Math.Min(data.Length, p + 2);
        }
        else { while (p < data.Length && data[p] != 0) p++; p = Math.Min(data.Length, p + 1); }
        return (string.IsNullOrEmpty(mime) ? "image/jpeg" : mime, p < data.Length ? data.AsSpan(p).ToArray() : null);
    }

    static int Syncsafe(byte[] b, int i) => ((b[i] & 0x7F) << 21) | ((b[i + 1] & 0x7F) << 14) | ((b[i + 2] & 0x7F) << 7) | (b[i + 3] & 0x7F);
    static int BigEndian(byte[] b, int i) => (b[i] << 24) | (b[i + 1] << 16) | (b[i + 2] << 8) | b[i + 3];

    static void WriteLegacyField(byte[] tag, int offset, int length, string value)
    {
        Array.Fill(tag, (byte)' ', offset, length);
        byte[] bytes = Encoding.Latin1.GetBytes(value.Trim());
        Array.Copy(bytes, 0, tag, offset, Math.Min(bytes.Length, length));
    }

    static void CopyRange(Stream source, Stream destination, long count)
    {
        var buffer = new byte[64 * 1024];
        while (count > 0)
        {
            int n = source.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (n == 0) throw new EndOfStreamException("The MP3 file changed while its tags were being saved.");
            destination.Write(buffer, 0, n);
            count -= n;
        }
    }
}
