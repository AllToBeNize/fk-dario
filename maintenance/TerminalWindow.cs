using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace JustCode;

public partial class MainWindow
{
    private bool startingSession;

    private ToolIdentity TerminalKey(bool create)
    {
        if (workspace == null) throw new SetupException("工作机访问范围尚未初始化，请重新启动客户端。");
        int.TryParse(DayPort.Text,out int port);
        var host = DayHost.Text.Trim().Trim('[',']');
        if (VpsSession.SavedFingerprint(host,port,KnownHosts) == null)
            throw new SetupException("请先在设置页核实主机指纹。");
        try
        {
            return ToolIdentity.Open(host,port,DayUser.Text.Trim(),workspace,create,Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"JustCode","TerminalKeys"));
        }
        catch (SetupException ex)
        { throw new SetupException(ex.Message.Replace("工具密钥", "终端密钥").Replace("准备专用公钥", "终端公钥")); }
    }

    private void PrepareTerminal(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = TerminalKey(true);
            CliPublic.Text = $"普通账户 {key.User}\n终端设备 {key.Device}\n工作机范围 {key.Project}\n{key.PublicKey}";
            CliPublic.Visibility = Visibility.Visible;
            CliStatus.Text = "仅在本机准备。请独立授权固定终端入口，禁止普通 Shell 权限。";
        }
        catch (SetupException ex) { CliStatus.Text = ex.Message; }
        catch { CliStatus.Text = "无法准备终端公钥，请检查本机存储。"; }
    }

    private async Task StartSessionAsync(bool resume, string? first = null)
    {
        if (startingSession) return;
        if (Current != null) { ShowEmbeddedTerminal(); return; }
        taken.Remove(SessionDesk.CurrentId);
        startingSession = true;
        if (!await MakeRoom())
        {
            startingSession = false;
            TellHome($"已有 {LiveLimit} 个对话正在处理，请等其中一个完成。");
            return;
        }
        RefreshControls();
        ShowHomeState();
        var created = Guid.Empty;
        var next = new LiveSession { Folder = SessionDesk.Folder };
        try
        {
            // Check both independent authorizations before opening either connection.
            using (var key = TerminalKey(false)) { }
            using (var key = Identity(false)) { }
            if (busy) { State.Text = HomeNote.Text = "正在执行其他任务，请稍后再试。"; return; }
            // A conversation that never received a message still needs its project line.
            string? message = first == null || SessionDesk.CanResume ? first : FirstMessage(first, SessionDesk.Folder);
            if (first != null && SessionDesk.CurrentId == Guid.Empty)
            {
                SessionDesk.Create(SessionPanel.TitleFrom(first), SessionDesk.Folder);
                created = SessionDesk.CurrentId;
            }
            if (OpenTerminalCore(next, resume, message, deferred: true))
            {
                next.Created = created != Guid.Empty;
                next.First = first;
                homeGallery?.Images.MovePendingTo(next.Pane!.Images);
                homeGallery?.Refresh();
                next.Pane!.ShowDraft(first == null ? HomeInput.Text : null);
                // The text now lives in the terminal composer; TerminalEnded returns it if it was never sent.
                drafts.Remove(shownId);
                HomeInput.Clear();
                if (created != Guid.Empty) homeQuotes?.Clear();
                shownId = SessionDesk.CurrentId;
                HomeNote.Text = "";
            }
            else
            {
                if (created != Guid.Empty) SessionDesk.Discard(created);
                State.Text = HomeNote.Text = CliStatus.Text;
            }
        }
        catch (SetupException ex)
        {
            State.Text = HomeNote.Text = ex.Message;
        }
        catch { State.Text = HomeNote.Text = "无法打开会话，请检查本机密钥存储及连接设置。"; }
        finally
        {
            if (!lives.Contains(next)) next.Lease.Cancel();
            startingSession = false;
            RefreshControls();
            ShowHomeState();
        }
    }

    private void ShowEmbeddedTerminal()
    {
        if ((Current ?? lives.FirstOrDefault()) is not { } live) return;
        SessionDesk.Pick(live.Id);
        if (DailyTab.IsChecked != true) DailyTab.IsChecked = true;
        ChangeTab(this, new RoutedEventArgs());
    }

    private void OpenTerminal(object sender, RoutedEventArgs e)
    {
        if (Current != null) { ShowEmbeddedTerminal(); return; }
        if (lives.Count >= LiveLimit) { CliStatus.Text = $"最多同时运行 {LiveLimit} 个对话，请先结束一个。"; return; }
        OpenTerminalCore(new LiveSession { Manual = true, Link = attached }, sender == ResumeCli);
    }

    // Session code of the tool link this conversation may use, after checking it belongs to the same server and account.
    private static string CheckedLink(ToolAttachment? bound, string root, string scope)
    {
        if (bound?.Session is not { } link || bound.Root != root || !bound.For(scope))
            throw new SetupException("回连尚未就绪或已被占用。请先连接工具通道，等状态提示可接入后再打开；或断开工具后仅对话。");
        return link;
    }

    private bool OpenTerminalCore(LiveSession live, bool resume, string? first = null, bool deferred = false, SessionShortcut? join = null)
    {
        ToolIdentity? key = null;
        try
        {
            key = TerminalKey(false);
            var pin = VpsSession.SavedFingerprint(key.Host,key.Port,KnownHosts);
            string root = key.Root, scope = $"{key.Host.ToLowerInvariant()}:{key.Port}/{pin}/{key.User}";
            var link = !deferred && (!live.Manual || toolStop != null) ? CheckedLink(live.Link, root, scope) : live.Link?.Session;
            if (live.Manual && link != null && activeDesktop != null)
                throw new SetupException("请先结束占用回连的远程桌面，或断开工具后仅对话。");
            // Joining leaves the selected conversation and the current page alone.
            var request = join == null ? SessionDesk.LaunchRequest(key.Project,resume,link) : SessionPanel.JoinRequest(key.Project,join);
            var id = join?.Id ?? SessionDesk.CurrentId;
            var pane = new TerminalPane(key,KnownHosts,request,deferred || link != null) { HistoryId = id, Resuming = resume };
            if (deferred) pane.Pending = async () =>
            {
                bool linked = await LinkTools(live);
                // A running conversation is shown even without tools; they are connected again in the background.
                if (!linked && join != null) return request;
                if (!linked) throw new SetupException(live.Status.Length > 0 ? live.Status : "没有连上工作机通道，请稍后重试。");
                // The request was made for this conversation; only the link is filled in now.
                var launch = System.Text.Json.Nodes.JsonNode.Parse(request)!;
                launch["link"] = CheckedLink(live.Link, root, scope);
                return launch.ToJsonString();
            };
            pane.Describe(join?.Label ?? SessionDesk.CurrentLabel, join?.Choice ?? SessionDesk.Choice, join == null ? SessionDesk.Folder : join.Folder);
            if (first != null) pane.Queue(first);
            pane.Submitted += () => SessionDesk.MarkUsed(id, pane.LastSent);
            pane.Chosen += choice => SessionDesk.SetChoice(id, choice);
            pane.UsageReported += value => { if (value != null && lives.Contains(live)) UsageChanged(value, live); };
            pane.Review += ReviewRequested;
            pane.Ended += TerminalEnded;
            pane.Upgrade += UpgradeRequested;
        pane.Behind += RefreshServer;
            live.Pane = pane;
            live.Id = id;
            rested.Remove(id);
            live.Folder = join == null ? SessionDesk.Folder : join.Folder;
            live.Resumed = resume;
            if (lives.Count == 0) meter.Pause();
            lives.Add(live);
            Forget(id);
            Watch(live);
            ShowLive();
            TerminalHost.Children.Add(pane);
            if (link != null) SessionDesk.SetLink(null,null);
            key = null;
            if (join != null)
            {
                pane.Visibility = Visibility.Hidden;
                if (id == SessionDesk.CurrentId && DailyTab.IsChecked == true) ChangeTab(this, new RoutedEventArgs());
                return true;
            }
            if (DailyTab.IsChecked != true) DailyTab.IsChecked = true;
            ChangeTab(this, new RoutedEventArgs());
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
        catch
        {
            if (live.Pane is { } failed) TerminalHost.Children.Remove(failed);
            lives.Remove(live);
            ShowLive();
            HomeNote.Text = CliStatus.Text = "终端未打开，请检查本机存储及 WebView2。";
            return false;
        }
        finally { key?.Dispose(); }
    }

    private void TerminalEnded(TerminalPane pane)
    {
        if (lives.Find(x => x.Pane == pane) is not { } live) return;
        pane.Ended -= TerminalEnded;
        pane.Review -= ReviewRequested;
        string result = pane.Result;
        var ended = live.Id;
        bool selected = SessionDesk.CurrentId == ended;
        bool discard = live.Created && !pane.Connected;
        // The official CLI exits at once when the history is missing, or when the ID is already in use.
        bool wrongStart = !discard && pane.EndedAtOnce, interrupted = pane.Interrupted;
        tried[ended] = DateTimeOffset.Now;
        // Text of a first message that never reached Claude goes back to the input box.
        string unsent = pane.FirstPending ? live.First ?? pane.Draft : pane.Draft;
        string? folder = live.Folder;
        lives.Remove(live);
        live.Lease.Cancel();
        if ((pane.Connected || live.Resumed && pane.HasHistory) && !wrongStart && !leaving)
        {
            KeepAsleep(ended, pane);
            if (pane.Taken) taken.Add(ended);
            if (interrupted)
            {
                dropped.Add(ended);
                joinSoon = true;
                pane.Tell("连接断开了。对话仍在服务器上继续，正在重新接上…");
            }
            else if (!pane.Connected || pane.Taken) pane.Tell(result);
        }
        else
        {
            TerminalHost.Children.Remove(pane);
            var owner = discard ? Guid.Empty : ended;
            if (selected) SaveHome();
            if (unsent.Length > 0 && !drafts.ContainsKey(owner)) drafts[owner] = unsent;
            pane.Images.MovePendingTo(ImagesFor(owner));
            if (wrongStart) SessionDesk.SetStarted(ended, !live.Resumed);
            if (discard)
            {
                SessionDesk.Discard(ended);
                if (selected) SessionDesk.SetFolder(folder);
            }
            pane.DisposeView();
            if (selected)
            {
                RefreshHome();
                if (HomeNote.Text.Length == 0) TellHome(!wrongStart ? result : live.Resumed
                    ? "没有找到这个对话的历史。发送消息会重新开始。" : "这个对话已有历史。点击左侧对话可以恢复。");
            }
        }
        ShowLive();
        if (lives.Count == 0) UsageChanged(null);
        CliStatus.Text = result;
        if (live.Manual && toolStop != null) StopToolLink(this, new RoutedEventArgs());
        ChangeTab(this, new RoutedEventArgs());
        RefreshControls();
    }
}

internal sealed partial class TerminalPane : UserControl
{
    private readonly WebView2 view = new() { AllowExternalDrop = false, DefaultBackgroundColor = System.Drawing.Color.FromArgb(24, 26, 25) };
    private readonly TextBlock status = new()
    {
        Foreground = Theme.Of(236, 238, 237), TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        FontSize = 14.5, FontWeight = FontWeights.SemiBold
    };
    private readonly Button review = new() { Content = "处理文件请求", Visibility = Visibility.Collapsed,
        FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
    private readonly TextBox input = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxHeight = 240,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        Background = Brushes.Transparent, Foreground = Theme.Of(232, 237, 245),
        BorderThickness = new Thickness(0), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0),
        FontSize = 15, CaretBrush = Theme.Of(236, 238, 237), IsEnabled = false
    };
    private readonly TextBlock placeholder = new()
    {
        Text = "继续提问或补充要求", Foreground = Theme.Of(124, 134, 150),
        IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 64
    };
    private readonly Button send = new()
    {
        Content = "↑", IsEnabled = false, Background = Theme.Of(241, 243, 242),
        Foreground = Theme.Of(24, 26, 25), FontWeight = FontWeights.Bold, FontSize = 17,
        Width = 34, Height = 34, Padding = new Thickness(0), Margin = new Thickness(10, 0, 0, 0), ToolTip = "发送（Enter）"
    };
    private readonly Button attach = new()
    {
        Content = "＋", IsEnabled = false, Background = Brushes.Transparent, FontSize = 17,
        Width = 32, Height = 32, Padding = new Thickness(0)
    };
    internal static readonly Brush Warning = Theme.Of(240, 163, 94);
    private readonly ImageTray gallery;
    private readonly TextBlock note = new()
    {
        Foreground = Theme.Of(255, 205, 130), TextWrapping = TextWrapping.Wrap,
        FontSize = 13, Margin = new Thickness(8, 4, 8, 2), Visibility = Visibility.Collapsed
    };
    private SessionImages images => gallery.Images;
    private bool toolsReady;
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource verified = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TerminalLink transport = new();
    private readonly ToolIdentity? key;
    private readonly string known;
    private string request;
    private readonly bool withTools;
    private bool accepting, finished, closing;
    internal event RoutedEventHandler? Review;
    internal event Action<TerminalPane>? Ended;
    internal string Result { get; private set; } = "会话已结束。";
    // Raised when the user submits something, from the composer or directly in the terminal.
    internal event Action? Submitted;
    private string heading = "Claude Code";
    private string? project, first;
    internal bool Connected { get; private set; }
    internal bool FirstPending => first != null && input.Text == first;
    internal string Draft => quotes.Compose(input.Text);

    internal void Describe(string? title, SessionChoice choice, string? folder)
    {
        heading = title ?? heading;
        status.Text = heading;
        project = folder;
        chosen = choice;
        ShowChoice();
    }

    // Holds the message the user already chose to send until the official prompt is visibly empty.
    internal void Queue(string text)
    {
        first = text;
        input.Text = text;
        ShowNote("正在等待 Claude 就绪，随后发送这条消息…");
    }

    private void WatchPrompt()
    {
        if (first != null && accepting && !closing && (toolsReady || !withTools))
            view.CoreWebView2?.PostWebMessageAsJson("{\"watch\":true}");
    }

    private void PromptChecked(bool ready)
    {
        if (first == null || closing || finished || !accepting) return;
        bool unchanged = input.Text == first;
        first = null;
        UpdateComposer();
        if (ready && unchanged) { SendComposer(); return; }
        ShowNote("消息尚未发送。请先查看上方终端，处理登录或确认后再点发送。");
    }

    private async void OpenLink(string target, bool labelled)
    {
        try
        {
            string? folder = project;
            var link = await Task.Run(() => LocalLinks.Resolve(target, folder));
            if (!Asleep && (closing || finished)) return;
            if (link.Kind == LinkKind.Web && labelled && !Floating.Ask(Window.GetWindow(this), "在浏览器中打开这个网址？\n\n" + link.Path,
                "打开链接", "打开")) return;
            await Task.Run(() => LocalLinks.Open(link));
            ShowNote("");
        }
        catch (SetupException ex) { ShowNote(ex.Message); }
        catch { ShowNote("无法打开这个链接，请检查文件和默认应用。"); }
    }

    internal void LinkState(ToolAttachment? value)
    {
        // Session is cleared once the CLI has initialized its MCP connection.
        bool before = toolsReady;
        toolsReady = value is { Session: null };
        UpdateComposer();
        if (!accepting || finished) return;
        if (toolsReady && !before) WatchPrompt();
        status.Text = heading + (value == null ? "  ·  工具已断开" : value.Session == null ? "" : "  ·  正在连接工具…");
    }

    internal void SetReview(bool pending) => review.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;

    internal void FocusComposer()
    {
        if (!Asleep && (closing || finished || !input.IsEnabled)) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!Asleep && (closing || finished || !input.IsEnabled)) return;
            input.Focus();
            Keyboard.Focus(input);
        }));
    }

    private void UpdateComposer()
    {
        bool ready = Asleep ? !waking : accepting && !closing && !finished;
        // Typing is possible while the conversation is still connecting; sending is not.
        input.IsEnabled = ready || !accepting && !closing && !finished && !Asleep && Pending != null && first == null;
        send.IsEnabled = ready && !gallery.Adding && (input.Text.Length > 0 || images.Pending.Count > 0 || quotes.Count > 0);
        attach.IsEnabled = ready && (toolsReady || Asleep) && !gallery.Adding;
        modeBox.IsEnabled = modelBox.IsEnabled = effortBox.IsEnabled = ready && !Asleep && first == null && changing == null;
        ShowSend();
        attach.ToolTip = toolsReady || Asleep ? "选择图片，或在输入框按 Ctrl+V 粘贴截图" : ImagesUnavailable;
        System.Windows.Automation.AutomationProperties.SetHelpText(attach, (string)attach.ToolTip);
    }

    private const string ImagesUnavailable = "工具通道未就绪，暂时不能附加图片。";

    internal ImageAnswer ReadImage(ImageRequest request) => closing || finished
        ? new ImageAnswer(false, "Unavailable") : images.Find(request);

    private void ShowNote(string text)
    {
        note.Text = text;
        note.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

#if DEBUG
    // Synthetic composer check for the layout test. No WebView, SSH session or clipboard.
    internal static void CheckComposer(byte[] sample)
    {
        static void Require(bool condition) { if (!condition) throw new InvalidOperationException("image composer"); }
        var pane = new TerminalPane(null, "", "", true) { accepting = true };
        pane.UpdateComposer();
        Require(!pane.attach.IsEnabled && pane.input.IsEnabled);
        pane.LinkState(new ToolAttachment("scope", "root", "session", "device"));
        Require(!pane.attach.IsEnabled);
        pane.LinkState(new ToolAttachment("scope", "root", null, "device"));
        Require(pane.attach.IsEnabled && !pane.send.IsEnabled);
        // An unconfirmed prompt never submits the queued message; an edited one stays under the user's control.
        int submitted = 0;
        pane.Submitted += () => submitted++;
        pane.Queue("合成首条消息");
        Require(pane.FirstPending && pane.note.Visibility == Visibility.Visible);
        pane.PromptChecked(false);
        Require(!pane.FirstPending && pane.input.Text == "合成首条消息" && submitted == 0 && pane.note.Text.Contains("尚未发送"));
        pane.Queue("项目目录：D:\\demo\n\n合成首条消息");
        Require(pane.FirstPending && !pane.modelBox.IsEnabled);
        pane.PromptChecked(false);
        Require(pane.modelBox.IsEnabled);
        pane.Queue("合成首条消息");
        pane.input.Text += "改";
        pane.PromptChecked(true);
        Require(pane.input.Text == "合成首条消息改" && submitted == 0);
        pane.input.Clear();
        CheckControls(pane);
        CheckActions(pane);
        CheckSuggestion(pane);
        QuoteTray.Check();
        CheckSleep();
        ChatCache.Check();
        pane.images.Add(SessionImages.Normalize(sample));
        pane.gallery.Refresh();
        pane.Measure(new Size(500, 400));
        pane.Arrange(new Rect(0, 0, 500, 400));
        pane.UpdateLayout();
        Require(pane.send.IsEnabled && pane.gallery.Children.Count == 1 && pane.gallery.ActualHeight >= 64 &&
            pane.attach.ActualWidth > 0 && pane.input.ActualWidth > 200);
        pane.LinkState(null);
        Require(!pane.attach.IsEnabled);
        pane.SendComposer();
        Require(pane.note.Visibility == Visibility.Visible && pane.images.Pending.Count == 1);
        var remove = ((Panel)pane.gallery.Children[0]).Children.OfType<Button>().Single();
        remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(pane.images.Pending.Count == 0 && !pane.send.IsEnabled && pane.gallery.Visibility == Visibility.Collapsed);
        pane.DisposeView();
    }
#endif

    private void SendComposer()
    {
        if (Asleep) { WakeUp(); return; }
        if (!accepting || closing || finished || gallery.Adding) return;
        if (Activity == SessionActivity.Waiting) { ShowNote("请先选择或回答上面的问题，再发送消息。"); return; }
        if (images.Pending.Count > 0 && !toolsReady)
        {
            ShowNote("工具通道已断开，Claude 无法读取图片。移除图片后可只发送文字。");
            return;
        }
        string text = images.Compose(Draft);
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
        images.MarkSent();
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { send = text }));
        first = null;
        LastSent = Draft;
        if (!QuoteTray.IsCommand(input.Text)) quotes.Clear();
        Submitted?.Invoke();
        LastSent = null;
        suggestion = "";
        ShowHint();
        input.Clear();
        ShowNote("");
        gallery.Refresh();
        input.Focus();
    }

    internal void CloseForHost()
    {
        SaveHistory();
        closing = true;
        accepting = false;
        UpdateComposer();
        if (!finished) _ = stop.CancelAsync();
    }

    internal bool Lasting => transport.Lasting;
    internal bool Taken => transport.Taken;
    // The connection was lost while the conversation goes on without it.
    internal bool Interrupted => Connected && Lasting && !exited && !closing && !Taken;

    // Ends the conversation on the server. CloseForHost only leaves it.
    internal void Finish()
    {
        if (!transport.Stop()) { CloseForHost(); return; }
        SaveHistory();
        closing = true;
        accepting = false;
        UpdateComposer();
        stop.CancelAfter(TimeSpan.FromSeconds(12));
    }

    private async void CheckRejoined()
    {
        await Task.Delay(TimeSpan.FromSeconds(40));
        if (!closing && !finished && !toolsReady)
            ShowNote("对话已接回，但本机工具还没有连上。如果一直这样，请右键这个对话选“停止运行”，再重新打开。");
    }

    internal void DisposeView()
    {
        disposed = true;
        Theme.Changed -= SendTheme;
        images.Clear();
        gallery.Children.Clear();
        try { view.Dispose(); } catch { }
    }

    internal TerminalPane(ToolIdentity? key, string known, string request, bool tools)
    {
        this.key = key;
        this.known = known;
        this.request = request;
        Submitted += () => submitted = true;
        withTools = tools;
        quotes = new QuoteTray(UpdateComposer, FocusComposer, ShowNote);
        gallery = new ImageTray(() => !Asleep && (closing || finished || !toolsReady) ? ImagesUnavailable : null, ShowNote, UpdateComposer, FocusComposer);
        Background = Theme.Of(24, 26, 25);
        var panel = new DockPanel();
        review.Click += (_, e) => Review?.Invoke(this, e);
        foreach (var button in new[] { review, upgrade })
        {
            DockPanel.SetDock(button, Dock.Right);
            button.VerticalAlignment = VerticalAlignment.Center;
            Head.Children.Add(button);
        }
        upgrade.Click += (_, _) => Upgrade?.Invoke(this);
        swap.Click += (_, _) => view.CoreWebView2?.PostWebMessageAsJson("{\"swap\":true}");
        Head.Children.Add(status);
        // Inside the conversation, in line with its text and the composer.
        var top = new Border { MaxWidth = 800, MinHeight = 28, Margin = new Thickness(26, 10, 26, 6), Child = Head };
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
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
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) gallery.Paste(e);
            else if (e.Key is Key.Tab or Key.Right && Keyboard.Modifiers == ModifierKeys.None && TakeSuggestion()) e.Handled = true;
        };
        attach.Click += (_, _) => gallery.Pick();
        System.Windows.Automation.AutomationProperties.SetName(attach, "附加图片");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(note, System.Windows.Automation.AutomationLiveSetting.Polite);
        ToolTipService.SetShowOnDisabled(attach, true);
        send.Click += (_, _) => SendClick();
        var inputGrid = new Grid();
        inputGrid.Children.Add(input);
        inputGrid.Children.Add(placeholder);
        AlignHint(input, placeholder);
        ShowHint();
        var inputStack = new StackPanel();
        inputStack.Children.Add(quotes);
        inputStack.Children.Add(gallery);
        inputStack.Children.Add(note);
        inputStack.Children.Add(inputGrid);
        attach.SetResourceReference(StyleProperty, "RoundButton");
        SendButton.Dress(send);
        System.Windows.Automation.AutomationProperties.SetName(send, "发送");
        System.Windows.Automation.AutomationProperties.SetName(input, "消息");
        var tray = new DockPanel { LastChildFill = false, Margin = new Thickness(2, 2, 2, 0) };
        DockPanel.SetDock(send, Dock.Right);
        DockPanel.SetDock(effortBox, Dock.Right);
        DockPanel.SetDock(modelBox, Dock.Right);
        SetUpChoices();
        tray.Children.Add(attach);
        SetUpActions(inputStack, tray);
        tray.Children.Add(modeBox);
        tray.Children.Add(UsageBox());
        tray.Children.Add(send);
        tray.Children.Add(effortBox);
        tray.Children.Add(modelBox);
        DockPanel.SetDock(swap, Dock.Right);
        swap.SetResourceReference(StyleProperty, "RoundButton");
        tray.Children.Add(swap);
        inputStack.Children.Add(tray);
        var composer = new Border
        {
            Background = Theme.Of(42, 45, 44), BorderBrush = Theme.Of(69, 74, 72), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20),
            Padding = new Thickness(11, 9, 9, 9), Margin = new Thickness(20, 8, 20, 18), MaxWidth = 800,
            Child = inputStack
        };
        DockPanel.SetDock(composer, Dock.Bottom);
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
            exited = true;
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
                else if (key != null && data.ValueKind == JsonValueKind.Object)
                {
                    if (data.TryGetProperty("open", out var target) && target.ValueKind == JsonValueKind.String)
                        OpenLink(target.GetString()!, data.TryGetProperty("labelled", out var labelled) && labelled.ValueKind == JsonValueKind.True);
                    else if (data.TryGetProperty("view", out var shown)) ShowView(shown.GetString());
                    else if (data.TryGetProperty("picture", out var wanted)) SendPicture(wanted.GetString());
                    else if (data.TryGetProperty("quote", out var quoted)) QuoteText(quoted.GetString(), data.TryGetProperty("action", out var how) ? how.GetString() : null);
                    else if (data.TryGetProperty("enlarge", out var large)) OpenPicture(large.GetString(),
                        data.TryGetProperty("all", out var others) && others.ValueKind == JsonValueKind.Array ? [.. others.EnumerateArray().Take(200).Select(x => x.GetString()).OfType<string>()] : []);
                    else if (Asleep) return;
                    else if (data.TryGetProperty("title", out var name)) { if (CleanTitle(name.GetString()) is { } title) TitleChanged?.Invoke(title); }
                    else if (data.TryGetProperty("chosen", out var chosenOne)) AnswerDone(chosenOne.ValueKind == JsonValueKind.True);
                    else if (data.TryGetProperty("ready", out var ready)) PromptChecked(ready.ValueKind == JsonValueKind.True);
                    else if (data.TryGetProperty("trust", out var answer)) AnswerTrust(answer.GetString());
                    else if (data.TryGetProperty("changed", out var done)) ChoiceDone(done.ValueKind == JsonValueKind.True);
                    else if (data.TryGetProperty("state", out var state)) ShowState(state, data);
                    else if (data.TryGetProperty("restore", out var back)) RestoreText(back.GetString());
                    else if (data.TryGetProperty("leftover", out var left)) ShowLeftover(left.ValueKind == JsonValueKind.True);
                }
                else if (accepting && data.ValueKind == JsonValueKind.String)
                {
                    string typed = data.GetString()!;
                    if (!transport.Input(typed)) _ = stop.CancelAsync();
                    else if (typed == "\r") Submitted?.Invoke();
                }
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
        stop.CancelAfter(Timeout.Infinite);
        SendTheme();
        Theme.Changed += SendTheme;
        await ShowOpening();
        if (Pending != null)
        {
            UpdateComposer();
            FocusComposer();
            request = await Pending().WaitAsync(ct);
        }
        await Task.Run(() => transport.Run(key, known, request, () => Dispatcher.Invoke(() =>
        {
            if (closing) return;
            accepting = Connected = true;
            lifetime.Start();
            if (transport.Attached && withTools) CheckRejoined();
            status.Text = heading;
            web.PostWebMessageAsString("start");
            web.PostWebMessageAsJson(JsonSerializer.Serialize(new { project = project != null }));
            web.PostWebMessageAsJson(JsonSerializer.Serialize(new { trust = "/home/" + key.User }));
            UpdateComposer();
            WatchPrompt();
            FocusComposer();
        }), data => Dispatcher.Invoke(() => { if (!closing) web.PostWebMessageAsString(data); }), ct, FollowChat), ct);
    }
}
