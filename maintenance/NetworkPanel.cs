using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace JustCode;

public partial class MainWindow
{
    private bool policyActive;
    private string testedSource = "";

    private void PrepareNetwork(string[] addresses, bool active)
    {
        var choices = new Dictionary<string, string> { [""] = "使用系统默认路由" };
        foreach (string ip in addresses)
            if (IPAddress.TryParse(ip, out _)) choices[ip] = ip;
        EntryBox.ItemsSource = choices.Keys.Where(ip => ip.Length > 0).ToArray();
        EntryBox.SelectedIndex = 0;
        SourceBox.ItemsSource = choices;
        SourceBox.SelectedValue = "";
        Expected.Text = InitialExit.Text.Trim();
        Policy.IsExpanded = active;
        Policy.IsEnabled = permitted;
        SetPolicy(active, active ? "检测到 JustCode 临时策略。可还原后再更换出口。" : "");
        ClearChecks();
    }

    private void PickEntry(object sender, RoutedEventArgs e)
    {
        if (busy || EntryBox.SelectedItem is not string ip || !IPAddress.TryParse(ip, out _))
        {
            State.Text = "没有可选的网卡地址。请断开后手动填写 SSH 入口。";
            return;
        }
        Reset();
        Host.Text = ip;
        KeyPath.Clear();
        Body.ScrollToTop();
        State.Text = "请向服务商核实该入口和端口，再重新连接。";
    }

    private void SetPolicy(bool active, string message)
    {
        policyActive = active;
        RestoreAddress.IsEnabled = active && permitted;
        BindAddress.IsEnabled = permitted && !active && testedSource.Length != 0;
        PolicyInfo.Text = message;
        PolicyInfo.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NetworkChoiceChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) ClearChecks();
    }

    private void ClearChecks()
    {
        testedSource = "";
        BindAddress.IsEnabled = false;
        ReportCard.Visibility = Visibility.Collapsed;
        Observed.Text = Reputation.Text = Endpoints.Text = "";
    }

    private static IPAddress? ExpectedIp(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (text.Contains('%') || !IPAddress.TryParse(text, out var addr) ||
            (addr.AddressFamily == AddressFamily.InterNetwork && text != addr.ToString()))
            throw new SetupException("请填写完整的预期公网 IPv4 或 IPv6 地址，也可以留空。");
        return addr;
    }

    private void DisplayNetwork(JsonElement result, string source, IPAddress? expected)
    {
        ClearChecks();
        var actual = result.TryGetProperty("ip", out var observed) ? observed.GetString() : null;
        if (IPAddress.TryParse(actual, out var address))
        {
            if (source == "" && detected.ValueKind == JsonValueKind.Object)
            {
                defaultExit = actual;
                defaultExitTime = DateTime.Now.ToString("HH:mm:ss");
                ShowOverview(this.actual);
            }
            bool consistent = expected == null || address.Equals(expected);
            bool direct = source.Length == 0 || address.Equals(IPAddress.Parse(source));
            string expectedText = expected == null ? "" : consistent ? "    与预期一致" : "    与预期不符";
            Observed.Text = $"实测出口  {actual}{expectedText}" + (direct ? "" : "    与源地址不同，可能有 NAT");
            Observed.Foreground = consistent && direct ? Green : Red;
            if (direct && consistent && address.AddressFamily == AddressFamily.InterNetwork)
                testedSource = source;
            var markers = result.GetProperty("markers");
            var score = result.GetProperty("score");
            string rating = score.ValueKind == JsonValueKind.Number ? score.ToString() : "未知";
            string Marker(string name) => markers.TryGetProperty(name, out var value) ? value.GetBoolean() ? "是" : "否" : "未知";
            Reputation.Text = $"IPQuery 风险分  {rating}     机房 {Marker("is_datacenter")}     代理 {Marker("is_proxy")}" +
                $"     VPN {Marker("is_vpn")}     Tor {Marker("is_tor")}     移动 {Marker("is_mobile")}";
        }
        else
        {
            Observed.Text = $"公网出口未知    {result.GetProperty("error")}";
            Observed.Foreground = Red;
            Reputation.Text = "IP 信誉未知";
        }

        var endpoints = result.GetProperty("checks").EnumerateArray().Select(row =>
        {
            string status = row.GetProperty("ok").GetBoolean()
                ? $"TLS 已通过  {row.GetProperty("ms")} ms    本地源  {row.GetProperty("local")}"
                : row.GetProperty("error").GetString() ?? "未确认";
            return $"{row.GetProperty("host")}     {status}";
        });
        Endpoints.Text = string.Join(Environment.NewLine, endpoints);
        BindAddress.IsEnabled = permitted && !policyActive && testedSource.Length > 0;
        ReportCard.Visibility = Visibility.Visible;
    }

    private async void NetworkAction(object sender, RoutedEventArgs e)
    {
        var ssh = session;
        if (busy || ssh == null) return;
        bool check = sender == CheckNetwork;
        try
        {
            string source = SourceBox.SelectedValue as string ?? "";
            NetworkRequest request;
            IPAddress? expected = null;
            if (check)
            {
                expected = ExpectedIp(Expected.Text);
                ClearChecks();
                request = new NetworkRequest("check", source);
            }
            else
            {
                if (!permitted) throw new SetupException("需要独立管理权限。");
                bool bind = sender == BindAddress;
                string user = User.Text.Trim();
                if (bind && (source == "" || source != testedSource || policyActive))
                    throw new SetupException("请先选择网卡上已有的公网 IPv4，核对检测结果。");
                if (bind && (!Regex.IsMatch(user, @"^[a-z_][a-z0-9_-]{0,30}$") || user is "root" or "nobody" || user == Admin.Text.Trim()))
                    throw new SetupException("请在软件与账户中填写独立的普通工作账户。");
                string prompt = bind
                    ? $"将 {user} 的新 IPv4 连接优先设为 {source}，直至手动还原或 VPS 重启。\n\n此操作会影响该账户的其他应用。程序不会修改 SSH、主路由或 IPv6。应用后将从此账户向 IPQuery 复查出口。仅用于本人获准的网络配置。\n\n确认应用到 {Host.Text}？"
                    : $"将移除 {Host.Text} 上由 JustCode 设置的工作账户临时 IPv4 出口策略。确认还原？";
                if (MessageBox.Show(this, prompt, "单独确认网络更改", MessageBoxButton.YesNo,
                                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                request = bind ? new NetworkRequest("bind", source, user) : new NetworkRequest("restore");
            }
            SetBusy(true, check ? "正在检测出口和 Claude 网络连接…" : "正在处理临时网络策略，请保持连接…");
            var data = await Task.Run(() => ssh.Network(request));
            if (check)
            {
                DisplayNetwork(data, source, expected);
                State.Text = "已返回检测结果，请分别核对出口和各站点。";
            }
            else
            {
                ClearChecks();
                SetPolicy(data.GetProperty("active").GetBoolean(), data.GetProperty("text").GetString() ?? "");
                State.Text = "网络操作已完成，未执行软件安装。";
            }
        }
        catch (Exception ex)
        {
            if (busy) ClearChecks();
            State.Text = ex is SetupException ? ex.Message : "未确认网络操作结果，请重新连接核对。";
            if (!check && busy) RestoreAddress.IsEnabled = permitted;
        }
        finally { SetBusy(false); }
    }

    private void CheckNetworkOffline()
    {
        using var sample = JsonDocument.Parse("""
        {"ip":"192.0.2.1","score":0,"markers":{"is_datacenter":true},"checks":[
           {"host":"claude.ai","ok":false,"error":"超时"}]}
        """);
        DisplayNetwork(sample.RootElement, "192.0.2.1", ExpectedIp("192.0.2.2"));
        if (BindAddress.IsEnabled || !Observed.Text.Contains("不符") || !Endpoints.Text.Contains("超时"))
            throw new InvalidOperationException();
        DisplayNetwork(sample.RootElement, "192.0.2.1", null);
        if (!BindAddress.IsEnabled || !Reputation.Text.Contains("机房 是")) throw new InvalidOperationException();
        Expected.Text = "192.0.2.1";
        if (BindAddress.IsEnabled || ReportCard.Visibility != Visibility.Collapsed) throw new InvalidOperationException();
        PrepareNetwork(new[] { "192.0.2.1" }, false);
        PickEntry(this, new RoutedEventArgs());
        if (Host.Text != "192.0.2.1" || Secret.Password.Length != 0 || ConnectPage.Visibility != Visibility.Visible)
            throw new InvalidOperationException();
    }
}
