using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JustCode;

// Debug build only. Exercise the same WPF controls with synthetic data and no SSH session.
public partial class MainWindow
{
    internal void CheckLayout()
    {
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
        DailyTab.IsChecked = true;
        Render("daily", 810, 555);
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
        AcceptState(probe.RootElement);
        StopWatching();
        Unconfirmed("连接中断，请重新核实服务器状态。");
        Render("interrupted", 880, 620);
    }
}
