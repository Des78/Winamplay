using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;

namespace Winamplay;

/// <summary>Borderless dark window with the same title bar and palette as MainWindow.</summary>
public class DialogWindow : Window
{
    readonly ContentControl _body = new();

    protected DialogWindow(string title)
    {
        Title = title;
        Background = Brush("#15161B"); Foreground = Brush("#D8DAE0");
        FontFamily = new FontFamily("Segoe UI"); FontSize = 12;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; UseLayoutRounding = true; SnapsToDevicePixels = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { Close(); e.Handled = true; } };
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Winamplay;component/DialogTheme.xaml", UriKind.Relative) });
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 26, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });

        var close = new Button { Content = "", Style = (Style)Resources["DialogTitleButton"], ToolTip = "Close" };
        close.Click += (_, _) => Close();
        var label = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
        label.Children.Add(new Image { Source = TryIcon(), Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontWeight = FontWeights.Bold, FontSize = 10.5, Foreground = Brush("#9A9EA8"), VerticalAlignment = VerticalAlignment.Center });
        var bar = new Grid { Background = Brush("#1B1C22"), Height = 26 };
        bar.Children.Add(label);
        bar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { close } });

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); dock.Children.Add(bar); dock.Children.Add(_body);
        base.Content = new Border { BorderBrush = Brush("#2E3038"), BorderThickness = new Thickness(1), Child = dock };
    }

    /// <summary>Sets the dialog body shown under the title bar.</summary>
    protected void SetBody(UIElement body) => _body.Content = body;

    static ImageSource? TryIcon()
    {
        try { return new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/icon.png")); }
        catch { return null; }
    }
    static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
}
