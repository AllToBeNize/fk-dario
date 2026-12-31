using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace JustCode;

// Taskbar badge for conversations that finished or need an answer while the user was elsewhere.
public partial class MainWindow
{
    private bool badgeReady;
    private int badge;

    private bool Watching(LiveSession live) => IsActive && WindowState != WindowState.Minimized && live == Current && DailyTab.IsChecked == true;

    private void SetUpBadge()
    {
        if (badgeReady) return;
        badgeReady = true;
        TaskbarItemInfo = new TaskbarItemInfo();
        Activated += (_, _) =>
        {
            if (Current is { } live && DailyTab.IsChecked == true && unread.Remove(live.Id)) ShowLive();
        };
    }

    // The official screen can look idle for a moment between two steps, so only a lasting change counts.
    private async void Notice(LiveSession live)
    {
        var state = live.Pane!.Activity;
        if (state is not (SessionActivity.Idle or SessionActivity.Waiting) || !live.Pane.HasSubmitted) return;
        await Task.Delay(1500);
        if (!lives.Contains(live) || live.Pane.Activity != state) return;
        SessionDesk.Bump(live.Id);
        if (Watching(live) || !unread.Add(live.Id)) return;
        ShowLive();
        if (!IsActive) Flash();
    }

    private async void ShowBadge()
    {
        int count = unread.Count(id => SessionDesk.LabelOf(id) != null);
        if (count == badge || TaskbarItemInfo == null) return;
        bool more = count > badge;
        badge = count;
        TaskbarItemInfo.Description = count == 0 ? "" : $"{count} 个对话有新进展";
        if (count == 0) { TaskbarItemInfo.Overlay = null; return; }
        // A short hop when something new arrives, unless Windows animations are off.
        if (more && SystemParameters.ClientAreaAnimation)
            foreach (double height in new[] { 0.0, 7, 11, 7, 0, 4, 0 })
            {
                TaskbarItemInfo.Overlay = Badge(count, height);
                await Task.Delay(45);
                if (badge != count) return;
            }
        TaskbarItemInfo.Overlay = Badge(count);
    }

    // White number on a dark disc. The transparent frame keeps the size fixed while it moves.
    internal static ImageSource Badge(int count, double lift = 0)
    {
        var drawing = new DrawingGroup();
        using (var draw = drawing.Open())
        {
            draw.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 32));
            double middle = lift > 0 ? 18 - lift / 2 : 16, radius = lift > 0 ? 13.5 : 16;
            draw.DrawEllipse(new SolidColorBrush(Color.FromRgb(32, 33, 35)), null, new Point(16, middle), radius, radius);
            var text = new FormattedText(count > 9 ? "9+" : count.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), count > 9 ? 17 : 22, Brushes.White, 1);
            draw.DrawText(text, new Point(16 - text.Width / 2, middle - text.Height / 2));
        }
        drawing.Freeze();
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo { internal uint Size; internal nint Window; internal uint Flags, Count, Timeout; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    // One nudge of the taskbar button. The number stays, the highlight does not.
    private async void Flash()
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = new WindowInteropHelper(this).Handle, Flags = 2, Count = 1 };
        if (info.Window == 0) return;
        FlashWindowEx(ref info);
        await Task.Delay(900);
        info.Flags = info.Count = 0;
        FlashWindowEx(ref info);
    }
}
