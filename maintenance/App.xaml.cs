using System.Windows;
using System.Windows.Controls;

namespace JustCode;

public partial class App : Application
{
    // WebView2 needs a window handle. Neither offline scenario should take focus.
    private static DesktopWindow HiddenViewer(VpsSession? session) => new(session, "fixture", testing: true)
    {
        ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = SystemParameters.VirtualScreenLeft - 4096,
        Top = SystemParameters.VirtualScreenTop - 4096, Opacity = 0
    };

    private async Task CheckViewer()
    {
        try
        {
            // A disconnected session fails at the real desktop request, before any network I/O.
            using var offline = new VpsSession(new Login("192.0.2.10", 22, "fixture", "",
                Guid.NewGuid().ToString("N")), _ => false);
            var failed = HiddenViewer(offline);
            failed.Show();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (failed.IsVisible && !failed.Interrupted)
                await Task.Delay(50, limit.Token);
            await Task.Delay(300);
            if (!failed.IsVisible || failed.Content is not StackPanel notice ||
                !notice.Children.OfType<TextBlock>().Any(t => t.Text == "管理连接已断开。"))
                throw new InvalidOperationException();
            var back = notice.Children.OfType<Button>().Single(b => b.Content as string == "返回配置");
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (failed.IsVisible) throw new InvalidOperationException();
            var viewer = HiddenViewer(null);
            viewer.Closed += (_, _) => Shutdown(viewer.Verified ? 0 : 2);
            viewer.Show();
        }
        catch { Shutdown(3); }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Theme.Load();
        if (e.Args.SequenceEqual(new[] { "--terminal-test" }))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var pane = new TerminalPane(null,"","",false);
            var test = new Window {
                Content = pane, Width = 800, Height = 600,
                ShowActivated=false, ShowInTaskbar=false, Opacity=0, WindowStartupLocation=WindowStartupLocation.Manual,
                Left=SystemParameters.VirtualScreenLeft-4096 };
            pane.Ended += _ => { int code = pane.Result == "verified" ? 0 : 1; test.Close(); Shutdown(code); };
            test.Show();
            return;
        }
        if (e.Args.SequenceEqual(new[] { "--viewer-test" }))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _ = CheckViewer();
            return;
        }
#if DEBUG
        if (e.Args.SequenceEqual(new[] { "--layout-test" }))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new MainWindow().CheckLayout();
            await new MainWindow().CheckPopups();
            Shutdown(0);
            return;
        }
#endif
        if (e.Args.SequenceEqual(new[] { "--self-test" }))
        {
            try
            {
                var window = new MainWindow();
                await window.CheckOffline();
                Shutdown(0);
            }
            catch { Shutdown(1); }
            return;
        }
        var main = new MainWindow();
        Theme.Dress(main);
        bool reconnect = false, monitor = false;
        var place = e.Args is ["--tools", "--reopen", "--place", var talk, var where, var called] && Guid.TryParseExact(talk, "D", out var talkId) ? (Id: talkId, Folder: where, Name: called) : default;
        bool reopen = place.Folder != null || e.Args.SequenceEqual(new[] { "--tools", "--reopen" });
        // Optional address for this launch only. Never initiate a connection or accept a host key.
        if (reopen || e.Args.SequenceEqual(new[] { "--tools" }))
        {
            // Daily startup fills in the known address. The administrator signs in only when settings are opened.
            monitor = main.LoadProfile();
            if (monitor) main.SignInOnSettings();
            var target = Environment.GetEnvironmentVariable("JUSTCODE_SSH_HOST");
            if (target is { Length: > 0 and <= 253 } && Uri.CheckHostName(target) != UriHostNameType.Unknown)
            {
                main.DayHost.Text = target;
                main.DayPort.Text = "22";
            }
            main.DailyTab.IsChecked = true;
            main.BindShortcuts();
        }
        else if (e.Args.SequenceEqual(new[] { "--prefill" }) &&
            Environment.GetEnvironmentVariable("JUSTCODE_SSH_HOST") is { Length: > 0 and <= 253 } host &&
            Uri.CheckHostName(host) != UriHostNameType.Unknown)
        {
            main.Host.Text = host;
            main.InitialExit.Text = Environment.GetEnvironmentVariable("JUSTCODE_EXPECTED_EXIT") ?? "";
        }
        else reconnect = main.LoadProfile() && e.Args.Length == 0;
        Environment.SetEnvironmentVariable("JUSTCODE_SSH_HOST", null);
        Environment.SetEnvironmentVariable("JUSTCODE_EXPECTED_EXIT", null);
        main.LoadWorkspace();
        main.BindShortcuts();
        main.Show();
        if (monitor) main.MonitorServer();
        if (place.Folder != null) main.SessionDesk.Place(place.Id, place.Folder, place.Name);
        if (reopen) main.SessionDesk.ReopenLast();
        if (reconnect) await main.ConnectAtStartup();
    }
}
