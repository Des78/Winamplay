using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Windows.Media;

namespace Winamplay;

public sealed class TrackAssignmentWindow : DialogWindow
{
    public LibraryLocation? MainLocation => _main.SelectedItem as LibraryLocation;
    public bool ArtistSubfolder => _artistSubfolder.IsChecked == true;
    public IReadOnlyList<LibraryLocation> SelectedCollections => _checks.Where(x => x.IsChecked == true).Select(x => (LibraryLocation)x.Tag).ToList();
    readonly ComboBox _main = new() { ItemTemplate = NameTemplate(), MinWidth = 280, Margin = new Thickness(0, 5, 0, 12) };
    readonly CheckBox _artistSubfolder = new() { Content = "Artist sub-folder", Margin = new Thickness(0, 0, 0, 12) };
    readonly List<CheckBox> _checks = new();
    public TrackAssignmentWindow(IEnumerable<LibraryLocation> mains, IEnumerable<LibraryLocation> collections,
        string currentMain, IEnumerable<string> selected, bool? currentArtistSubfolder = null) : base("Assign Track")
    {
        Width = 400; SizeToContent = SizeToContent.Height;
        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(Heading("MAIN LOCATION"));
        _main.ItemsSource = mains.ToList(); _main.SelectedItem = _main.Items.Cast<LibraryLocation>().FirstOrDefault(x => Same(x.Folder, currentMain)); root.Children.Add(_main);
        _artistSubfolder.IsChecked = currentArtistSubfolder ?? (MainLocation?.GroupByArtist == true);
        _main.SelectionChanged += (_, _) => _artistSubfolder.IsChecked = MainLocation?.GroupByArtist == true;
        root.Children.Add(_artistSubfolder);
        root.Children.Add(Heading("COLLECTIONS"));
        var list = new StackPanel();
        foreach (var c in collections)
        {
            var cb = new CheckBox { Content = c.Name, Tag = c, IsChecked = selected.Any(x => Same(x, c.Folder)), Margin = new Thickness(0, 3, 0, 3) };
            _checks.Add(cb); list.Children.Add(cb);
        }
        root.Children.Add(new Border { Background = (Brush)Resources["Panel"], BorderBrush = (Brush)new BrushConverter().ConvertFromString("#262830")!, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 5, 0, 0),
            Child = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list } });
        var save = new Button { Content = "Apply", Width = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        save.Click += (_, _) => { if (_main.SelectedItem == null) { MessageBox.Show(this, "Choose a main location."); return; } DialogResult = true; };
        root.Children.Add(save); SetBody(root);
    }
    static DataTemplate NameTemplate()
    {
        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Name"));
        return new DataTemplate { VisualTree = tb };
    }
    static TextBlock Heading(string text) => new() { Text = text, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = (Brush)new BrushConverter().ConvertFromString("#7D828E")! };
    static bool Same(string a, string b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
