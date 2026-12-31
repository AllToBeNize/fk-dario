using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JustCode;

// Attached pictures at full size, floating over the window: zoom, drag, and step through. Nothing is written to disk.
internal sealed class PictureWindow : Grid
{
    private readonly int count;
    private readonly Func<int, Task<byte[]?>> load;
    private readonly Canvas table = new() { ClipToBounds = true, Background = Brushes.Transparent };
    private readonly Image image = new() { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed };
    private readonly TextBlock note = new() { FontSize = 14, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    private readonly TextBlock place = new() { FontSize = 13, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) };
    private readonly Button percent, back, next;
    private BitmapSource? bitmap;
    private Point at, grip;
    private bool fitted = true, dragging, moved;
    private Action away = () => { };

    internal int Index { get; private set; }
    // Screen pixels for one picture pixel, so 1 is exactly sharp on every display scale.
    internal double Zoom { get; private set; } = 1;
    internal bool Ready => bitmap != null;

    private PictureWindow(int count, int index, Func<int, Task<byte[]?>> load)
    {
        (this.count, this.load, Index) = (count, load, index);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        table.Children.Add(image);
        Children.Add(table);
        Children.Add(note);
        back = Tool("‹", "上一张", () => Step(-1), 44, 24);
        next = Tool("›", "下一张", () => Step(1), 44, 24);
        (back.HorizontalAlignment, next.HorizontalAlignment) = (HorizontalAlignment.Left, HorizontalAlignment.Right);
        back.Margin = next.Margin = new Thickness(16);
        var close = Tool("×", "关闭", () => away(), 36, 20);
        (close.HorizontalAlignment, close.VerticalAlignment, close.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(16));
        percent = Tool("100%", "在适合窗口和原始大小之间切换", Toggle, 62, 13);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16) };
        if (count > 1) bar.Children.Add(place);
        bar.Children.Add(Tool("−", "缩小", () => ZoomTo(Zoom / 1.25), 36, 18));
        bar.Children.Add(percent);
        bar.Children.Add(Tool("＋", "放大", () => ZoomTo(Zoom * 1.25), 36, 16));
        foreach (var part in new UIElement[] { back, next, close, bar }) Children.Add(part);
        table.SizeChanged += (_, _) => { if (fitted) Fit(); else Place(); };
        table.MouseWheel += (_, e) => { e.Handled = true; ZoomTo(Zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2), e.GetPosition(table)); };
        table.MouseLeftButtonDown += Press;
        table.MouseMove += Drag;
        table.MouseLeftButtonUp += (_, _) => { dragging = false; table.ReleaseMouseCapture(); };
    }

    private static Button Tool(string text, string name, Action run, double width, double size)
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(Border.CornerRadiusProperty, new CornerRadius(18));
        face.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        face.AppendChild(content);
        var quiet = new SolidColorBrush(Color.FromArgb(190, 32, 34, 33));
        var button = new Button
        {
            Content = text, ToolTip = name, Width = width, Height = width == 44 ? 44 : 36, FontSize = size, Foreground = Brushes.White, Background = quiet, Cursor = Cursors.Hand,
            Margin = new Thickness(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center, Focusable = false, Template = new ControlTemplate(typeof(Button)) { VisualTree = face }
        };
        button.MouseEnter += (_, _) => button.Background = new SolidColorBrush(Color.FromArgb(230, 80, 86, 83));
        button.MouseLeave += (_, _) => button.Background = quiet;
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => run();
        return button;
    }

    private double Dots => VisualTreeHelper.GetDpi(this).DpiScaleX;
    private double FitZoom => bitmap == null ? 1 : Math.Min(1, Math.Min(Math.Max(50, table.ActualWidth - 40) * Dots / bitmap.PixelWidth, Math.Max(50, table.ActualHeight - 80) * Dots / bitmap.PixelHeight));

    internal void Step(int by)
    {
        if (Index + by < 0 || Index + by >= count) return;
        Index += by;
        _ = Show();
    }

    private async Task Show()
    {
        int wanted = Index;
        (back.Visibility, next.Visibility) = (wanted > 0 ? Visibility.Visible : Visibility.Collapsed, wanted < count - 1 ? Visibility.Visible : Visibility.Collapsed);
        place.Text = $"{wanted + 1} / {count}";
        bitmap = null;
        image.Visibility = Visibility.Collapsed;
        note.Text = "正在取图片…";
        BitmapSource? found = null;
        try { if (await load(wanted) is { } data) found = Read(data); }
        catch { /* Reported below. */ }
        if (wanted != Index) return;
        bitmap = found;
        note.Text = found == null ? "暂时取不到这张图片。请等对话连接后再试。" : "";
        image.Source = found;
        image.Visibility = found == null ? Visibility.Collapsed : Visibility.Visible;
        Fit();
    }

    private void Fit()
    {
        if (bitmap == null) return;
        fitted = true;
        Zoom = FitZoom;
        at = new Point((table.ActualWidth - bitmap.PixelWidth * Zoom / Dots) / 2, (table.ActualHeight - bitmap.PixelHeight * Zoom / Dots) / 2);
        Place();
    }

    internal void Toggle() { if (fitted && Zoom < 1) ZoomTo(1); else if (fitted) ZoomTo(2); else Fit(); }

    // Keeps the point under the mouse, or the middle, where it is.
    internal void ZoomTo(double zoom, Point? around = null)
    {
        if (bitmap == null) return;
        zoom = Math.Clamp(zoom, Math.Min(FitZoom, 0.1), 8);
        var center = around ?? new Point(table.ActualWidth / 2, table.ActualHeight / 2);
        double by = zoom / Zoom;
        at = new Point(center.X - (center.X - at.X) * by, center.Y - (center.Y - at.Y) * by);
        Zoom = zoom;
        fitted = false;
        Place();
    }

    private void Place()
    {
        if (bitmap == null) return;
        double width = bitmap.PixelWidth * Zoom / Dots, height = bitmap.PixelHeight * Zoom / Dots;
        // A picture smaller than the window is centered; a larger one cannot be dragged out of sight.
        static double Hold(double value, double size, double room) => size <= room ? (room - size) / 2 : Math.Clamp(value, room - size, 0);
        at = new Point(Hold(at.X, width, table.ActualWidth), Hold(at.Y, height, table.ActualHeight));
        (image.Width, image.Height) = (width, height);
        Canvas.SetLeft(image, Math.Round(at.X * Dots) / Dots);
        Canvas.SetTop(image, Math.Round(at.Y * Dots) / Dots);
        percent.Content = $"{Zoom * 100:F0}%";
    }

    private void Press(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!ReferenceEquals(e.OriginalSource, image)) { away(); return; }
        if (e.ClickCount == 2) { if (fitted) ZoomTo(Zoom < 1 ? 1 : 2, e.GetPosition(table)); else Fit(); return; }
        (dragging, moved, grip) = (true, false, e.GetPosition(table));
        table.CaptureMouse();
    }

    private void Drag(object sender, MouseEventArgs e)
    {
        if (!dragging) return;
        var now = e.GetPosition(table);
        if (!moved && (now - grip).Length < 3) return;
        moved = true;
        at += now - grip;
        grip = now;
        fitted = false;
        Place();
    }

    private void Key(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == System.Windows.Input.Key.Left) Step(-1);
        else if (e.Key == System.Windows.Input.Key.Right) Step(1);
        else if (e.Key is System.Windows.Input.Key.Add or System.Windows.Input.Key.OemPlus) ZoomTo(Zoom * 1.25);
        else if (e.Key is System.Windows.Input.Key.Subtract or System.Windows.Input.Key.OemMinus) ZoomTo(Zoom / 1.25);
        else if (e.Key is System.Windows.Input.Key.D0 or System.Windows.Input.Key.NumPad0) Fit();
        else e.Handled = false;
    }

    internal static BitmapSource Read(byte[] data)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = new MemoryStream(data, false);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    internal static PictureWindow Open(Window? owner, int count, int index, Func<int, Task<byte[]?>> load)
    {
        var card = new PictureWindow(count, index, load);
        var layer = new Floating(owner, card, true) { Title = "图片" };
        (card.HorizontalAlignment, card.VerticalAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        card.away = layer.Away;
        layer.PreviewKeyDown += card.Key;
        layer.Show();
        _ = card.Show();
        return card;
    }
}

internal sealed partial class TerminalPane
{
    // The picture of an earlier message: from memory, otherwise from the conversation's own transcript.
    // The others of this conversation can be reached from there.
    private void OpenPicture(string? id, IReadOnlyList<string> all)
    {
        if (id == null || !new ImageRequest(id).Valid) return;
        var list = all.Where(x => new ImageRequest(x).Valid).Distinct().ToList();
        if (!list.Contains(id)) list = [id];
        PictureWindow.Open(Window.GetWindow(this), list.Count, list.IndexOf(id), async index =>
            images.Find(new ImageRequest(list[index])) is { Ok: true, Data: { } kept } ? kept : disposed ? null : await FetchPicture(list[index]));
    }
}
