namespace Winamplay;

public sealed class LibraryLocation
{
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public bool GroupByArtist { get; set; }
    public bool IsCollection { get; set; }
    public bool CopyFiles { get; set; } = true;
}
