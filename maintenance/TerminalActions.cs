using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

internal enum SessionActivity { Starting, Idle, Working, Waiting }

// Clickable controls around the official terminal. Each one only presses the documented key for what the screen
// currently shows, and the page checks the screen again right before pressing it.
internal sealed partial class TerminalPane
{
    private static readonly Brush Card = Theme.Of(38, 41, 40), Soft = Theme.Of(195, 201, 198);
    private readonly TextBlock question = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Soft, Margin = new Thickness(4, 2, 4, 6) };
    private readonly StackPanel answers = new();
    private readonly Border dialog = new() { Background = Card, CornerRadius = new CornerRadius(12), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button actions = new()
    {
        Content = "/", IsEnabled = false, Background = Brushes.Transparent, FontSize = 16, Width = 32, Height = 32,
        Padding = new Thickness(0), ToolTip = "常用操作"
    };
    private string offered = "";
    private bool commanding, waking;

    internal event Action? ActivityChanged;
    internal event Action<string>? TitleChanged;
    internal event Action<TerminalPane, string>? Wake;
    internal SessionActivity Activity { get; private set; }
    internal DateTimeOffset ActiveAt { get; private set; } = DateTimeOffset.Now;
    // A conversation joined again counts once it is seen working or asking, not for being idle as before.
    internal bool HasSubmitted => submitted || transport.Attached && Activity == SessionActivity.Waiting;
    internal string? LastSent { get; private set; }
    // The server side has ended. The last screen stays readable and the next message continues the conversation.
    internal bool Asleep { get; private set; }

    private void SetUpActions(Panel stack, Panel tray)
    {
        var content = new StackPanel();
        content.Children.Add(question);
        content.Children.Add(answers);
        dialog.Child = content;
        AutomationProperties.SetName(dialog, "Claude 的选项");
        AutomationProperties.SetLiveSetting(question, AutomationLiveSetting.Polite);
        stack.Children.Insert(0, dialog);
        stack.Children.Insert(0, formHost);
        actions.SetResourceReference(StyleProperty, "RoundButton");
        AutomationProperties.SetName(actions, "常用操作");
        actions.Click += (_, _) => ShowActions();
        tray.Children.Insert(1, actions);
    }

    private void ShowActions()
    {
        var menu = new ContextMenu { PlacementTarget = actions, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        void Item(string text, string hint, Action run, bool enabled)
        {
            var item = new MenuItem { Header = text, InputGestureText = hint, IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        bool idle = Activity == SessionActivity.Idle && changing == null;
        Item("展开或收起工具详情", "Ctrl+O", () => Post(new { key = "details" }), true);
        menu.Items.Add(new Separator());
        Item("压缩上下文", "/compact", () => Command("/compact"), idle);
        Item("查看上下文明细", "/context", () => Command("/context"), idle);
        Item("回到之前的步骤…", "/rewind", () => { Command("/rewind"); Post(new { focus = true }); }, idle);
        menu.IsOpen = true;
    }

    private void Post(object message)
    {
        if (accepting && !closing && view.CoreWebView2 != null) view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void Command(string text)
    {
        if (changing != null) return;
        commanding = true;
        ShowNote("");
        Post(new { command = text });
    }

    private bool CommandDone(bool done)
    {
        if (!commanding) return false;
        commanding = false;
        if (!done) ShowNote("没有执行。请等当前回复结束，并确认终端输入行是空的。");
        return true;
    }

    private void ShowActivity(SessionActivity next)
    {
        if (Activity == next) return;
        Activity = next;
        ActiveAt = DateTimeOffset.Now;
        // Older output shown while joining may contain an earlier busy screen.
        if (next == SessionActivity.Working && transport.Attached && lifetime.Elapsed > TimeSpan.FromSeconds(3)) submitted = true;
        if (next == SessionActivity.Idle) SaveHistory();
        ShowSend();
        ActivityChanged?.Invoke();
    }

    // Same button for both: stop while Claude works and nothing is typed, otherwise send.
    private bool Stopping => Activity == SessionActivity.Working && accepting && !Asleep && first == null && input.Text.Length == 0 && images.Pending.Count == 0 && quotes.Count == 0;

    private void ShowSend()
    {
        bool stopping = Stopping;
        SendButton.Show(send, stopping);
        send.ToolTip = stopping ? "停止当前回复（Esc）" : "发送（Enter）";
        AutomationProperties.SetName(send, stopping ? "停止" : "发送");
        if (stopping && !closing && !finished) send.IsEnabled = true;
        actions.IsEnabled = accepting && !closing && !finished && !Asleep;
    }

    private void SendClick()
    {
        if (Stopping) Post(new { stop = true });
        else SendComposer();
    }

    private void ShowDialog(JsonElement report)
    {
        string title = "";
        List<string> options = [];
        if (report.TryGetProperty("dialog", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            title = data.GetProperty("question").GetString() ?? "";
            options = data.GetProperty("options").EnumerateArray().Take(12).Select(x => x.GetString() ?? "").ToList();
        }
        string shown = title + "\n\n" + string.Join('\n', options);
        if (shown == offered) return;
        offered = shown;
        answers.Children.Clear();
        dialog.Visibility = options.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (options.Count == 0) return;
        question.Text = title;
        question.Visibility = title.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        for (int i = 0; i < options.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                Content = new TextBlock { Text = $"{i + 1}.  {options[i]}", TextWrapping = TextWrapping.Wrap },
                HorizontalContentAlignment = HorizontalAlignment.Left, HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(12, 7, 12, 7), FontSize = 13
            };
            AutomationProperties.SetName(button, options[i]);
            button.Click += (_, _) =>
            {
                foreach (Button other in answers.Children) other.IsEnabled = false;
                Post(new { choose = index, labels = string.Join('\n', options) });
            };
            answers.Children.Add(button);
        }
        if (IsVisible) dialog.BringIntoView();
    }

    private void AnswerDone(bool done)
    {
        foreach (Button button in answers.Children) button.IsEnabled = true;
        ShowNote(done ? "" : "选项已经变化，没有选择。请重新点一次，或在上方终端里操作。");
    }

    internal void Rename(string title)
    {
        if (status.Text == heading) status.Text = title;
        heading = title;
    }

    internal static string? CleanTitle(string? text)
    {
        string title = Regex.Replace(text ?? "", @"^[^\p{L}\p{N}]+", "").Trim();
        return title.Length < 2 || title.Contains('/') || title.Contains('@') || title.StartsWith("claude", StringComparison.OrdinalIgnoreCase) ? null : title;
    }

    internal void Sleep()
    {
        SaveHistory();
        Asleep = true;
        upgrade.Visibility = Visibility.Collapsed;
        view.CoreWebView2?.PostWebMessageAsJson("{\"ended\":true}");
        closing = waking = commanding = false;
        changing = null;
        offered = "";
        answers.Children.Clear();
        dialog.Visibility = Visibility.Collapsed;
        form = null;
        formHost.Child = null;
        formHost.Visibility = Visibility.Collapsed;
        ShowNote("");
        status.Text = heading;
        suggestion = "";
        ShowHint();
        if (first != null) first = null;
        Activity = SessionActivity.Idle;
        UpdateComposer();
        if (IsVisible) FocusComposer();
    }

    private void WakeUp()
    {
        if (waking || gallery.Adding || input.Text.Trim().Length == 0 && images.Pending.Count == 0 && quotes.Count == 0) return;
        waking = true;
        UpdateComposer();
        ShowNote("正在继续这个对话…");
        Wake?.Invoke(this, Draft);
    }

    internal void WakeFailed(string reason)
    {
        waking = false;
        UpdateComposer();
        gallery.Refresh();
        ShowNote(reason);
    }

#if DEBUG
    private static void CheckActions(TerminalPane pane)
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("actions " + name); }
        void Report(string json)
        {
            using var data = JsonDocument.Parse(json);
            pane.ShowState(data.RootElement.GetProperty("state"), data.RootElement);
        }
        const string idle = """{"state":{"working":false,"mode":"plan"},"usage":null,"dialog":null}""";
        Report("""{"state":{"working":true,"mode":"plan"},"usage":null,"dialog":null}""");
        Require(pane.Activity == SessionActivity.Working && (string)pane.send.Content == "■" && pane.send.IsEnabled, "stop");
        pane.input.Text = "补充";
        Require((string)pane.send.Content == "↑", "send while working");
        pane.input.Clear();
        Report("""{"state":null,"usage":null,"dialog":{"question":"是否继续？","options":["Yes","No, and tell Claude"]}}""");
        Require(pane.Activity == SessionActivity.Waiting && pane.dialog.Visibility == Visibility.Visible && pane.answers.Children.Count == 2, "dialog");
        pane.input.Text = "不应发送";
        pane.SendComposer();
        Require(pane.input.Text == "不应发送" && pane.note.Text.Contains("选择"), "send into dialog");
        pane.input.Clear();
        Report(idle);
        Require(pane.Activity == SessionActivity.Idle && pane.dialog.Visibility == Visibility.Collapsed && !pane.send.IsEnabled, "idle");
        using (var asked = JsonDocument.Parse("""[{"question":"继续？","options":[{"label":"好"},{"label":"不"}]}]"""))
            pane.ShowQuestions("t1", AskedQuestion.Parse(asked.RootElement));
        Report("""{"state":{"working":true,"mode":"plan"},"usage":null,"dialog":null}""");
        Require(pane.Activity == SessionActivity.Waiting && pane.formHost.Visibility == Visibility.Visible, "questions");
        pane.ReadQuestions("""{"k": "asked"}""");
        Report(idle);
        Require(pane.Activity == SessionActivity.Idle && pane.formHost.Visibility == Visibility.Collapsed, "questions answered");
        QuestionForm.Check();
        Require(CleanTitle("✳ 改进会话界面") == "改进会话界面" && CleanTitle("Claude Code") == null && CleanTitle("me@host:~/x") == null, "title");
        pane.ShowNote("");
    }

    internal static void CheckSleep()
    {
        var pane = new TerminalPane(null, "", "", true) { accepting = true };
        string? woken = null;
        pane.Wake += (_, text) => woken = text;
        pane.accepting = false;
        pane.finished = true;
        pane.Sleep();
        if (!pane.input.IsEnabled || pane.send.IsEnabled || pane.actions.IsEnabled) throw new InvalidOperationException("asleep");
        pane.input.Text = "继续";
        pane.SendComposer();
        if (woken != "继续" || pane.input.IsEnabled || pane.input.Text != "继续") throw new InvalidOperationException("wake");
        pane.WakeFailed("失败");
        if (!pane.input.IsEnabled || pane.input.Text != "继续" || pane.note.Text != "失败") throw new InvalidOperationException("wake failed");
        pane.DisposeView();
    }
#endif
}
