using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace JustCode;

public partial class MainWindow
{
    private TerminalPane? terminal;
    private bool startingSession;

    private ToolIdentity TerminalKey(bool create)
    {
        if (workspace == null) throw new SetupException("请在设置中选择本机项目，再准备终端公钥。");
        int.TryParse(DayPort.Text,out int port);
        var host = DayHost.Text.Trim().Trim('[',']');
        if (VpsSession.SavedFingerprint(host,port,KnownHosts) == null)
            throw new SetupException("请先在设置页核实主机指纹。");
        return ToolIdentity.Open(host,port,DayUser.Text.Trim(),workspace,create,Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"JustCode","TerminalKeys"));
    }

    private void PrepareTerminal(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = TerminalKey(true);
            CliPublic.Text = $"普通账户 {key.User}\n终端设备 {key.Device}\n终端项目 {key.Project}\n{key.PublicKey}";
            CliPublic.Visibility = Visibility.Visible;
            CliStatus.Text = "仅在本机准备。请独立授权固定终端入口，禁止普通 Shell 权限。";
        }
        catch (SetupException ex) { CliStatus.Text = ex.Message; }
        catch { CliStatus.Text = "无法准备终端公钥，请检查本机存储。"; }
    }

    private void NewSessionClick(object sender, RoutedEventArgs e) => SessionDesk.StartNew();

    private async Task StartSessionAsync(bool resume)
    {
        if (startingSession) return;
        if (terminal != null) { ShowEmbeddedTerminal(); return; }
        if (workspace == null)
        {
            State.Text = HomeNote.Text = "请先在设置中选择本机项目。";
            return;
        }
        startingSession = true;
        try
        {
            if (toolStop == null)
            {
                if (busy) { State.Text = HomeNote.Text = "正在执行其他任务，请稍后再试。"; return; }
                State.Text = HomeNote.Text = "正在连接工作机…";
            }
            if (!await EnsureToolLinkForSessionAsync())
            {
                State.Text = HomeNote.Text = "连接工作机失败或尚未就绪。请稍后重试，或到设置查看原因。";
                return;
            }
            State.Text = HomeNote.Text = resume ? "正在恢复会话…" : "正在打开新会话…";
            if (OpenTerminalCore(resume)) HomeNote.Text = "终端已打开。";
            else State.Text = HomeNote.Text = "终端没有打开，请到设置查看原因。";
        }
        finally { startingSession = false; }
    }

    private void ShowEmbeddedTerminal()
    {
        if (terminal == null) return;
        if (DailyTab.IsChecked != true) DailyTab.IsChecked = true;
        ChangeTab(this, new RoutedEventArgs());
    }

    private async Task<bool> EnsureToolLinkForSessionAsync()
    {
        if (toolStop != null && attached?.Session != null) return true;
        for (int i = 0; i < 80 && toolStop != null; i++) await Task.Delay(100);
        if (toolStop != null) return false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0) await Task.Delay(800);
            var ready = toolReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            StartToolLink(this, new RoutedEventArgs());
            try
            {
                if (await ready.Task.WaitAsync(TimeSpan.FromSeconds(40))) return true;
            }
            catch (TimeoutException) { }
            if (toolStop != null && attached?.Session != null) return true;
            if (toolStop != null) StopToolLink(this, new RoutedEventArgs());
            for (int i = 0; i < 50 && toolStop != null; i++) await Task.Delay(100);
            ToolStatus.Text = "连接工作机失败，正在重试…";
        }
        return false;
    }

    private void OpenTerminal(object sender, RoutedEventArgs e) => OpenTerminalCore(sender == ResumeCli);

    private bool OpenTerminalCore(bool resume)
    {
        if (terminal != null) { ShowEmbeddedTerminal(); return true; }
        ToolIdentity? key = null;
        try
        {
            key = TerminalKey(false);
            var pin = VpsSession.SavedFingerprint(key.Host,key.Port,KnownHosts);
            if (toolStop != null && (attached?.Session == null || attached.Root != key.Root ||
                !attached.For($"{key.Host.ToLowerInvariant()}:{key.Port}/{pin}/{key.User}")))
                throw new SetupException("回连尚未就绪或已被占用。请先连接工具通道，等状态提示可接入后再打开；或断开工具后仅对话。");
            var link = attached?.Session;
            if (link != null && activeDesktop != null)
                throw new SetupException("请先结束占用回连的远程桌面，或断开工具后仅对话。");
            var request = SessionDesk.LaunchRequest(key.Project,resume,link);
            var pane = new TerminalPane(key,KnownHosts,request,link != null);
            pane.Review += ReviewRequested;
            pane.Ended += TerminalEnded;
            terminal = pane;
            TerminalHost.Children.Clear();
            TerminalHost.Children.Add(pane);
            if (link != null) SessionDesk.SetLink(null,null);
            if (DailyTab.IsChecked != true) DailyTab.IsChecked = true;
            ChangeTab(this, new RoutedEventArgs());
            key = null;
            CliStatus.Text = "请在终端中核对启动结果和官方账号。会话结束后可重新打开。";
            RefreshControls();
            return true;
        }
        catch (SetupException ex)
        {
            CliStatus.Text = ex.Message.Replace("工具密钥","终端密钥").Replace("准备专用公钥","点击「终端公钥」");
            HomeNote.Text = CliStatus.Text;
            return false;
        }
        catch { terminal = null; TerminalHost.Children.Clear(); CliStatus.Text = "终端未打开，请检查本机存储及 WebView2。"; HomeNote.Text = CliStatus.Text; return false; }
        finally { key?.Dispose(); }
    }

    private void TerminalEnded(TerminalPane pane)
    {
        if (terminal != pane) return;
        pane.Ended -= TerminalEnded;
        pane.Review -= ReviewRequested;
        string result = pane.Result;
        TerminalHost.Children.Remove(pane);
        TerminalHost.Visibility = Visibility.Collapsed;
        terminal = null;
        pane.DisposeView();
        CliStatus.Text = result;
        if (toolStop != null) StopToolLink(this, new RoutedEventArgs());
        HomeNote.Text = "会话已结束。点击「新建会话」开始。";
        ChangeTab(this, new RoutedEventArgs());
        RefreshControls();
    }
}

internal sealed class TerminalPane : UserControl
{
    private readonly WebView2 view = new() { AllowExternalDrop = false };
    private readonly TextBlock status = new()
    {
        Foreground = Brushes.WhiteSmoke, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 5, 10, 5), FontSize = 13
    };
    private readonly Button review = new() { Content = "处理文件请求", Visibility = Visibility.Collapsed,
        Margin = new Thickness(6), Padding = new Thickness(10, 4, 10, 4) };
    private readonly TextBox input = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 42, MaxHeight = 120,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        Background = Brushes.Transparent, Foreground = new SolidColorBrush(Color.FromRgb(232, 237, 245)),
        BorderThickness = new Thickness(0), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0),
        FontSize = 14, CaretBrush = Brushes.White, IsEnabled = false
    };
    private readonly TextBlock placeholder = new()
    {
        Text = "给 Claude 发消息…", Foreground = new SolidColorBrush(Color.FromRgb(124, 134, 150)),
        IsHitTestVisible = false, FontSize = 14, Margin = new Thickness(8, 8, 0, 0), VerticalAlignment = VerticalAlignment.Top
    };
    private readonly Button send = new()
    {
        Content = "发送", IsEnabled = false, Background = new SolidColorBrush(Color.FromRgb(143, 187, 255)),
        Foreground = new SolidColorBrush(Color.FromRgb(20, 34, 56)), FontWeight = FontWeights.SemiBold,
        Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 0, 0, 0), MinWidth = 64,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource verified = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TerminalLink transport = new();
    private readonly ToolIdentity? key;
    private readonly string known;
    private readonly string request;
    private bool accepting, finished, closing;
    internal event RoutedEventHandler? Review;
    internal event Action<TerminalPane>? Ended;
    internal string Result { get; private set; } = "会话已结束。";

    internal void LinkState(ToolAttachment? value)
    {
        if (!accepting || finished) return;
        status.Text = "Claude Code" + (value == null ? "  ·  工具已断开" : value.Session == null ? "  ·  工具已连接" : "  ·  等待工具接入");
    }

    internal void SetReview(bool pending) => review.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;

    internal void FocusComposer()
    {
        if (closing || finished || !accepting) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (closing || finished || !accepting) return;
            input.Focus();
            Keyboard.Focus(input);
        }));
    }

    private void UpdateComposer()
    {
        bool ready = accepting && !closing && !finished;
        input.IsEnabled = ready;
        send.IsEnabled = ready && input.Text.Length > 0;
    }

    private void SendComposer()
    {
        if (!accepting || closing || finished) return;
        string text = input.Text;
        if (text.Length == 0) return;
        if (Encoding.UTF8.GetByteCount(text) > 28000)
        {
            status.Text = "消息过长，请分多次发送。";
            return;
        }
        if (view.CoreWebView2 == null)
        {
            status.Text = "终端尚未就绪，请稍后再试。";
            return;
        }
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { send = text }));
        input.Clear();
        input.Focus();
    }

    private void RequestClose()
    {
        if (closing || finished) return;
        if (accepting && MessageBox.Show(Window.GetWindow(this), "断开后可能结束当前会话。确认结束？", "Claude Code",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        closing = true;
        accepting = false;
        UpdateComposer();
        stop.Cancel();
    }

    internal void CloseForHost()
    {
        closing = true;
        accepting = false;
        UpdateComposer();
        if (!finished) _ = stop.CancelAsync();
    }

    internal void DisposeView()
    {
        try { view.Dispose(); } catch { }
    }

    internal TerminalPane(ToolIdentity? key, string known, string request, bool tools)
    {
        this.key = key;
        this.known = known;
        this.request = request;
        Background = new SolidColorBrush(Color.FromRgb(22, 23, 27));
        var panel = new DockPanel();
        var end = new Button { Content = "结束会话", Margin = new Thickness(6), Padding = new Thickness(10, 4, 10, 4) };
        end.Click += (_, _) => RequestClose();
        review.Click += (_, e) => Review?.Invoke(this, e);
        var bar = new DockPanel();
        DockPanel.SetDock(end, Dock.Right);
        DockPanel.SetDock(review, Dock.Right);
        bar.Children.Add(end);
        bar.Children.Add(review);
        bar.Children.Add(status);
        var top = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(27, 29, 33)), BorderBrush = new SolidColorBrush(Color.FromRgb(48, 50, 57)),
            BorderThickness = new Thickness(0, 0, 0, 1), Child = bar
        };
        DockPanel.SetDock(top, Dock.Top);
        input.TextChanged += (_, _) =>
        {
            placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateComposer();
        };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                SendComposer();
            }
        };
        send.Click += (_, _) => SendComposer();
        var inputGrid = new Grid();
        inputGrid.Children.Add(input);
        inputGrid.Children.Add(placeholder);
        var composerBox = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(31, 34, 40)), BorderBrush = new SolidColorBrush(Color.FromRgb(58, 63, 74)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(4),
            Child = inputGrid
        };
        var composer = new Grid { Margin = new Thickness(12, 8, 12, 10) };
        composer.ColumnDefinitions.Add(new ColumnDefinition());
        composer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(composerBox, 0);
        composer.Children.Add(composerBox);
        Grid.SetColumn(send, 1);
        composer.Children.Add(send);
        DockPanel.SetDock(composer, Dock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(composer);
        panel.Children.Add(view);
        Content = panel;
        status.Text = "正在打开 Claude 会话…";
        Loaded += Start;
        IsVisibleChanged += (_, _) => { if (IsVisible) FocusComposer(); };
    }

    private async void Start(object? sender, RoutedEventArgs e)
    {
        Loaded -= Start;
        try
        {
            await Run();
            Result = key == null ? "verified" : "会话已结束。";
        }
        catch (SetupException ex) { Result = ex.Message; }
        catch { Result = "连接中断或终端入口不可用。请核对连接、CLI 版本和网络；未重放输入。"; }
        finally
        {
            accepting = false;
            UpdateComposer();
            finished = true;
            key?.Dispose();
            if (!closing) status.Text = Result;
            Ended?.Invoke(this);
        }
    }

    private async Task Run()
    {
        var ct = stop.Token;
        stop.CancelAfter(TimeSpan.FromSeconds(20));
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "WebView");
        var env = await CoreWebView2Environment.CreateAsync(null, folder).WaitAsync(ct);
        await view.EnsureCoreWebView2Async(env).WaitAsync(ct);
        var web = view.CoreWebView2;
        ViewerAssets.LockDown(web, true);
        web.ProcessFailed += (_, _) => _ = stop.CancelAsync();
        web.WebMessageReceived += (_, e) =>
        {
            if (closing || e.Source != ViewerAssets.Terminal) return;
            try
            {
                using var doc = JsonDocument.Parse(e.WebMessageAsJson);
                var data = doc.RootElement;
                if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 2)
                {
                    loaded.TrySetResult();
                    if (accepting && !transport.Resize(data[0].GetInt32(), data[1].GetInt32())) _ = stop.CancelAsync();
                }
                else if (key == null && data.ValueKind == JsonValueKind.Object && data.GetProperty("test").GetBoolean())
                    verified.TrySetResult();
                else if (accepting && data.ValueKind == JsonValueKind.String && !transport.Input(data.GetString()!))
                    _ = stop.CancelAsync();
            }
            catch { _ = stop.CancelAsync(); }
        };
        web.Navigate(ViewerAssets.Terminal);
        await loaded.Task.WaitAsync(ct);
        if (key == null)
        {
            web.PostWebMessageAsJson(JsonSerializer.Serialize(new { sample = "中文" }));
            await verified.Task.WaitAsync(ct);
            return;
        }
        status.Text = "正在验证 Claude 终端专用授权…";
        stop.CancelAfter(Timeout.Infinite);
        await Task.Run(() => transport.Run(key, known, request, () => Dispatcher.Invoke(() =>
        {
            if (closing) return;
            accepting = true;
            status.Text = "Claude Code  ·  终端已连接";
            web.PostWebMessageAsString("start");
            UpdateComposer();
            FocusComposer();
        }), data => Dispatcher.Invoke(() => { if (!closing) web.PostWebMessageAsString(data); }), ct), ct);
    }
}
