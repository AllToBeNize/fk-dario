using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// Shared by the main window and the modal desktop. No independent connection.
public sealed class ServerStatus : StackPanel
{
    private static readonly Brush TextColor = new SolidColorBrush(Color.FromRgb(219,229,243));
    private static readonly Brush Good = new SolidColorBrush(Color.FromRgb(123,219,175));
    private static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(141,190,255));
    private static readonly Brush Alert = new SolidColorBrush(Color.FromRgb(245,189,112));
    private readonly TextBlock path = Caption(), rtt = Caption(), cpu = Caption(), ram = Caption();
    private readonly TextBlock disk = Caption(), ramSize = Caption(), diskSize = Caption();
    private readonly ProgressBar cpuBar = Meter(), ramBar = Meter(), diskBar = Meter();

    private static TextBlock Caption() => new()
    {
        FontSize = 13, FontWeight = FontWeights.Medium, Foreground = TextColor, VerticalAlignment = VerticalAlignment.Center
    };

    private static ProgressBar Meter() => new()
    {
        Width = 42, Height = 5, Maximum = 100, Background = new SolidColorBrush(Color.FromRgb(59,68,82)),
        BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, Focusable = false
    };

    public ServerStatus()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        void Add(FrameworkElement element, int gap)
        {
            element.Margin = new Thickness(gap, 0, 0, 0);
            Children.Add(element);
        }
        path.Foreground = Blue;
        ramSize.Foreground = diskSize.Foreground = new SolidColorBrush(Color.FromRgb(178,191,211));
        Add(path,0); Add(rtt,9); Add(cpu,18); Add(cpuBar,7);
        Add(ram,18); Add(ramBar,7); Add(ramSize,8);
        Add(disk,18); Add(diskBar,7); Add(diskSize,8);
        ShowCapacities(false);
        AutomationProperties.SetName(cpuBar,"服务器 CPU 使用率");
        AutomationProperties.SetName(ramBar,"服务器内存使用率");
        AutomationProperties.SetName(diskBar,"服务器根分区使用率");
    }

    internal void ShowCapacities(bool show) =>
        ramSize.Visibility = diskSize.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    private static string Capacity(long used, long total) => total >= 1073741824
        ? $"{used/1073741824d:F1} / {total/1073741824d:F1} TiB"
        : $"{used/1048576d:F1} / {total/1048576d:F1} GiB";

    internal void Display(string? label, LiveStats? sample, bool compact = false, bool missing = false)
    {
        Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        path.Text = label ?? "";
        rtt.Text = sample != null ? $"实时延迟 {sample.RoundTripMs} ms" : missing ? "未更新" : "测量中";
        rtt.Foreground = sample == null ? TextColor : sample.RoundTripMs >= 150 ? Alert : Good;
        cpu.Text = sample?.Cpu is double used ? (used < 10 ? $"CPU {used:F1}%" : $"CPU {used:F0}%") : "CPU —";
        ram.Text = sample != null ? $"内存 {sample.Memory:F0}%" : "内存 —";
        disk.Text = sample?.Disk is double percentUsed ? $"磁盘 {percentUsed:F0}%" : "磁盘 —";
        void Gauge(ProgressBar bar, double? percent, Brush normal)
        {
            bar.Visibility = !compact && percent != null ? Visibility.Visible : Visibility.Collapsed;
            bar.Value = percent ?? 0;
            bar.Foreground = percent >= 90 ? Alert : normal;
        }
        Gauge(cpuBar, sample?.Cpu, Good);
        Gauge(ramBar, sample?.Memory, Blue);
        Gauge(diskBar, sample?.Disk, Blue);
        ramSize.Text = sample == null ? "" : Capacity(sample.UsedKiB, sample.TotalKiB);
        diskSize.Text = sample?.Disk == null ? "" : Capacity(sample.DiskUsedKiB, sample.DiskTotalKiB);
        ToolTip = sample == null ? "等待服务器的只读状态数据" :
            $"已连接的 SSH 往返耗时，含采样时间，每约 3 秒更新\nCPU 取相邻采样差值\n内存已用 / 总量  {ramSize.Text}\n" +
            (sample.Disk == null ? "根分区 / 暂无数据" : $"根分区 / 已用 / 总量  {diskSize.Text}");
        AutomationProperties.SetName(this, $"服务器 {path.Text} {rtt.Text} {cpu.Text} {ram.Text} {ramSize.Text} {disk.Text} {diskSize.Text}");
    }
}

public partial class MainWindow
{
    private CancellationTokenSource? watching;
    private DesktopWindow? activeDesktop;
    private LiveStats? latest;
    private bool missingSample;

    private void DisplayStats(string? path, LiveStats? sample, bool missing = false)
    {
        latest = sample;
        missingSample = missing;
        Vitals.Display(path, sample, missing: missing);
        activeDesktop?.Vitals.Display(path, sample, compact: true, missing: missing);
    }

    private void StopWatching()
    {
        var previous = watching;
        watching = null;
        if (previous != null) _ = previous.CancelAsync();
        DisplayStats(null, null);
        RouteInfo.Text = "";
        RouteInfo.Visibility = Visibility.Collapsed;
    }

    private async Task Watch(VpsSession current, PathChoice route)
    {
        StopWatching();
        RouteInfo.Text = route.Comparison;
        RouteInfo.Visibility = Visibility.Visible;
        DisplayStats(route.Path.Label, null);
        using var source = new CancellationTokenSource();
        watching = source;
        try
        {
            while (!source.IsCancellationRequested && current.Connected)
            {
                try
                {
                    await Task.Run(() => current.MonitorAsync(sample =>
                    {
                        _ = Dispatcher.InvokeAsync(() =>
                        {
                            if (watching == source && !source.IsCancellationRequested)
                                DisplayStats(route.Path.Label, sample);
                        });
                    }, source.Token));
                }
                catch (Exception) when (!source.IsCancellationRequested)
                {
                    if (watching != source || !current.Connected) break;
                    DisplayStats(route.Path.Label, null, missing: true);
                    await Task.Delay(TimeSpan.FromSeconds(10), source.Token);
                }
            }
        }
        catch (Exception) when (source.IsCancellationRequested) { }
        finally
        {
            if (watching == source)
            {
                watching = null;
                DisplayStats(null, null);
                RouteInfo.Text = "SSH 已断开。请断开管理连接后重新连接并测速。";
                Unconfirmed("SSH 连接已断开，请重新连接核实状态。");
                Stage("已断开", Red);
            }
        }
    }
}
