using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace JustCode;

public partial class MainWindow
{
    private CancellationTokenSource? toolStop;
    private bool closeAfterTools;
    private ToolAttachment? attached;
    private string? workspace = LocalExcerpt.WorkstationScope, excerptText;
    private TaskCompletionSource<string?>? approval;
    private string? editAuditDirectory;
    private CancellationTokenSource? approvalOwner;
    private readonly SemaphoreSlim textRequestGate = new(1, 1);
    private readonly SemaphoreSlim editGate = new(1, 1);
    internal bool HasPendingRequest => approval != null;

    private void HidePublicKey()
    {
        CliPublic.Clear();
        CliPublic.Visibility = Visibility.Collapsed;
        CliStatus.Text = "终端使用独立授权。未连接工具时仅对话。";
        PublicDetails.Clear();
        PublicDetails.Visibility = Visibility.Collapsed;
        ToolStatus.Text = "未连接 · 需要独立授权的 SSH 工具入口。";
    }

    internal void LoadWorkspace()
    {
        workspace = LocalExcerpt.WorkstationScope;
        RootLabel.Text = "访问范围：本机全部目录 · 当前 Windows 用户权限。无需选择项目。";
        BindShortcuts();
    }

    internal void BindShortcuts()
    {
        // The endpoint is locked while a session runs, so its list must stay as it is.
        if (terminal != null) return;
        string? before = SessionDesk.LimitsStore;
        BindSessions();
        if (SessionDesk.LimitsStore != before) meter.Restore(SessionDesk.LastLimits, DateTimeOffset.Now);
        RefreshHome();
    }

    private void BindSessions()
    {
        var host = DayHost.Text.Trim().Trim('[',']').ToLowerInvariant();
        try
        {
            if (int.TryParse(DayPort.Text, out var port) && Uri.CheckHostName(host) != UriHostNameType.Unknown &&
                VpsSession.SavedFingerprint(host,port,KnownHosts) is string pin)
            {
                SessionDesk.Bind($"{host}:{port}/{pin}/{DayUser.Text.Trim()}" + (workspace == null ? "" : "/" + workspace), null);
                return;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        SessionDesk.Bind(null, null);
    }

    private ToolIdentity Identity(bool create)
    {
        if (workspace == null) throw new SetupException("工作机访问范围尚未初始化，请重新启动客户端。");
        int.TryParse(DayPort.Text, out int port);
        return ToolIdentity.Open(DayHost.Text.Trim().Trim('[',']'), port, DayUser.Text.Trim(), workspace, create);
    }

    private void PrepareKey(object sender, RoutedEventArgs e)
    {
        HidePublicKey();
        try
        {
            using var id = Identity(true);
            PublicDetails.Text = $"工具账户 {id.Device}\n工作机范围 {id.Project}\n回环端口 {id.ReversePort}\n{ id.PublicKey }";
            PublicDetails.Visibility = Visibility.Visible;
            ToolStatus.Text = "公钥已在本机准备好。仅向本人信任的独立维护人员提供以下授权信息。";
        }
        catch (SetupException ex) { ToolStatus.Text = ex.Message; }
        catch { ToolStatus.Text = "无法准备本机专用公钥。"; }
    }

    private void ToggleTools(bool active)
    {
        RefreshControls();
        DayEndpoint.IsEnabled = !active && terminal == null;
        PrepareTools.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        StopTools.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        StopTools.IsEnabled = true;
        if (DailyTab.IsChecked == true && !HasProbe)
            Stage(active ? "工作机  ·  回连" : "工作机  ·  工具", Muted);
    }

    private async void StartToolLink(object sender, RoutedEventArgs e)
    {
        if (toolStop != null || closeAfterTools || busy) return;
        HidePublicKey();
        using var lease = new CancellationTokenSource();
        toolStop = lease;
        ToggleTools(true);
        State.Text = "本地读取、修改、新建和命令直接执行；是否调用由 Claude Code 的权限控制。";
        try
        {
            await RunLink(lease, text => ToolStatus.Text = text, AttachTools, () => lives.Find(x => x.Manual)?.Folder,
                () => lives.Find(x => x.Manual)?.Pane);
        }
        finally
        {
            toolStop = null;
            ToggleTools(false);
            if (DailyTab.IsChecked == true) State.Text = DailyHint();
            if (closeAfterTools) Close();
        }
    }

    // Manual tool session from the settings page, used by the remote desktop or a terminal opened there.
    private void AttachTools(ToolAttachment? value)
    {
        attached = value;
        SessionDesk.SetLink(value?.Session, value?.Device);
        var manual = lives.Find(x => x.Manual);
        if (manual != null) manual.Link = value;
        manual?.Pane?.LinkState(value);
        activeDesktop?.SetAttachment(manual == null ? value : null);
    }

    private void StopToolLink(object sender, RoutedEventArgs e)
    {
        StopTools.IsEnabled = false;
        ToolStatus.Text = "正在断开…";
        var lease = toolStop;
        lease?.Cancel();
        AttachTools(null);
        ClearRequest(lease);
    }

    // Ending one conversation must not answer a file request of another.
    private void ClearRequest(CancellationTokenSource? lease)
    {
        if (approval != null && approvalOwner == lease) ClearRequest();
    }

    private void ClearRequest()
    {
        approval?.TrySetResult(null);
        approval = null;
        RequestLabel.Text = "请求一份项目文本";
        excerptText = null;
        Excerpt.Clear();
        AllowText.IsEnabled = false;
        PreviewText.Content = "选择文本文件";
        PreviewText.Visibility = Visibility.Visible;
        AllowText.Content = "仅发送这一次";
        FileLabel.Text = "";
        ApprovalPane.Visibility = Visibility.Collapsed;
        RefreshControls();
    }

    private async Task<string?> RequestText(CancellationTokenSource lease, ReadRequest? range, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return null;
        if (range != null)
        {
            if (workspace == null) return null;
            try
            {
                var folder = workspace;
                var text = await Task.Run(() => LocalExcerpt.Read(folder,
                    LocalExcerpt.EditPath(folder, range.Relative), range), ct);
                if (!Serving(lease) || ct.IsCancellationRequested) return null;
                return text;
            }
            catch (SetupException ex)
            {
                if (DailyTab.IsChecked == true) State.Text = "未发送：" + ex.Message;
                return null;
            }
            catch (OperationCanceledException) { return null; }
            catch { return null; }
        }
        await textRequestGate.WaitAsync(ct);
        try
        {
            if (approval != null) return null;
            var pending = approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
            approvalOwner = lease;
            excerptText = null;
            string? asking = lives.Find(x => x.Lease == lease) is { } live ? SessionDesk.LabelOf(live.Id) : null;
            RequestLabel.Text = asking == null ? "请求一份项目文本" : $"「{asking}」请求一份项目文本";
            PreviewText.Content = "选择文本文件";
            PreviewText.Visibility = Visibility.Visible;
            AllowText.IsEnabled = false;
            AllowText.Content = "仅发送这一次";
            Excerpt.Clear();
            FileLabel.Text = "";
            if (DailyTab.IsChecked == true) State.Text = "等待你选择文本或拒绝本次请求。";
            ApprovalPane.Visibility = Visibility.Visible;
            RefreshControls();
            _ = Dispatcher.BeginInvoke(() => { if (pending == approval && DailyTab.IsChecked == true) ApprovalPane.BringIntoView(); });
            try
            {
                var answer = await pending.Task.WaitAsync(ct);
                if (!Serving(lease) || ct.IsCancellationRequested) return null;
                if (DailyTab.IsChecked == true) State.Text = answer == null ? "已拒绝。" : "已发送本次文本。";
                return answer;
            }
            catch (OperationCanceledException)
            {
                if (Serving(lease) && DailyTab.IsChecked == true) State.Text = "请求已过期或取消。";
                return null;
            }
            finally { if (approval == pending) ClearRequest(); }
        }
        finally { textRequestGate.Release(); }
    }

    private async Task<SearchAnswer?> RequestGlob(CancellationTokenSource lease, GlobRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return new SearchAnswer(false, "Declined");
        if (workspace == null) return new SearchAnswer(false, "Unavailable");
        try
        {
            var folder = workspace;
            var text = await Task.Run(() => LocalSearch.Glob(folder, request, ct), ct);
            if (!Serving(lease) || ct.IsCancellationRequested) return new SearchAnswer(false, "Declined");
            if (DailyTab.IsChecked == true) State.Text = "已检索本地文件列表。";
            return new SearchAnswer(true, text);
        }
        catch (SetupException ex) { return new SearchAnswer(false, ex.Message); }
        catch (OperationCanceledException) { return null; }
        catch { return new SearchAnswer(false, "Unavailable"); }
    }

    private async Task<SearchAnswer?> RequestGrep(CancellationTokenSource lease, GrepRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return new SearchAnswer(false, "Declined");
        if (workspace == null) return new SearchAnswer(false, "Unavailable");
        try
        {
            var folder = workspace;
            var text = await Task.Run(() => LocalSearch.Grep(folder, request, ct), ct);
            if (!Serving(lease) || ct.IsCancellationRequested) return new SearchAnswer(false, "Declined");
            if (DailyTab.IsChecked == true) State.Text = "已检索本地文件内容。";
            return new SearchAnswer(true, text);
        }
        catch (SetupException ex) { return new SearchAnswer(false, ex.Message); }
        catch (OperationCanceledException) { return null; }
        catch { return new SearchAnswer(false, "Unavailable"); }
    }

    private ImageAnswer? RequestImage(CancellationTokenSource lease, ImageRequest request, CancellationToken ct, TerminalPane? pane)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return new ImageAnswer(false, "Declined");
        return pane?.ReadImage(request) ?? new ImageAnswer(false, "Unavailable");
    }

    private async Task<EditAnswer?> RequestEdit(CancellationTokenSource lease, EditRequest change, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return new EditAnswer(false, "Declined");
        if (workspace == null) return new EditAnswer(false, "Unavailable");
        try
        {
            await editGate.WaitAsync(ct);
            try
            {
                var folder = workspace;
                var preview = await Task.Run(() => LocalEdit.Prepare(folder, change), ct);
                if (!Serving(lease) || ct.IsCancellationRequested) return new EditAnswer(false, "Declined");
                var answer = LocalEdit.Apply(folder, preview, attached?.Device ?? toolDevice, editAuditDirectory);
                if (DailyTab.IsChecked == true)
                    State.Text = answer.Applied ? "已在本地执行文件操作。" :
                        $"未写入：{answer.LocalNote ?? answer.Message}";
                return answer;
            }
            finally { editGate.Release(); }
        }
        catch (EditFailure ex)
        {
            if (DailyTab.IsChecked == true) State.Text = "未写入：" + ex.Message;
            return new EditAnswer(false, ex.Code, ex.Message);
        }
        catch (OperationCanceledException) { return null; }
        catch { return new EditAnswer(false, "Unavailable", "无法执行本地文件操作。"); }
    }

    private async Task<CommandAnswer?> RequestCommand(CancellationTokenSource lease, CommandRequest request, CancellationToken ct,
        string? project = null)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return new CommandAnswer(false, "Declined");
        if (workspace == null) return new CommandAnswer(false, "Unavailable");
        var folder = workspace;
        // A conversation in a project runs commands there unless Claude names another directory.
        if (string.IsNullOrEmpty(request.WorkingDirectory) && project != null)
            request = request with { WorkingDirectory = project };
        if (DailyTab.IsChecked == true) State.Text = "正在本地运行命令…";
        var answer = await LocalShell.Run(folder, request, attached?.Device ?? toolDevice, editAuditDirectory, ct);
        if (DailyTab.IsChecked == true) State.Text = answer.Ok ? "本地命令已执行。" : "本地命令未完成。";
        return answer;
    }

    private void PickText(object sender, RoutedEventArgs e)
    {
        var pending = approval;
        if (pending == null || workspace == null) return;
        AllowText.IsEnabled = false;
        excerptText = null;
        Excerpt.Clear();
        FileLabel.Text = "";
        var file = new OpenFileDialog { Title = "选择本次发送的 UTF-8 文本",
            InitialDirectory = LocalExcerpt.DirectoryPath(workspace, ""),
            AddToRecent = false, DereferenceLinks = false, CheckFileExists = true };
        if (file.ShowDialog(this) != true || pending != approval) return;
        try
        {
            excerptText = LocalExcerpt.Read(workspace, file.FileName);
            Excerpt.Text = excerptText;
            FileLabel.Text = (workspace == LocalExcerpt.WorkstationScope ? file.FileName : Path.GetRelativePath(workspace, file.FileName)) + " · 路径不会附加到正文";
            AllowText.IsEnabled = true;
        }
        catch (SetupException ex) { FileLabel.Text = ex.Message; }
        catch { FileLabel.Text = "读取失败。请检查文件格式、位置和权限。"; }
    }

    private void DenyExcerpt(object sender, RoutedEventArgs e) => approval?.TrySetResult(null);
    private void AllowExcerpt(object sender, RoutedEventArgs e)
    {
        if (excerptText != null && AllowText.IsEnabled) approval?.TrySetResult(excerptText);
    }
}
