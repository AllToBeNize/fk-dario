using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace JustCode;

internal sealed record AskedOption(string Label, string Detail);

internal sealed record AskedQuestion(string Text, string Header, IReadOnlyList<AskedOption> Options, bool Multiple)
{
    internal static IReadOnlyList<AskedQuestion> Parse(JsonElement list)
    {
        static string Read(JsonElement item, string name) =>
            item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
        return list.EnumerateArray().Take(8).Select(x => new AskedQuestion(Read(x, "question"), Read(x, "header"),
            x.GetProperty("options").EnumerateArray().Take(12).Select(o => new AskedOption(Read(o, "label"), Read(o, "description"))).ToArray(),
            x.TryGetProperty("multiSelect", out var many) && many.ValueKind == JsonValueKind.True)).ToArray();
    }
}

// All questions of one request: switch between them freely, type an own answer, and submit everything at once.
internal sealed class QuestionForm : Border
{
    private static readonly Brush Panel = Shade(44, 47, 46), Badge = Shade(62, 67, 65), Chosen = Shade(57, 62, 60), Ink = Shade(236, 238, 237),
        Quiet = Shade(169, 175, 172), Blue = Shade(143, 187, 255), Dark = Shade(24, 26, 25), Edge = Shade(66, 71, 69);
    private static SolidColorBrush Shade(byte r, byte g, byte b) => Theme.Of(r, g, b);

    private static ControlTemplate Rounded(int radius) => (ControlTemplate)System.Windows.Markup.XamlReader.Parse($$"""
        <ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border x:Name="Box" CornerRadius="{{radius}}" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="Center"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource C6A726F}"/></Trigger>
            <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Box" Property="BorderBrush" Value="{DynamicResource CA7D6FF}"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Box" Property="Opacity" Value=".45"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
        """);
    private static readonly ControlTemplate Pill = Rounded(15), Line = Rounded(8);

    private readonly IReadOnlyList<AskedQuestion> questions;
    private readonly HashSet<int>[] picks;
    private readonly TextBox[] own;
    private readonly Grid[] ownRows;
    private readonly WrapPanel tabs = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly StackPanel page = new();
    private readonly ScrollViewer scroll;
    private readonly Border typing = new();
    private readonly Button submit = Small("发送"), skip = Small("跳过"), close = Small("×");
    private readonly List<Action> marks = [];
    private int shown;

    internal string Use { get; }
    // Answers by question text, or null when the user skips.
    internal event Action<Dictionary<string, string>?>? Done;

    private static Button Small(string text) => new()
    {
        Content = text, Template = Pill, Background = Brushes.Transparent, BorderBrush = Edge, Foreground = Ink, FontSize = 13, MinHeight = 0, Height = 30,
        Padding = new Thickness(13, 0, 13, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom
    };

    internal QuestionForm(string use, IReadOnlyList<AskedQuestion> questions)
    {
        Use = use;
        this.questions = questions;
        picks = questions.Select(_ => new HashSet<int>()).ToArray();
        own = new TextBox[questions.Count];
        ownRows = questions.Select((_, i) => OwnAnswer(i)).ToArray();
        Background = Panel;
        BorderBrush = Edge;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(18);
        Padding = new Thickness(14, 10, 12, 12);
        Margin = new Thickness(0, 0, 0, 8);
        AutomationProperties.SetName(this, "Claude 的提问");

        var head = new DockPanel { Margin = new Thickness(4, 0, 0, 6) };
        close.BorderBrush = Brushes.Transparent;
        close.Foreground = Quiet;
        close.FontSize = 15;
        close.Width = 30;
        close.Padding = new Thickness(0);
        close.ToolTip = skip.ToolTip = "不回答，让 Claude 自己判断并继续";
        AutomationProperties.SetName(close, "跳过提问");
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new Border
        {
            Width = 15, Height = 15, CornerRadius = new CornerRadius(8), BorderBrush = Quiet, BorderThickness = new Thickness(1.2), Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "?", FontSize = 10, Foreground = Quiet, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        });
        head.Children.Add(new TextBlock { Text = questions.Count > 1 ? $"{questions.Count} 个问题" : "问题", FontSize = 13, Foreground = Quiet, VerticalAlignment = VerticalAlignment.Center });

        // Typing row with the buttons at its end, as the last line of the card.
        var last = new DockPanel { Margin = new Thickness(4, 6, 0, 0) };
        DockPanel.SetDock(submit, Dock.Right);
        DockPanel.SetDock(skip, Dock.Right);
        last.Children.Add(submit);
        last.Children.Add(skip);
        last.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,12 L1,8.5 9,0.5 11.5,3 3.5,11 Z"), Stroke = Quiet, StrokeThickness = 1.2, Width = 13, Height = 13, Stretch = Stretch.Uniform,
            Margin = new Thickness(4, 9, 5, 0), VerticalAlignment = VerticalAlignment.Top
        });
        last.Children.Add(typing);
        submit.Background = Ink;
        submit.Foreground = Dark;
        submit.FontWeight = FontWeights.SemiBold;
        close.Click += (_, _) => Finish(null);
        skip.Click += (_, _) => Finish(null);
        submit.Click += (_, _) => { if (Complete) Submit(); else Advance(); };
        scroll = new ScrollViewer { Content = page, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var all = new StackPanel();
        all.Children.Add(head);
        all.Children.Add(tabs);
        all.Children.Add(scroll);
        all.Children.Add(last);
        Child = all;
        Show(0);
    }

    private Grid OwnAnswer(int index)
    {
        var box = own[index] = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 4000, MinHeight = 30, MaxHeight = 110, FontSize = 14, Margin = new Thickness(0),
            Padding = new Thickness(4, 5, 4, 5), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink, CaretBrush = Theme.Of(236, 238, 237),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var hint = new TextBlock { Text = questions[index].Multiple ? "补充，或自行撰写回复" : "或自行撰写回复", Foreground = Quiet, IsHitTestVisible = false };
        AutomationProperties.SetName(box, "自己输入答案");
        box.TextChanged += (_, _) =>
        {
            hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (box.Text.Trim().Length > 0 && !questions[index].Multiple) picks[index].Clear();
            Mark();
        };
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            Advance();
        };
        TerminalPane.AlignHint(box, hint);
        var row = new Grid();
        row.Children.Add(box);
        row.Children.Add(hint);
        return row;
    }

    private string Answer(int index) => string.Join(", ",
        picks[index].Order().Select(x => questions[index].Options[x].Label).Append(own[index].Text.Trim()).Where(x => x.Length > 0));

    private bool Complete => Enumerable.Range(0, questions.Count).All(i => Answer(i).Length > 0);

    // Goes to the next question without an answer; submitting stays an explicit step.
    private void Advance()
    {
        int open = Enumerable.Range(1, questions.Count).Select(x => (shown + x) % questions.Count).FirstOrDefault(i => Answer(i).Length == 0, -1);
        if (open >= 0) Show(open);
        else submit.Focus();
    }

    private void Pick(int option)
    {
        var chosen = picks[shown];
        if (questions[shown].Multiple)
        {
            if (!chosen.Remove(option)) chosen.Add(option);
            Mark();
            return;
        }
        chosen.Clear();
        chosen.Add(option);
        own[shown].Clear();
        Mark();
        if (questions.Count > 1) Advance();
    }

    private void Show(int index)
    {
        shown = Math.Clamp(index, 0, questions.Count - 1);
        marks.Clear();
        page.Children.Clear();
        tabs.Children.Clear();
        tabs.Visibility = questions.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < questions.Count; i++)
        {
            int target = i;
            var tab = Small("");
            tab.FontSize = 12;
            tab.Height = 26;
            tab.BorderBrush = Brushes.Transparent;
            tab.Margin = new Thickness(0, 0, 4, 0);
            tab.Click += (_, _) => Show(target);
            marks.Add(() =>
            {
                string name = questions[target].Header.Length > 0 ? questions[target].Header : $"问题 {target + 1}";
                tab.Content = (Answer(target).Length > 0 ? "✓ " : $"{target + 1}  ") + name;
                tab.Background = target == shown ? Badge : Brushes.Transparent;
                tab.Foreground = target == shown ? Ink : Quiet;
            });
            tabs.Children.Add(tab);
        }
        var question = questions[shown];
        page.Children.Add(new TextBlock
        {
            Text = question.Text + (question.Multiple ? "（可多选）" : ""), TextWrapping = TextWrapping.Wrap, FontSize = 14, FontWeight = FontWeights.SemiBold,
            Foreground = Ink, Margin = new Thickness(4, 2, 4, 8)
        });
        for (int i = 0; i < question.Options.Count; i++)
        {
            int option = i;
            var number = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var badge = new Border { Width = 21, Height = 21, CornerRadius = new CornerRadius(5), Child = number, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = question.Options[i].Label, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Ink });
            if (question.Options[i].Detail.Length > 0)
                words.Children.Add(new TextBlock { Text = question.Options[i].Detail, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Quiet, Margin = new Thickness(0, 2, 0, 0) });
            var line = new DockPanel();
            line.Children.Add(badge);
            line.Children.Add(words);
            var button = new Button
            {
                Content = line, Template = Line, BorderBrush = Brushes.Transparent, MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(3, 4, 6, 4)
            };
            button.Click += (_, _) => Pick(option);
            int at = shown;
            marks.Add(() =>
            {
                bool on = picks[at].Contains(option);
                number.Text = on ? "✓" : $"{option + 1}";
                number.Foreground = on ? Dark : Ink;
                badge.Background = on ? Blue : Badge;
                button.Background = on ? Chosen : Brushes.Transparent;
                AutomationProperties.SetName(button, (on ? "已选 " : "") + question.Options[option].Label);
            });
            page.Children.Add(button);
        }
        typing.Child = ownRows[shown];
        scroll.ScrollToTop();
        Mark();
    }

    private void Mark()
    {
        foreach (var update in marks) update();
        bool here = Answer(shown).Length > 0;
        submit.IsEnabled = here || Complete;
        submit.Content = here && !Complete ? "下一题" : "发送";
    }

    private void Submit()
    {
        if (!Complete) return;
        var answers = new Dictionary<string, string>();
        for (int i = 0; i < questions.Count; i++) answers[questions[i].Text] = Answer(i);
        Finish(answers);
    }

    private void Finish(Dictionary<string, string>? answers)
    {
        IsEnabled = false;
        Done?.Invoke(answers);
    }

#if DEBUG
    internal static void Check()
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("question form " + name); }
        using var data = JsonDocument.Parse("""
            [{"question":"布局？","header":"布局","options":[{"label":"居中","description":"说明"},{"label":"靠左"}]},
             {"question":"功能？","options":[{"label":"A"},{"label":"B"}],"multiSelect":true},{"question":"名字？","header":"名字","options":[{"label":"X"},{"label":"Y"}]}]
            """);
        var form = new QuestionForm("t", AskedQuestion.Parse(data.RootElement));
        form.Measure(new Size(620, double.PositiveInfinity));
        form.Arrange(new Rect(0, 0, 620, form.DesiredSize.Height));
        form.UpdateLayout();
        Require(form.DesiredSize.Height is > 120 and < 330 && form.typing.ActualWidth > 300 && form.submit.ActualWidth > 40, $"layout {form.DesiredSize}");
        Dictionary<string, string>? sent = null;
        int done = 0;
        form.Done += value => { sent = value; done++; };
        form.Pick(0);
        Require(form.shown == 1 && !form.submit.IsEnabled, "advance");
        form.Pick(1);
        form.Pick(0);
        form.own[1].Text = "补充";
        Require(form.shown == 1 && form.Answer(1) == "A, B, 补充" && (string)form.submit.Content == "下一题", "multiple");
        form.submit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Require(form.shown == 2 && done == 0, "next");
        form.Pick(0);
        form.own[2].Text = "自定义";
        Require(form.Answer(2) == "自定义" && form.submit.IsEnabled && (string)form.submit.Content == "发送", "own answer");
        form.Show(0);
        form.Pick(1);
        form.Submit();
        Require(done == 1 && sent is { Count: 3 } && sent["布局？"] == "靠左" && !form.IsEnabled, "submit");
    }
#endif
}

internal sealed partial class TerminalPane
{
    private readonly Border formHost = new() { Visibility = Visibility.Collapsed };
    private QuestionForm? form;

    // Questions waiting in this conversation, or null once they are answered elsewhere or withdrawn.
    private void ShowQuestions(string? use, IReadOnlyList<AskedQuestion>? questions)
    {
        if (use != null && form?.Use == use) return;
        form = use == null || questions is not { Count: > 0 } ? null : new QuestionForm(use, questions);
        formHost.Child = form;
        formHost.Visibility = form == null ? Visibility.Collapsed : Visibility.Visible;
        // Leaves more room for the conversation, which explains what the question is about.
        input.MinHeight = form == null ? 70 : 34;
        Post(new { asking = form != null });
        if (form == null) { ShowActivity(Working ? SessionActivity.Working : SessionActivity.Idle); return; }
        form.Done += SendAnswers;
        ShowNote("");
        ShowActivity(SessionActivity.Waiting);
    }

    private async void SendAnswers(Dictionary<string, string>? answers)
    {
        if (form is not { } sending) return;
        bool done = false;
        try
        {
            if (history is { } from && !Asleep && !finished)
            {
                object answer = answers == null ? new { use = sending.Use, skip = true } : new { use = sending.Use, answers };
                string request = JsonSerializer.Serialize(new { project = from.Project, id = from.Id, answer });
                await Task.Run(() => ChatLink.Follow(from.Ssh, request, lines =>
                {
                    using var item = JsonDocument.Parse(lines[0]);
                    done = item.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
                }, from.Stop), from.Stop);
            }
        }
        catch { /* Reported below. */ }
        if (form != sending) return;
        if (done) ShowQuestions(null, null);
        else
        {
            sending.IsEnabled = true;
            ShowNote("没有提交成功，选择还在。请再点一次提交。");
        }
    }

    private void ReadQuestions(string line)
    {
        using var item = JsonDocument.Parse(line);
        string? kind = item.RootElement.GetProperty("k").GetString();
        if (kind == "asked") { if (form != null) ShowQuestions(null, null); }
        else if (kind == "ask") ShowQuestions(item.RootElement.GetProperty("use").GetString(), AskedQuestion.Parse(item.RootElement.GetProperty("questions")));
    }
}
