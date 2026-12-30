using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace JustCode;

public partial class MainWindow
{
    private CancellationTokenSource? toolStop;
    private bool closeAfterTools;
    private ToolAttachment? attached;
    private string? workspace, excerptText;
    private TaskCompletionSource<string?>? approval;
    private string? editAuditDirectory;
    private TaskCompletionSource<bool>? toolReady;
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

    private void PickWorkspace(object sender, RoutedEventArgs e)
    {
        var folder = new OpenFolderDialog { Title = "选择工作机项目", AddToRecent = false };
        if (folder.ShowDialog(this) != true) return;
        HidePublicKey();
        try
        {
            workspace = LocalExcerpt.Root(folder.FolderName);
            RootLabel.Text = workspace;
            SaveWorkspace();
            BindShortcuts();
        }
        catch { workspace = null; SessionDesk.Bind(null, null); RootLabel.Text = "请选择本机目录，不能包含链接。"; }
    }

    private static string WorkspaceFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "Workspace.txt");

    internal void LoadWorkspace()
    {
        try
        {
            if (!File.Exists(WorkspaceFile)) return;
            var saved = File.ReadAllText(WorkspaceFile).Trim();
            if (saved.Length is not (> 0 and <= 260)) return;
            workspace = LocalExcerpt.Root(saved);
            RootLabel.Text = workspace;
            BindShortcuts();
        }
        catch { workspace = null; }
    }

    private void SaveWorkspace()
    {
        try
        {
            if (workspace == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(WorkspaceFile)!);
            File.WriteAllText(WorkspaceFile, workspace);
        }
        catch { }
    }

    internal void BindShortcuts()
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
        if (workspace == null) throw new SetupException("请先选择本机项目。");
        int.TryParse(DayPort.Text, out int port);
        return ToolIdentity.Open(DayHost.Text.Trim().Trim('[',']'), port, DayUser.Text.Trim(), workspace, create);
    }

    private void PrepareKey(object sender, RoutedEventArgs e)
    {
        HidePublicKey();
        try
        {
            using var id = Identity(true);
            PublicDetails.Text = $"工具账户 {id.Device}\n项目 {id.Project}\n回环端口 {id.ReversePort}\n{ id.PublicKey }";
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
            using var id = Identity(false);
            var link = new ToolLink(id, KnownHosts, label => Dispatcher.BeginInvoke(() =>
            {
                if (toolStop == lease && !lease.IsCancellationRequested) ToolStatus.Text = label;
            }), (range,ct) => Dispatcher.InvokeAsync(() => RequestText(lease, range, ct)).Task.Unwrap(),
                (change,ct) => Dispatcher.InvokeAsync(() => RequestEdit(lease, change, ct)).Task.Unwrap(),
                (command,ct) => Dispatcher.InvokeAsync(() => RequestCommand(lease, command, ct)).Task.Unwrap(),
                attachment => Dispatcher.BeginInvoke(() =>
            {
                if (toolStop == lease && !lease.IsCancellationRequested) AttachTools(attachment);
            }),
                (globRequest,ct) => Dispatcher.InvokeAsync(() => RequestGlob(lease, globRequest, ct)).Task.Unwrap(),
                (grepRequest,ct) => Dispatcher.InvokeAsync(() => RequestGrep(lease, grepRequest, ct)).Task.Unwrap(),
                (imageRequest,ct) => Dispatcher.InvokeAsync(() => RequestImage(lease, imageRequest, ct)).Task);
            await Task.Run(() => link.Run(lease.Token));
        }
        catch (SetupException ex) { ToolStatus.Text = ex.Message; }
        catch (EndOfStreamException) { ToolStatus.Text = "对端已关闭，未完成的本地操作已取消。请确认远程会话后重新连接。"; }
        catch (OperationCanceledException) { ToolStatus.Text = "连接已取消或超时。"; }
        catch { ToolStatus.Text = "回连中断。请核对固定入口、独占连接和项目授权后重试。"; }
        finally
        {
            if (lease.IsCancellationRequested) ToolStatus.Text = "已断开 · 未完成的本地请求已取消。";
            lease.Cancel();
            ClearRequest();
            AttachTools(null);
            toolReady?.TrySetResult(false);
            toolReady = null;
            toolStop = null;
            ToggleTools(false);
            if (DailyTab.IsChecked == true) State.Text = DailyHint();
            if (closeAfterTools) Close();
        }
    }

    private void AttachTools(ToolAttachment? value)
    {
        attached = value;
        if (value?.Session != null) toolReady?.TrySetResult(true);
        SessionDesk.SetLink(value?.Session, value?.Device);
        terminal?.LinkState(value);
        activeDesktop?.SetAttachment(terminal == null ? value : null);
    }

    private void StopToolLink(object sender, RoutedEventArgs e)
    {
        StopTools.IsEnabled = false;
        ToolStatus.Text = "正在断开…";
        toolStop?.Cancel();
        AttachTools(null);
        ClearRequest();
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
        if (ct.IsCancellationRequested || lease != toolStop) return null;
        if (range != null)
        {
            if (workspace == null) return null;
            try
            {
                var folder = workspace;
                var text = await Task.Run(() => LocalExcerpt.Read(folder,
                    Path.Combine(folder, range.Relative.Replace('/', '\\')), range), ct);
                if (lease != toolStop || ct.IsCancellationRequested) return null;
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
            excerptText = null;
            RequestLabel.Text = "请求一份项目文本";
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
                if (lease != toolStop || ct.IsCancellationRequested) return null;
                if (DailyTab.IsChecked == true) State.Text = answer == null ? "已拒绝。" : "已发送本次文本。";
                return answer;
            }
            catch (OperationCanceledException)
            {
                if (lease == toolStop && DailyTab.IsChecked == true) State.Text = "请求已过期或取消。";
                return null;
            }
            finally { if (approval == pending) ClearRequest(); }
        }
        finally { textRequestGate.Release(); }
    }

    private async Task<SearchAnswer?> RequestGlob(CancellationTokenSource lease, GlobRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || lease != toolStop) return new SearchAnswer(false, "Declined");
        if (workspace == null) return new SearchAnswer(false, "Unavailable");
        try
        {
            var folder = workspace;
            var text = await Task.Run(() => LocalSearch.Glob(folder, request, ct), ct);
            if (lease != toolStop || ct.IsCancellationRequested) return new SearchAnswer(false, "Declined");
            if (DailyTab.IsChecked == true) State.Text = "已检索本地文件列表。";
            return new SearchAnswer(true, text);
        }
        catch (SetupException ex) { return new SearchAnswer(false, ex.Message); }
        catch (OperationCanceledException) { return null; }
        catch { return new SearchAnswer(false, "Unavailable"); }
    }

    private async Task<SearchAnswer?> RequestGrep(CancellationTokenSource lease, GrepRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || lease != toolStop) return new SearchAnswer(false, "Declined");
        if (workspace == null) return new SearchAnswer(false, "Unavailable");
        try
        {
            var folder = workspace;
            var text = await Task.Run(() => LocalSearch.Grep(folder, request, ct), ct);
            if (lease != toolStop || ct.IsCancellationRequested) return new SearchAnswer(false, "Declined");
            if (DailyTab.IsChecked == true) State.Text = "已检索本地文件内容。";
            return new SearchAnswer(true, text);
        }
        catch (SetupException ex) { return new SearchAnswer(false, ex.Message); }
        catch (OperationCanceledException) { return null; }
        catch { return new SearchAnswer(false, "Unavailable"); }
    }

    private ImageAnswer? RequestImage(CancellationTokenSource lease, ImageRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || lease != toolStop) return new ImageAnswer(false, "Declined");
        return terminal?.ReadImage(request) ?? new ImageAnswer(false, "Unavailable");
    }

    private async Task<EditAnswer?> RequestEdit(CancellationTokenSource lease, EditRequest change, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || lease != toolStop) return new EditAnswer(false, "Declined");
        if (workspace == null) return new EditAnswer(false, "Unavailable");
        try
        {
            await editGate.WaitAsync(ct);
            try
            {
                var folder = workspace;
                var preview = await Task.Run(() => LocalEdit.Prepare(folder, change), ct);
                if (lease != toolStop || ct.IsCancellationRequested) return new EditAnswer(false, "Declined");
                var answer = LocalEdit.Apply(folder, preview, attached?.Device, editAuditDirectory);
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

    private async Task<CommandAnswer?> RequestCommand(CancellationTokenSource lease, CommandRequest request, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || lease != toolStop) return new CommandAnswer(false, "Declined");
        if (workspace == null) return new CommandAnswer(false, "Unavailable");
        var folder = workspace;
        if (DailyTab.IsChecked == true) State.Text = "正在本地运行命令…";
        var answer = await LocalShell.Run(folder, request, attached?.Device, editAuditDirectory, ct);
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
        var file = new OpenFileDialog { Title = "选择本次发送的 UTF-8 文本", InitialDirectory = workspace,
            AddToRecent = false, DereferenceLinks = false, CheckFileExists = true };
        if (file.ShowDialog(this) != true || pending != approval) return;
        try
        {
            excerptText = LocalExcerpt.Read(workspace, file.FileName);
            Excerpt.Text = excerptText;
            FileLabel.Text = Path.GetRelativePath(workspace, file.FileName) + " · 路径不会附加到正文";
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
