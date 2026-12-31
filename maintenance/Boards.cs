using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Renci.SshNet;

namespace JustCode;

// Pages of the left bar that take the place of the conversation: rules to edit, and skills to look at.
internal static class BoardParts
{
    internal static readonly Brush Text = Theme.Of(236, 238, 237), Soft = Theme.Of(195, 201, 198), Quiet = Theme.Of(169, 175, 172),
        Line = Theme.Of(52, 56, 55), Card = Theme.Of(38, 41, 40), Picked = Theme.Of(54, 58, 56);

    internal static TextBlock Words(string text, double size, Brush color, bool strong = false, Thickness margin = default) => new()
    {
        Text = text, FontSize = size, Foreground = color, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
        Margin = margin, LineHeight = Math.Round(size * 1.6)
    };

    internal static Button Action(string text, bool main, Action run)
    {
        var button = new Button
        {
            Content = text, FontSize = 13, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(8, 0, 0, 0),
            Background = main ? Theme.Of(143, 187, 255) : Picked, Foreground = main ? Theme.Of(20, 34, 56) : Text
        };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => run();
        return button;
    }

    internal static Border Side(UIElement content) => new()
    {
        Width = 270, Background = Theme.Of(31, 33, 32), BorderBrush = Line, BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(10, 16, 10, 10),
        Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content }
    };
}

internal sealed class RuleBoard : DockPanel
{
    private sealed record Target(string Key, string Name, string About, string Place, string? Folder);
    private readonly Dictionary<string, (string Saved, string Text)> open = [];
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
    private readonly Button save, undo;
    private List<Target> targets = [];
    private string current = RuleBook.Everything;
    private bool showing;

    internal RuleBoard()
    {
        var side = BoardParts.Side(list);
        SetDock(side, Dock.Left);
        Children.Add(side);
        save = BoardParts.Action("保存", true, Save);
        undo = BoardParts.Action("撤销修改", false, () => { if (open.TryGetValue(current, out var x)) { open[current] = (x.Saved, x.Saved); Show(); } });
        var head = new DockPanel { Margin = new Thickness(16, 8, 10, 8) };
        SetDock(save, Dock.Right);
        SetDock(undo, Dock.Right);
        foreach (var part in new UIElement[] { save, undo, place }) head.Children.Add(part);
        var card = new DockPanel();
        var top = new Border { BorderBrush = BoardParts.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = head };
        SetDock(top, Dock.Top);
        card.Children.Add(top);
        card.Children.Add(editor);
        var page = new DockPanel { MaxWidth = 860, Margin = new Thickness(32, 26, 32, 24) };
        foreach (var part in new[] { title, about }) { SetDock(part, Dock.Top); page.Children.Add(part); }
        SetDock(note, Dock.Bottom);
        page.Children.Add(note);
        page.Children.Add(new Border { Background = BoardParts.Card, BorderBrush = BoardParts.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = card });
        Children.Add(page);
        AutomationProperties.SetName(editor, "rule 内容");
        editor.TextChanged += (_, _) =>
        {
            if (showing || !open.TryGetValue(current, out var x)) return;
            open[current] = (x.Saved, editor.Text);
            Mark();
        };
    }

    internal void Refresh(string? account, string accountName, IEnumerable<(string Folder, string Name)> projects)
    {
        targets = [new(RuleBook.Everything, "总 rule", "对所有账号、所有项目的新对话生效", "存在这台电脑", null)];
        if (account != null) targets.Add(new(account, "账号 rule", "只对当前服务器账号的新对话生效", "存在这台电脑，账号：" + accountName, null));
        targets.AddRange(projects.Select(x => new Target("project " + x.Folder, x.Name, "只对这个项目的新对话生效，其他工具和同事也会读到这个文件", RuleBook.ProjectFile(x.Folder), x.Folder)));
        if (targets.All(x => x.Key != current)) current = RuleBook.Everything;
        // Something edited in another program shows up here; what is being typed stays.
        foreach (var (key, value) in open.ToArray()) if (value.Saved == value.Text) open.Remove(key);
        Show();
    }

    private Target Chosen => targets.First(x => x.Key == current);
    private static string Load(Target target) => (target.Folder == null ? RuleBook.Read(target.Key) : RuleBook.ReadProject(target.Place)).Replace("\r\n", "\n").Replace("\n", "\r\n");

    private void Show()
    {
        list.Children.Clear();
        list.Children.Add(BoardParts.Words("Rule", 15, BoardParts.Text, true, new Thickness(10, 0, 0, 6)));
        foreach (var target in targets)
        {
            if (target.Folder != null && targets.Find(x => x.Folder != null) == target) list.Children.Add(BoardParts.Words("项目 rule", 14.5, BoardParts.Text, true, new Thickness(10, 16, 0, 4)));
            var name = new TextBlock { Text = target.Name, FontSize = 14, Foreground = BoardParts.Text, TextTrimming = TextTrimming.CharacterEllipsis, Width = 210 };
            var item = new Button { Content = name, Tag = target.Key, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 1, 0, 1), Background = target.Key == current ? BoardParts.Picked : Brushes.Transparent, ToolTip = target.Place };
            AutomationProperties.SetName(item, target.Name);
            item.Click += (_, _) => { current = target.Key; Show(); };
            list.Children.Add(item);
        }
        if (targets.All(x => x.Folder == null)) list.Children.Add(BoardParts.Words("添加项目后，可以在这里写项目 rule", 12.5, BoardParts.Quiet, margin: new Thickness(10, 14, 6, 0)));
        var chosen = Chosen;
        title.Text = chosen.Folder == null ? chosen.Name : chosen.Name + " 的项目 rule";
        about.Text = chosen.About;
        place.Text = chosen.Place;
        place.ToolTip = chosen.Place;
        string problem = "";
        if (!open.ContainsKey(current))
        {
            try { string text = Load(chosen); open[current] = (text, text); }
            catch (SetupException error) { problem = error.Message; }
        }
        showing = true;
        editor.MaxLength = chosen.Folder == null ? RuleBook.Limit : 0;
        editor.IsEnabled = problem.Length == 0;
        editor.Text = open.TryGetValue(current, out var x) ? x.Text : "";
        showing = false;
        Tell(problem);
        Mark();
    }

    private void Tell(string problem) => note.Text = problem.Length > 0 ? problem : (TerminalLink.RulesLeft ? "服务器上的会话入口较旧，rule 还没有生效，请先更新会话入口。\n" : "") +
        "新对话会同时带上总 rule、账号 rule 和所在项目的 rule。已有的对话沿用开始时的内容，压缩上下文后才会换成新的。不要在这里写密码。";

    private void Mark()
    {
        bool changed = open.TryGetValue(current, out var x) && x.Saved != x.Text;
        save.IsEnabled = undo.IsEnabled = changed;
        foreach (var item in list.Children.OfType<Button>())
            ((TextBlock)item.Content).Text = targets.First(t => t.Key == (string)item.Tag).Name + (open.TryGetValue((string)item.Tag, out var y) && y.Saved != y.Text ? "  · 未保存" : "");
    }

    internal void Save()
    {
        var target = Chosen;
        if (!open.TryGetValue(current, out var x)) return;
        try
        {
            if (Load(target) != x.Saved && !Floating.Ask(Window.GetWindow(this), "这份 rule 在别处改过。用这里的内容覆盖吗？", "内容有变化", "覆盖")) return;
            if (target.Folder == null) RuleBook.Write(target.Key, x.Text);
            else RuleBook.WriteProject(target.Place, x.Text);
            open[current] = (x.Text, x.Text);
            Mark();
            Tell("");
            if (target.Folder != null && System.Text.Encoding.UTF8.GetByteCount(x.Text) > RuleBook.FileLimit)
                Tell("已保存。但这个文件太长，新对话只会带上文件位置，由 Claude 自己去读。");
        }
        catch (SetupException error) { Tell(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Tell("没有保存，请检查磁盘和权限。"); }
    }

#if DEBUG
    internal void Check(string folder)
    {
        static void Require(bool good, string name) { if (!good) throw new InvalidOperationException("rule page " + name); }
        string before = RuleBook.Root, project = Path.Combine(folder, "rule-page");
        RuleBook.Root = Path.Combine(folder, "rules-page");
        Directory.CreateDirectory(project);
        try
        {
            Refresh("account", "合成账号", [(project, "合成项目")]);
            Require(targets.Count == 3 && !save.IsEnabled && editor.Text == "", "start");
            editor.Text = "甲\r\n乙";
            Require(save.IsEnabled && RuleBook.Read(RuleBook.Everything) == "", "not saved yet");
            list.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(editor.Text == "" && title.Text.StartsWith("合成项目"), "project shown");
            editor.Text = "项目内容";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(File.ReadAllText(Path.Combine(project, "CLAUDE.md")) == "项目内容" && !save.IsEnabled, "project saved");
            list.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(editor.Text == "甲\r\n乙" && save.IsEnabled, "typed text stays");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(RuleBook.Read(RuleBook.Everything) == "甲\r\n乙", "saved");
        }
        finally { RuleBook.Root = before; open.Clear(); current = RuleBook.Everything; }
    }
#endif
}

internal sealed record Skill(string Name, string About, string Source, bool Manual)
{
    internal static Skill[] Parse(string line)
    {
        using var item = JsonDocument.Parse(line);
        static string Words(JsonElement x, string name) => x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        return [.. item.RootElement.GetProperty("items").EnumerateArray().Take(300).Select(x => new Skill(Words(x, "name"), Words(x, "about"), Words(x, "source"),
            x.TryGetProperty("manual", out var manual) && manual.ValueKind == JsonValueKind.True)).Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.Name, @"\A[\w.:-]{1,130}\z"))];
    }

    // Null when the server entry is older than this page.
    internal static async Task<Skill[]?> Load(ToolIdentity identity, string known)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = TerminalLink.Client(identity, auth);
        await TerminalLink.Open(ssh, identity, known, limit.Token, CancellationToken.None);
        Skill[]? found = null;
        await ChatLink.Follow(ssh, JsonSerializer.Serialize(new { project = identity.Project, skills = true }), lines => found = Parse(lines[0]), limit.Token);
        return found;
    }
}

internal sealed class SkillBoard : DockPanel
{
    private readonly StackPanel rows = new();
    private readonly TextBox search = new() { FontSize = 14, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 0, 8), Background = BoardParts.Card, Foreground = BoardParts.Text, CaretBrush = BoardParts.Text, BorderBrush = BoardParts.Line };
    private readonly Action<string> use;
    private Skill[] skills = [];
    private string state = "";
    private bool loading;

    internal SkillBoard(Action<string> use, Action reload)
    {
        this.use = use;
        var page = new StackPanel { MaxWidth = 860, Margin = new Thickness(32, 26, 32, 24) };
        var head = new DockPanel();
        var again = BoardParts.Action("刷新", false, reload);
        SetDock(again, Dock.Right);
        head.Children.Add(again);
        head.Children.Add(BoardParts.Words("Skill", 21, BoardParts.Text, true));
        page.Children.Add(head);
        page.Children.Add(BoardParts.Words("服务器账号上能用的 skill，这里只能查看。点“使用”会把命令填进输入框，由你补充后发送。", 14, BoardParts.Quiet, margin: new Thickness(0, 4, 0, 18)));
        page.Children.Add(search);
        page.Children.Add(rows);
        AutomationProperties.SetName(search, "搜索 skill");
        search.ToolTip = "搜索 skill";
        search.TextChanged += (_, _) => Show();
        Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page });
    }

    internal async Task Load(Func<Task<Skill[]?>> read)
    {
        if (loading) return;
        loading = true;
        state = "正在读取…";
        Show();
        try
        {
            var found = await read();
            skills = found ?? [];
            state = found == null ? "服务器上的会话入口较旧，更新会话入口后才能查看。" : found.Length == 0 ? "这个账号还没有安装 skill。官方自带的命令可以在输入框打 / 查看。" : "";
        }
        catch (SetupException error) { state = error.Message; }
        catch { state = "没有连上服务器，请稍后点“刷新”。"; }
        finally { loading = false; }
        Show();
    }

    private void Show()
    {
        rows.Children.Clear();
        string query = search.Text.Trim();
        search.Visibility = skills.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var shown = skills.Where(x => (x.Name + "\n" + x.About).Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        string text = state.Length > 0 ? state : shown.Count == 0 ? "没有匹配的 skill" : "";
        if (text.Length > 0) rows.Children.Add(BoardParts.Words(text, 14, BoardParts.Quiet, margin: new Thickness(2, 10, 0, 0)));
        if (state.Length > 0 && skills.Length == 0) return;
        foreach (var skill in shown)
        {
            var row = new DockPanel();
            var button = BoardParts.Action("使用", false, () => use("/" + skill.Name + " "));
            button.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(button, "使用 " + skill.Name);
            SetDock(button, Dock.Right);
            row.Children.Add(button);
            var words = new StackPanel();
            var name = BoardParts.Words(skill.Name, 14.5, BoardParts.Text, true);
            name.Inlines.Add(new System.Windows.Documents.Run("   " + skill.Source + (skill.Manual ? " · 只能手动使用" : "")) { FontSize = 12, FontWeight = FontWeights.Normal, Foreground = BoardParts.Quiet });
            words.Children.Add(name);
            if (skill.About.Length > 0) words.Children.Add(BoardParts.Words(skill.About, 13.5, BoardParts.Soft, margin: new Thickness(0, 2, 12, 0)));
            row.Children.Add(words);
            rows.Children.Add(new Border { BorderBrush = BoardParts.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 13, 4, 13), Child = row });
        }
    }

#if DEBUG
    internal static async Task Check()
    {
        static void Require(bool good, string name) { if (!good) throw new InvalidOperationException("skill page " + name); }
        string used = "";
        var board = new SkillBoard(x => used = x, () => { });
        await board.Load(() => Task.FromResult<Skill[]?>(null));
        Require(board.rows.Children.Count == 1 && board.state.Contains("更新会话入口"), "older entry");
        await board.Load(() => throw new IOException());
        Require(board.state.Contains("没有连上"), "offline");
        var found = Skill.Parse("""{"k":"skills","items":[{"name":"tidy","about":"合成说明","source":"个人","manual":true},{"name":"kit:deploy","about":"","source":"插件"},{"name":"bad name;x","about":"","source":""}]}""");
        await board.Load(() => Task.FromResult<Skill[]?>(found));
        Require(found.Length == 2 && board.rows.Children.Count == 2, "rows");
        ((DockPanel)((Border)board.rows.Children[1]).Child).Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(used == "/kit:deploy ", "use");
        board.search.Text = "合成";
        Require(board.rows.Children.Count == 1, "search");
    }
#endif
}

public partial class MainWindow
{
    private RuleBoard? rulePage;
    private SkillBoard? skillPage;
    private bool BoardOpen => RuleTab.IsChecked == true || SkillTab.IsChecked == true;

    private void ShowBoard()
    {
        Board.Visibility = BoardOpen ? Visibility.Visible : Visibility.Collapsed;
        if (RuleTab.IsChecked == true)
        {
            bool fresh = Board.Child != rulePage || rulePage == null;
            Board.Child = rulePage ??= new RuleBoard();
            if (fresh) rulePage.Refresh(SessionDesk.AccountKey, $"{DayUser.Text}@{DayHost.Text}", SessionDesk.Projects);
        }
        else if (SkillTab.IsChecked == true)
        {
            if (skillPage != null && Board.Child == skillPage) return;
            Board.Child = skillPage ??= new SkillBoard(UseSkill, LoadSkills);
            LoadSkills();
        }
        else Board.Child = null;
    }

    private void LoadSkills() => _ = skillPage!.Load(async () =>
    {
        using var key = TerminalKey(false);
        return await Task.Run(() => Skill.Load(key, KnownHosts));
    });

    private void UseSkill(string command)
    {
        DailyTab.IsChecked = true;
        if (ShownPane is { } pane) pane.Put(command);
        else
        {
            HomeInput.Text = command + HomeInput.Text;
            FocusHome();
        }
    }

    // The conversation's name and buttons share the window's own top row instead of a second one below it.
    private void ShowHead()
    {
        var head = DailyTab.IsChecked == true ? ShownPane?.Head : null;
        if (HeadHost.Child != head) HeadHost.Child = head;
        bool wide = ActualWidth >= 1100;
        BrandName.Visibility = head == null || wide ? Visibility.Visible : Visibility.Collapsed;
        // Lines the name up with the conversation below.
        Brand.Width = head != null && wide ? SessionDesk.ActualWidth + 60 - 16 : double.NaN;
    }
}

internal sealed partial class TerminalPane
{
    internal DockPanel Head { get; } = new() { VerticalAlignment = VerticalAlignment.Center };

    // In front of what is already typed. Nothing is sent.
    internal void Put(string text)
    {
        input.Text = text + input.Text;
        input.CaretIndex = text.Length;
        FocusComposer();
    }
}
