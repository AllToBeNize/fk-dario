using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace JustCode;

// A card floating over the window instead of a system dialog. A click beside it, or Esc, puts it away.
// It is a window of its own because the embedded pages would cover anything drawn inside the main window.
internal sealed class Floating : Window
{
    private readonly Window? over;
    private readonly bool brief;
    private bool gone, agreed;

    // A brief card also goes away when the user switches to another program.
    internal Floating(Window? over, FrameworkElement card, bool brief)
    {
        this.over = over is { IsVisible: true } ? over : null;
        this.brief = brief;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        UseLayoutRounding = true;
        var shade = new Border { Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), CornerRadius = new CornerRadius(over?.WindowState == WindowState.Maximized ? 0 : 8) };
        shade.MouseLeftButtonDown += (_, e) => { e.Handled = true; Away(); };
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        Content = new Grid { Children = { shade, card } };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Away(); } };
        Deactivated += (_, _) => { if (this.brief) Away(); };
        Closing += (_, _) => gone = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (this.over == null)
        {
            var area = SystemParameters.WorkArea;
            (Left, Top, Width, Height) = (area.Left, area.Top, area.Width, area.Height);
            return;
        }
        Owner = this.over;
        Cover();
        this.over.LocationChanged += Follow;
        this.over.SizeChanged += Follow;
        Closed += (_, _) =>
        {
            this.over.LocationChanged -= Follow;
            this.over.SizeChanged -= Follow;
        };
    }

    private void Follow(object? sender, EventArgs e) { if (!gone) Cover(); }

    private void Cover()
    {
        if (over?.Content is not FrameworkElement face || PresentationSource.FromVisual(face)?.CompositionTarget is not { } target) return;
        var corner = target.TransformFromDevice.Transform(face.PointToScreen(new Point()));
        (Left, Top, Width, Height) = (corner.X, corner.Y, Math.Max(200, face.ActualWidth), Math.Max(150, face.ActualHeight));
    }

    internal void Away()
    {
        if (gone) return;
        gone = true;
        Close();
    }

    private static Button Choice(string text, bool main, bool danger = false)
    {
        var button = new Button
        {
            Content = text, MinWidth = 84, Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(10, 0, 0, 0), FontSize = 14,
            Background = danger ? TerminalPane.Warning : main ? Theme.Of(143, 187, 255) : Theme.Of(48, 52, 51),
            Foreground = danger ? Theme.Of(24, 26, 25) : main ? Theme.Of(20, 34, 56) : Theme.Of(236, 238, 237)
        };
        AutomationProperties.SetName(button, text);
        return button;
    }

    internal static Border Card(string title, string text, string? yes, string no, Action<bool> done, bool danger = false)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var stay = Choice(no, yes == null);
        stay.Click += (_, _) => done(false);
        // The safe answer has the focus, so Enter alone never confirms.
        stay.Loaded += (_, _) => stay.Focus();
        buttons.Children.Add(stay);
        if (yes != null)
        {
            var go = Choice(yes, true, danger);
            go.Click += (_, _) => done(true);
            buttons.Children.Add(go);
        }
        var body = new DockPanel();
        var heading = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.Of(236, 238, 237), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(heading);
        body.Children.Add(buttons);
        body.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = text, FontSize = 14, LineHeight = 23, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Of(221, 225, 223) }
        });
        return new Border
        {
            Background = Theme.Of(38, 41, 40), BorderBrush = Theme.Of(71, 77, 74), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(24, 20, 24, 20), Margin = new Thickness(20), MinWidth = 300, MaxWidth = 480, Child = body
        };
    }

    internal static bool Ask(Window? owner, string text, string title, string yes, bool danger = false)
    {
        Floating? layer = null;
        layer = new Floating(owner, Card(title, text, yes, "取消", answer => { layer!.agreed = answer; layer.Away(); }, danger), false);
        layer.Title = title;
        layer.ShowDialog();
        return layer.agreed;
    }

    internal static void Tell(Window? owner, string text, string title)
    {
        Floating? layer = null;
        layer = new Floating(owner, Card(title, text, null, "知道了", _ => layer!.Away()), false) { Title = title };
        layer.ShowDialog();
    }
}
