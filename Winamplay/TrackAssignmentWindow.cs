using System.Windows;
using System.Windows.Controls;
using System.IO;
using System.Windows.Media;
using System.Windows.Markup;

namespace Winamplay;

public sealed class TrackAssignmentWindow : DialogWindow
{
    static readonly ControlTemplate CollectionCheckTemplate = (ControlTemplate)XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type CheckBox}'><StackPanel Orientation='Horizontal'><Border x:Name='Box' Width='16' Height='16' CornerRadius='2' BorderThickness='1' BorderBrush='#656A75' Background='#22252C' VerticalAlignment='Center'><Grid><TextBlock x:Name='Tick' Text='✓' Foreground='#15161B' FontWeight='Bold' HorizontalAlignment='Center' Visibility='Collapsed'/><TextBlock x:Name='Dash' Text='−' Foreground='#15161B' FontWeight='Bold' HorizontalAlignment='Center' Visibility='Collapsed'/></Grid></Border><ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='True'/></StackPanel><ControlTemplate.Triggers><Trigger Property='IsChecked' Value='True'><Setter TargetName='Box' Property='Background' Value='#4CFF7A'/><Setter TargetName='Box' Property='BorderBrush' Value='#4CFF7A'/><Setter TargetName='Tick' Property='Visibility' Value='Visible'/></Trigger><Trigger Property='IsChecked' Value='{x:Null}'><Setter TargetName='Box' Property='Background' Value='#858A96'/><Setter TargetName='Box' Property='BorderBrush' Value='#A5A9B2'/><Setter TargetName='Dash' Property='Visibility' Value='Visible'/></Trigger></ControlTemplate.Triggers></ControlTemplate>");
    public LibraryLocation? MainLocation => _main.SelectedItem as LibraryLocation;
    public bool ArtistSubfolder => _artistSubfolder.IsChecked == true;
    public IReadOnlyDictionary<string, bool?> CollectionStates => _checks.ToDictionary(x => ((LibraryLocation)x.Tag).Folder, x => x.IsChecked, StringComparer.OrdinalIgnoreCase);
    readonly ComboBox _main = new() { ItemTemplate = NameTemplate(), MinWidth = 280, Margin = new Thickness(0, 5, 0, 12) };
    readonly CheckBox _artistSubfolder = new() { Content = "Artist sub-folder", Margin = new Thickness(0, 0, 0, 12) };
    readonly List<CheckBox> _checks = new();
    public TrackAssignmentWindow(IEnumerable<LibraryLocation> mains, IEnumerable<LibraryLocation> collections,
        string currentMain, IEnumerable<string> selected, bool? currentArtistSubfolder = null, IEnumerable<string>? mixed = null,
        string? fromLocationName = null) : base(string.IsNullOrWhiteSpace(fromLocationName) ? "ASSIGN TRACK" : $"ASSIGN TRACK - from {fromLocationName}")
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
        var mixedSet = (mixed ?? Array.Empty<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var c in collections)
        {
            var isMixed = mixedSet.Contains(c.Folder);
            var cb = new CheckBox { Content = c.Name, Tag = c, Template = CollectionCheckTemplate, IsThreeState = isMixed,
                IsChecked = isMixed ? null : selected.Any(x => Same(x, c.Folder)), Margin = new Thickness(0, 3, 0, 3) };
            if (isMixed) cb.Click += (_, _) => { if (cb.IsChecked == null) cb.IsChecked = true; cb.IsThreeState = false; };
            _checks.Add(cb); list.Children.Add(cb);
        }
        root.Children.Add(new Border { Background = (Brush)Resources["Panel"], BorderBrush = (Brush)new BrushConverter().ConvertFromString("#262830")!, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 5, 0, 0),
            Child = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list } });
        var save = new Button { Content = "Apply", Width = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        save.Click += (_, _) => { if (_main.SelectedItem == null) { MessageBox.Show(this, "Choose a main location."); return; } DialogResult = true; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            if (_main.SelectedItem == null) MessageBox.Show(this, "Choose a main location."); else DialogResult = true;
            e.Handled = true;
        };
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
