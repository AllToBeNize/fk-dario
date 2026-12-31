using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace JustCode;

// The tool row doubles as the title bar: drag it to move, double-click to maximize.
public partial class MainWindow
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Area { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Screen { internal int Size; internal Area Whole, Work; internal int Flags; }
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref Screen info);

    private void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        bool full = WindowState == WindowState.Maximized;
        MaximizeWindow.Content = Geometry.Parse(full ? "M0.5,2.5 H7.5 V9.5 H0.5 Z M2.5,2.5 V0.5 H9.5 V7.5 H7.5" : "M0.5,0.5 H9.5 V9.5 H0.5 Z");
        MaximizeWindow.ToolTip = full ? "还原" : "最大化";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeWindow, full ? "还原" : "最大化");
        if (WindowState != WindowState.Minimized) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, FitScreen);
    }

    // A maximized window reaches past the screen edges by its hidden border. Keep the content inside the work area.
    private void FitScreen()
    {
        var content = (FrameworkElement)Content;
        content.Margin = new Thickness();
        if (WindowState != WindowState.Maximized) return;
        UpdateLayout();
        var info = new Screen { Size = Marshal.SizeOf<Screen>() };
        if (!GetMonitorInfo(MonitorFromWindow(new WindowInteropHelper(this).Handle, 2), ref info)) return;
        var scale = VisualTreeHelper.GetDpi(this);
        var from = content.PointToScreen(new Point());
        var to = content.PointToScreen(new Point(content.ActualWidth, content.ActualHeight));
        static double Inside(double value) => Math.Clamp(value, 0, 24);
        content.Margin = new Thickness(Inside((info.Work.Left - from.X) / scale.DpiScaleX), Inside((info.Work.Top - from.Y) / scale.DpiScaleY),
            Inside((to.X - info.Work.Right) / scale.DpiScaleX), Inside((to.Y - info.Work.Bottom) / scale.DpiScaleY));
    }
}
