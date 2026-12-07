using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Winamplay;

public partial class Id3TagEditorWindow : Window
{
    Id3TagDocument _document;
    byte[]? _artwork;
    string _mimeType;
    readonly Action? _beforeWrite;
    readonly Action? _afterWrite;
    public string FilePath { get; }

    public Id3TagEditorWindow(string filePath, Action? beforeWrite = null, Action? afterWrite = null)
    {
        InitializeComponent();
        FilePath = filePath;
        _beforeWrite = beforeWrite;
        _afterWrite = afterWrite;
        _document = Id3TagDocument.Read(filePath);
        _artwork = _document.Artwork;
        _mimeType = _document.ArtworkMimeType;
        TitleBox.Text = _document.Title;
        ArtistBox.Text = _document.Artist;
        AlbumBox.Text = _document.Album;
        AlbumArtistBox.Text = _document.AlbumArtist;
        YearBox.Text = _document.Year;
        TrackBox.Text = _document.Track;
        GenreBox.Text = _document.Genre;
        CommentBox.Text = _document.Comment;
        FileText.Text = filePath;
        FileText.ToolTip = filePath;
        ShowArtwork();
        StatusText.Text = "Changes are written to the MP3 file.";
    }

    void ShowArtwork()
    {
        var image = _artwork == null ? null : DecodeImage(_artwork);
        ArtworkImage.Source = image;
        ArtworkInfo.Text = image == null ? "No embedded artwork" : $"Embedded cover · {_mimeType}";
    }

    static BitmapImage? DecodeImage(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 500;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    void LoadArtwork_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load cover artwork",
            Filter = "Image files (*.jpg;*.jpeg;*.png;*.gif;*.bmp)|*.jpg;*.jpeg;*.png;*.gif;*.bmp|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dialog.FileName);
            if (DecodeImage(bytes) == null)
            {
                MessageBox.Show(this, "This file could not be opened as an image.", "Load artwork", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _artwork = bytes;
            _mimeType = Path.GetExtension(dialog.FileName).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".gif" => "image/gif", ".bmp" => "image/bmp", _ => "image/jpeg",
            };
            ShowArtwork();
            StatusText.Text = "Cover image loaded. Save changes to embed it.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Load artwork", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void SaveArtwork_Click(object sender, RoutedEventArgs e)
    {
        if (_artwork == null)
        {
            MessageBox.Show(this, "This track has no cover image to save.", "Save artwork", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string extension = _mimeType switch { "image/png" => ".png", "image/gif" => ".gif", "image/bmp" => ".bmp", _ => ".jpg" };
        var dialog = new SaveFileDialog
        {
            Title = "Save cover artwork",
            Filter = "Image file (*" + extension + ")|*" + extension + "|All files (*.*)|*.*",
            FileName = Path.GetFileNameWithoutExtension(FilePath) + "-cover" + extension,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dialog.FileName, _artwork);
            StatusText.Text = "Cover image saved.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save artwork", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void RemoveArtwork_Click(object sender, RoutedEventArgs e)
    {
        _artwork = null;
        ShowArtwork();
        StatusText.Text = "Cover image removed. Save changes to update the file.";
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _document.Title = TitleBox.Text;
            _document.Artist = ArtistBox.Text;
            _document.Album = AlbumBox.Text;
            _document.AlbumArtist = AlbumArtistBox.Text;
            _document.Year = YearBox.Text;
            _document.Track = TrackBox.Text;
            _document.Genre = GenreBox.Text;
            _document.Comment = CommentBox.Text;
            _document.Artwork = _artwork;
            _document.ArtworkMimeType = _mimeType;
            _beforeWrite?.Invoke();
            try { _document.Save(FilePath); }
            finally { _afterWrite?.Invoke(); }
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "The tags could not be saved. Check that the file is writable and isn't being edited by another app.\n\n" + ex.Message,
                "Save song tags", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        Close();
        e.Handled = true;
    }
}
