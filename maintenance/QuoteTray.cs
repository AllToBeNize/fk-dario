using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace JustCode;

// Passages picked in the conversation, each with its own remark. They become plain "> " lines of the user's message.
internal sealed class QuoteTray : ScrollViewer
{
    internal const int Limit = 10, MaxLength = 4000;
    private readonly StackPanel list = new();
    private readonly List<(string Text, TextBox Remark)> items = [];
    private readonly Action changed, focus;
    private readonly Action<string> tell;
    internal int Count => items.Count;

    internal QuoteTray(Action changed, Action focus, Action<string> tell)
    {
        this.changed = changed;
        this.focus = focus;
        this.tell = tell;
        Content = list;
        MaxHeight = 230;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Visibility = Visibility.Collapsed;
        Margin = new Thickness(2, 2, 2, 4);
        AutomationProperties.SetName(this, "引用的内容");
    }

    internal void Add(string text, string remark = "", bool write = true)
    {
        text = string.Join('\n', text.Replace("\r", "").Split('\n').Select(x => x.TrimEnd())).Trim();
        while (text.Contains("\n\n\n")) text = text.Replace("\n\n\n", "\n\n");
        if (text.Length == 0) return;
        if (items.Count >= Limit) { tell($"一条消息最多引用 {Limit} 段，请先发送或移除一些。"); return; }
        if (text.Length > MaxLength) text = text[..(char.IsHighSurrogate(text[MaxLength - 1]) ? MaxLength - 1 : MaxLength)] + "…";

        var box = new TextBox
        {
            Text = remark, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 28, MaxHeight = 90, MaxLength = 4000, Margin = new Thickness(0),
            Padding = new Thickness(0, 3, 0, 3), Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Theme.Of(236, 238, 237), CaretBrush = System.Windows.Media.Brushes.White, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetName(box, "对这段的意见");
        var hint = new TextBlock { Text = "对这段的意见（可不写）", Foreground = Theme.Of(138, 145, 141), IsHitTestVisible = false, Visibility = remark.Length == 0 ? Visibility.Visible : Visibility.Collapsed };
        box.TextChanged += (_, _) => { hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; changed(); };
        box.PreviewKeyDown += (_, e) =>
        {
            // Sending stays one deliberate Enter in the message box, so a remark can be followed by another quote.
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            focus();
        };
        TerminalPane.AlignHint(box, hint);
        var remarkRow = new Grid();
        remarkRow.Children.Add(box);
        remarkRow.Children.Add(hint);

        var quoted = new TextBlock
        {
            Text = text, FontSize = 12.5, Foreground = Theme.Of(169, 175, 172), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 36, ToolTip = text.Length > 600 ? text[..600] + "…" : text
        };
        var remove = new Button
        {
            Content = "×", Width = 20, Height = 20, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0, -2, 0, 0), FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, Background = System.Windows.Media.Brushes.Transparent, ToolTip = "移除引用"
        };
        remove.SetResourceReference(StyleProperty, "RoundButton");
        AutomationProperties.SetName(remove, "移除引用");
        var head = new DockPanel();
        DockPanel.SetDock(remove, Dock.Right);
        head.Children.Add(remove);
        head.Children.Add(quoted);
        var words = new StackPanel();
        words.Children.Add(head);
        words.Children.Add(remarkRow);
        var card = new Border
        {
            Background = Theme.Of(38, 41, 40), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 8, 5), Margin = new Thickness(0, 0, 0, 5),
            Child = new Border { BorderBrush = Theme.Of(143, 187, 255), BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(9, 0, 0, 0), Child = words }
        };
        var item = (text, box);
        items.Add(item);
        list.Children.Add(card);
        remove.Click += (_, _) =>
        {
            items.Remove(item);
            list.Children.Remove(card);
            Shown();
            focus();
        };
        Shown();
        ScrollToEnd();
        if (!write) focus();
        else Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            box.Focus();
            box.CaretIndex = box.Text.Length;
        });
    }

    private void Shown()
    {
        Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        changed();
    }

    internal void Clear()
    {
        items.Clear();
        list.Children.Clear();
        Shown();
    }

    internal static bool IsCommand(string message) => message.Length > 0 && message[0] is '/' or '!' or '#';

    // A command must stay the first thing in the message, so quotes wait for the next one.
    internal string Compose(string message)
    {
        if (items.Count == 0 || IsCommand(message)) return message;
        var parts = items.Select(x => "> " + x.Text.Replace("\n", "\n> ") + (x.Remark.Text.Trim() is { Length: > 0 } remark ? "\n\n" + remark : ""));
        return string.Join("\n\n", message.Trim().Length == 0 ? parts : parts.Append(message));
    }

#if DEBUG
    internal static void Check()
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("quote " + name); }
        int focused = 0;
        string told = "";
        var tray = new QuoteTray(() => { }, () => focused++, x => told = x);
        Require(tray.Compose("只有正文") == "只有正文" && tray.Visibility == Visibility.Collapsed, "empty");
        tray.Add("  第一段\r\n\r\n\r\n第二行  ", "改短一点");
        tray.Add("另一段", "", false);
        Require(tray.Count == 2 && focused == 1, "add");
        Require(tray.Compose("就这些") == "> 第一段\n> \n> 第二行\n\n改短一点\n\n> 另一段\n\n就这些", "compose");
        Require(tray.Compose("/compact") == "/compact" && tray.Compose("").EndsWith("> 另一段"), "command");
        Require(SessionPanel.TitleFrom(tray.Compose("就这些")) == "改短一点" && SessionPanel.TitleFrom("> 只有引用") == "只有引用", "title");
        for (int i = 0; i < 12; i++) tray.Add("段落", "", false);
        Require(tray.Count == Limit && told.Contains("最多"), "limit");
        tray.Clear();
        tray.Add(new string('长', 5000), "", false);
        Require(tray.Compose("").Length == MaxLength + 3, "length");
    }
#endif
}

internal sealed partial class TerminalPane
{
    private readonly QuoteTray quotes;
    internal event Action<string>? AskNew;

    private void QuoteText(string? text, string? action)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (action == "new") { AskNew?.Invoke(text); return; }
        quotes.Add(text, action switch { "explain" => "解释一下这段", "change" => "这里改一下：", _ => "" }, action != "explain");
    }
}

public partial class MainWindow
{
    private QuoteTray? homeQuotes;

    // The passage goes to a new conversation of the same project; the current one keeps running.
    private void AskInNew(string text)
    {
        SessionDesk.Draft(SessionDesk.Folder);
        homeQuotes?.Add(text);
    }
}
