using System.IO;
using System.Windows;

namespace JustCode;

// One running conversation: its terminal, its own tool session and what it started with.
internal sealed class LiveSession
{
    internal Guid Id;
    internal TerminalPane? Pane;
    internal string? Folder, First;
    internal bool Created, Resumed;
    // Opened by hand from the settings page. It uses the manually connected tool session, if any.
    internal bool Manual;
    internal CancellationTokenSource Lease = new();
    internal TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal ToolAttachment? Link;
    internal string Status = "";
    internal bool Linking;
    // Estimated cost now and when growth of each account limit was last divided.
    internal double? Cost;
    internal double FiveCost, WeekCost;
}

public partial class MainWindow
{
    // sshd allows ten sessions per connection by default; leave room for a manual one and for closing ones.
    private const int LiveLimit = 8;
    private readonly List<LiveSession> lives = [];
    private readonly SemaphoreSlim hostGate = new(1, 1);
    private ToolHost? toolHost;
    private int hostUsers;
    private string? toolDevice;
    // Tool sessions started by this window. Requests from anything else are declined, even if not cancelled.
    private readonly HashSet<CancellationTokenSource> links = [];

    private bool Serving(CancellationTokenSource lease) =>
        !lease.IsCancellationRequested && (lease == toolStop || links.Contains(lease));

    private LiveSession? Current => SessionDesk.CurrentId == Guid.Empty ? null : lives.Find(x => x.Id == SessionDesk.CurrentId);
    // The selected conversation, or any running one when a page only needs to know that something is open.
    private TerminalPane? terminal => (Current ?? lives.FirstOrDefault())?.Pane;
    private bool TerminalSelected => ShownPane != null;

    private async Task<ToolHost> ShareHost(Action<string> update, CancellationToken stop)
    {
        await hostGate.WaitAsync(stop);
        try
        {
            if (toolHost is { Connected: true } ready)
            {
                hostUsers++;
                return ready;
            }
            if (toolHost is { } broken)
            {
                toolHost = null;
                await Task.Run(broken.Dispose);
            }
            using var id = Identity(false);
            var host = new ToolHost(id, KnownHosts);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(35));
            try { await Task.Run(() => host.Connect(update, limit.Token, stop)); }
            catch
            {
                await Task.Run(host.Dispose);
                throw;
            }
            toolHost = host;
            hostUsers = 1;
            return host;
        }
        finally { hostGate.Release(); }
    }

    // The last conversation closes the connection. A connection that was already replaced is not counted here.
    private async Task ReleaseHost(ToolHost host)
    {
        await hostGate.WaitAsync();
        try
        {
            if (host != toolHost || --hostUsers > 0) return;
            toolHost = null;
            await Task.Run(host.Dispose);
        }
        finally { hostGate.Release(); }
    }

    // Runs one tool session until its lease ends. Every callback belongs to this lease and conversation only.
    private async Task RunLink(CancellationTokenSource lease, Action<string> tell, Action<ToolAttachment?> bind,
        Func<string?> folder, Func<TerminalPane?> pane, Guid conversation = default)
    {
        void Update(string label) => Dispatcher.BeginInvoke(() => { if (!lease.IsCancellationRequested) tell(label); });
        links.Add(lease);
        ToolHost? host = null;
        string result = "";
        try
        {
            host = await ShareHost(Update, lease.Token);
            using var id = Identity(false);
            toolDevice = id.Device;
            var link = new ToolLink(id, KnownHosts, Update,
                (range, ct) => Dispatcher.InvokeAsync(() => RequestText(lease, range, ct)).Task.Unwrap(),
                (change, ct) => Dispatcher.InvokeAsync(() => RequestEdit(lease, change, ct)).Task.Unwrap(),
                (command, ct) => Dispatcher.InvokeAsync(() => RequestCommand(lease, command, ct, folder())).Task.Unwrap(),
                attachment => Dispatcher.BeginInvoke(() => { if (!lease.IsCancellationRequested) bind(attachment); }),
                (request, ct) => Dispatcher.InvokeAsync(() => RequestGlob(lease, request, ct)).Task.Unwrap(),
                (request, ct) => Dispatcher.InvokeAsync(() => RequestGrep(lease, request, ct)).Task.Unwrap(),
                (request, ct) => Dispatcher.InvokeAsync(() => RequestImage(lease, request, ct, pane())).Task, host,
                conversation == Guid.Empty ? null : id.SessionFor(conversation),
                (request, ct) => Dispatcher.InvokeAsync(() => RequestRule(lease, request, ct, folder())).Task.Unwrap());
            await Task.Run(() => link.Run(lease.Token));
        }
        catch (SetupException ex) { result = ex.Message; }
        catch (EndOfStreamException) { result = "对端已关闭，未完成的本地操作已取消。请确认远程会话后重新连接。"; }
        catch (OperationCanceledException) { result = "连接已取消或超时。"; }
        catch { result = "回连中断。请核对固定入口、独占连接和项目授权后重试。"; }
        finally
        {
            if (lease.IsCancellationRequested) result = "已断开 · 未完成的本地请求已取消。";
            lease.Cancel();
            links.Remove(lease);
            ClearRequest(lease);
            tell(result);
            bind(null);
            if (host != null) await ReleaseHost(host);
        }
    }

    // Connects the tools of one conversation. Other conversations keep running untouched.
    private async Task<bool> LinkTools(LiveSession live)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(800);
                // Closed while it was connecting.
                if (!lives.Contains(live)) return false;
                live.Lease = new();
                live.Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            var ready = live.Ready;
            _ = RunLink(live.Lease, text => live.Status = text, value =>
            {
                live.Link = value;
                ready.TrySetResult(value?.Session != null);
                live.Pane?.LinkState(value);
            }, () => live.Folder, () => live.Pane, live.Id);
            try { if (await ready.Task.WaitAsync(TimeSpan.FromSeconds(50))) return true; }
            catch (TimeoutException) { }
            live.Lease.Cancel();
        }
        return false;
    }
}
