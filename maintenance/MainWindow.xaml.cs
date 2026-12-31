using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace JustCode;

public partial class MainWindow : Window
{
    private VpsSession? session;
    private bool busy;
    private bool permitted;
    private string? observedPin;
    private static readonly string KnownHosts = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "Hosts");

    public MainWindow()
    {
        InitializeComponent();
        SessionDesk.OpenSession = resume => _ = StartSessionAsync(resume);
        ((FrameworkElement)Content).SizeChanged += (_, e) => Vitals.ShowCapacities(e.NewSize.Width >= 1010);
        Title = $"JustCode  ·  {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        BuildList();
        RefreshLogin();
        Waiting();
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        Height = Math.Min(Height, MaxHeight);
        ChangeTab(this, new RoutedEventArgs());
    }

    private void AuthChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        bool key = KeyMode.IsChecked == true;
        KeyPanel.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
        SecretLabel.Text = key ? "私钥口令（未加密可留空）" : "登录密码";
        Secret.Clear();
        RefreshLogin();
    }

    private void BrowseKey(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择 SSH 私钥", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) KeyPath.Text = dialog.FileName;
    }

    private void OpenRegions(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.anthropic.com/legal/supported-regions") { UseShellExecute = true });
        }
        catch { State.Text = "无法打开浏览器。请在 Anthropic 官网查看支持地区。"; }
    }

    private void EndpointChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        SshResult.Visibility = Visibility.Collapsed;
        RouteHint.Text = "自动比较直连和系统代理。代理可见 SSH 入口与端口，不改变 VPS 出口。";
        observedPin = null;
        Secret.Clear();
        KeyPath.Clear();
        InitialExit.Clear();
        AddressEdited();
        RefreshLogin();
        Stage("待连接", Muted);
        State.Foreground = Muted;
        State.Text = "先测试 SSH，确认地址和主机指纹。";
    }

    private async void TestSsh(object sender, RoutedEventArgs e)
    {
        if (busy || session != null) return;
        try
        {
            var (host, port) = ReadEndpoint();
            SetBusy(true, "正在比较直连和系统代理，仅测试 SSH 握手…");
            RouteHint.Text = "正在测速…";
            SshResult.Visibility = Visibility.Collapsed;
            var route = await PathChoice.Measure(host, port);
            string algorithm = route.Key.Algorithm, pin = route.Key.Pin;
            RouteHint.Text = route.Comparison;
            SshResult.Text = $"收到主机指纹   {algorithm}    {pin}";
            SshResult.Foreground = Amber;
            SshResult.Visibility = Visibility.Visible;
            if (observedPin != null && observedPin != pin)
                throw new SetupException("本次测试的指纹已变化。请先通过服务商控制台核对。");
            observedPin = pin;
            if (VpsSession.CheckHost(host, port, pin, () => false, KnownHosts))
                SshResult.Foreground = Green;
            State.Text = "SSH 可达，未登录。请在服务商控制台核对指纹，连接时再次确认。";
            Stage("SSH 可达  ·  未登录", Green);
        }
        catch (Exception ex)
        {
            RouteHint.Text = "未选定线路。请核对 SSH 入口后重试。";
            State.Text = ex is SetupException ? ex.Message : "未完成 SSH 握手。";
            State.Foreground = Red;
            Stage("未连接", Amber);
        }
        finally { SetBusy(false); }
    }

    private (string host, int port) ReadEndpoint()
    {
        string host = Host.Text.Trim().Trim('[', ']');
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Length == 0)
            throw new SetupException("请填写 VPS 公网 IP 或域名，不含协议、端口和路径。");
        if (!int.TryParse(Port.Text, out int port) || port is < 1 or > 65535)
            throw new SetupException("端口范围是 1 到 65535。");
        return (host, port);
    }

    private Login ReadLogin()
    {
        var (host, port) = ReadEndpoint();
        _ = ExpectedIp(InitialExit.Text);
        string user = Admin.Text.Trim();
        string key = KeyMode.IsChecked == true ? KeyPath.Text : "";
        if (!Regex.IsMatch(user, @"^[a-zA-Z_][a-zA-Z0-9_.-]{0,31}$"))
            throw new SetupException("请检查 SSH 用户名。");
        if (KeyMode.IsChecked == true && key.Length == 0) throw new SetupException("请选择 SSH 私钥。");
        bool remember = key.Length == 0 && RememberPassword.IsChecked == true;
        string secret = Secret.Password;
        if (key.Length == 0 && secret.Length == 0 && !(remember && storedLogin && !rejectedSavedLogin))
            throw new SetupException("请填写 SSH 登录密码。");
        return new Login(host, port, user, key, secret, remember);
    }

    private bool Verify(string host, int port, string fingerprint) =>
        observedPin != null && observedPin != fingerprint
        ? throw new SetupException("指纹与本次 SSH 测试结果不符，连接已停止。")
        : VpsSession.CheckHost(host, port, fingerprint, () => Dispatcher.Invoke(() =>
            MessageBox.Show(this,
                $"首次连接  {host}  /  {port}\n\n{fingerprint}\n\n请在服务商的 VPS 控制台核对主机公钥指纹。\n仅在确认完全一致后选择“是”。",
                "验证 SSH 主机", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            == MessageBoxResult.Yes), KnownHosts);

    private void ShowProbe(JsonElement data, string host)
    {
        updating = true;
        detected = data;
        observedAt = DateTime.Now.ToString("HH:mm:ss");
        string Str(string key) => data.GetProperty(key).GetString() ?? "";
        string[] addresses = data.GetProperty("addresses").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        var geo = data.GetProperty("geo");
        var suggestion = data.GetProperty("suggestion");
        bool located = geo.TryGetProperty("ip", out var ip);
        string location = located ? $"{ip}  ·  {geo.GetProperty("country")}" : "未定位";
        Target.Text = host + "   /   " + Str("os") + "   ·   " + Str("arch");
        ResourcesInfo.Text = $"CPU {data.GetProperty("cpu")} 核     内存 {data.GetProperty("memory")} MiB     可用磁盘 {data.GetProperty("free").GetDouble() / 1024:F1} GiB     " +
            (data.GetProperty("desktop").GetBoolean() ? "已安装 XFCE" : "未检测到 XFCE") +
            (data.GetProperty("reboot").GetBoolean() ? "     系统提示待重启" : "");
        var ingress = data.GetProperty("ingress");
        var endpoint = ingress.TryGetProperty("ip", out var entry) ? $"{entry}  /  {ingress.GetProperty("port")}" : "未知";
        NetworkInfo.Text = $"SSH 入口  {host}  /  {Port.Text}    →    VPS 接收地址  {endpoint}\n网卡  {string.Join(" · ", addresses)}     定位出口  {location}";
        Existing.Text = "当前时区  " + Str("current") + "     语言  " + (Str("lang") is { Length: > 0 } lang ? lang : "未设置") +
            "     Claude Code（APT）  " + (Str("claude") is { Length: > 0 } version ? version : "未检测到");
        Recommendation.Text = located ? $"按 {RegionName()} 推荐。每项独立设置，完成后自动复查。" :
            "未自动定位。请分别选择时区、语言及输入法。";
        var zones = new Dictionary<string, string> { [""] = "请选择时区" };
        foreach (var x in data.GetProperty("zones").EnumerateArray()) zones[x.GetString()!] = x.GetString()!;
        var locales = new Dictionary<string, string> { [""] = "请选择语言" };
        var inputs = new Dictionary<string, string> { [""] = "请选择输入法" };
        foreach (var x in data.GetProperty("profiles").EnumerateObject()) locales[x.Name] = x.Value.GetString()!;
        foreach (var x in data.GetProperty("inputs").EnumerateObject())
            if (!inputs.ContainsValue(x.Value.GetString()!)) inputs[x.Name] = x.Value.GetString()!;
        InputBox.ItemsSource = inputs;
        string im = Value(data.GetProperty("inputs"), Value(suggestion,"locale"));
        InputBox.SelectedValue = inputs.FirstOrDefault(x => x.Value == im).Key ?? "";
        Zone.ItemsSource = zones;
        LocaleBox.ItemsSource = locales;
        Zone.SelectedValue = suggestion.GetProperty("zone").GetString();
        LocaleBox.SelectedValue = suggestion.GetProperty("locale").GetString();
        User.Text = "justcode";
        permitted = data.GetProperty("privileged").GetBoolean();
        updating = false;
        PrepareNetwork(addresses, data.GetProperty("active").GetBoolean());
        EntryOptions.IsExpanded = false;
        ResetLink();
        AcceptState(data);
        if (DayHost.Text.Length == 0 && toolStop == null)
        {
            DayHost.Text = Host.Text.Trim();
            DayPort.Text = Port.Text.Trim();
            DayUser.Text = User.Text.Trim();
            BindShortcuts();
        }
        ConnectPage.Visibility = Visibility.Collapsed;
        ConfigurePage.Visibility = Back.Visibility = Visibility.Visible;
        ChangeTab(this, new RoutedEventArgs());
        Primary.Content = "重新检测";
        Primary.IsDefault = false;
        Body.ScrollToTop();
    }

    private void Report(string text)
    {
        Dispatcher.Invoke(() =>
        {
            LogPanel.Visibility = Visibility.Visible;
            Log.AppendText($"{DateTime.Now:HH:mm:ss}    {text}" + Environment.NewLine);
            Log.ScrollToEnd();
            State.Text = text;
        });
    }

    private void SetBusy(bool value, string? label = null)
    {
        busy = value;
        RefreshControls();
        if (value) State.Foreground = Ink;
        Activity.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        if (label != null) State.Text = label;
    }

    private async void OnPrimary(object sender, RoutedEventArgs e) => await ConnectAndInspect(false);

    internal Task ConnectAtStartup() => ConnectAndInspect(true);

    private async Task ConnectAndInspect(bool automatic)
    {
        if (busy) return;
        if (automatic && (session != null || ConfigTab.IsChecked != true)) return;
        if (DailyTab.IsChecked == true)
        {
            if (toolStop == null) await CheckDaily();
            return;
        }
        if (activeDesktop != null) return;
        bool applying = session != null;
        try
        {
            if (!applying)
            {
                Login login = ReadLogin();
                if (automatic && !passwords.CanReconnect(login))
                    throw new SetupException("缺少已保存的密码或主机指纹，请手动核对后连接。");
                string host = login.Host;
                int port = login.Port;
                bool locate = Geo.IsChecked == true;
                var profile = !automatic && login.Remember
                    ? new AddressProfile(host, port, ExpectedIp(InitialExit.Text)?.ToString() ?? "", login.User, locate)
                    : null;
                Secret.Clear();
                SshResult.Visibility = Visibility.Collapsed;
                Log.Clear();
                LogPanel.Visibility = Visibility.Collapsed;
                Waiting(connecting: true);
                SetBusy(true, (automatic ? "自动连接 · " : "") + "正在比较 SSH 直连和系统代理…");
                RouteHint.Text = "正在测速…";
                var route = await PathChoice.Measure(host, port);
                RouteHint.Text = route.Comparison;
                State.Text = $"正在通过{route.Path.Label}连接 SSH 并检测系统…";
                bool profileFailed = false;
                var data = await Task.Run(() =>
                {
                    bool Trust(string pin) => automatic
                        ? VpsSession.CheckHost(host, port, pin, () => false, KnownHosts)
                        : Verify(host, port, pin);
                    try { session = new VpsSession(login, Trust, passwords, route); }
                    finally { login = login with { Secret = "" }; }
                    session.Connect();
                    if (profile != null && (session.SavedPassword || session.UsedSavedPassword))
                    {
                        try { profile.Save(AddressProfile.Location); }
                        catch { profileFailed = true; }
                    }
                    return session.Detect(locate, Report);
                });
                ShowProbe(data, host);
                if (profile != null && !profileFailed && !session!.SaveFailed)
                {
                    ShowSaved();
                }
                ShowLoginResult(session!, automatic, profileFailed);
                _ = Watch(session!, route);
            }
            else await InspectAgain();
        }
        catch (Exception ex)
        {
            string reason = ex is SetupException ? ex.Message : "连接失败或中断。请检查地址、SSH 端口和服务器状态。";
            if (busy && applying) Unconfirmed(reason);
            else
            {
                if (busy)
                {
                    if (RouteHint.Text == "正在测速…") RouteHint.Text = "未选定线路，请检查 SSH 入口后重试。";
                    bool rejected = session?.UsedSavedPassword == true && reason.Contains("未通过认证");
                    Disconnect();
                    Waiting(failed: true);
                    rejectedSavedLogin = rejected;
                    RefreshLogin(preserveChoice: true);
                }
                State.Text = automatic ? "自动连接未完成 · " + reason : reason;
                if (automatic) State.Foreground = Red;
            }
        }
        finally { SetBusy(false); }
    }

    private void Disconnect()
    {
        StopWatching();
        session?.Dispose();
        session = null;
        Secret.Clear();
        KeyPath.Clear();
    }

    private void Reset()
    {
        Disconnect();
        updating = false;
        actual = default;
        State.Foreground = Muted;
        permitted = false;
        Log.Clear();
        LogTitle.Text = "执行记录";
        ConfigurePage.Visibility = Back.Visibility = LogPanel.Visibility = Visibility.Collapsed;
        ConnectPage.Visibility = Visibility.Visible;
        detected = default;
        ResetLink();
        RefreshLogin();
        Waiting();
        RouteHint.Text = "自动比较直连和系统代理。代理可见 SSH 入口与端口，不改变 VPS 出口。";
        SshResult.Visibility = Visibility.Collapsed;
        Primary.Visibility = Visibility.Visible;
        Primary.Content = "连接并检测";
        Primary.IsDefault = true;
        SetBusy(false, "先检测服务器，确认配置后才会安装。");
        Body.ScrollToTop();
    }

    private void OpenDesktop(object sender, RoutedEventArgs e)
    {
        if (busy || activeDesktop != null || DailyTab.IsChecked == true || !permitted || needsCheck ||
            session is not { Connected: true } || !OpenScreen.IsEnabled) return;
        try
        {
            string user = SelectedUser();
            if (Value(actual, "user") != user || user == Admin.Text.Trim() || !Flag(actual, "screenReady") ||
                !Flag(actual, "desktopReady") || Value(actual, "account") != "present")
                throw new SetupException("请先核对桌面组件和普通账户。");
            var window = new DesktopWindow(session, user);
            activeDesktop = window;
            window.SetAttachment(terminal == null ? attached : null);
            window.Review += ShowDesktopRequest;
            window.Vitals.Display(session.Route?.Path.Label, latest, compact: true, missing: missingSample);
            window.Closed += DesktopClosed;
            RefreshControls();
            State.Text = "桌面已打开。可切到日常会话审批，结束桌面后可继续维护。";
            window.Show();
        }
        catch (Exception ex)
        {
            activeDesktop = null;
            RefreshControls();
            State.Foreground = ScreenNote.Foreground = Red;
            ScreenNote.Text = State.Text = ex is SetupException ? ex.Message : "本机查看器启动失败，请检查 WebView2 运行时。";
        }
    }

    private void ShowDesktopRequest(object? sender, EventArgs e)
    {
        if (sender != activeDesktop || !HasPendingRequest || busy) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        ReviewRequested(this, new RoutedEventArgs());
    }

    private void DesktopClosed(object? sender, EventArgs e)
    {
        if (sender is not DesktopWindow window || window != activeDesktop) return;
        window.Closed -= DesktopClosed;
        window.Review -= ShowDesktopRequest;
        activeDesktop = null;
        UpdateRows();
        RefreshControls();
        if (DailyTab.IsChecked != true)
        {
            Report(window.Result);
            State.Foreground = window.Verified ? Green : Amber;
        }
        if (window.Interrupted)
        {
            ScreenNote.Text = window.Result;
            ScreenNote.Foreground = Amber;
        }
    }

    private void ReturnToDesktop(object sender, RoutedEventArgs e)
    {
        if (activeDesktop is not { } window) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (!busy && activeDesktop == null && DailyTab.IsChecked != true) Reset();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (terminal != null)
        {
            e.Cancel = true;
            WindowState = WindowState.Minimized;
            return;
        }
        if (activeDesktop != null || busy)
        {
            e.Cancel = true;
            State.Text = activeDesktop != null ? "远程桌面仍在运行。请先点「返回桌面」，保存工作并结束桌面。" :
                "正在等待 VPS 返回结果，请保持连接。";
            return;
        }
        if (toolStop != null)
        {
            e.Cancel = true;
            closeAfterTools = true;
            StopToolLink(this, new RoutedEventArgs());
            return;
        }
        Disconnect();
    }

    internal async Task CheckOffline()
    {
        if (workspace != LocalExcerpt.WorkstationScope) throw new InvalidOperationException("project still required");
        await StartSessionAsync(false);
        if (!HomeNote.Text.Contains("指纹") || HomeNote.Text.Contains("选择本机项目") || terminal != null || toolStop != null)
            throw new InvalidOperationException("missing fingerprint was not shown before network access");
        using var data = JsonDocument.Parse("""
        {"addresses":[],"os":"Ubuntu","arch":"x86_64","memory":4096,"free":16384,"lang":"en_US.UTF-8",
         "cpu":2,"active":false,"reboot":false,"ingress":{},"git":"2","tmux":"",
         "desktop":false,"claude":"","current":"UTC","privileged":true,"geo":{},
         "engines":[],"inputs":{"ja_JP":"Mozc · JP 键盘"},"user":"justcode","account":"present",
         "configured":[],"profileKnown":true,"suggestion":{"zone":"Asia/Tokyo","locale":"ja_JP"},
         "zones":["Asia/Tokyo"],"profiles":{"ja_JP":"日本語"}}
        """);
        DailyTab.IsChecked = true;
        if (ConnectPage.Visibility != Visibility.Collapsed || DailyPage.Visibility != Visibility.Visible ||
            PageTitle.Text != "日常会话" || !DailyTab.Focusable || !DailyTab.IsTabStop ||
            System.Windows.Automation.AutomationProperties.GetName(DailyTab) != PageTitle.Text ||
            Primary.Content.ToString() != "验证工作机通道") throw new InvalidOperationException();
        ConfigTab.IsChecked = true;
        if (RememberPassword.IsChecked == true) throw new InvalidOperationException();
        RememberPassword.IsChecked = true;
        KeyMode.IsChecked = true;
        if (PasswordOptions.Visibility != Visibility.Collapsed || RememberPassword.IsChecked == true)
            throw new InvalidOperationException();
        PasswordMode.IsChecked = true;
        RememberPassword.IsChecked = true;
        Admin.Text = "fixture";
        if (RememberPassword.IsChecked == true || PasswordOptions.Visibility != Visibility.Visible)
            throw new InvalidOperationException();
        Admin.Text = "root";
        var profile = new AddressProfile("192.0.2.10", 22, "192.0.2.20");
        string temp = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            profile.Save(temp);
            if (AddressProfile.Load(temp) != profile ||
                System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(temp)).Contains(profile.Host))
                throw new InvalidOperationException();
            var remembered = profile with { Admin = "fixture", Locate = false };
            remembered.Save(temp);
            if (AddressProfile.Load(temp) != remembered) throw new InvalidOperationException();
            AddressProfile.Forget(temp);
            if (File.Exists(temp)) throw new InvalidOperationException();
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        Host.Text = profile.Host;
        InitialExit.Text = profile.ExpectedExit;
        SetBusy(true);
        ShowProbe(data.RootElement, profile.Host);
        DisplayStats("直连", new LiveStats(51, 22.5, 1048576, 4194304, 8388608, 16777216));
        if (Vitals.Visibility != Visibility.Visible || latest?.Memory != 25 ||
            !System.Windows.Automation.AutomationProperties.GetName(Vitals).Contains("实时延迟 51 ms") ||
            !System.Windows.Automation.AutomationProperties.GetName(Vitals).Contains("磁盘 50%"))
            throw new InvalidOperationException();
        DisplayStats("直连", new LiveStats(51, 22.5, 1048576, 4194304, 0, 0));
        if (!System.Windows.Automation.AutomationProperties.GetName(Vitals).Contains("磁盘 —"))
            throw new InvalidOperationException();
        DisplayStats("系统代理", null, missing: true);
        if (latest != null || System.Windows.Automation.AutomationProperties.GetName(Vitals).Contains("51 ms"))
            throw new InvalidOperationException();
        StopWatching();
        if (Vitals.Visibility != Visibility.Collapsed || RouteInfo.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException();
        SetBusy(false);
        if (Expected.Text != profile.ExpectedExit || !ExitComparison.Text.Contains("待检测"))
            throw new InvalidOperationException();
        using (var observed = JsonDocument.Parse("""
            {"ip":"192.0.2.20","score":null,"markers":{},"checks":[]}
            """))
        {
            DisplayNetwork(observed.RootElement, "", ExpectedIp(Expected.Text));
            if (ExitIp.Text != profile.ExpectedExit || ExitComparison.Text != "与预期一致")
                throw new InvalidOperationException();
        }
        using (var changed = JsonDocument.Parse("""
            {"ip":"192.0.2.21","score":null,"markers":{},"checks":[]}
            """))
        {
            DisplayNetwork(changed.RootElement, "", ExpectedIp(Expected.Text));
            if (ExitIp.Text != "192.0.2.21" || !ExitComparison.Text.Contains("不符") ||
                !ExitComparison.Text.Contains(profile.ExpectedExit) || BindAddress.IsEnabled)
                throw new InvalidOperationException();
        }
        if (!QuickSetup.IsEnabled || Register.IsEnabled || rows.Count != 10 || OpenScreen.IsEnabled || InstallScreen.IsEnabled || !rows["chrome"].Action.IsEnabled || rows["git"].Action.Content.ToString() != "复查" ||
            rows["tmux"].Action.Content.ToString() != "安装" || Choice("input") != "ja_JP" ||
            !rows["claude"].Action.IsEnabled) throw new InvalidOperationException();
        User.Text = "other";
        if (QuickSetup.IsEnabled || Revoke.IsEnabled || rows["chrome"].Action.IsEnabled || rows["input"].Action.IsEnabled || rows["account"].Action.Content.ToString() != "检测")
            throw new InvalidOperationException();
        User.Text = "justcode";
        var plan = new Plan("zone","Asia/Tokyo","justcode");
        if (!VpsSession.Command(plan,false).Contains("sudo -n")) throw new InvalidOperationException();
        using var post = JsonDocument.Parse("""
        {"item":"zone","value":"Asia/Tokyo","user":"justcode","account":"present","configured":[],
         "current":"Asia/Tokyo","lang":"en_US.UTF-8","inputVerified":"","free":15700,
         "git":"2","tmux":"","reboot":false,"desktop":false,"claude":"","engines":[]}
        """);
        Verified(plan, post.RootElement);
        if (!rows["zone"].Ready || rows["locale"].Ready || rows["input"].Ready) throw new InvalidOperationException();
        try { Verified(plan with { item = "input" }, post.RootElement); throw new InvalidOperationException(); }
        catch (SetupException) { }
        using var cli = JsonDocument.Parse("""
        {"item":"claude","value":"","user":"justcode","account":"present","configured":[],
         "current":"Asia/Tokyo","lang":"en_US.UTF-8","free":15700,"git":"2","tmux":"",
         "desktop":false,"reboot":false,"engines":[],"claude":"2.1.0-1","cliVersion":"2.1.0"}
        """);
        Verified(new Plan("claude", "", "justcode", true), cli.RootElement);
        if (!rows["claude"].Ready || !ClaudeStatus(cli.RootElement).Contains("2.1.0") ||
            !ClaudeStatus(cli.RootElement).Contains("未检查登录状态")) throw new InvalidOperationException();
        using var desktop = JsonDocument.Parse("""
        {"user":"justcode","account":"present","configured":[],"current":"Asia/Tokyo","lang":"en_US.UTF-8",
         "free":15700,"git":"2","tmux":"","reboot":false,"desktop":true,"desktopReady":true,"claude":"",
         "screenVersion":"1.13","screenReady":true,"engines":[]}
        """);
        AcceptState(desktop.RootElement);
        if (!OpenScreen.IsEnabled || !rows["screen"].Ready) throw new InvalidOperationException();
        await CheckIndependentNavigation();
        Unconfirmed("测试中断");
        if (OpenScreen.IsEnabled) throw new InvalidOperationException();
        if (QuickSetup.IsEnabled || Register.IsEnabled || Revoke.IsEnabled) throw new InvalidOperationException();
        AcceptState(data.RootElement);
        permitted = false;
        UpdateRows();
        if (QuickSetup.IsEnabled || Register.IsEnabled || Revoke.IsEnabled) throw new InvalidOperationException();
        permitted = true;
        NetworkTab.IsChecked = true;
        if (PlanTab.Visibility != Visibility.Collapsed || Primary.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException();
        CheckNetworkOffline();
        if (InitialExit.Text != "") throw new InvalidOperationException();
        Reset();
    }

    private async Task CheckIndependentNavigation()
    {
        // No network I/O. Keep a real session object and verify its lifetime by identity.
        using var retained = new VpsSession(new Login("192.0.2.10", 22, "fixture", "",
            Guid.NewGuid().ToString("N")), _ => false);
        session = retained;
        using var monitor = new CancellationTokenSource();
        watching = monitor;
        DayHost.Text = "192.0.2.11";
        DayUser.Text = "other";
        DailyTab.IsChecked = true;
        if (session != retained || watching != monitor || !HasProbe || Back.Visibility != Visibility.Collapsed ||
            DayHost.Text != "192.0.2.11" || DayUser.Text != "other") throw new InvalidOperationException();
        using var lease = new CancellationTokenSource();
        toolStop = lease;
        ToggleTools(true);
        var viewer = activeDesktop = new DesktopWindow(null,"fixture",testing:true);
        ConfigTab.IsChecked = true;
        if (Back.IsEnabled || ConfigurePage.IsEnabled || !Rail.IsEnabled ||
            DesktopReturn.Visibility != Visibility.Visible) throw new InvalidOperationException();
        var pending = RequestText(lease, null, lease.Token);
        if (ReviewPending.Visibility != Visibility.Visible || pending.IsCompleted)
            throw new InvalidOperationException();
        NetworkTab.IsChecked = true;
        ReviewRequested(this, new RoutedEventArgs());
        if (ConfigTab.IsChecked != true || DayEndpoint.IsEnabled || !HasPendingRequest ||
            session != retained || activeDesktop != viewer || toolStop != lease || !DenyText.IsEnabled)
            throw new InvalidOperationException();
        DenyExcerpt(this, new RoutedEventArgs());
        if (await pending != null || HasPendingRequest || AllowText.IsEnabled)
            throw new InvalidOperationException();
        using var expired = new CancellationTokenSource();
        var second = RequestText(lease, null, expired.Token);
        ConfigTab.IsChecked = true;
        expired.Cancel();
        if (await second != null || ReviewPending.Visibility != Visibility.Collapsed || HasPendingRequest)
            throw new InvalidOperationException();
        string editRoot = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "jc-edit-" + Guid.NewGuid().ToString("N"))).FullName;
        string editLog = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "jc-edit-log-" + Guid.NewGuid().ToString("N"))).FullName;
        var oldWorkspace = workspace;
        var oldAudit = editAuditDirectory;
        try
        {
            workspace = LocalExcerpt.Root(editRoot);
            editAuditDirectory = editLog;
            string sample = Path.Combine(editRoot, "sample.cs");
            File.WriteAllText(sample, "class A {}\n");
            var read = await RequestText(lease, new ReadRequest("sample.cs", 1, 1), lease.Token);
            if (read != "class A {}" || HasPendingRequest) throw new InvalidOperationException();
            var editAnswer = await RequestEdit(lease, new EditRequest("sample.cs", "A", "B", false), lease.Token);
            if (editAnswer == null || !editAnswer.Applied || HasPendingRequest || AllowText.IsEnabled ||
                File.ReadAllText(sample) != "class B {}\n")
                throw new InvalidOperationException();
            var commandAnswer = await RequestCommand(lease, new CommandRequest("Get-Content -Raw -Encoding UTF8 sample.cs", 30), lease.Token);
            if (commandAnswer == null || !commandAnswer.Ok || !commandAnswer.Message.Contains("class B") ||
                !File.Exists(Path.Combine(editLog, "operations.jsonl")))
                throw new InvalidOperationException();
            workspace = LocalExcerpt.WorkstationScope;
            var allRead = await RequestText(lease, new ReadRequest(sample, 1, 1), lease.Token);
            if (allRead != "class B {}") throw new InvalidOperationException("unbound workstation read");
            using var disconnected = new CancellationTokenSource();
            var offlineWrite = await RequestEdit(disconnected, new EditRequest(sample, "B", "C", false), disconnected.Token);
            var offlineCommand = await RequestCommand(disconnected, new CommandRequest("throw 'must not run'", 1, editRoot), disconnected.Token);
            if (offlineWrite?.Applied != false || offlineCommand?.Ok != false || File.ReadAllText(sample) != "class B {}\n")
                throw new InvalidOperationException("offline workstation executed a request");
        }
        finally
        {
            workspace = oldWorkspace;
            editAuditDirectory = oldAudit;
            try { Directory.Delete(editRoot, true); Directory.Delete(editLog, true); } catch { }
        }
        activeDesktop = null;
        toolStop = null;
        ToggleTools(false);
        if (session != retained || watching != monitor || monitor.IsCancellationRequested ||
            !Back.IsEnabled || !ConfigurePage.IsEnabled || !OpenScreen.IsEnabled)
            throw new InvalidOperationException();
        watching = null;
        session = null;
    }
}
