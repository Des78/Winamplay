using System.Text;
using System.IO;

namespace Winamplay;

/// <summary>Collection membership stored as a relative-path M3U in each collection folder.</summary>
public static class CollectionIndex
{
    public static string PlaylistPath(LibraryLocation collection) => Path.Combine(collection.Folder, ".winamplay.m3u8");

    public static HashSet<string> Read(LibraryLocation collection)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var file = PlaylistPath(collection);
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
        File.WriteAllLines(temp, new[] { "#EXTM3U" }.Concat(files.Select(f => Path.GetRelativePath(collection.Folder, f))), new UTF8Encoding(false));
        File.Move(temp, playlist, true);
    }
}
