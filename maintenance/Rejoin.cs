using System.Windows;

namespace JustCode;

// Conversations keep running on the server when this window closes or the network drops. They are joined again by themselves.
public partial class MainWindow
{
    // Running on the server according to its last report.
    private readonly HashSet<Guid> remote = [];
    // Left on purpose after a long idle time, or taken over by another window. Opening one or sending a message joins it again.
    private readonly HashSet<Guid> rested = [], taken = [], dropped = [];
    private readonly Dictionary<Guid, DateTimeOffset> tried = [];
    private bool joinSoon = true, joining;

    // Asks once after the start and after each lost connection. The load monitor repeats the same report while it runs.
    private async Task KeepJoined(CancellationToken stop)
    {
        int wait = 3;
        try
        {
            while (true)
            {
                if (joinSoon)
                {
                    joinSoon = false;
                    if (await AskRunning(stop))
                    {
                        wait = 3;
                        if (ChatLink.Stale) RefreshServer();
                    }
                    else
                    {
                        joinSoon = true;
                        await Task.Delay(TimeSpan.FromSeconds(wait), stop);
                        wait = Math.Min(wait * 2, 60);
                    }
                }
                await Task.Delay(1000, stop);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<bool> AskRunning(CancellationToken stop)
    {
        using var once = CancellationTokenSource.CreateLinkedTokenSource(stop);
        bool answered = false;
        Guid[]? found = null;
        try
        {
            using var key = TerminalKey(false);
            await Task.Run(() => ChatLink.Load(key, KnownHosts, (_, _, _, _, running, _) =>
            {
                if (answered) return;
                answered = true;
                found = running;
                once.Cancel();
            }, once.Token), stop);
            // An older entry has no such report and nothing to join.
            answered = true;
        }
        catch (SetupException) { return MissingSetup() != null; }
        catch (Exception) when (!stop.IsCancellationRequested) { }
        if (found != null) SeenRunning(found);
        return answered;
    }

    private void SeenRunning(Guid[] running)
    {
        remote.Clear();
        remote.UnionWith(running);
        rested.IntersectWith(remote);
        taken.IntersectWith(remote);
        foreach (var id in dropped.Where(x => !remote.Contains(x)).ToArray())
            sleeping.Find(x => x.Id == id).Pane?.Tell("断开期间这个对话已经结束，发送消息可以继续。");
        dropped.IntersectWith(remote);
        ShowLive();
        JoinRunning();
    }

    // One after another: each needs its own handshake, and the first ones are usable sooner.
    private async void JoinRunning()
    {
        if (joining || leaving) return;
        joining = true;
        try
        {
            foreach (var id in remote.OrderByDescending(x => x == SessionDesk.CurrentId).ToArray())
            {
                if (leaving || busy || startingSession || lives.Count >= LiveLimit) return;
                if (!remote.Contains(id) || rested.Contains(id) || taken.Contains(id) || lives.Any(x => x.Id == id) ||
                    tried.TryGetValue(id, out var last) && DateTimeOffset.Now - last < TimeSpan.FromSeconds(dropped.Contains(id) ? 3 : 20) ||
                    SessionDesk.Find(id) is not { } item) continue;
                tried[id] = DateTimeOffset.Now;
                Join(item);
                for (int i = 0; i < 300 && lives.Find(x => x.Id == id) is { Pane.Connected: false }; i++) await Task.Delay(200);
            }
        }
        finally { joining = false; }
    }

    private void Join(SessionShortcut item)
    {
        // Text typed on the start page of this conversation moves along.
        bool home = item.Id == shownId && !TerminalSelected;
        if (home) SaveHome();
        var live = new LiveSession();
        if (!OpenTerminalCore(live, true, deferred: true, join: item)) return;
        dropped.Remove(item.Id);
        live.Pane!.ShowDraft(drafts.GetValueOrDefault(item.Id));
        drafts.Remove(item.Id);
        ImagesFor(item.Id).MovePendingTo(live.Pane.Images);
        live.Pane.ShowDraft(null);
        if (home) HomeInput.Clear();
        ShowLive();
        RefreshControls();
    }

    // Closes the connection only. The server keeps a conversation that can outlive it.
    private void Leave(LiveSession live)
    {
        if (live.Pane!.Lasting)
        {
            rested.Add(live.Id);
            remote.Add(live.Id);
        }
        live.Pane.CloseForHost();
    }

    // New tool connection for a conversation that is still open. Its tools find it by the same session code.
    private async void Relink(LiveSession live)
    {
        if (live.Linking) return;
        live.Linking = true;
        try
        {
            live.Lease.Cancel();
            live.Lease = new();
            live.Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await LinkTools(live);
        }
        catch { /* Tried again with the next check. */ }
        finally
        {
            live.Linking = false;
            if (!lives.Contains(live)) live.Lease.Cancel();
        }
    }
}
