using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Renci.SshNet;

namespace JustCode;

// One CLAUDE.md on the server: the account's own, or the one of a single project. Nothing is kept on this computer.
internal sealed record RuleFile(string Text, bool Ok, bool Readable)
{
    internal const int Limit = 40_000;

    // Names the project's folder on the server without telling the path. The empty key is the account.
    internal static string Key(string folder) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        "JustCode/Project/v1/" + System.IO.Path.TrimEndingDirectorySeparator(folder).ToLowerInvariant())))[..32].ToLowerInvariant();

    internal static string Mark(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    internal static RuleFile Parse(string line)
    {
        using var item = JsonDocument.Parse(line);
        bool readable = item.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String;
        return new(readable ? text.GetString()! : "", item.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True, readable);
    }

    // Reads, or with new text replaces what was read before. Null when the server entry is older than this page.
    internal static async Task<RuleFile?> Ask(ToolIdentity identity, string known, string key, string? text, string before)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = TerminalLink.Client(identity, auth);
        await TerminalLink.Open(ssh, identity, known, limit.Token, CancellationToken.None);
        RuleFile? found = null;
        string request = text == null ? JsonSerializer.Serialize(new { project = identity.Project, rule = key })
            : JsonSerializer.Serialize(new { project = identity.Project, rule = key, text, before = Mark(before) });
        await ChatLink.Follow(ssh, request, lines => found = Parse(lines[0]), limit.Token);
        return found;
    }
}

internal sealed class RuleBoard : DockPanel
{
    private sealed record Target(string Key, string Name, string About, string Place);
    // Raw is the file as the server has it, Shown the same text for the editor, Text what is being typed.
    private sealed record Page(string Raw, string Shown, string Text);
    private readonly Dictionary<string, Page> open = [];
    private readonly Dictionary<string, string> problems = [];
    private readonly HashSet<string> busy = [];
    private readonly Func<string, string?, string, Task<RuleFile?>> ask;
    private readonly StackPanel list = new();
    private readonly TextBlock title = BoardParts.Words("", 21, BoardParts.Text, true), about = BoardParts.Words("", 14, BoardParts.Quiet, margin: new Thickness(0, 4, 0, 18));
    private readonly TextBlock place = new() { FontSize = 13, Foreground = BoardParts.Quiet, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock note = BoardParts.Words("", 13, BoardParts.Quiet, margin: new Thickness(2, 12, 0, 0));
    private readonly TextBox editor = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, MinHeight = 320, FontSize = 14, Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0),
        Background = Brushes.Transparent, Foreground = BoardParts.Text, CaretBrush = BoardParts.Text, BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalContentAlignment = VerticalAlignment.Top
    };
    // The shared field style centers its text. A page of text starts at the top left.
    private static readonly ControlTemplate face = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate TargetType="TextBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border Background="{TemplateBinding Background}">
            <ScrollViewer x:Name="PART_ContentHost" Focusable="False"/>
          </Border>
        </ControlTemplate>
        """);
    private readonly TextBlock hint = BoardParts.Words("直接写规则本身，一行一条。例如：回答用简体中文。", 14, BoardParts.Quiet, margin: new Thickness(16, 10, 14, 0));
    private readonly Border side;
    private readonly Button save, undo, again;
    private List<Target> targets = [];
    private string current = "all", account = "";
    private bool showing;

    internal RuleBoard(Func<string, string?, string, Task<RuleFile?>> ask)
    {
        this.ask = ask;
        side = BoardParts.Side(list);
        editor.Template = face;
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Top;
        SetDock(side, Dock.Left);
        Children.Add(side);
        save = BoardParts.Action("保存", true, () => _ = Save());
        undo = BoardParts.Action("撤销修改", false, () => { if (open.TryGetValue(current, out var x)) { open[current] = x with { Text = x.Shown }; Show(); } });
        again = BoardParts.Action("刷新", false, () => _ = Load(current));
        var head = new DockPanel { Margin = new Thickness(16, 8, 10, 8) };
        foreach (var button in new[] { save, undo, again }) { SetDock(button, Dock.Right); head.Children.Add(button); }
        head.Children.Add(place);
        var card = new DockPanel();
        var top = new Border { BorderBrush = BoardParts.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = head };
        SetDock(top, Dock.Top);
        card.Children.Add(top);
        var paper = new Grid();
        paper.Children.Add(editor);
        paper.Children.Add(hint);
        card.Children.Add(paper);
        var page = new DockPanel { MaxWidth = 860, Margin = new Thickness(32, 26, 32, 24) };
        foreach (var part in new[] { title, about }) { SetDock(part, Dock.Top); page.Children.Add(part); }
        SetDock(note, Dock.Bottom);
        page.Children.Add(note);
        page.Children.Add(new Border { Background = BoardParts.Card, BorderBrush = BoardParts.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = card });
        Children.Add(page);
        AutomationProperties.SetName(editor, "CLAUDE.md 内容");
        editor.TextChanged += (_, _) =>
        {
            if (showing || !open.TryGetValue(current, out var x)) return;
            open[current] = x with { Text = editor.Text };
            Mark();
        };
    }

    // As wide as the list of conversations, so nothing jumps when changing pages.
    internal double ListWidth { set => side.Width = value; }

    internal Task Refresh(string accountName, IEnumerable<(string Folder, string Name)> projects)
    {
        // Another account has files of its own; nothing typed for one may end up in the other.
        if (account != accountName) { open.Clear(); problems.Clear(); current = "all"; }
        account = accountName;
        targets = [new("all", "公共", "JustCode 里所有项目的对话都会读", "~/.claude/justcode/CLAUDE.md"),
            new("", "个人", "这个服务器账号的所有对话都会读，包括不在 JustCode 里开的", "~/.claude/CLAUDE.md"),
            .. projects.Select(x => new Target(RuleFile.Key(x.Folder), x.Name, "只有这个项目里的对话会读，不会带到其他项目", "服务器上这个项目自己的 CLAUDE.md"))];
        if (targets.All(x => x.Key != current)) current = "all";
        // Files changed elsewhere are read again; what is being typed stays.
        foreach (var (key, value) in open.ToArray()) if (value.Shown == value.Text) open.Remove(key);
        return Pick(current);
    }

    private Task Pick(string key)
    {
        current = key;
        Show();
        return open.ContainsKey(key) ? Task.CompletedTask : Load(key);
    }

    private static string ForEditor(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private const string Old = "服务器上的程序正在更新，请稍后点“刷新”。如果一直这样，请点对话顶部的“更新服务器”。";

    private async Task Load(string key)
    {
        string from = account;
        if (!busy.Add(key)) return;
        problems.Remove(key);
        Show();
        string problem = "";
        RuleFile? file = null;
        try
        {
            file = await ask(key, null, "");
            problem = file == null ? Old : file.Readable ? "" : "服务器上的这个文件太大、是链接或不是 UTF-8，不能在这里编辑。";
        }
        catch (SetupException error) { problem = error.Message; }
        catch { problem = "没有连上服务器，请稍后点“刷新”。"; }
        finally { busy.Remove(key); }
        if (from != account) return;
        if (problem.Length > 0) problems[key] = problem;
        else
        {
            string shown = ForEditor(file!.Text);
            // Typed text survives a refresh, and is then compared with what the server has now.
            open[key] = new(file.Text, shown, open.TryGetValue(key, out var x) && x.Text != x.Shown ? x.Text : shown);
        }
        Show();
    }

    internal async Task Save()
    {
        string key = current, from = account;
        if (!open.TryGetValue(key, out var x) || busy.Contains(key)) return;
        string text = x.Text.Replace("\r\n", "\n");
        if (string.IsNullOrWhiteSpace(text)) text = "";
        if (Encoding.UTF8.GetByteCount(text) > RuleFile.Limit) { problems[key] = "内容太长，请控制在 1.3 万个汉字以内。"; Mark(); return; }
        busy.Add(key);
        problems.Remove(key);
        Mark();
        string problem = "";
        try
        {
            var file = await ask(key, text, x.Raw);
            if (from != account) return;
            if (file == null) problem = Old;
            else if (!file.Readable) problem = "没有保存：服务器上的这个文件不能在这里编辑。";
            else if (file.Ok) open[key] = new(text, ForEditor(text), open[key].Text == x.Text ? ForEditor(text) : open[key].Text);
            else
            {
                open[key] = new(file.Text, ForEditor(file.Text), open[key].Text);
                problem = "没有保存：服务器上的文件刚被改过。再点一次“保存”会覆盖它，点“撤销修改”可以看它现在的内容。";
            }
        }
        catch (SetupException error) { problem = error.Message; }
        catch { problem = "连接中断，不能确定是否已保存。你写的内容还在这里，请点“刷新”后再看。"; }
        finally { busy.Remove(key); }
        if (problem.Length > 0) problems[key] = problem;
        Show();
    }

    private void Show()
    {
        list.Children.Clear();
        list.Children.Add(BoardParts.Words("Rule", 15, BoardParts.Text, true, new Thickness(10, 0, 0, 6)));
        foreach (var target in targets)
        {
            if (targets.Count > 2 && target == targets[2]) list.Children.Add(BoardParts.Words("项目", 14.5, BoardParts.Text, true, new Thickness(10, 16, 0, 4)));
            var name = new TextBlock { FontSize = 14, Foreground = BoardParts.Text, TextTrimming = TextTrimming.CharacterEllipsis, Width = 210 };
            var item = new Button { Content = name, Tag = target.Key, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 1, 0, 1), Background = target.Key == current ? BoardParts.Picked : Brushes.Transparent };
            AutomationProperties.SetName(item, target.Name);
            item.Click += (_, _) => _ = Pick(target.Key);
            list.Children.Add(item);
        }
        var chosen = targets.First(x => x.Key == current);
        title.Text = chosen.Name + " · CLAUDE.md";
        about.Text = chosen.About;
        place.Text = place.ToolTip as string == chosen.Place ? place.Text : chosen.Place;
        place.ToolTip = chosen.Place;
        string text = open.TryGetValue(current, out var x) ? x.Text : "";
        if (editor.Text != text)
        {
            showing = true;
            editor.Text = text;
            showing = false;
        }
        Mark();
    }

    private void Mark()
    {
        bool working = busy.Contains(current), changed = open.TryGetValue(current, out var x) && x.Shown != x.Text;
        editor.IsEnabled = x != null;
        hint.Visibility = x is { Text.Length: 0 } ? Visibility.Visible : Visibility.Collapsed;
        save.IsEnabled = undo.IsEnabled = changed && !working;
        again.IsEnabled = !working;
        note.Text = working ? x == null ? "正在读取…" : "正在和服务器同步…" : problems.TryGetValue(current, out var problem) ? problem :
            "保存后，从下一条消息开始生效。有冲突时，项目的优先于公共的，公共的优先于个人的。不要在这里写密码。";
        foreach (var item in list.Children.OfType<Button>())
            ((TextBlock)item.Content).Text = targets.First(t => t.Key == (string)item.Tag).Name + (open.TryGetValue((string)item.Tag, out var y) && y.Shown != y.Text ? "  · 未保存" : "");
    }

#if DEBUG
    internal static async Task Check()
    {
        static void Require(bool good, string name) { if (!good) throw new InvalidOperationException("rule page " + name); }
        var files = new Dictionary<string, string> { [""] = "甲\n乙" };
        bool old = false, broken = false;
        var board = new RuleBoard((key, text, before) =>
        {
            if (broken) throw new System.IO.IOException();
            if (old) return Task.FromResult<RuleFile?>(null);
            string now = files.GetValueOrDefault(key, "");
            if (text == null) return Task.FromResult<RuleFile?>(new(now, false, true));
            if (now != before) return Task.FromResult<RuleFile?>(new(now, false, true));
            files[key] = text;
            return Task.FromResult<RuleFile?>(new(text, true, true));
        });
        string one = RuleFile.Key(@"D:\One"), two = RuleFile.Key(@"D:\Two");
        Require(one == RuleFile.Key(@"d:\one\") && one != two && one.Length == 32, "key");
        (string, string)[] projects = [(@"D:\One", "合成一"), (@"D:\Two", "合成二")];
        await board.Refresh("a", projects);
        Require(board.current == "all" && board.list.Children.OfType<Button>().Select(x => ((TextBlock)x.Content).Text).SequenceEqual(["公共", "个人", "合成一", "合成二"]), "order");
        await board.Pick("");
        Require(board.editor.Text == "甲\r\n乙" && !board.save.IsEnabled && board.hint.Visibility == Visibility.Collapsed, "account");
        board.Measure(new Size(1000, 760));
        board.Arrange(new Rect(0, 0, 1000, 760));
        board.UpdateLayout();
        var first = board.editor.GetRectFromCharacterIndex(0);
        Require(board.editor.ActualHeight > 300 && first.Top is >= 0 and < 30 && first.Left is >= 0 and < 30, $"text starts at the top left {first} {board.editor.ActualHeight}");
        await board.Pick(one);
        board.editor.Text = "只给一";
        await board.Save();
        Require(files[one] == "只给一" && !files.ContainsKey(two) && files[""] == "甲\n乙" && !board.save.IsEnabled, "only its own file");
        await board.Pick(two);
        Require(board.editor.Text == "" && board.hint.Visibility == Visibility.Visible, "no crossing");
        await board.Pick("all");
        board.editor.Text = "共用";
        await board.Save();
        Require(files["all"] == "共用" && files[one] == "只给一" && files[""] == "甲\n乙", "layer for all projects");
        await board.Pick("");
        board.editor.Text = "丙";
        await board.Pick(one);
        await board.Pick("");
        Require(board.editor.Text == "丙" && board.save.IsEnabled, "typed text stays");
        files[""] = "别处";
        await board.Save();
        Require(files[""] == "别处" && board.editor.Text == "丙" && board.note.Text.Contains("刚被改过"), "changed elsewhere");
        await board.Save();
        Require(files[""] == "丙", "second save");
        board.editor.Text = "丁";
        broken = true;
        await board.Save();
        Require(board.editor.Text == "丁" && board.note.Text.Contains("不能确定"), "unknown result");
        broken = false;
        files[one] = "另一个账号";
        await board.Refresh("b", projects);
        await board.Pick("");
        Require(board.editor.Text == "丙", "other account starts clean");
        old = true;
        await board.Refresh("c", projects);
        Require(!board.editor.IsEnabled && board.note.Text == Old, "older entry");
    }
#endif
}
