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

// Both windows display the existing management connection's samples. One quiet line; the amounts are in the details.
public sealed class ServerStatus : StackPanel
{
    private static readonly Brush TextColor = Theme.Of(195, 201, 198), Quiet = Theme.Of(169, 175, 172), Good = Theme.Of(123, 219, 175),
        Blue = Theme.Of(141, 190, 255), Alert = Theme.Of(240, 163, 94), Lit = Theme.Of(43, 46, 45);
    private readonly StackPanel link;
    private readonly System.Windows.Shapes.Ellipse dot = new() { Width = 6, Height = 6, Fill = Good, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock rtt = Caption(42), cpu = Caption(27), ram = Caption(27), disk = Caption(27), enable = Caption(0);
    private readonly ContextRing cpuRing = Ring("CPU "), ramRing = Ring("内存"), diskRing = Ring("磁盘");
    private readonly HoverCard card;
    private ServerSize? size;
    private bool offered;
    internal event Action? EnableRequested;
    // Why the server cannot be read without a conversation. Shown in the details, never as a number.
    internal string Problem = "";

    private static ContextRing Ring(string name) => new(14, 2.4, name, 90);

    // Room for the usual numbers, so the line does not move with every sample.
    private static TextBlock Caption(double room) => new()
    {
        FontSize = 12, Foreground = TextColor, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap, MinWidth = room, Margin = new Thickness(6, 0, 0, 0)
    };

    private StackPanel Cell(FrameworkElement mark, string name, params TextBlock[] values)
    {
        var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Children.Count == 0 ? 0 : 12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        cell.Children.Add(mark);
        if (name.Length > 0)
        {
            var label = Caption(0);
            label.Text = name;
            label.Foreground = Quiet;
            cell.Children.Add(label);
        }
        foreach (var value in values) cell.Children.Add(value);
        Children.Add(cell);
        return cell;
    }

    public ServerStatus()
    {
        Orientation = Orientation.Horizontal;
        VerticalAlignment = VerticalAlignment.Center;
        Visibility = Visibility.Collapsed;
        Focusable = true;
        FocusVisualStyle = null;
        link = Cell(dot, "", rtt);
        Cell(cpuRing, "CPU", cpu, enable);
        Cell(ramRing, "内存", ram);
        Cell(diskRing, "磁盘", disk);
        enable.Text = "点击启用";
        enable.Foreground = Blue;
        enable.Background = Brushes.Transparent;
        enable.Cursor = System.Windows.Input.Cursors.Hand;
        enable.Visibility = Visibility.Collapsed;
        enable.MouseLeftButtonUp += (_, _) => { if (offered) EnableRequested?.Invoke(); };
        card = new HoverCard(this, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        MouseEnter += (_, _) => InvalidateVisual();
        MouseLeave += (_, _) => InvalidateVisual();
        GotKeyboardFocus += (_, _) => InvalidateVisual();
        LostKeyboardFocus += (_, _) => InvalidateVisual();
    }

    // Lights up as one button. Drawn a little larger than the text itself.
    protected override void OnRender(DrawingContext drawing) => drawing.DrawRoundedRectangle(IsMouseOver || IsKeyboardFocused ? Lit : Brushes.Transparent, null,
        new Rect(-9, -5, ActualWidth + 18, ActualHeight + 10), 7, 7);

    private static string Capacity(long used, long total) => total >= 1073741824
        ? $"{used / 1073741824d:0.#}/{total / 1073741824d:0.#}T"
        : $"{used / 1048576d:0.#}/{total / 1048576d:0.#}G";

    private static void Show(TextBlock text, ContextRing ring, double? share)
    {
        text.Text = share == null ? "—" : $"{share:F0}%";
        text.Foreground = share >= 90 ? Alert : TextColor;
        ring.Set(share == null ? null : (int)Math.Round(share.Value));
    }

    private void Describe(string lead, string cores, string memory, string space, string rest)
    {
        static string More(string text) => text.Length == 0 ? "" : "，" + text;
        card.Text = lead + $"CPU：{cpu.Text}{More(cores)}\n内存：{ram.Text}{More(memory.Length == 0 ? "" : "已用/总量 " + memory)}\n磁盘：{disk.Text}{More(space.Length == 0 ? "" : "已用/总量 " + space)}" + rest;
    }

    internal void DisplayShares(int? cpuShare, int? ramShare, int? diskShare, string? delay = null, bool slow = false, ServerSize? amounts = null, bool offer = false)
    {
        // An older server entry reports shares only.
        offered = offer && amounts == null && size == null;
        size = amounts ?? size;
        Visibility = cpuShare == null && ramShare == null && diskShare == null && Problem.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        link.Visibility = delay == null ? Visibility.Collapsed : Visibility.Visible;
        rtt.Text = delay ?? "";
        dot.Fill = slow ? Alert : Good;
        Show(cpu, cpuRing, cpuShare);
        Show(ram, ramRing, ramShare);
        Show(disk, diskRing, diskShare);
        enable.Visibility = offered ? Visibility.Visible : Visibility.Collapsed;
        string cores = size?.Cores is { } count ? $"{count} 核" : "", memory = amounts?.Memory is { } m ? Capacity(m[0], m[1]) : "", space = amounts?.Disk is { } d ? Capacity(d[0], d[1]) : "";
        Describe(delay == null ? "" : $"延迟：{delay}\n", cores + (size is { Cores: not null, Cpu: { } model } ? "，" + model : ""), memory, space,
            (offered ? "\n具体数值需要先更新服务器上的程序，通常会自动完成，也可以点“点击启用”。" : "") + (Problem.Length == 0 ? "" : "\n服务器监控未连接：" + Problem));
        AutomationProperties.SetName(this, $"服务器 {(delay == null ? "" : $"延迟 {delay} ")}CPU {cpu.Text} {(offered ? enable.Text : cores)} 内存 {ram.Text} {memory} 磁盘 {disk.Text} {space}");
    }

    internal void Display(string? label, LiveStats? sample, bool missing = false)
    {
        offered = false;
        enable.Visibility = Visibility.Collapsed;
        link.Visibility = Visibility.Visible;
        Visibility = label == null ? Visibility.Collapsed : Visibility.Visible;
        rtt.Text = sample != null ? $"{sample.RoundTripMs} ms" : missing ? "未更新" : "测量中";
        dot.Fill = sample == null ? Quiet : sample.RoundTripMs >= 150 ? Alert : Good;
        Show(cpu, cpuRing, sample?.Cpu);
        Show(ram, ramRing, sample?.Memory);
        Show(disk, diskRing, sample?.Disk);
        string memory = sample == null ? "" : Capacity(sample.UsedKiB, sample.TotalKiB), space = sample?.Disk == null ? "" : Capacity(sample.DiskUsedKiB, sample.DiskTotalKiB);
        if (sample == null) card.Text = "等待服务器的只读状态数据";
        else Describe($"延迟：{rtt.Text}（{label}）\n", size?.Cores is { } count ? $"{count} 核" : "", memory, space, "");
        AutomationProperties.SetName(this, $"服务器 {label} {(sample == null ? "" : "实时延迟 ")}{rtt.Text} CPU {cpu.Text} 内存 {ram.Text} {memory} 磁盘 {disk.Text} {space}");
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
        activeDesktop?.Vitals.Display(path, sample, missing);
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
