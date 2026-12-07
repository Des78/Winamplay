using System.Windows;
using System.Windows.Controls;
using System.IO;

namespace Winamplay;

public sealed class TrackAssignmentWindow : Window
{
    public LibraryLocation? MainLocation => _main.SelectedItem as LibraryLocation;
    public bool ArtistSubfolder => _artistSubfolder.IsChecked == true;
    public IReadOnlyList<LibraryLocation> SelectedCollections => _checks.Where(x => x.IsChecked == true).Select(x => (LibraryLocation)x.Tag).ToList();
    readonly ComboBox _main = new() { DisplayMemberPath = "Name", MinWidth = 280, Margin = new Thickness(0, 5, 0, 12) };
    readonly CheckBox _artistSubfolder = new() { Content = "Artist sub-folder", Margin = new Thickness(0, 0, 0, 12) };
    readonly List<CheckBox> _checks = new();
    public TrackAssignmentWindow(IEnumerable<LibraryLocation> mains, IEnumerable<LibraryLocation> collections,
        string currentMain, IEnumerable<string> selected, bool? currentArtistSubfolder = null)
    {
        Title = "Assign Track"; Width = 400; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterOwner; WindowStyle = WindowStyle.ToolWindow; ResizeMode = ResizeMode.NoResize;
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock { Text = "Main location" });
        _main.ItemsSource = mains.ToList(); _main.SelectedItem = _main.Items.Cast<LibraryLocation>().FirstOrDefault(x => Same(x.Folder, currentMain)); root.Children.Add(_main);
        _artistSubfolder.IsChecked = currentArtistSubfolder ?? (MainLocation?.GroupByArtist == true);
        _main.SelectionChanged += (_, _) => _artistSubfolder.IsChecked = MainLocation?.GroupByArtist == true;
        root.Children.Add(_artistSubfolder);
        root.Children.Add(new TextBlock { Text = "Collections" });
        foreach (var c in collections)
        {
            var cb = new CheckBox { Content = c.Name, Tag = c, IsChecked = selected.Any(x => Same(x, c.Folder)), Margin = new Thickness(2, 4, 2, 4) };
            _checks.Add(cb); root.Children.Add(cb);
        }
        var save = new Button { Content = "Apply", Width = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        save.Click += (_, _) => { if (_main.SelectedItem == null) { MessageBox.Show(this, "Choose a main location."); return; } DialogResult = true; };
        root.Children.Add(save); Content = root;
    }
    static bool Same(string a, string b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
