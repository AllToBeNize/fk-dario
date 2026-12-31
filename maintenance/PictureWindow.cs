using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JustCode;

// Full-size view of one attached picture, floating over the window. Nothing is written to disk.
internal static class PictureWindow
{
    internal static Border Frame(BitmapSource bitmap)
    {
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        return new Border
        {
            Child = image, Margin = new Thickness(32), Padding = new Thickness(6), CornerRadius = new CornerRadius(12),
            Background = Theme.Of(24, 26, 25), BorderBrush = Theme.Of(71, 77, 74), BorderThickness = new Thickness(1)
        };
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

    internal static void Open(Window? owner, byte[] data)
    {
        try
        {
            new Floating(owner, Frame(Read(data)), true) { Title = "图片" }.Show();
        }
        catch (Exception error) when (error is NotSupportedException or IOException or ArgumentException or InvalidOperationException) { }
    }
}

internal sealed partial class TerminalPane
{
    // The picture of an earlier message: from memory, otherwise from the conversation's own transcript.
    private async void OpenPicture(string? id)
    {
        if (id == null || !new ImageRequest(id).Valid) return;
        byte[]? raw = null;
        try { raw = images.Find(new ImageRequest(id)) is { Ok: true, Data: { } kept } ? kept : await FetchPicture(id); }
        catch { /* Reported below. */ }
        if (disposed) return;
        if (raw != null) PictureWindow.Open(Window.GetWindow(this), raw);
        else ShowNote("暂时取不到这张图片。请等对话连接后再点一次。");
    }
}
