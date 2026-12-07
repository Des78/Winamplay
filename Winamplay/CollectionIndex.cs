using System.Text;
using System.IO;

namespace Winamplay;

/// <summary>Collection membership stored as paths to main-library files in each collection M3U.</summary>
public static class CollectionIndex
{
    public static string PlaylistPath(LibraryLocation collection)
    {
        var name = string.IsNullOrWhiteSpace(collection.Name) ? "Collection" : collection.Name.Trim();
        foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
        return Path.Combine(collection.Folder, $".winamplay.{name}.m3u8");
    }

    public static HashSet<string> Read(LibraryLocation collection)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var file = PlaylistPath(collection);
        if (!File.Exists(file)) file = Path.Combine(collection.Folder, ".winamplay.m3u8");
        if (!File.Exists(file)) return result;
        foreach (var line in File.ReadLines(file, Encoding.UTF8).Select(x => x.Trim()))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var path = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(collection.Folder, line));
            result.Add(path);
        }
        return result;
    }

    public static void Write(LibraryLocation collection, IEnumerable<string> files)
    {
        Directory.CreateDirectory(collection.Folder);
        var playlist = PlaylistPath(collection);
        var temp = playlist + ".tmp";
        var root = Path.GetPathRoot(Path.GetFullPath(collection.Folder));
        File.WriteAllLines(temp, new[] { "#EXTM3U" }.Concat(files.Select(f =>
        {
            var full = Path.GetFullPath(f);
            return string.Equals(root, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase)
                ? Path.GetRelativePath(collection.Folder, full) : full;
        })), new UTF8Encoding(false));
        File.Move(temp, playlist, true);
    }
}
