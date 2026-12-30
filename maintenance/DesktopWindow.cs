using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Renci.SshNet;

namespace JustCode;

internal sealed partial class DesktopWindow : Window
{
    private readonly VpsSession? ssh;
    private readonly string user;
    private readonly WebView2 viewer = new() { AllowExternalDrop = false };
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
    internal ServerStatus Vitals { get; } = new();
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim frames = new(12, 12);
    private readonly Channel<byte[]> input = Channel.CreateBounded<byte[]>(512);
    private bool closing, finished, closeRequested;
    private bool endSelected;
    private readonly SessionPanel sidebar = new() { Width = 330, Visibility = Visibility.Collapsed };
    private readonly Button review = new() { Content = "文件待审批", Visibility = Visibility.Collapsed,
        Padding = new Thickness(8,6,8,6), Margin = new Thickness(0,0,4,0) };
    internal event EventHandler? Review;
    private ToolAttachment? attachment;
    private bool shortcutsLoaded;
    internal void SetReview(bool pending) => review.Visibility = pending && attachment != null
        ? Visibility.Visible : Visibility.Collapsed;

    internal void SetAttachment(ToolAttachment? value)
    {
        var next = value != null && ssh != null && value.For(ssh.DesktopScope(user)) ? value : null;
        if (next == attachment) return;
        bool sameProject = next != null && next.Root == attachment?.Root;
        attachment = next;
        if (next == null) SetReview(false);
        if (!shortcutsLoaded) return;
        if (sameProject) sidebar.SetLink(next?.Session, next?.Device);
        else LoadShortcuts();
    }

    private void LoadShortcuts()
    {
        if (ssh == null || closing) return;
        var scope = ssh.DesktopScope(user);
        sidebar.Bind(attachment == null ? scope : scope + "/" + attachment.Root, value =>
        {
            if (!connected || closing || !IsActive) return;
            viewer.Focus();
            viewer.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { shortcut = value }));
        });
        sidebar.SetLink(attachment?.Session, attachment?.Device);
        shortcutsLoaded = true;
    }
    private volatile bool connected;
    internal bool Verified { get; private set; }
    private const string ClosedMessage = "桌面已关闭。";
    internal string Result { get; private set; } = ClosedMessage;
    internal bool Interrupted => finished && !closeRequested && !Verified;

    internal DesktopWindow(VpsSession? ssh, string user, bool testing = false)
    {
        this.ssh = ssh;
        this.user = user;
        Title = "JustCode  ·  XFCE 远程桌面";
        Width = Math.Min(1490, SystemParameters.WorkArea.Width);
        Height = Math.Min(1030, SystemParameters.WorkArea.Height);
        MinWidth = 680;
        MinHeight = 450;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(24, 27, 33));
        Foreground = Brushes.WhiteSmoke;
        var panel = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(18, 10, 14, 10) };
        var end = new Button { Content = "结束桌面", Padding = new Thickness(16, 6, 16, 6),
            Background = new SolidColorBrush(Color.FromRgb(57, 66, 82)), Foreground = Brushes.White,
            BorderBrush = Brushes.Transparent };
        end.Click += (_, _) => { endSelected = true; Close(); endSelected = false; };
        DockPanel.SetDock(end, Dock.Right);
        bar.Children.Add(end);
        AddClipboard(bar, testing || ssh == null);
        review.Click += (_, _) => Review?.Invoke(this, EventArgs.Empty);
        var sessions = new Button { Content = "会话", Padding = new Thickness(12,6,12,6), Margin = new Thickness(0,0,4,0) };
        var minimize = new Button { Content = "收起", Padding = new Thickness(12,6,12,6), Margin = new Thickness(0,0,4,0),
            ToolTip = "最小化到任务栏，保持当前连接。断网仍可能结束桌面。" };
        foreach (var action in new[] {minimize, sessions, review})
        {
            action.Foreground = Brushes.White;
            action.Background = end.Background;
            action.BorderBrush = Brushes.Transparent;
            DockPanel.SetDock(action, Dock.Right);
            bar.Children.Add(action);
        }
        minimize.Click += (_,_) => WindowState = WindowState.Minimized;
        sessions.Click += (_,_) =>
        {
            if (!connected || closing || testing || ssh == null) return;
            bool show = sidebar.Visibility != Visibility.Visible;
            if (show) LoadShortcuts();
            sidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            sessions.Content = show ? "收起会话" : "会话";
        };
        var header = new Grid();
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        status.Margin = new Thickness(18, 0, 8, 0);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(bar, 2);
        header.Children.Add(status);
        header.Children.Add(Vitals);
        header.Children.Add(bar);
        header.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 1190;
            Grid.SetRow(Vitals, narrow ? 1 : 0);
            Grid.SetColumn(Vitals, narrow ? 0 : 1);
            Grid.SetColumnSpan(Vitals, narrow ? 3 : 1);
            Vitals.Margin = narrow ? new Thickness(18, 0, 14, 8) : new Thickness(0);
        };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        DockPanel.SetDock(sidebar, Dock.Left);
        panel.Children.Add(sidebar);
        panel.Children.Add(viewer);
        Content = panel;
        Loaded += Start;
        Closing += BeforeClose;
    }

    private void BeforeClose(object? sender, CancelEventArgs e)
    {
        if (finished) return;
        e.Cancel = true;
        if (closing) return;
        if (connected && !endSelected)
        {
            WindowState = WindowState.Minimized;
            return;
        }
        if (connected && MessageBox.Show(this, "退出会结束本次 XFCE 会话。请先保存打开的文件。继续吗？",
            "结束远程桌面", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        closeRequested = true;
        Stop();
    }

    private void Stop()
    {
        if (closing) return;
        closing = true;
        transfer.Cancel();
        status.Text = "正在关闭桌面和 SSH 图形通道…";
        input.Writer.TryComplete();
        stop.Cancel();
    }

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closing || e.Source != ViewerAssets.Page) return;
        try
        {
            string packet = e.TryGetWebMessageAsString();
            if (packet.StartsWith("clip:", StringComparison.Ordinal))
            {
                HandleClipboard(packet);
                return;
            }
            switch (packet)
            {
                case "ready": ready.TrySetResult(); break;
                case "ack": frames.Release(); break;
                case "connected":
                    connected = true;
                    status.Text = NormalStatus;
                    SetClipboardMode();
                    if (ssh != null && IsActive) viewer.Focus();
                    break;
                case "closed":
                case "error":
                    Result = "远程桌面已断开。请复查桌面组件和 SSH 连接。";
                    Stop();
                    break;
                default:
                    if (packet.Length > 32768 || !packet.StartsWith("in:", StringComparison.Ordinal) ||
                        !input.Writer.TryWrite(Convert.FromBase64String(packet[3..]))) Stop();
                    break;
            }
        }
        catch { Stop(); }
    }

    private async void Start(object sender, RoutedEventArgs e)
    {
        Loaded -= Start;
        try
        {
            status.Text = "正在加载本机查看器…";
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                         "JustCode", "WebView");
            var env = await CoreWebView2Environment.CreateAsync(null, folder);
            await viewer.EnsureCoreWebView2Async(env);
            var web = viewer.CoreWebView2;
            ViewerAssets.LockDown(web);
            web.WebMessageReceived += Receive;
            web.ProcessFailed += (_, _) =>
            {
                if (closing) return;
                Result = "本机查看器已停止响应。请检查 WebView2 运行时。";
                Stop();
            };
            web.Navigate(ViewerAssets.Page);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(18), stop.Token);
            status.Text = "正在通过 SSH 启动独立的 XFCE 桌面…";
            if (ssh == null)
            {
                await ExerciseViewer();
                return;
            }
            await Task.Run(Run);
        }
        catch (SetupException ex) { Result = ex.Message; }
        catch (OperationCanceledException) when (closing) { }
        catch (TimeoutException) { Result = "查看器或桌面启动超时，未确认远程状态。"; }
        catch { Result = "未能建立桌面。请核对本机 WebView2、SSH 连接和远端桌面组件。"; }
        finally
        {
            Stop();
            viewer.Dispose();
            finished = true;
            if (closeRequested || ssh == null) Close();
            else ShowInterruption();
        }
    }

    // Keep a failed launch readable until the user returns to the same configuration page.
    private void ShowInterruption()
    {
        if (Verified)
            Result = "远程会话已结束，SSH 图形通道已关闭。";
        else if (Result == ClosedMessage)
            Result = "未收到有效的桌面连接结果。请重新检测 SSH 连接和桌面组件。";
        var notice = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 530, Margin = new Thickness(32)
        };
        notice.Children.Add(new TextBlock
        {
            Text = connected ? "远程桌面连接已结束" : "远程桌面未能启动",
            FontSize = 22, FontWeight = FontWeights.SemiBold
        });
        notice.Children.Add(new TextBlock
        {
            Text = Result, TextWrapping = TextWrapping.Wrap, FontSize = 15,
            Foreground = Brushes.LightGray, Margin = new Thickness(0, 12, 0, 24)
        });
        var back = new Button
        {
            Content = "返回配置", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(18, 8, 18, 8), Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromRgb(50, 73, 104)), BorderThickness = new Thickness(0)
        };
        back.Click += (_, _) => Close();
        notice.Children.Add(back);
        Content = notice;
    }

    private async Task Send(byte[] buffer, int count)
    {
        await frames.WaitAsync(stop.Token);
        string encoded = Convert.ToBase64String(buffer, 0, count);
        await Dispatcher.InvokeAsync(() =>
        {
            if (!closing) viewer.CoreWebView2.PostWebMessageAsString(encoded);
        });
    }

    private async Task Run()
    {
        using SshCommand command = ssh!.Desktop(user);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var completion = command.ExecuteAsync(timeout.Token);
        using var incoming = command.OutputStream;
        using var outgoing = command.CreateInputStream();
        using var stopInput = stop.Token.Register(() =>
        {
            input.Writer.TryComplete();
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
        });
        Task writer = Task.Run(async () =>
        {
            try
            {
                await foreach (var block in input.Reader.ReadAllAsync(stop.Token))
                    outgoing.Write(block, 0, block.Length);
            }
            catch (OperationCanceledException) { }
            catch { _ = Dispatcher.BeginInvoke(Stop); }
            finally { outgoing.Dispose(); }
        });
        try
        {
            using var line = new MemoryStream();
            while (line.Length < 4096)
            {
                int next = incoming.ReadByte();
                if (next == -1) throw new SetupException("未收到桌面启动结果，请核对连接和维护权限。");
                if (next == 10) break;
                line.WriteByte((byte)next);
            }
            using var doc = JsonDocument.Parse(line.ToArray());
            var root = doc.RootElement;
            if (root.GetProperty("kind").GetString() == "error")
                throw new SetupException(root.GetProperty("text").GetString() ?? "远程桌面未就绪。");
            if (root.GetProperty("kind").GetString() != "desktop" || root.GetProperty("user").GetString() != user ||
                root.GetProperty("width").GetInt32() != 1440 || root.GetProperty("height").GetInt32() != 900)
                throw new SetupException("桌面会话信息不符，已关闭。");
            if (!stop.IsCancellationRequested) timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            var buffer = new byte[65536];
            while (!stop.IsCancellationRequested)
            {
                int size = incoming.Read(buffer, 0, buffer.Length);
                if (size == 0) break;
                await Send(buffer, size);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            input.Writer.TryComplete();
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                await writer.WaitAsync(TimeSpan.FromSeconds(4));
                await completion.WaitAsync(TimeSpan.FromSeconds(14));
                Verified = connected && command.ExitStatus == 0;
                if (Verified) Result = "桌面已结束，SSH 图形通道已关闭。";
                else if (command.ExitStatus != 0) Result = "桌面已断开，远程退出状态异常。";
            }
            catch { Result = "本机通道已关闭，未确认服务端退出状态。"; }
        }
    }

    private async Task ExerciseViewer()
    {
        async Task Feed(byte[] data) => await Send(data, data.Length);
        using var timeout = new CancellationTokenSource(8000);
        var banner = "RFB 003.008\n"u8.ToArray();
        await Feed(banner);
        if (!(await input.Reader.ReadAsync(timeout.Token)).SequenceEqual(banner)) throw new InvalidDataException();
        await Feed([1, 1]);
        if (!(await input.Reader.ReadAsync(timeout.Token)).SequenceEqual(new byte[] { 1 })) throw new InvalidDataException();
        await Feed([0, 0, 0, 0]);
        await input.Reader.ReadAsync(timeout.Token);
        await Feed([0, 64, 0, 64, 32, 24, 0, 1, 0, 255, 0, 255, 0, 255, 16, 8, 0, 0, 0, 0, 0, 0, 0, 2, 74, 67]);
        while (!connected) await Task.Delay(40, timeout.Token);
        await ExerciseClipboard(Feed, timeout.Token);
        Close();
        if (closing || WindowState != WindowState.Minimized || stop.IsCancellationRequested)
            throw new InvalidDataException();
        Verified = true;
    }
}
