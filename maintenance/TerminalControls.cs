using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// Bottom bar of the running conversation: mode, model, effort, context share and estimated cost.
internal sealed partial class TerminalPane
{
    private readonly ComboBox modeBox = Choice("权限模式"), modelBox = Choice("模型"), effortBox = Choice("推理强度");
    private readonly ContextRing ring = new() { Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock spent = new()
    {
        FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0),
        Foreground = Theme.Of(195, 201, 198), TextWrapping = TextWrapping.NoWrap
    };
    internal static readonly Brush Accent = Theme.Of(143, 187, 255);
    private static readonly string[] ModeKeys = ["default", "plan", "bypass", "accept"];
    private readonly Stopwatch lifetime = new();
    private bool submitted, exited, showing;
    private SessionChoice chosen = new(0, 0, 0);
    private SessionChoice? changing;

    internal event Action<SessionChoice>? Chosen;
    internal event Action<UsageInfo?>? UsageReported;
    internal SessionImages Images => gallery.Images;
    // Assume work in progress until the official screen shows otherwise.
    internal bool Working { get; private set; } = true;
    internal bool EndedAtOnce => Connected && exited && !closing && !submitted && !transport.Attached && lifetime.Elapsed < TimeSpan.FromSeconds(12);

    private static ComboBox Choice(string name)
    {
        var box = new ComboBox();
        box.SetResourceReference(StyleProperty, "Quiet");
        AutomationProperties.SetName(box, name);
        return box;
    }

    private void SetUpChoices()
    {
        modeBox.ItemsSource = SessionChoice.Modes.Append("自动接受编辑").ToArray();
        CurrentChoice.Fill(modelBox, SessionChoice.Models, "模型");
        CurrentChoice.Fill(effortBox, SessionChoice.Levels, "强度");
        modeBox.ToolTip = "切换权限模式，等同于在终端按 Shift+Tab";
        modelBox.ToolTip = "切换模型，等同于在终端输入 /model";
        effortBox.ToolTip = "切换推理强度，等同于在终端输入 /effort";
        ShowChoice();
        ShowUsage(null);
        modeBox.SelectionChanged += (_, _) =>
        {
            if (!showing && modeBox.SelectedIndex >= 0)
                Change(modeBox.SelectedIndex < SessionChoice.Modes.Length ? chosen with { Mode = modeBox.SelectedIndex } : chosen,
                    new { mode = ModeKeys[modeBox.SelectedIndex] });
        };
        modelBox.SelectionChanged += (_, _) =>
        {
            if (!showing && modelBox.SelectedIndex >= 0) Change(chosen with { Model = modelBox.SelectedIndex },
                new { command = "/model " + (modelBox.SelectedIndex == 0 ? "default" : SessionChoice.Models[modelBox.SelectedIndex].ToLowerInvariant()) });
        };
        effortBox.SelectionChanged += (_, _) =>
        {
            if (!showing && effortBox.SelectedIndex >= 0) Change(chosen with { Effort = effortBox.SelectedIndex },
                new { command = "/effort " + (effortBox.SelectedIndex == 0 ? "auto" : SessionChoice.Levels[effortBox.SelectedIndex]) });
        };
    }

    private int trustKeys;
    // Sent straight to the CLI, so it does not count as a message from the user.
    private void AnswerTrust(string? answer)
    {
        if (++trustKeys > 3 || lifetime.Elapsed > TimeSpan.FromMinutes(1)) return;
        if (answer == "enter") transport.Input("\r");
        else if (answer == "down") transport.Input("\u001b[B");
    }

    private void ShowChoice()
    {
        showing = true;
        modeBox.SelectedIndex = chosen.Mode;
        var last = CurrentChoice.Last;
        CurrentChoice.Show(modelBox, SessionChoice.Models, chosen.Model, actual?.Model, last.Model ?? "模型");
        CurrentChoice.Show(effortBox, SessionChoice.Levels, chosen.Effort, actual?.Effort, last.Effort ?? "强度");
        // The official status leaves the effort out when the model has none.
        effortBox.Visibility = actual is { Model: not null, Effort: null } ? Visibility.Collapsed : Visibility.Visible;
        showing = false;
        ColorMode();
    }

    private CurrentChoice? actual;
    private DateTimeOffset switched;

    private void ShowActual(UsageInfo info)
    {
        if (info.Model == null || changing != null) return;
        var next = new CurrentChoice(info.Model, info.Effort);
        // The status line refreshes every few seconds, so right after a switch it still names the old choice.
        if (next == before && DateTimeOffset.Now - switched < TimeSpan.FromSeconds(12)) return;
        before = null;
        if (next == actual) return;
        actual = next;
        if (chosen is { Model: 0, Effort: 0 }) CurrentChoice.Remember(next);
        if (!modelBox.IsDropDownOpen && !effortBox.IsDropDownOpen) ShowChoice();
    }

    private CurrentChoice? before;

    private void ColorMode()
    {
        if (modeBox.SelectedIndex == 2) modeBox.Foreground = Warning;
        else modeBox.ClearValue(ForegroundProperty);
    }

    // The page applies the change only at an empty, idle official prompt and reports whether it did.
    private void Change(SessionChoice next, object message)
    {
        if (!accepting || closing || changing != null || view.CoreWebView2 == null) { ShowChoice(); return; }
        changing = next;
        ShowNote("");
        UpdateComposer();
        view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void ChoiceDone(bool done)
    {
        if (CommandDone(done)) return;
        if (changing is not { } next) return;
        changing = null;
        if (done)
        {
            if (next.Model != chosen.Model || next.Effort != chosen.Effort)
            {
                before = actual;
                switched = DateTimeOffset.Now;
                actual = null;
            }
            chosen = next;
            ShowChoice();
            Chosen?.Invoke(next);
        }
        else
        {
            ShowChoice();
            ShowNote("没有切换。请等当前回复结束，并确认终端输入行是空的。");
        }
        UpdateComposer();
    }

    private void ShowState(JsonElement state, JsonElement report)
    {
        if (Asleep) return;
        ShowSuggestion(report);
        ShowDialog(report);
        if (state.ValueKind == JsonValueKind.Object)
        {
            Working = state.GetProperty("working").ValueKind != JsonValueKind.False;
            int mode = state.GetProperty("mode") is { ValueKind: JsonValueKind.String } name ? Array.IndexOf(ModeKeys, name.GetString()) : -1;
            if (mode >= 0 && changing == null && mode != modeBox.SelectedIndex)
            {
                showing = true;
                modeBox.SelectedIndex = mode;
                showing = false;
                ColorMode();
            }
        }
        else Working = true;
        if (offered.Length > 2 || form != null) ShowActivity(SessionActivity.Waiting);
        else if (state.ValueKind == JsonValueKind.Object) ShowActivity(Working ? SessionActivity.Working : SessionActivity.Idle);
        // A dialog can cover the status line for a moment; keep the last numbers then.
        if (report.TryGetProperty("usage", out var data) && UsageInfo.Parse(data) is { } info)
        {
            ShowUsage(info);
            ShowActual(info);
            UsageReported?.Invoke(info);
        }
    }

    private UsageInfo? shownUsage;
    private QuotaShare? share;

    internal void ShowShare(QuotaShare value)
    {
        share = value;
        ShowUsage(shownUsage);
    }

    // The ring alone only reacts on its thin line, so the whole group is the hover target.
    private readonly StackPanel usageBox = new() { Orientation = Orientation.Horizontal, Background = Brushes.Transparent };
    private HoverCard? usageCard;

    private StackPanel UsageBox()
    {
        usageBox.Children.Add(ring);
        usageBox.Children.Add(spent);
        usageCard = new HoverCard(usageBox, System.Windows.Controls.Primitives.PlacementMode.Top);
        ShowUsage(null);
        return usageBox;
    }

    private void ShowUsage(UsageInfo? info)
    {
        shownUsage = info;
        ring.Set(info?.Context);
        string part = share != null ? $"  ·  周额度约 {QuotaShare.Show(share.Week)}" : info?.Cost is { } money ? $"  ·  ≈${money:F2}" : "";
        spent.Text = info == null ? "" : (info.Context == null ? "—" : info.Context + "%") + part;
        if (usageCard == null) return;
        usageCard.Text = info == null ? "当前对话的上下文和消耗。需要在设置中启用用量显示。" :
            info.ContextDetail +
            (share == null ? "" : $"\n本对话约占本周额度 {QuotaShare.Show(share.Week)}，5 小时额度 {QuotaShare.Show(share.Five)}" +
                "\n按运行期间账号用量的涨幅估算，多个对话同时运行时按各自费用分摊") +
            (info.Cost == null ? "" : $"\n按 API 价格折算约 ${info.Cost:F2}，不是订阅实际扣费");
    }

    internal void ShowDraft(string? text)
    {
        if (!string.IsNullOrEmpty(text)) input.Text = text;
        gallery.Refresh();
    }

#if DEBUG
    private static void CheckControls(TerminalPane pane)
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("controls " + name); }
        using var report = JsonDocument.Parse("""
            {"state":{"working":false,"mode":"plan"},"usage":{"five":23,"fiveLeft":"2h13m","week":41,"weekLeft":null,"context":35,"tokens":"71k/200k","cost":1.2,"cpu":7,"memory":40,"disk":null}}
            """);
        UsageInfo? seen = null;
        SessionChoice? saved = null;
        pane.UsageReported += value => seen = value;
        pane.Chosen += value => saved = value;
        Require(pane.Working, "initial");
        pane.ShowState(report.RootElement.GetProperty("state"), report.RootElement);
        Require(!pane.Working && pane.modeBox.SelectedIndex == 1 && saved == null, "state");
        Require(seen is { Five: 23, FiveLeft: "2 小时 13 分钟", Week: 41, WeekLeft: null, Disk: null } && pane.spent.Text == "35%  ·  ≈$1.20", "usage");
        var meter = new AccountMeter();
        var time = DateTimeOffset.UnixEpoch;
        double Grow(double five, string? left, double minutes)
        {
            time += TimeSpan.FromMinutes(minutes);
            return meter.Take(seen! with { Five = five, FiveLeft = left, Week = null, WeekLeft = null }, time).Five;
        }
        double Now() => meter.Apply(seen!).Five ?? -1;
        Require(Grow(20, "2 小时 0 分钟", 0) == 0 && Now() == 20, "meter baseline");
        Require(Grow(26.5, "1 小时 50 分钟", 10) == 6.5, "meter growth");
        Require(Grow(20, "1 小时 49 分钟", 1) == 0 && Now() == 26.5, "meter idle session");
        Require(Grow(2, "4 小时 55 分钟", 120) == 2 && Now() == 2, "meter new window");
        meter.Pause();
        Require(Grow(9, "4 小时 0 分钟", 55) == 0 && Grow(10, "3 小时 59 分钟", 1) == 1, "meter pause");
        Require(AccountMeter.Split(6, [1, 2, 0], 2).SequenceEqual([2.0, 4, 0]) && AccountMeter.Split(6, [0, 0], 1).SequenceEqual([0.0, 6]), "split");
        var at = DateTimeOffset.UnixEpoch;
        QuotaShare? part = QuotaShare.Next(null, seen! with { Five = 20, Week = 40 }, 0, 0, at);
        part = QuotaShare.Next(part, seen! with { Five = 26.5, Week = 41 }, 6.5, 1, at.AddHours(1));
        Require(part is { Five: 6.5, Week: 1 }, "share growth");
        part = QuotaShare.Next(part, seen! with { Five = 2, Week = 41 }, 2, 0, at.AddHours(2));
        Require(part is { Five: 2, Week: 1 }, "share new window");
        part = QuotaShare.Next(part, seen! with { Five = 9, Week = 42 }, 0, 0, at.AddHours(8));
        Require(part is { Five: 0, Week: 1 }, "share expired");
        pane.ShowShare(part!);
        Require(pane.spent.Text == "35%  ·  周额度约 1%" && pane.usageCard!.Text.Contains("71k tokens") &&
            (seen! with { Context = 60, Tokens = "240k / 1000k" }).ContextDetail.Contains("约 400k 时自动压缩"), "share text");
        var (command, request) = VpsSession.EntryRequest(true);
        using (var parsed = JsonDocument.Parse(request))
            Require(command.Length < 30000 && !request.Contains('\n') && !request.Contains("\\r") &&
                parsed.RootElement.GetProperty("files").GetProperty("terminal.py").GetString()!.Contains("STATUS"), "entry request");
        Require(VpsSession.EntryResult("{\"state\": \"current\"}\n") == "current", "entry result");
        foreach (var bad in new[] { "", "[]", "{\"state\":\"refused\",\"reason\":\"changed\"}" })
        {
            try { VpsSession.EntryResult(bad); Require(false, "entry accepted"); }
            catch (SetupException) { }
        }
        // Without a page nothing can be applied, so the visible choice returns to the real one.
        pane.modelBox.SelectedIndex = 2;
        Require(pane.modelBox.SelectedIndex == 0 && saved == null, "revert");
        pane.chosen = new(0, 1, 0);
        pane.ShowActual(seen! with { Model = "Opus 5.6", Effort = "high" });
        Require(pane.modelBox.SelectedIndex == 2 && (string)pane.modelBox.SelectionBoxItem == "Opus 5.6" &&
            pane.effortBox.SelectedIndex == 3 && pane.chosen.Model == 0 && saved == null, "current model");
        pane.ShowActual(seen! with { Model = "Fable 5.2", Effort = null });
        Require(pane.modelBox.SelectedIndex == 0 && (string)pane.modelBox.SelectionBoxItem == "Fable 5.2" &&
            pane.effortBox.Visibility == Visibility.Collapsed, "other model");
        pane.changing = new(1, 1, 0);
        pane.ChoiceDone(true);
        pane.ShowActual(seen! with { Model = "Fable 5.2", Effort = null });
        Require(pane.modelBox.SelectedIndex == 1, "stale model");
        saved = null;
        pane.changing = new(2, 0, 0);
        pane.ChoiceDone(false);
        Require(saved == null && pane.note.Visibility == Visibility.Visible, "refused");
        pane.changing = new(2, 0, 0);
        pane.ChoiceDone(true);
        Require(saved is { Model: 2 }, "saved");
        foreach (int share in new[] { 0, 35, 50, 85, 100, 130 }) pane.ring.Set(share);
        pane.ShowNote("");
    }
#endif
}
