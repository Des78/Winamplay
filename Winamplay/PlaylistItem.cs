using System.ComponentModel;

namespace Winamplay;

public sealed class PlaylistItem : INotifyPropertyChanged
{
    string _title;
    string? _artist;
    TimeSpan? _duration;
    int _number;
    bool _isCurrent;

    public PlaylistItem(string path)
    {
        Path = path;
        _title = System.IO.Path.GetFileNameWithoutExtension(path);
    }

    public string Path { get; private set; }
    public void UpdatePath(string path) { Path = path; Raise(nameof(Path)); }
    public string? Album { get; set; }
    public string? AlbumArtist { get; set; }
    public bool MetadataLoaded { get; set; }

    public string Title
    {
        get => _title;
        set { _title = value; Raise(nameof(Title)); Raise(nameof(Display)); }
    }

    public string? Artist
    {
        get => _artist;
        set { _artist = value; Raise(nameof(Artist)); Raise(nameof(Display)); }
    }

    public TimeSpan? Duration
    {
        get => _duration;
        set { _duration = value; Raise(nameof(Duration)); Raise(nameof(DurationText)); }
    }

    public int Number
    {
        get => _number;
        set { if (_number != value) { _number = value; Raise(nameof(Number)); } }
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set { if (_isCurrent != value) { _isCurrent = value; Raise(nameof(IsCurrent)); } }
    }

    public string Display => string.IsNullOrWhiteSpace(Artist) ? Title : $"{Artist} - {Title}";
    public string DurationText => Duration is { } d ? MainWindow.FormatTime(d) : "";

    // Used by screen readers / UI Automation as the list item's name.
    public override string ToString() => Display;

    public void Apply(TrackInfo info)
    {
        if (!string.IsNullOrWhiteSpace(info.Title)) Title = info.Title!;
        Artist = info.Artist;
        AlbumArtist = info.AlbumArtist;
        Album = info.Album;
        if (info.Duration is { } d && d > TimeSpan.Zero) Duration = d;
        MetadataLoaded = true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
