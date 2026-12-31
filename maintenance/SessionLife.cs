using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace JustCode;

// Conversations have no manual end. The official history stays on the server, so a process that stopped, dropped
// or sat idle is simply left alone and started again with the next message.
public partial class MainWindow
{
    private const int SleepingLimit = 4;
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(30);
    private readonly List<(Guid Id, TerminalPane Pane)> sleeping = [];
    private readonly HashSet<Guid> unread = [];
    private DispatcherTimer? idleTimer;
    private bool leaving;

    private TerminalPane? SleepingPane => SessionDesk.CurrentId == Guid.Empty ? null : sleeping.Find(x => x.Id == SessionDesk.CurrentId).Pane;
    private TerminalPane? ShownPane => Current?.Pane ?? SleepingPane;

    private void ShowLive()
    {
        foreach (var item in sleeping.ToArray())
            if (SessionDesk.LabelOf(item.Id) == null) Forget(item.Id);
        var shown = lives.ToDictionary(x => x.Id, x => x.Pane?.Activity switch
        {
            SessionActivity.Waiting => "● 等你确认",
            SessionActivity.Working => "● 处理中",
            SessionActivity.Starting => "正在打开…",
            _ => unread.Contains(x.Id) ? "● 有新回复" : ""
        });
        // Still running on the server without a window here.
        foreach (var id in remote) shown.TryAdd(id, "");
        SessionDesk.SetLive(shown);
        ShowBadge();
    }

    private void Watch(LiveSession live)
    {
        var pane = live.Pane!;
        SetUpBadge();
        pane.ActivityChanged += () =>
        {
            if (pane.Activity == SessionActivity.Working) unread.Remove(live.Id);
            else Notice(live);
            ShowLive();
        };
        pane.TitleChanged += title => SessionDesk.SuggestTitle(live.Id, title);
        pane.Wake += WakeSession;
        pane.AskNew += AskInNew;
        SessionDesk.Named += (id, title) => { if (id == live.Id) pane.Rename(title); };
        if (idleTimer != null) return;
        idleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        idleTimer.Tick += (_, _) => RestIdle();
        idleTimer.Start();
    }

    private void RestIdle()
    {
        foreach (var live in lives.ToArray())
        {
            if (live.Manual || live.Pane is not { Connected: true } pane) continue;
            bool idle = pane.Activity == SessionActivity.Idle, quiet = idle && live != Current && DateTimeOffset.Now - pane.ActiveAt > IdleLimit;
            if (pane.Lasting && !quiet)
            {
                if (live.Link == null) Relink(live);
                continue;
            }
            // Without tools the conversation cannot reach this PC, so the next message should reconnect both.
            if (quiet || idle && live.Link == null) Leave(live);
        }
    }

    // Starting one more conversation than allowed rests the one that has been idle longest.
    private async Task<bool> MakeRoom()
    {
        if (lives.Count < LiveLimit) return true;
        var oldest = lives.Where(x => !x.Manual && x.Pane?.Activity == SessionActivity.Idle).MinBy(x => x.Pane!.ActiveAt);
        if (oldest == null) return false;
        Leave(oldest);
        for (int i = 0; i < 80 && lives.Contains(oldest); i++) await Task.Delay(100);
        return lives.Count < LiveLimit;
    }

    private void KeepAsleep(Guid id, TerminalPane pane)
    {
        Forget(id);
        sleeping.Add((id, pane));
        pane.Sleep();
        while (sleeping.Count > SleepingLimit)
            Forget(sleeping.Find(x => x.Id != SessionDesk.CurrentId).Id);
    }

    // Drops the kept screen. Text and images that were never sent move to the normal draft.
    private void Forget(Guid id)
    {
        int index = sleeping.FindIndex(x => x.Id == id);
        if (index < 0) return;
        var pane = sleeping[index].Pane;
        sleeping.RemoveAt(index);
        pane.Wake -= WakeSession;
        if (SessionDesk.LabelOf(id) != null)
        {
            if (pane.Draft.Length > 0) drafts[id] = pane.Draft;
            pane.Images.MovePendingTo(ImagesFor(id));
        }
        TerminalHost.Children.Remove(pane);
        pane.DisposeView();
    }

    private async void WakeSession(TerminalPane pane, string text)
    {
        var id = SessionDesk.CurrentId;
        if (pane != SleepingPane || busy || startingSession) { pane.WakeFailed("正在处理其他操作，请稍后再发。"); return; }
        pane.Images.MovePendingTo(ImagesFor(id));
        pane.ShowDraft(null);
        await StartSessionAsync(SessionDesk.CanResume, text);
        if (lives.Any(x => x.Id == id)) return;
        ImagesFor(id).MovePendingTo(pane.Images);
        pane.WakeFailed(HomeNote.Text.Length > 0 ? HomeNote.Text : "没有连上，请稍后重试。");
    }

    // The only way to end a conversation that is still running.
    private async void StopRequested(Guid id)
    {
        if (lives.Find(x => x.Id == id)?.Pane is { } pane)
        {
            if (pane.Activity is SessionActivity.Working or SessionActivity.Waiting && !Floating.Ask(this, "这个对话正在处理，停止后当前回复会中断。已有内容会保留。",
                "停止运行", "停止")) return;
            remote.Remove(id);
            pane.Finish();
            return;
        }
        if (!remote.Contains(id) || !Floating.Ask(this, "这个对话还在服务器上运行。停止后，没完成的回复会中断，已有内容会保留。", "停止运行", "停止")) return;
        tried[id] = DateTimeOffset.Now;
        try
        {
            using var key = TerminalKey(false);
            await Task.Run(() => TerminalLink.Finish(key, KnownHosts, id));
            remote.Remove(id);
            rested.Remove(id);
            ShowLive();
        }
        catch (Exception ex) { Floating.Tell(this, ex is SetupException ? ex.Message : "没有连上服务器，对话没有停止。请稍后再试。", "停止运行"); }
    }

    private readonly HashSet<Guid> erasing = [];

    // Removes a conversation for good. The list entry goes only after the server confirmed the deletion.
    private async void EraseRequested(Guid id)
    {
        if (SessionDesk.Find(id) is not { } item || erasing.Contains(id)) return;
        var pane = lives.Find(x => x.Id == id)?.Pane;
        if (pane is { Connected: true, Lasting: false })
        {
            Floating.Tell(this, "这个对话是按旧方式打开的。请先右键选“停止运行”，再彻底删除。", "彻底删除");
            return;
        }
        if (!Floating.Ask(this, $"彻底删除「{item.Label}」？\n\n服务器上的对话记录、附图和文件快照都会删除，不能恢复。Claude 已经改过的项目文件不受影响。" +
            (pane != null || remote.Contains(id) ? "\n\n它还在运行，会先停止。" : ""), "彻底删除", "彻底删除", danger: true)) return;
        erasing.Add(id);
        taken.Add(id);
        try
        {
            using var key = TerminalKey(false);
            if (lives.Find(x => x.Id == id)?.Pane is { } open)
            {
                open.Finish();
                for (int i = 0; i < 150 && lives.Any(x => x.Id == id); i++) await Task.Delay(100);
                if (lives.Any(x => x.Id == id)) throw new SetupException("对话没有停下来，没有删除。请稍后再试。");
            }
            await Task.Run(() => TerminalLink.Erase(key, KnownHosts, id));
            foreach (var set in new[] { remote, rested, dropped }) set.Remove(id);
            SessionDesk.DropEntry(id);
            Forget(id);
            drafts.Remove(id);
            homeImages.Remove(id);
            ShowLive();
        }
        catch (Exception ex)
        {
            Floating.Tell(this, ex is SetupException ? ex.Message : "连接中断，不能确定是否已经删除，对话仍保留在列表里。请稍后再试一次。", "彻底删除");
        }
        finally
        {
            erasing.Remove(id);
            taken.Remove(id);
        }
    }

    // Closing the window leaves every conversation running on the server. Only an older server entry would interrupt them.
    protected override void OnClosing(CancelEventArgs e)
    {
        if (lives.Count > 0)
        {
            e.Cancel = true;
            if (leaving) return;
            int active = lives.Count(x => x.Pane is { Lasting: false, Activity: SessionActivity.Working or SessionActivity.Waiting });
            if (active > 0 && !Floating.Ask(this, $"{active} 个对话还没处理完，关闭会中断当前回复。已有内容会保留，下次可以继续。",
                "关闭 JustCode", "关闭")) return;
            leaving = true;
            _ = Leave();
            return;
        }
        base.OnClosing(e);
    }

    private async Task Leave()
    {
        foreach (var live in lives.ToArray()) live.Pane?.CloseForHost();
        for (int i = 0; i < 60 && lives.Count > 0; i++) await Task.Delay(100);
        lives.Clear();
        leaving = false;
        Close();
    }
}
