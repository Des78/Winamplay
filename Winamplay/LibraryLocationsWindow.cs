using System.Windows;
using System.Windows.Controls;
using System.IO;

namespace Winamplay;

public sealed class LibraryLocationsWindow : DialogWindow
{
    readonly DataGrid _main = Grid(false);
    readonly DataGrid _collections = Grid(true);
    public List<LibraryLocation> MainFolders { get; private set; }
    public List<LibraryLocation> Collections { get; private set; }

    static DataGrid Grid(bool collection) => new() { AutoGenerateColumns = false, CanUserAddRows = true, CanUserSortColumns = false, Margin = new Thickness(0, 6, 0, 6),
        Columns = { new DataGridTextColumn { Header = "Name", Binding = new System.Windows.Data.Binding("Name") },
            new DataGridTextColumn { Header = "Folder", Binding = new System.Windows.Data.Binding("Folder"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) },
            new DataGridCheckBoxColumn { Header = "Group by artist", Binding = new System.Windows.Data.Binding("GroupByArtist") },
            new DataGridCheckBoxColumn { Header = "Copy files", Binding = new System.Windows.Data.Binding("CopyFiles"), Visibility = collection ? Visibility.Visible : Visibility.Collapsed } } };

    public LibraryLocationsWindow(IEnumerable<LibraryLocation> main, IEnumerable<LibraryLocation> collections) : base("Library Locations")
    {
        Width = 720; Height = 500;
        MainFolders = main.Where(x => !x.IsCollection).Select(Clone).ToList();
        Collections = collections.Select(Clone).ToList();
        _main.ItemsSource = MainFolders; _collections.ItemsSource = Collections;
        var tabs = new TabControl();
        var mainPanel = Panel(_main, MainFolders); var collectionPanel = Panel(_collections, Collections);
        tabs.Items.Add(new TabItem { Header = "Main folders", Content = mainPanel });
        tabs.Items.Add(new TabItem { Header = "Collections", Content = collectionPanel });
        var save = new Button { Content = "Save", Width = 80 };
        save.Click += (_, _) => { _main.CommitEdit(DataGridEditingUnit.Row, true); _collections.CommitEdit(DataGridEditingUnit.Row, true); if (Validate()) DialogResult = true; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            _main.CommitEdit(DataGridEditingUnit.Cell, true); _main.CommitEdit(DataGridEditingUnit.Row, true);
            _collections.CommitEdit(DataGridEditingUnit.Cell, true); _collections.CommitEdit(DataGridEditingUnit.Row, true);
            if (Validate()) DialogResult = true;
            e.Handled = true;
        };
        save.HorizontalAlignment = HorizontalAlignment.Right; save.Margin = new Thickness(0, 10, 0, 0);
        var root = new DockPanel { Margin = new Thickness(12) }; DockPanel.SetDock(save, Dock.Bottom); root.Children.Add(save); root.Children.Add(tabs); SetBody(root);
    }
    static LibraryLocation Clone(LibraryLocation x) => new() { Name = x.Name, Folder = x.Folder, GroupByArtist = x.GroupByArtist, IsCollection = x.IsCollection, CopyFiles = x.CopyFiles };
    static UIElement Panel(DataGrid grid, List<LibraryLocation> items)
    {
        Button Icon(string glyph, string name, string tip)
        {
            var button = new Button { Content = glyph, ToolTip = tip, FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 14, Width = 32, Height = 28, Margin = new Thickness(0, 0, 4, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, name); return button;
        }
        var add = Icon("\uE710", "Add folder", "Add folder");
        add.Click += (_, _) => { var d = new Microsoft.Win32.OpenFolderDialog { Title = "Select folder" }; if (d.ShowDialog() == true) items.Add(new LibraryLocation { Name = Path.GetFileName(d.FolderName), Folder = d.FolderName }); grid.Items.Refresh(); };
        var remove = Icon("\uE738", "Remove selected", "Remove selected folder");
        var up = Icon("\uE74A", "Move up", "Move selected folder up");
        var down = Icon("\uE74B", "Move down", "Move selected folder down");
        void Move(int delta)
        {
            var item = grid.SelectedItem as LibraryLocation;
            var from = item == null ? -1 : items.IndexOf(item); var to = from + delta;
            if (from < 0 || to < 0 || to >= items.Count) return;
            items.RemoveAt(from); items.Insert(to, item!); grid.Items.Refresh(); grid.SelectedItem = item;
        }
        up.Click += (_, _) => Move(-1); down.Click += (_, _) => Move(1);
        remove.Click += (_, _) => { if (grid.SelectedItem is LibraryLocation selected) { items.Remove(selected); grid.Items.Refresh(); } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 6) };
        buttons.Children.Add(add); buttons.Children.Add(remove); buttons.Children.Add(up); buttons.Children.Add(down);
        var p = new DockPanel(); DockPanel.SetDock(buttons, Dock.Top); p.Children.Add(buttons); p.Children.Add(grid); return p;
    }
    bool Validate()
    {
        var mains = MainFolders.Where(x => !string.IsNullOrWhiteSpace(x.Folder)).Select(x => Path.GetFullPath(x.Folder).TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var c in Collections.Where(x => !string.IsNullOrWhiteSpace(x.Folder)))
            if (mains.Contains(Path.GetFullPath(c.Folder).TrimEnd('\\'))) { MessageBox.Show(this, "A folder cannot be both a main folder and a collection."); return false; }
        return true;
    }
}
