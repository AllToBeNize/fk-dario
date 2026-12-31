using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JustCode;

// Thumbnails, file picker and paste for images waiting to be sent. Shared by the new conversation page and the terminal.
internal sealed class ImageTray : WrapPanel
{
    private readonly Func<string?> blocked;
    private readonly Action<string> tell;
    private readonly Action changed, focus;
    private SessionImages images = new();
    internal bool Adding { get; private set; }

    internal ImageTray(Func<string?> blocked, Action<string> tell, Action changed, Action focus)
    {
        this.blocked = blocked;
        this.tell = tell;
        this.changed = changed;
        this.focus = focus;
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(4, 4, 4, 0);
    }

    internal SessionImages Images
    {
        get => images;
        set { images = value; Refresh(); }
    }

    internal void Refresh()
    {
        Children.Clear();
        int number = 0;
        foreach (var (id, image) in images.Pending)
        {
            number++;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelHeight = 224;
            bitmap.StreamSource = new MemoryStream(image.Data, false);
            bitmap.EndInit();
            // Square thumbnail with a small close button on its corner.
            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            var picture = new Border
            {
                Width = 56, Height = 56, CornerRadius = new CornerRadius(10), Background = brush, BorderThickness = new Thickness(1),
                BorderBrush = Theme.Of(86, 93, 90)
            };
            AutomationProperties.SetName(picture, $"待发送图片 {number}，点击查看");
            picture.Cursor = Cursors.Hand;
            picture.ToolTip = "点击查看大图";
            picture.Focusable = true;
            picture.MouseLeftButtonUp += (_, e) => { e.Handled = true; Enlarge(id); };
            picture.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Enlarge(id); } };
            var remove = new Button
            {
                Content = "×", Width = 18, Height = 18, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0, -2, 0, 0), FontSize = 12,
                Margin = new Thickness(0, -6, -6, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Background = Theme.Of(86, 93, 90), ToolTip = "移除"
            };
            remove.SetResourceReference(StyleProperty, "RoundButton");
            AutomationProperties.SetName(remove, $"移除图片 {number}");
            remove.Click += (_, _) =>
            {
                images.Remove(id);
                tell("");
                Refresh();
                focus();
            };
            var item = new Grid { Margin = new Thickness(4, 8, 8, 4) };
            item.Children.Add(picture);
            item.Children.Add(remove);
            Children.Add(item);
        }
        Visibility = number == 0 ? Visibility.Collapsed : Visibility.Visible;
        changed();
    }

    private void Enlarge(string id)
    {
        var all = images.Pending.ToList();
        if (all.FindIndex(x => x.Key == id) is var index and >= 0)
            PictureWindow.Open(Window.GetWindow(this), all.Count, index, x => Task.FromResult<byte[]?>(all[x].Value.Data));
    }

    private async Task Add(IReadOnlyList<Func<byte[]>> sources)
    {
        if (Adding) return;
        if (blocked() is { } reason) { tell(reason); return; }
        // Decoding is asynchronous; the images stay with the conversation where they were added.
        var target = images;
        Adding = true;
        tell("正在处理图片…");
        changed();
        string problem = "";
        try
        {
            foreach (var source in sources) target.Add(await Task.Run(() => SessionImages.Normalize(source())));
        }
        catch (SetupException ex) { problem = ex.Message; }
        catch { problem = "无法读取图片，请检查文件位置和权限。"; }
        finally
        {
            Adding = false;
            tell(problem);
            Refresh();
        }
    }

    internal async void Pick()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要附加的图片", Multiselect = true, AddToRecent = false, CheckFileExists = true,
            Filter = "图片|*.png;*.jpg;*.jpeg;*.gif;*.webp"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            await Add(dialog.FileNames.Select(path => (Func<byte[]>)(() => SessionImages.ReadFile(path))).ToArray());
        focus();
    }

    // Leaves the event alone when the clipboard should be pasted as text.
    internal void Paste(KeyEventArgs e)
    {
        try
        {
            if (FromClipboard() is not { } sources) return;
            e.Handled = true;
            _ = Add(sources);
        }
        catch
        {
            e.Handled = true;
            tell("无法读取剪贴板，请重试。");
        }
    }

    private static IReadOnlyList<Func<byte[]>>? FromClipboard()
    {
        if (Clipboard.ContainsText()) return null;
        if (Clipboard.ContainsFileDropList())
            return Clipboard.GetFileDropList().Cast<string>()
                .Select(path => (Func<byte[]>)(() => SessionImages.ReadFile(path))).ToArray();
        if (!Clipboard.ContainsImage() || Clipboard.GetImage() is not { } bitmap) return null;
        // Clipboard bitmaps often carry an unused, fully transparent alpha channel.
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
        using var output = new MemoryStream();
        encoder.Save(output);
        var data = output.ToArray();
        return [() => data];
    }
}
