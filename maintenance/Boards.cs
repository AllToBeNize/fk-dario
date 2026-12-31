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
            state = found == null ? "服务器上的程序正在更新，请稍后点“刷新”。" : found.Length == 0 ? "这个账号还没有安装 skill。官方自带的命令可以在输入框打 / 查看。" : "";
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
        Require(board.rows.Children.Count == 1 && board.state.Contains("正在更新"), "older entry");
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
            if (rulePage != null && Board.Child == rulePage) return;
            Board.Child = rulePage ??= new RuleBoard(AskRule);
            _ = rulePage.Refresh($"{DayUser.Text}@{DayHost.Text}:{DayPort.Text}", SessionDesk.Projects);
        }
        else if (SkillTab.IsChecked == true)
        {
            if (skillPage != null && Board.Child == skillPage) return;
            Board.Child = skillPage ??= new SkillBoard(UseSkill, LoadSkills);
            LoadSkills();
        }
        else Board.Child = null;
    }

    private async Task<RuleFile?> AskRule(string key, string? text, string before)
    {
        using var identity = TerminalKey(false);
        return await Task.Run(() => RuleFile.Ask(identity, KnownHosts, key, text, before));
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
    private void ShowHead() => ShowHead(DailyTab.IsChecked == true ? ShownPane?.Head : null, ActualWidth);

    internal void ShowHead(DockPanel? head, double width)
    {
        if (HeadHost.Child != head) HeadHost.Child = head;
        // A wide list leaves less for the name, so the program's own name gives way first.
        bool wide = width - SessionDesk.ActualWidth >= 880;
        BrandName.Visibility = head == null || wide ? Visibility.Visible : Visibility.Collapsed;
        // "Workstation, read only" says nothing in a conversation. Trouble with the connection still shows.
        StatusName.Visibility = head != null && StatusName.Text.StartsWith("工作机") ? Visibility.Collapsed : Visibility.Visible;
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
