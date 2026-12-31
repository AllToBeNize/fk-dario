using System.Windows;

namespace JustCode;

// Server load shown whether or not a conversation is open. Uses the conversation key on its own connection. Only an
// older server entry without that query falls back to the login the user saved on this PC, on its own
// connection that runs the fixed read-only metrics query, plus an entry update the user confirms. The settings page keeps its separate sign-in.
public partial class MainWindow
{
    private bool monitored;
    private bool monitorSoon;

    internal async void MonitorServer()
    {
        LoadDeskWidth();
        Vitals.EnableRequested += () => UpgradeRequested(Current?.Pane ?? lives.FirstOrDefault()?.Pane);
        _ = Task.Run(ChatCache.Prune);
        using var closing = new CancellationTokenSource();
        Closed += (_, _) => closing.Cancel();
        _ = KeepJoined(closing.Token);
        int wait = 5;
        bool refused = false;
        try
        {
            while (true)
            {
                // The management connection already delivers the load, but not the account limits.
                while (busy) await Task.Delay(1000, closing.Token);
                bool seen = false;
                try
                {
                    seen = await LoadOnce(closing.Token);
                    if (!seen && !refused && watching == null) seen = await MonitorOnce(closing.Token);
                }
                catch (SetupException ex) when (ex.Message.Contains("认证") || ex.Message.Contains("密码") || ex.Message.Contains("指纹"))
                {
                    // Never repeat a rejected login or an unexpected host key.
                    refused = true;
                    Vitals.Problem = ex.Message;
                }
                catch (Exception ex) when (!closing.IsCancellationRequested)
                {
                    Vitals.Problem = ex is SetupException ? ex.Message : "监控连接中断，稍后自动重试。";
                }
                finally
                {
                    monitored = false;
                    if (watching == null && !closing.IsCancellationRequested) ShowServerLoad();
                }
                wait = seen ? 5 : Math.Min(wait * 2, 300);
                for (int i = 0; i < wait && !monitorSoon; i++) await Task.Delay(1000, closing.Token);
                monitorSoon = false;
            }
        }
        catch (OperationCanceledException) { }
    }

    // A program that was replaced on the server keeps running as it was until its connection ends.
    private CancellationTokenSource? loadStream;
    private void RestartLoad()
    {
        monitorSoon = true;
        loadStream?.Cancel();
    }

    private async Task<bool> LoadOnce(CancellationToken stop)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(stop);
        bool seen = false;
        ToolIdentity key;
        try { key = TerminalKey(false); }
        catch (SetupException) { return false; }
        string? account = SessionDesk.LimitsStore;
        using (key)
        {
            try
            {
                loadStream = source;
                await Task.Run(() => ChatLink.Load(key, KnownHosts, (cpu, memory, disk, size, running, limits) => Dispatcher.BeginInvoke(() =>
                {
                    if (source.IsCancellationRequested) return;
                    // Another server was entered meanwhile; the next round asks that one.
                    if (SessionDesk.LimitsStore != account) { source.Cancel(); return; }
                    seen = true;
                    if (limits != null) SessionDesk.SyncLimits(limits, DateTimeOffset.Now);
                    monitored = watching == null;
                    if (!monitored) return;
                    Vitals.Problem = "";
                    load = (cpu, memory, disk, size);
                    ShowLoad();
                    if (running != null) SeenRunning(running);
                    _ = MeasureDelay();
                }), source.Token), stop);
            }
            catch (Exception) when (seen || watching != null || source.IsCancellationRequested && !stop.IsCancellationRequested) { }
            finally { loadStream = null; }
        }
        return seen;
    }

    private (int? Cpu, int? Memory, int? Disk, ServerSize? Size) load;
    private void ShowLoad() => Vitals.DisplayShares(load.Cpu, load.Memory, load.Disk, delay, slow, load.Size, offer: true);

    private async Task<VpsSession> ConnectSaved(CancellationToken stop)
    {
        var (host, port) = ReadEndpoint();
        var login = new Login(host, port, Admin.Text.Trim(), "", "", true);
        if (!passwords.CanReconnect(login)) throw new SetupException("没有已保存的密码。");
        var route = await PathChoice.Measure(host, port);
        stop.ThrowIfCancellationRequested();
        return await Task.Run(() =>
        {
            // An unknown host key is refused here; confirming one stays on the settings page.
            var link = new VpsSession(login, pin => VpsSession.CheckHost(host, port, pin, () => false, KnownHosts), passwords, route);
            try { link.Connect(); }
            catch { link.Dispose(); throw; }
            return link;
        }, CancellationToken.None);
    }

    private async Task<bool> MonitorOnce(CancellationToken stop)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(stop);
        bool seen = false;
        VpsSession? link = null;
        try
        {
            link = await ConnectSaved(stop);
            await Task.Run(() => link!.MonitorAsync(sample => Dispatcher.BeginInvoke(() =>
            {
                if (source.IsCancellationRequested) return;
                if (watching != null) { source.Cancel(); return; }
                seen = monitored = true;
                Vitals.Problem = "";
                Vitals.Display("独立连接", sample);
            }), source.Token), stop);
        }
        catch (Exception) when (seen) { }
        finally
        {
            source.Cancel();
            if (link != null) await Task.Run(link.Dispose);
        }
        return seen;
    }
}
