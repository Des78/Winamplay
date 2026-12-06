using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Winamplay;

/// <summary>
/// Playlist drag &amp; drop: drag items up/down to reorder (multi-selection supported), and drop
/// files/folders from Explorer at a specific position. A green line marks the insertion point.
/// </summary>
public partial class MainWindow
{
    const string InternalDragFormat = "Winamplay.PlaylistItems";
    const double AutoScrollZone = 24;

    Point _dragStart;
    PlaylistItem? _dragCandidate;
    bool _deferredSelect;
    ScrollViewer? _playlistScroll;

    // ---------------- starting a drag ----------------

    void PlaylistBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        _deferredSelect = false;

        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ScrollBar>(source) != null) return;
        var container = FindAncestor<ListBoxItem>(source);
        if (container?.DataContext is not PlaylistItem item) return;

        _dragStart = e.GetPosition(PlaylistBox);
        _dragCandidate = item;

        // Pressing on an item that is part of a multi-selection would normally collapse the
        // selection to that one item, making it impossible to drag the group. Defer that until
        // mouse-up, and only apply it if no drag happened.
        if (e.ClickCount == 1 && container.IsSelected && PlaylistBox.SelectedItems.Count > 1
            && Keyboard.Modifiers == ModifierKeys.None)
        {
            _deferredSelect = true;
            container.Focus();
            e.Handled = true;
        }
    }

    void PlaylistBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_deferredSelect && _dragCandidate != null)
        {
            PlaylistBox.SelectedItems.Clear();
            PlaylistBox.SelectedItem = _dragCandidate;
        }
        _deferredSelect = false;
        _dragCandidate = null;
    }

    void PlaylistBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate == null || e.LeftButton != MouseButtonState.Pressed) return;

        var delta = e.GetPosition(PlaylistBox) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var items = PlaylistBox.SelectedItems.Cast<PlaylistItem>().ToList();
        if (!items.Contains(_dragCandidate)) items = new List<PlaylistItem> { _dragCandidate };
        items = items.OrderBy(i => _playlist.IndexOf(i)).ToList();

        _deferredSelect = false;
        _dragCandidate = null;

        try
        {
            DragDrop.DoDragDrop(PlaylistBox, new DataObject(InternalDragFormat, items), DragDropEffects.Move);
        }
        finally
        {
            HideDropLine();
        }
    }

    // ---------------- drag over / drop ----------------

    void PlaylistBox_DragOver(object sender, DragEventArgs e)
    {
        bool internalDrag = e.Data.GetDataPresent(InternalDragFormat);
        bool fileDrag = e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!internalDrag && !fileDrag)
        {
            e.Effects = DragDropEffects.None;
            HideDropLine();
            e.Handled = true;
            return;
        }

        e.Effects = internalDrag ? DragDropEffects.Move : DragDropEffects.Copy;
        var pos = e.GetPosition(PlaylistBox);
        ShowDropLine(GetDropIndex(pos));
        AutoScroll(pos);
        e.Handled = true; // don't let the window-level handler override the effect
    }

    void PlaylistBox_DragLeave(object sender, DragEventArgs e)
    {
        // DragLeave also bubbles up when moving between items; only hide when truly leaving.
        var p = e.GetPosition(PlaylistBox);
        if (p.X < 0 || p.Y < 0 || p.X >= PlaylistBox.ActualWidth || p.Y >= PlaylistBox.ActualHeight)
            HideDropLine();
    }

    void PlaylistBox_Drop(object sender, DragEventArgs e)
    {
        HideDropLine();
        int index = GetDropIndex(e.GetPosition(PlaylistBox));

        if (e.Data.GetData(InternalDragFormat) is List<PlaylistItem> items)
        {
            MovePlaylistItems(items, index);
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            bool idle = !_isPlaying && !_isPaused;
            var added = AddPaths(paths, index);
            if (added.Count > 0)
            {
                PlaylistBox.SelectedItems.Clear();
                foreach (var a in added) PlaylistBox.SelectedItems.Add(a);
                PlaylistBox.ScrollIntoView(added[0]);
                if (idle) PlayIndex(_playlist.IndexOf(added[0]));
            }
        }
        e.Handled = true; // the window's Drop handler would append to the end
    }

    void MovePlaylistItems(List<PlaylistItem> items, int targetIndex)
    {
        var moving = items.Where(_playlist.Contains).OrderBy(i => _playlist.IndexOf(i)).ToList();
        if (moving.Count == 0) return;

        // Account for moved items that sit above the target: they shift it up once removed.
        int insertAt = targetIndex - moving.Count(i => _playlist.IndexOf(i) < targetIndex);
        foreach (var item in moving) _playlist.Remove(item);
        insertAt = Math.Clamp(insertAt, 0, _playlist.Count);
        for (int k = 0; k < moving.Count; k++) _playlist.Insert(insertAt + k, moving[k]);

        PlaylistBox.SelectedItems.Clear();
        foreach (var item in moving) PlaylistBox.SelectedItems.Add(item);
        PlaylistBox.ScrollIntoView(moving[0]);
    }

    // ---------------- helpers ----------------

    /// <summary>Insertion index (0..Count) for a point relative to the playlist.</summary>
    int GetDropIndex(Point pos)
    {
        var container = FindAncestor<ListBoxItem>(PlaylistBox.InputHitTest(pos) as DependencyObject);
        if (container != null)
        {
            int i = PlaylistBox.ItemContainerGenerator.IndexFromContainer(container);
            if (i >= 0)
            {
                var local = PlaylistBox.TranslatePoint(pos, container);
                return local.Y > container.ActualHeight / 2 ? i + 1 : i;
            }
        }
        return _playlist.Count; // empty area below the last item
    }

    void ShowDropLine(int index)
    {
        double y;
        if (_playlist.Count == 0)
        {
            y = 0;
        }
        else
        {
            bool after = index >= _playlist.Count;
            var container = PlaylistBox.ItemContainerGenerator.ContainerFromIndex(after ? _playlist.Count - 1 : index) as FrameworkElement;
            if (container == null || !container.IsVisible) { HideDropLine(); return; }
            y = container.TranslatePoint(new Point(0, 0), DropCanvas).Y + (after ? container.ActualHeight : 0);
        }

        y = Math.Clamp(y - 1, 0, Math.Max(0, DropCanvas.ActualHeight - 2));
        Canvas.SetTop(DropLine, y);
        Canvas.SetLeft(DropLine, 4);
        DropLine.Width = Math.Max(0, DropCanvas.ActualWidth - 12);
        DropLine.Visibility = Visibility.Visible;
    }

    void HideDropLine() => DropLine.Visibility = Visibility.Collapsed;

    void AutoScroll(Point pos)
    {
        _playlistScroll ??= FindDescendant<ScrollViewer>(PlaylistBox);
        if (_playlistScroll == null) return;
        if (pos.Y < AutoScrollZone) _playlistScroll.LineUp();
        else if (pos.Y > PlaylistBox.ActualHeight - AutoScrollZone) _playlistScroll.LineDown();
    }

    static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }
}
