using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

public partial class MainWindow
{
    private JsonElement detected;
    private string observedAt = "";
    private string defaultExit = "";
    private string defaultExitTime = "";
    private static readonly Brush Green = ColorOf("#7FDBAD");
    private static readonly Brush Muted = ColorOf("#B1BACA");
    private static readonly Brush Ink = ColorOf("#E9EEF5");
    private static readonly Brush Amber = ColorOf("#F0C47A");
    private static readonly Brush Red = ColorOf("#FF9994");

    private static Brush ColorOf(string value)
    {
        var brush = Theme.Of((Color)ColorConverter.ConvertFromString(value));
        return brush;
    }

    private static TextBlock Label(string text, Brush color, double size = 14, bool strong = false) =>
        new() { Text = text, Foreground = color, FontSize = size,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private static string Value(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var x) && x.ValueKind == JsonValueKind.String
        ? x.GetString() ?? "" : "";

    private void Stage(string state, Brush color)
    {
        StatusName.Text = state;
        StatusName.Foreground = color;
        if (IsInitialized) ShowState();
    }

    private void RegionModeChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !busy) Waiting();
    }

    private void Waiting(bool connecting = false, bool failed = false)
    {
        Stage(failed ? "连接失败" : connecting ? "检测中" : "待连接", failed ? Red : connecting ? Amber : Muted);
        defaultExit = defaultExitTime = "";
        bool auto = Geo.IsChecked == true;
        ModeSummary.Text = auto ? "先显示服务器当前设置，再分别选择要配置的项目。" : "只读取服务器现有设置，由你选择是否更改。";
        ModeDetail.Text = auto ? "VPS 会向 ipapi.co 查询出口 IP，失败时改用 ipwho.is。定位结果可手动修改。"
                               : "不会请求定位服务。下一步仍可单独检测公网出口与网络连接。";
    }

    private string RegionName()
    {
        var geo = detected.GetProperty("geo");
        string code = Value(geo, "country");
        if (code.Length == 0) return Geo.IsChecked == true ? "定位未成功" : "未启用定位";
        string country = code;
        try { country = new RegionInfo(code).DisplayName; }
        catch (ArgumentException) { }
        return Value(geo, "city") is { Length: > 0 } city ? $"{country} · {city}" : country;
    }

    private void ShowOverview(JsonElement data)
    {
        var ip = Value(detected.GetProperty("geo"), "ip");
        string geoIp = ip;
        bool refreshed = defaultExit.Length != 0;
        if (refreshed) ip = defaultExit;
        Entry.Text = $"{Host.Text.Trim()}  /  {Port.Text.Trim()}";
        ExitIp.Text = ip != "" ? ip : Geo.IsChecked == true ? "未获取" : "未启用定位";
        ExitIp.ToolTip = ip == "" ? "可在服务器维护页检测" : refreshed ? $"IPQuery · {defaultExitTime}" : $"地区定位 · {observedAt}";
        LocationName.Text = refreshed && ip != geoIp ? "当前出口未定位" : RegionName();
        var expected = ExpectedIp(InitialExit.Text);
        ExitComparison.Visibility = expected == null ? Visibility.Collapsed : Visibility.Visible;
        if (expected != null)
        {
            bool match = System.Net.IPAddress.TryParse(ip, out var found) && expected.Equals(found);
            ExitComparison.Foreground = match ? Green : ip == "" ? Amber : Red;
            ExitComparison.Text = match ? "与预期一致" : (ip == "" ? "待检测" : "与预期不符") + $" · 预期 {expected}";
            ExitComparison.ToolTip = $"预期出口 {expected}。可在服务器维护页用默认路由复查。";
        }
        OverviewTitle.Text = Value(detected, "os") + "  ·  " + Value(detected, "arch");
        OverviewNote.Text = $"可用磁盘 {data.GetProperty("free").GetDouble() / 1024:F1} GiB" +
            (Flag(data, "reboot") ? "  ·  待重启" : $"  ·  {observedAt} 连接");
    }

    private bool HasProbe => detected.ValueKind == JsonValueKind.Object;

    // Keep navigation and the two authenticated connections independent.
    private void RefreshControls()
    {
        bool daily = DailyTab.IsChecked == true;
        bool desktop = activeDesktop != null;
        bool tools = toolStop != null;
        bool managing = !busy && !desktop;
        Rail.IsEnabled = !busy;
        FooterBar.Visibility = (daily || BoardOpen) && !HasPendingRequest ? Visibility.Collapsed : Visibility.Visible;
        DailyPage.IsEnabled = !busy;
        DailySettings.IsEnabled = !busy;
        DayEndpoint.IsEnabled = !tools && terminal == null;
        PrepareTools.IsEnabled = PrepareCli.IsEnabled = terminal == null;
        ResumeCli.IsEnabled = Current == null;
        // Other conversations stay reachable while one is running.
        SessionDesk.IsEnabled = !busy && !startingSession;
        OpenCli.Content = Current == null ? "打开 Claude 终端" : "返回终端";
        foreach (var live in lives) live.Pane?.SetReview(!busy && HasPendingRequest);
        ConnectPage.IsEnabled = ConfigurePage.IsEnabled = managing;
        Back.Visibility = !daily && HasProbe ? Visibility.Visible : Visibility.Collapsed;
        Back.IsEnabled = managing;
        Primary.IsEnabled = daily ? !busy && !tools : managing;
        Primary.IsDefault = !daily && !BoardOpen && !HasProbe && managing;
        Primary.Visibility = daily || BoardOpen || desktop || (HasProbe && NetworkTab.IsChecked == true)
            ? Visibility.Collapsed : Visibility.Visible;
        DesktopReturn.Visibility = desktop ? Visibility.Visible : Visibility.Collapsed;
        ReviewPending.Visibility = HasPendingRequest ? Visibility.Visible : Visibility.Collapsed;
        ReviewPending.IsEnabled = !busy;
        activeDesktop?.SetReview(!busy && HasPendingRequest);
    }

    private void ReviewRequested(object sender, RoutedEventArgs e)
    {
        if (busy || !HasPendingRequest) return;
        ConfigTab.IsChecked = true;
        _ = Dispatcher.BeginInvoke(() => { DenyText.Focus(); ApprovalPane.BringIntoView(); });
    }

    private string DailyHint() => HasPendingRequest ? "有文件请求待审批。请先查看。" :
        lives.Count > 1 ? $"{lives.Count} 个会话正在运行。" : terminal != null ? "会话窗口已打开。" :
        "本机全部目录 · 输入消息即可开始，首次使用请在设置中用管理员账户连接一次。";

    private void ChangeTab(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        bool daily = DailyTab.IsChecked == true;
        bool network = NetworkTab.IsChecked == true;
        if (daily)
        {
            Secret.Clear();
            KeyPath.Clear();
            if (!HasProbe) Stage("工作机  ·  只读", Muted);
        }
        bool connected = HasProbe;
        if (connected && session != null)
        {
            if (!session.Connected) Stage("管理已断开", Red);
            else if (needsCheck) Stage("管理待复查", Amber);
            else Stage(daily ? "管理已连接" : "已检测", Green);
        }
        if (!daily && !connected) Waiting();
        DailyPage.Visibility = daily ? Visibility.Visible : Visibility.Collapsed;
        DailySettings.Visibility = ConfigTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SessionDesk.Visibility = daily ? Visibility.Visible : Visibility.Collapsed;
        bool terminalVisible = daily && TerminalSelected;
        PageTitle.Visibility = daily ? Visibility.Collapsed : Visibility.Visible;
        // Hidden terminals keep running; only the selected one is drawn. They keep their size, because a page that was never
        // laid out does not load, and a conversation may be joined in the background.
        foreach (var live in lives)
            if (live.Pane is { } pane) pane.Visibility = live == Current ? Visibility.Visible : Visibility.Hidden;
        foreach (var item in sleeping) item.Pane.Visibility = item.Pane == ShownPane ? Visibility.Visible : Visibility.Collapsed;
        if (terminalVisible && IsActive && Current is { } opened && unread.Remove(opened.Id)) ShowLive();
        TerminalHost.Visibility = terminalVisible ? Visibility.Visible : Visibility.Hidden;
        Body.Visibility = terminalVisible || BoardOpen ? Visibility.Collapsed : Visibility.Visible;
        ShowBoard();
        ShowState();
        if (terminalVisible) Dispatcher.BeginInvoke(new Action(() => ShownPane?.FocusComposer()));
        ConnectPage.Visibility = !daily && !connected ? Visibility.Visible : Visibility.Collapsed;
        ConfigurePage.Visibility = !daily && connected ? Visibility.Visible : Visibility.Collapsed;
        NetworkPane.Visibility = network ? Visibility.Visible : Visibility.Collapsed;
        PlanTab.Visibility = network ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = daily ? "日常会话" : network ? "服务器维护" : "设置";
        Primary.Content = daily ? "验证工作机通道" : !connected ? "连接并检测" : "重新检测";
        RefreshControls();
        State.Foreground = Muted;
        State.Text = daily ? DailyHint() :
            activeDesktop != null ? "桌面窗口仍在运行。可切到日常会话审批，结束桌面后可继续维护。" :
            !connected ? "先检测服务器，确认配置后才会安装。" : needsCheck ? "上次操作未确认，请先重新检测。" :
            network ? "网络检测不会安装软件。更改工作账户出口需单独确认。" :
            permitted ? "可一键配置基础环境，或逐项操作。" : "当前为只读连接，配置需要 root 或免密 sudo。";
        Body.ScrollToTop();
        if (ConfigTab.IsChecked == true && HasPendingRequest) _ = Dispatcher.BeginInvoke(() => ApprovalPane.BringIntoView());
    }
}
