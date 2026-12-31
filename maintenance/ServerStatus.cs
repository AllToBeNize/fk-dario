using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// What the server has, next to how busy it is. Sizes are in KiB.
internal sealed record ServerSize(int? Cores, string? Cpu, long[]? Memory, long[]? Disk)
{
    internal static ServerSize? Parse(System.Text.Json.JsonElement report)
    {
        if (!report.TryGetProperty("size", out var size) || size.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        long[]? Pair(string name) => size.TryGetProperty(name, out var pair) && pair.ValueKind == System.Text.Json.JsonValueKind.Array && pair.GetArrayLength() == 2 &&
            pair[0].TryGetInt64(out long used) && pair[1].TryGetInt64(out long total) && used >= 0 && total > 0 ? [used, total] : null;
        return new(size.TryGetProperty("cores", out var cores) ? cores.TryGetInt32Safe() : null,
            size.TryGetProperty("model", out var model) && model.ValueKind == System.Text.Json.JsonValueKind.String ? model.GetString() : null, Pair("memory"), Pair("disk"));
    }
}

// Both windows display the existing management connection's samples.
public sealed class ServerStatus : StackPanel
{
    private static readonly Brush TextColor = Theme.Of(219,229,243);
    private static readonly Brush Good = Theme.Of(123,219,175);
    private static readonly Brush Blue = Theme.Of(141,190,255);
    private static readonly Brush Alert = Theme.Of(245,189,112);
    private static readonly Brush Quiet = Theme.Of(169,175,172);
    private readonly StackPanel link;
    private readonly TextBlock cpuName = Named("CPU"), ramName = Named("内存"), diskName = Named("磁盘"), cpuNote = Caption(), route = Caption();
    private readonly TextBlock path = Caption(), rtt = Caption(), cpu = Caption(), ram = Caption();
    private readonly TextBlock disk = Caption(), ramSize = Caption(), diskSize = Caption();
    private readonly ProgressBar cpuBar = Meter(), ramBar = Meter(), diskBar = Meter();

    private static TextBlock Named(string text)
    {
        var name = Caption();
        name.Text = text;
        return name;
    }

    private readonly List<DockPanel> heads = [];
    private readonly HoverCard card;
    private bool capacities;
    private ServerSize? size;
    private bool offered;
    internal event Action? EnableRequested;
    // Why the server cannot be read without a conversation. Shown in the details, never as a number.
    internal string Problem = "";

    private static TextBlock Caption() => new()
    {
        FontSize = 12, Foreground = TextColor, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap
    };

    private static ProgressBar Meter() => new()
    {
        Height = 3, MinHeight = 3, Maximum = 100, Background = Theme.Of(60,65,63),
        BorderThickness = new Thickness(0), Margin = new Thickness(0, 4, 0, 0), Focusable = false
    };

    // Same shape as the account limits in the session list: name and share, a thin bar, details below.
    private StackPanel Cell(TextBlock name, TextBlock value, ProgressBar? bar, TextBlock detail)
    {
        name.Foreground = detail.Foreground = Quiet;
        value.Margin = new Thickness(8, 0, 0, 0);
        detail.FontSize = 11;
        detail.Margin = new Thickness(0, 3, 0, 0);
        var head = new DockPanel();
        DockPanel.SetDock(value, Dock.Right);
        head.Children.Add(value);
        head.Children.Add(name);
        heads.Add(head);
        var cell = new StackPanel { Margin = new Thickness(Children.Count == 0 ? 0 : 22, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        cell.Children.Add(head);
        // Without a gauge, the same space keeps the details on one line with the other cells.
        if (bar == null) cell.Children.Add(new Border { Height = 7 });
        else
        {
            bar.Width = 72;
            bar.HorizontalAlignment = HorizontalAlignment.Left;
            cell.Children.Add(bar);
        }
        cell.Children.Add(detail);
        Children.Add(cell);
        return cell;
    }

    public ServerStatus()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        Background = Brushes.Transparent;
        path.Text = "延迟";
        link = Cell(path, rtt, null, route);
        Cell(cpuName, cpu, cpuBar, cpuNote);
        Cell(ramName, ram, ramBar, ramSize);
        Cell(diskName, disk, diskBar, diskSize);
        card = new HoverCard(this, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        cpuNote.Background = Brushes.Transparent;
        cpuNote.MouseLeftButtonUp += (_, _) => { if (offered) EnableRequested?.Invoke(); };
        ShowCapacities(false);
        AutomationProperties.SetName(cpuBar,"服务器 CPU 使用率");
        AutomationProperties.SetName(ramBar,"服务器内存使用率");
        AutomationProperties.SetName(diskBar,"服务器根分区使用率");
    }

    // Full cells share one width so the bars line up. Compact ones only take the space of their text.
    private void Arrange(bool compact)
    {
        foreach (var head in heads) head.HorizontalAlignment = HorizontalAlignment.Left;
        foreach (var head in heads.Skip(1)) head.Width = compact ? double.NaN : 72;
        // An empty line under the CPU keeps its bar level with the others.
        cpuNote.Text = size?.Cores is { } cores ? $"{cores} 核" : offered ? "点击启用" : " ";
        cpuNote.Foreground = offered ? Blue : Quiet;
        cpuNote.Cursor = offered ? System.Windows.Input.Cursors.Hand : null;
    }

    internal void ShowCapacities(bool show)
    {
        capacities = show;
        ShowDetails();
    }

    private void ShowDetails()
    {
        // The amounts are always shown; only the connection label needs a wide window.
        bool details = offered || size?.Cores != null || ramSize.Text.Length > 0;
        cpuNote.Visibility = ramSize.Visibility = diskSize.Visibility = route.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        route.MaxWidth = capacities ? double.PositiveInfinity : 0;
    }

    private static string Capacity(long used, long total) => total >= 1073741824
        ? $"{used / 1073741824d:0.#}/{total / 1073741824d:0.#}T"
        : $"{used / 1048576d:0.#}/{total / 1048576d:0.#}G";

    internal void DisplayShares(int? cpuShare, int? ramShare, int? diskShare, string? delay = null, bool slow = false, ServerSize? amounts = null, bool offer = false)
    {
        // An older server entry reports shares only.
        offered = offer && amounts == null && size == null;
        size = amounts ?? size;
        Visibility = cpuShare == null && ramShare == null && diskShare == null && Problem.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        link.Visibility = delay == null ? Visibility.Collapsed : Visibility.Visible;
        rtt.Text = delay ?? "";
        rtt.Foreground = slow ? Alert : Good;
        route.Text = " ";
        ramSize.Text = amounts?.Memory is { } memory ? Capacity(memory[0], memory[1]) : "";
        diskSize.Text = amounts?.Disk is { } space ? Capacity(space[0], space[1]) : "";
        void Show(TextBlock text, ProgressBar bar, int? share, Brush normal)
        {
            text.Text = share == null ? "—" : $"{share}%";
            bar.Visibility = share == null ? Visibility.Collapsed : Visibility.Visible;
            bar.Value = share ?? 0;
            bar.Foreground = share >= 90 ? Alert : normal;
        }
        Show(cpu, cpuBar, cpuShare, Good);
        Show(ram, ramBar, ramShare, Blue);
        Show(disk, diskBar, diskShare, Blue);
        Arrange(false);
        ShowDetails();
        card.Text = "约每几秒更新一次。\n延迟是本机到服务器的 ping，服务器不回应时显示“—”。" +
            (offered ? "\n核数和内存、磁盘的具体数值需要先更新服务器上的会话入口。点击“点击启用”开始，会先请你确认。" : "") +
            (size?.Cores is { } count ? $"\nCPU：{count} 核" + (size.Cpu is { } name ? $"，{name}" : "") : "") +
            (ramSize.Text.Length > 0 ? $"\n内存：已用/总量 {ramSize.Text}" : "") + (diskSize.Text.Length > 0 ? $"\n磁盘：已用/总量 {diskSize.Text}" : "") + (Problem.Length == 0 ? "" : "\n服务器监控未连接：" + Problem);
        AutomationProperties.SetHelpText(cpuBar, Problem);
        AutomationProperties.SetName(this, $"服务器 {(delay == null ? "" : $"延迟 {delay} ")}CPU {cpu.Text} {cpuNote.Text} 内存 {ram.Text} {ramSize.Text} 磁盘 {disk.Text} {diskSize.Text}");
    }

    internal void Display(string? label, LiveStats? sample, bool compact = false, bool missing = false)
    {
        link.Visibility = Visibility.Visible;
        Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        route.Text = label ?? "";
        rtt.Text = sample != null ? $"{sample.RoundTripMs} ms" : missing ? "未更新" : "测量中";
        rtt.Foreground = sample == null ? TextColor : sample.RoundTripMs >= 150 ? Alert : Good;
        cpu.Text = sample?.Cpu is double used ? (used < 10 ? $"{used:F1}%" : $"{used:F0}%") : "—";
        ram.Text = sample != null ? $"{sample.Memory:F0}%" : "—";
        disk.Text = sample?.Disk is double percentUsed ? $"{percentUsed:F0}%" : "—";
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
        Arrange(compact);
        ShowDetails();
        card.Text = sample == null ? "等待服务器的只读状态数据" :
            $"已连接的 SSH 往返耗时，含采样时间，每约 3 秒更新\nCPU 取相邻采样差值\n内存已用 / 总量  {ramSize.Text}\n" +
            (sample.Disk == null ? "根分区 / 暂无数据" : $"根分区 / 已用 / 总量  {diskSize.Text}");
        AutomationProperties.SetName(this, $"服务器 {route.Text} {(sample == null ? "" : "实时延迟 ")}{rtt.Text} CPU {cpu.Text} 内存 {ram.Text} {ramSize.Text} 磁盘 {disk.Text} {diskSize.Text}");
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
