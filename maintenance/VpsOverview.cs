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
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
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

    private bool choosing;
    private void ChangeTab(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || choosing) return;
        bool daily = DailyTab.IsChecked == true;
        bool network = NetworkTab.IsChecked == true;
        if (daily)
        {
            if (session != null)
            {
                if (MessageBox.Show(this, "进入工作机页面将断开管理连接。继续吗？",
                    "断开管理连接", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    choosing = true;
                    (NetworkPane.Visibility == Visibility.Visible ? NetworkTab : ConfigTab).IsChecked = true;
                    choosing = false;
                    return;
                }
                DayHost.Text = Host.Text.Trim();
                DayPort.Text = Port.Text.Trim();
                DayUser.Text = User.Text.Trim();
                Reset();
            }
            Secret.Clear();
            KeyPath.Clear();
            Stage("工作机  ·  只读", Muted);
        }
        bool connected = session != null || detected.ValueKind == JsonValueKind.Object;
        if (!daily && !connected) Waiting();
        DailyPage.Visibility = daily ? Visibility.Visible : Visibility.Collapsed;
        ConnectPage.Visibility = !daily && !connected ? Visibility.Visible : Visibility.Collapsed;
        ConfigurePage.Visibility = !daily && connected ? Visibility.Visible : Visibility.Collapsed;
        NetworkPane.Visibility = network ? Visibility.Visible : Visibility.Collapsed;
        PlanTab.Visibility = network ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = daily ? "日常会话" : network ? "服务器维护" : "VPS 配置";
        Primary.Content = daily ? "验证工作机通道" : !connected ? "连接并检测" : "重新检测";
        Primary.Visibility = connected && network ? Visibility.Collapsed : Visibility.Visible;
        Primary.IsDefault = !connected;
        State.Foreground = Muted;
        State.Text = daily ? "此页只使用本机专用密钥，不需要管理员凭据。" :
            !connected ? "先检测服务器，确认配置后才会安装。" : needsCheck ? "上次操作未确认，请先重新检测。" :
            network ? "网络检测不会安装软件。更改工作账户出口需单独确认。" :
            permitted ? "可一键配置基础环境，或逐项操作。" : "当前为只读连接，配置需要 root 或免密 sudo。";
        Body.ScrollToTop();
    }
}
