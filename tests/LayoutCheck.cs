using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace JustCode;

// Debug build only. Exercise the same WPF controls with synthetic data and no SSH session.
public partial class MainWindow
{
    internal void CheckLayout()
    {
        SessionDesk.OpenSession = null;
        workspace = null;
        var root = (FrameworkElement)Content;
        var output = Path.GetFullPath("tests/obj/visual");
        Directory.CreateDirectory(output);
        void Render(string stage, int width = 1018, int height = 747)
        {
            var bounds = new Size(width, height);
            root.Measure(bounds);
            root.Arrange(new Rect(bounds));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, stage + ".png"));
            encoder.Save(file);
        }

        Host.Text = "192.0.2.10";
        InitialExit.Text = "192.0.2.20";
        Render("connect");
        TerminalPane.CheckComposer(File.ReadAllBytes(Path.Combine(output, "connect.png")));
        DailyTab.IsChecked = true;
        Render("daily", 810, 555);
        if (!OpenCli.IsTabStop || !PrepareCli.Focusable || !ResumeCli.IsTabStop) throw new InvalidOperationException();
        OpenCli.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!CliStatus.Text.Contains("选择本机项目") || terminal != null) throw new InvalidOperationException();
        Render("terminalMissingProject",810,555);
        DayHost.Text = "192.0.2.10";
        var profile = Directory.CreateDirectory(Path.Combine(output,Guid.NewGuid().ToString("N"))).FullName;
        SessionDesk.Bind("device-a/project-a",null,profile);
        SessionDesk.Model.SelectedIndex = 1;
        SessionDesk.Effort.SelectedIndex = 3;
        SessionDesk.Mode.SelectedIndex = 1;
        SessionDesk.TitleEdit.Text = "本机示例";
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(SessionDesk.RenameShortcut);
        Click(SessionDesk.Defaults);
        Click(SessionDesk.AddSession);
        Click(SessionDesk.Launch);
        using (var launch = JsonDocument.Parse(SessionDesk.LaunchRequest(new string('a',32),true,null)))
        {
            if (!launch.RootElement.GetProperty("resume").GetBoolean() ||
                launch.RootElement.GetProperty("link").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("unexpected terminal request");
        }
        string proposed = SessionDesk.Preview.Text;
        if (!proposed.Contains("--model sonnet --effort high --permission-mode plan") ||
            proposed.Contains("本机示例") || !SessionDesk.Insert.Focusable || !AllowText.IsTabStop)
            throw new InvalidOperationException("shortcut settings");
        SessionDesk.Bind("device-a/project-b",null,profile);
        if (SessionDesk.Sessions.Items.Count != 1 || SessionDesk.Model.SelectedIndex != 0)
            throw new InvalidOperationException("cross project");
        SessionDesk.Bind("device-b/project-a",null,profile);
        if (SessionDesk.Sessions.Items.Count != 1) throw new InvalidOperationException("cross device");
        SessionDesk.Bind("device-a/project-a",null,profile);
        Click(SessionDesk.Launch);
        if (SessionDesk.Preview.Text != proposed || SessionDesk.Sessions.Items.Count != 2)
            throw new InvalidOperationException("shortcut reload");
        Click(SessionDesk.Resume);
        if (!SessionDesk.Preview.Text.Contains("--resume")) throw new InvalidOperationException("resume");
        SessionDesk.Sessions.SelectedIndex = 1;
        if (SessionDesk.TitleEdit.Text != "本机示例" || SessionDesk.Insert.IsEnabled)
            throw new InvalidOperationException("stale preview");
        SessionDesk.SetLink("01234567890123456789","jct_012345678901234567890123");
        Click(SessionDesk.Launch);
        if (!SessionDesk.Preview.Text.Contains("--mcp-config")) throw new InvalidOperationException("tool command");
        SessionDesk.SetLink(null,null);
        if (SessionDesk.Preview.Text != "") throw new InvalidOperationException("expired command");
        Render("sessions", 1120, 805);
        ToggleTools(true);
        ToolStatus.Text = "MCP 已就绪 · 等待请求，逐次审批。";
        ApprovalPane.Visibility = Visibility.Visible;
        Excerpt.Text = "fixture sample";
        AllowText.IsEnabled = true;
        Render("approval", 1018, 747);
        Body.ScrollToEnd();
        Render("approvalScrolled", 1018, 747);
        ClearRequest();
        ToggleTools(false);
        HidePublicKey();
        ConfigTab.IsChecked = true;
        Host.Text = "192.0.2.10";
        KeyMode.IsChecked = true;
        Manual.IsChecked = true;
        Render("manual", 810, 600);
        PasswordMode.IsChecked = Geo.IsChecked = true;
        using var probe = JsonDocument.Parse("""
        {"addresses":["192.0.2.10"], "os":"Ubuntu 24.04 LTS", "arch":"x86_64","memory":3990,"free":21504,
         "lang":"en_US.UTF-8","cpu":2,"active":false,"reboot":false,"ingress":{"ip":"192.0.2.10","port":22},
         "desktop":false,"claude":"","current":"UTC","privileged":true,"geo":{"ip":"192.0.2.20","country":"JP","city":"Tokyo"},
         "engines":[],"configured":[],"profileKnown":true,"account":"present","user":"justcode",
         "git":"2.43.0","tmux":"","inputs":{"ja_JP":"Mozc · JP 键盘","en_US":"US 键盘"},
         "suggestion":{"zone":"Asia/Tokyo","locale":"ja_JP","ambiguous":false},"zones":["Asia/Tokyo","UTC"],
         "profiles":{"ja_JP":"日语  (ja_JP)","en_US":"美式英语  (en_US)"}}
        """);
        ShowProbe(probe.RootElement, Host.Text);
        RouteInfo.Text = "登录前 SSH 握手耗时    直连 182 ms     系统代理 96 ms     选用系统代理";
        RouteInfo.Visibility = Visibility.Visible;
        DisplayStats("系统代理", new LiveStats(47, 22, 1584000, 4096000, 11010048, 33554432));
        observedAt = "10:26:35";
        ShowOverview(probe.RootElement);
        Render("detected");
        InitialExit.Text = "192.0.2.40";
        ShowOverview(probe.RootElement);
        Render("otherExit", 820, 610);
        InitialExit.Text = "192.0.2.20";
        ShowOverview(probe.RootElement);
        NetworkTab.IsChecked = true;
        Render("network");
        ConfigTab.IsChecked = true;
        var plan = new Plan("input","ja_JP","justcode");
        using var done = JsonDocument.Parse("""
        {"current":"Asia/Tokyo","lang":"ja_JP.UTF-8","inputVerified":"Mozc · JP 键盘","git":"2.43.0","free":19865,
         "configured":["Mozc · JP 键盘"],"item":"input","value":"ja_JP","profileKnown":true,"user":"justcode",
         "account":"present","tmux":"3.4","reboot":false,"desktop":true,"desktopReady":true,"screenReady":true,"screenVersion":"1.13.1","claude":"2.1.0","engines":["Mozc"]}
        """);
        Verified(plan, done.RootElement);
        DisplayStats("直连", new LiveStats(164, 94, 3614000, 4096000, 31981568, 33554432));
        RouteInfo.Text = "登录前 SSH 握手耗时    直连 178 ms     系统代理 不可用     选用直连";
        State.Text = "输入法与键盘 · 已配置，VPS 复查通过。下次登录 X11 桌面后生效。";
        LinkState.Text = "只读验证通过  ·  Claude Code 2.1.0  ·  10:26:45";
        LinkState.Foreground = Green;
        Render("verified");
        using (var link = new CancellationTokenSource())
        {
            toolStop = link;
            activeDesktop = new DesktopWindow(null, "fixture", testing:true);
            ToggleTools(true);
            approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ToolStatus.Text = "MCP 已就绪 · 等待请求，逐次审批。";
            ApprovalPane.Visibility = Visibility.Visible;
            ConfigTab.IsChecked = true;
            RefreshControls();
            Render("desktopPending", 820, 555);
            DailyTab.IsChecked = true;
            Render("desktopDaily", 820, 555);
            ClearRequest();
            activeDesktop = null;
            toolStop = null;
            ToggleTools(false);
            ConfigTab.IsChecked = true;
        }
        AcceptState(probe.RootElement);
        StopWatching();
        Unconfirmed("连接中断，请重新核实服务器状态。");
        Render("interrupted", 880, 620);
    }
}
