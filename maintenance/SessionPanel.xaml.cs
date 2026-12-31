using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Input;

namespace JustCode;

internal record SessionChoice(int Model, int Effort, int Mode)
{
    internal static readonly string[] Models = ["跟随 CLI", "Sonnet", "Opus", "Haiku"];
    internal static readonly string[] Levels = ["跟随 CLI", "low", "medium", "high", "xhigh", "max"];
    internal static readonly string[] Modes = ["手动确认", "计划模式", "全部允许"];
    internal bool Valid => Model >= 0 && Model < Models.Length && Effort >= 0 && Effort < Levels.Length && Mode is 0 or 1 or 2;

    internal string Start(Guid id, bool resume, bool native)
    {
        if (!Valid || id == Guid.Empty) throw new InvalidDataException();
        string exe = native ? "~/.local/bin/claude" : "claude";
        return $"{exe} {(resume ? "--resume" : "--session-id")} {id:D}" +
            (Model == 0 ? "" : " --model " + Models[Model].ToLowerInvariant()) +
            (Effort == 0 ? "" : " --effort " + Levels[Effort]) +
            " --permission-mode " + (Mode == 2 ? "bypassPermissions" : Mode == 1 ? "plan" : "default") +
            " --tools \"\" --strict-mcp-config";
    }
}

// Folder only groups sessions and sets the default command directory. It never changes the access scope.
// Started is null for entries saved by older versions, where it is unknown.
internal record SessionShortcut(Guid Id, string Label, SessionChoice Choice, string? Folder = null,
    bool? Started = null, DateTimeOffset? Used = null, QuotaShare? Share = null);

// A name for a project that differs from its folder. Shown on this computer only.
internal sealed record ProjectLabel(string Folder, string Name);

// Items are in the order of the list. Folded holds the project folders whose conversations are hidden in the list; an empty text is the group without a project.
internal record SessionBook(SessionChoice Defaults, bool Native, List<SessionShortcut> Items, Guid Current, List<string>? Folded = null,
    List<string>? Projects = null, List<ProjectLabel>? Names = null)
{
    internal const int Limit = 500;
    internal static SessionBook Empty() => new(new(0, 0, 2), true, [], Guid.Empty);

    internal void Validate()
    {
        if (!Defaults.Valid || Items.Count > Limit || Names is { Count: > 2 * Limit } || Names?.Any(x => x is not { Folder.Length: > 0 and <= 260, Name.Length: > 0 and <= 36 } || x.Name.Any(char.IsControl)) == true || Projects is { Count: > 2 * Limit } || Projects?.Any(x => x is not { Length: > 0 and <= 260 } || x.Any(char.IsControl)) == true || Items.Select(x => x.Id).Distinct().Count() != Items.Count ||
            (Current != Guid.Empty && !Items.Any(x => x.Id == Current)) || Items.Any(x => x.Id == Guid.Empty || !x.Choice.Valid ||
                x.Label.Length is < 1 or > 36 || x.Label.Any(char.IsControl) ||
                x.Share is { Valid: false } || (x.Folder != null && (x.Folder.Length is 0 or > 260 || x.Folder.Any(char.IsControl))))) throw new InvalidDataException();
    }
}

// One part of the list: the "projects" title, one project, or the conversations without one. Hidden counts the conversations behind "show more".
public sealed class SessionGroup(string folder)
{
    public string Folder => folder;
    public string Heading { get; init; } = "";
    public string Name { get; init; } = "";
    public string Note { get; init; } = "";
    public bool Recent { get; init; }
    public bool IsProject => folder.Length > 0;
    public bool Folded { get; init; }
    public int Count { get; init; }
    public int Hidden { get; init; }
    public bool Extended { get; init; }
    public bool Active { get; init; }
    public string More => $"展开更多（{Hidden}）";
    public string Hint => (folder.Length == 0 ? "没有放进项目的对话，最近用过的在前" : folder) + (Folded ? "\n点击展开" : "\n点击收起");
}

public sealed record SessionRow(Guid Id, string Label, SessionGroup Group, string Tag, bool Live)
{
    // Shown as a turning ring instead of text.
    public bool Busy => Tag is "● 处理中" or "正在打开…";
    public string Detail => Tag.Length == 0 ? Label : $"{Label} · {Tag}";
}

public sealed class FolderName : IValueConverter
{
    internal static string Of(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return "对话";
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return name.Length == 0 ? folder : name;
    }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => Of(value as string);
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public partial class SessionPanel : UserControl
{
    // Main window only. The remote desktop sidebar has no subscriber and creates entries immediately.
    public event EventHandler? Picked;
    internal Action<bool>? OpenSession;
    private SessionBook book = SessionBook.Empty();
    private bool loading = true, drafting = true;
    private string? store, draftFolder;
    private byte[]? scope;
    private Action<string>? insert;
    private string? linkCode, deviceId;
    private string template = "";
    private Dictionary<Guid, string> live = [];
    public event Action<Guid>? Stopped;
    public event Action<Guid>? Erased;
    private Guid renaming;
    private readonly HoverCard limitsCard;
    private readonly LimitsDetails limitsBody = new();
    internal LimitRings Rings { get; } = new();
    private void ShowLimitsCard(object sender, RoutedEventArgs e) => limitsCard.Open();

    private SessionShortcut? Selected => drafting ? null : book.Items.Find(x => x.Id == book.Current);
    internal Guid CurrentId => Selected?.Id ?? Guid.Empty;
    internal string? CurrentLabel => Selected?.Label;
    internal bool CanResume => Selected is { Started: not false };
    internal string? Folder => Selected is { } item ? item.Folder : draftFolder;
    internal SessionChoice Choice => Selected?.Choice ?? book.Defaults;
    internal IReadOnlyList<string> Folders => (book.Projects ?? []).Concat(book.Items.Select(x => x.Folder).Append(draftFolder).OfType<string>())
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public SessionPanel()
    {
        InitializeComponent();
        Model.ItemsSource = SessionChoice.Models;
        Effort.ItemsSource = SessionChoice.Levels;
        Mode.ItemsSource = SessionChoice.Modes;
        limitsCard = new HoverCard(Limits, System.Windows.Controls.Primitives.PlacementMode.Top, limitsBody) { Text = NoLimits };
        // Numbers that no conversation refreshes any more turn into saved ones, and expire at their reset.
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        clock.Tick += (_, _) => { if (!Synced && DateTimeOffset.Now - LastLimits?.At > TimeSpan.FromSeconds(90)) ShowSaved(DateTimeOffset.Now); };
        Loaded += (_, _) => clock.Start();
        Unloaded += (_, _) => clock.Stop();
        RingsHost.Child = Rings;
        (FiveDot.Fill, WeekDot.Fill) = (LimitRings.Outer, LimitRings.Inner);
        Refresh();
    }

    internal void Bind(string? identity, Action<string>? action, string? directory = null)
    {
        insert = action;
        linkCode = deviceId = draftFolder = null;
        book = SessionBook.Empty();
        store = null;
        scope = null;
        EndRename();
        bool unreadable = false;
        string? limitsBefore = LimitsStore;
        LimitsStore = null;
        if (identity != null)
        {
            scope = SHA256.HashData(Encoding.UTF8.GetBytes("JustCode/CLI/v1/" + identity));
            directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "Shortcuts");
            store = Path.Combine(directory, Convert.ToHexString(scope) + ".dpapi");
            LimitsStore = Path.Combine(directory, Convert.ToHexString(scope) + ".limits.dpapi");
            try
            {
                if (File.Exists(store))
                {
                    var data = ProtectedData.Unprotect(File.ReadAllBytes(store), scope, DataProtectionScope.CurrentUser);
                    var saved = JsonSerializer.Deserialize<SessionBook>(data) ?? throw new InvalidDataException();
                    saved.Validate();
                    book = saved;
                }
            }
            catch
            {
                store = null;
                unreadable = true;
            }
        }
        // Another server or account has its own limits.
        if (LimitsStore != limitsBefore)
        {
            synced = null;
            LastLimits = writtenLimits = LimitsStore == null ? null : SavedLimits.Load(LimitsStore, scope!);
            ShowSaved(DateTimeOffset.Now);
        }
        drafting = Picked != null;
        if (!drafting && book.Items.Count == 0) AddItem("会话 1", null);
        Refresh();
        if (unreadable) Note.Text = "无法读取本机对话列表。仅本次可用，不覆盖原记录。";
    }

    internal void SetLink(string? code, string? device)
    {
        linkCode = code;
        deviceId = device;
        Refresh();
    }

    private const string NoLimits = "收到第一条回复后显示账号用量。";
    private SavedLimits? writtenLimits;
    internal SavedLimits? LastLimits { get; private set; }
    internal string? LimitsStore { get; private set; }

    // Reports arrive every few seconds; the file follows when a number moved, otherwise once a minute.
    internal void KeepLimits(SavedLimits value)
    {
        LastLimits = value;
        if (LimitsStore == null || scope == null || writtenLimits is { } old && old.Five == value.Five && old.Week == value.Week &&
            value.At - old.At < TimeSpan.FromMinutes(1)) return;
        writtenLimits = value;
        value.Store(LimitsStore, scope);
    }

    // While the server answers, its numbers count: they cover every workstation, this one included.
    private DateTimeOffset? synced;
    internal bool Synced => DateTimeOffset.Now - synced < TimeSpan.FromSeconds(20);

    internal void SyncLimits(SavedLimits value, DateTimeOffset now)
    {
        synced = now;
        KeepLimits(value);
        ShowSaved(now);
    }

    internal void ShowSaved(DateTimeOffset now)
    {
        if (LastLimits is not { } saved)
        {
            PaintLimits(new UsageInfo(null, null, null, null, null, null, null, null, null, null), "收到第一条回复后显示。");
            limitsCard.Text = NoLimits;
            return;
        }
        var (five, week) = (saved.FiveDue(now), saved.WeekDue(now));
        var at = saved.At.ToLocalTime();
        PaintLimits(new UsageInfo(five ? null : saved.Five, SavedLimits.Left(saved.FiveReset, now), week ? null : saved.Week,
            SavedLimits.Left(saved.WeekReset, now), null, null, null, null, null, null),
            (Synced ? "各电脑同步 · 更新于 " : "上次更新于 ") + at.ToString(at.Date == now.ToLocalTime().Date ? "HH:mm" : "M月d日 HH:mm") +
            (Synced ? "，以官方 /usage 为准" : "，收到新回复后刷新"), five, week);
    }

    internal void ShowLimits(UsageInfo info) => PaintLimits(info, $"更新于 {DateTime.Now:HH:mm:ss}，以官方 /usage 为准");

    private void PaintLimits(UsageInfo info, string about, bool fiveDue = false, bool weekDue = false)
    {
        static void Show(TextBlock text, System.Windows.Shapes.Ellipse dot, double? used, Brush usual)
        {
            text.Text = used == null ? "—" : $"剩 {LimitRings.Left(used):F0}%";
            text.Foreground = LimitRings.ColorOf(used, BoardParts.Text);
            dot.Fill = LimitRings.ColorOf(used, usual);
        }
        Show(FiveText, FiveDot, info.Five, LimitRings.Outer);
        Show(WeekText, WeekDot, info.Week, LimitRings.Inner);
        Rings.Set(info.Five, info.Week);
        limitsBody.Show(info, about, fiveDue, weekDue);
        static string Line(string name, double? used, string? left, bool due) => due ? $"{name}：已到重置时间，待刷新" :
            used == null ? $"{name}：官方暂未提供" :
            $"{name}：剩余 {LimitRings.Left(used):0.#}%" + (left == null ? "" : $"，约 {left}后重置");
        limitsCard.Text = Line("5 小时", info.Five, info.FiveLeft, fiveDue) + "\n" + Line("本周", info.Week, info.WeekLeft, weekDue) + "\n" + about;
    }

    // Reopens a conversation that has history. Selecting with the keyboard alone does not connect.
    public event EventHandler? Opened;

    // After an update restart: return to the conversation that was open.
    internal void ReopenLast()
    {
        if (book.Items.Find(x => x.Id == book.Current) is not { Started: not false } item) return;
        Pick(item.Id);
        Opened?.Invoke(this, EventArgs.Empty);
    }

    internal QuotaShare? ShareOf(Guid id) => book.Items.Find(x => x.Id == id)?.Share;

    internal void SetShare(Guid id, QuotaShare share)
    {
        int index = book.Items.FindIndex(x => x.Id == id);
        if (index < 0) return;
        var old = book.Items[index].Share;
        book.Items[index] = book.Items[index] with { Share = share };
        // Reports arrive every few seconds; write the file only when a number moved. The list itself does not change.
        if (old != null && old with { At = share.At } == share) return;
        try { Save(); }
        catch { Tell("无法保存本机对话列表，本次仍可使用。"); }
    }

    internal void SetStarted(Guid id, bool started)
    {
        int index = book.Items.FindIndex(x => x.Id == id);
        if (index < 0) return;
        book.Items[index] = book.Items[index] with { Started = started };
        Refresh(true);
    }

    internal void SetChoice(Guid id, SessionChoice choice)
    {
        int index = book.Items.FindIndex(x => x.Id == id);
        if (index < 0 || !choice.Valid) return;
        book.Items[index] = book.Items[index] with { Choice = choice };
        Refresh(true);
    }

    internal string? LabelOf(Guid id) => book.Items.Find(x => x.Id == id)?.Label;
    internal HoverCard LimitsCard => limitsCard;

    // Running conversations and what they are doing. An empty text is a quiet one, shown like any other.
    internal void SetLive(Dictionary<Guid, string> states)
    {
        if (states.Count == live.Count && states.All(x => live.TryGetValue(x.Key, out var old) && old == x.Value)) return;
        live = states;
        ShowRows();
    }

    private static bool Unnamed(string label) => System.Text.RegularExpressions.Regex.IsMatch(label, @"^(会话 \d+|新对话|图片对话)$");

    // Older entries only have a number. The official title of the conversation replaces it, never a chosen name.
    internal void SuggestTitle(Guid id, string title)
    {
        int index = book.Items.FindIndex(x => x.Id == id);
        if (index < 0 || renaming == id || !Unnamed(book.Items[index].Label)) return;
        book.Items[index] = book.Items[index] with { Label = TitleFrom(title) };
        Refresh(true);
        Named?.Invoke(id, book.Items[index].Label);
    }

    internal event Action<Guid, string>? Named;

    private void Save()
    {
        if (store == null) return;
        book.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(store)!);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(book),scope,DataProtectionScope.CurrentUser);
        var temp = store + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, data); File.Move(temp,store,true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string When(DateTimeOffset? used)
    {
        if (used is not { } time) return "";
        var age = DateTimeOffset.Now - time;
        return age.TotalMinutes < 1 ? "刚刚" : age.TotalHours < 1 ? $"{(int)age.TotalMinutes} 分钟" :
            age.TotalDays < 1 ? $"{(int)age.TotalHours} 小时" : age.TotalDays < 7 ? $"{(int)age.TotalDays} 天" :
            time.LocalDateTime.ToString("M月d日");
    }

    private const int FirstRows = 5, MoreRows = 10;
    private readonly Dictionary<string, int> shownMore = new(StringComparer.OrdinalIgnoreCase);

    private bool IsFolded(string folder) => book.Folded?.Contains(folder, StringComparer.OrdinalIgnoreCase) == true;

    internal void SetFolded(string folder, bool folded)
    {
        if (IsFolded(folder) == folded) return;
        var others = (book.Folded ?? []).Where(x => !x.Equals(folder, StringComparison.OrdinalIgnoreCase) &&
            (x.Length == 0 || book.Projects?.Contains(x, StringComparer.OrdinalIgnoreCase) == true));
        book = book with { Folded = folded ? [.. others, folder] : [.. others] };
        Refresh(true);
    }

    private void FoldGroup(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SessionGroup group } && Search.Text.Trim().Length == 0) SetFolded(group.Folder, !group.Folded);
    }

    // A project stays in the list after its last conversation is gone, until the user removes it.
    private void KeepProjects()
    {
        var all = (book.Projects ?? []).Concat(book.Items.Select(x => x.Folder).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (all.Count != (book.Projects?.Count ?? 0)) book = book with { Projects = all };
    }

    private void AddProject(object sender, RoutedEventArgs e)
    {
        if (ChooseFolder(Window.GetWindow(this)) is { } folder) AddProject(folder);
    }

    internal void AddProject(string folder)
    {
        if (book.Projects?.Contains(folder, StringComparer.OrdinalIgnoreCase) != true) book = book with { Projects = [folder, .. book.Projects ?? []] };
        SetFolded(folder, false);
        Refresh(true);
    }

    private void RemoveProject(string folder)
    {
        bool used = book.Items.Any(x => folder.Equals(x.Folder, StringComparison.OrdinalIgnoreCase));
        if (used && !Floating.Ask(Window.GetWindow(this), $"移除项目「{ProjectName(folder)}」？\n里面的对话会移到「最近对话」，不再默认使用这个文件夹。文件夹本身和对话记录都不会删除。", "移除项目", "移除")) return;
        DropProject(folder);
    }

    internal void DropProject(string folder)
    {
        for (int i = 0; i < book.Items.Count; i++)
            if (folder.Equals(book.Items[i].Folder, StringComparison.OrdinalIgnoreCase)) book.Items[i] = book.Items[i] with { Folder = null };
        book = book with { Projects = (book.Projects ?? []).Where(x => !x.Equals(folder, StringComparison.OrdinalIgnoreCase)).ToList() };
        bool chosen = drafting && folder.Equals(draftFolder, StringComparison.OrdinalIgnoreCase);
        if (chosen) draftFolder = null;
        Refresh(true);
        if (chosen) Picked?.Invoke(this, EventArgs.Empty);
    }

    private static void OpenProject(string place, Action<string> tell)
    {
        if (!Directory.Exists(place)) { tell("找不到这个项目文件夹。"); return; }
        var start = new System.Diagnostics.ProcessStartInfo("explorer.exe");
        start.ArgumentList.Add(place);
        System.Diagnostics.Process.Start(start)?.Dispose();
    }

    private void ProjectMenu(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SessionGroup group } button) ShowProjectMenu(group.Folder, button);
    }

    private void ShowProjectMenu(string folder, Button? button)
    {
        var menu = new ContextMenu { PlacementTarget = button ?? (UIElement)Sessions, Placement = button == null ?
            System.Windows.Controls.Primitives.PlacementMode.MousePoint : System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Option(string text, Action run)
        {
            var option = new MenuItem { Header = text };
            option.Click += (_, _) => run();
            menu.Items.Add(option);
        }
        if (Picked != null) Option("新建对话", () => Draft(folder));
        Option("重命名", () => BeginProjectName(folder));
        Option("在资源管理器中打开", () => OpenProject(folder, Tell));
        menu.Items.Add(new Separator());
        Option("移除项目", () => RemoveProject(folder));
        menu.IsOpen = true;
    }

    // The same as in the menu: for good when the server has records, otherwise only the entry.
    private void DeleteRow(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: SessionRow row } || book.Items.Find(x => x.Id == row.Id) is not { } item) return;
        if (Erased != null) Erased.Invoke(item.Id);
        else if (live.ContainsKey(item.Id)) Tell("对话正在运行，请先右键停止运行。");
        else Remove(item);
    }

    private void ShowMoreRows(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SessionGroup group }) return;
        shownMore[group.Folder] = shownMore.GetValueOrDefault(group.Folder, FirstRows) + MoreRows;
        ShowRows();
    }

    private void ShowFewerRows(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SessionGroup group }) return;
        shownMore.Remove(group.Folder);
        ShowRows();
    }

    private void ShowRows()
    {
        // The list must not be rebuilt under the mouse; it catches up when the drag ends.
        if (dragging) { stale = true; return; }
        bool before = loading;
        loading = true;
        string query = Search.Text.Trim();
        var found = book.Items.Where(x => query.Length == 0 || x.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            ProjectName(x.Folder).Contains(query, StringComparison.CurrentCultureIgnoreCase));
        var rows = new List<SessionRow>();
        var hits = found.ToLookup(x => x.Folder ?? "", StringComparer.OrdinalIgnoreCase);
        var projects = (book.Projects ?? []).Where(x => query.Length == 0 || hits.Contains(x)).ToList();
        // The titles are always there, also while nothing is under them yet.
        var parts = new List<SessionGroup> { new("") { Heading = "项目", Note = projects.Count > 0 ? "" : query.Length > 0 ? "没有匹配的项目对话" : "还没有项目，点 ＋ 选一个文件夹" } };
        foreach (string folder in projects.Append(""))
        {
            var all = hits[folder].ToList();
            int limit = query.Length > 0 ? int.MaxValue : shownMore.GetValueOrDefault(folder, FirstRows);
            // The open conversation and those with something going on are never hidden behind "show more".
            var shown = all.Where((x, i) => i < limit || x.Id == CurrentId || live.GetValueOrDefault(x.Id) is { Length: > 0 }).ToList();
            var group = new SessionGroup(folder)
            {
                Heading = folder.Length == 0 ? "最近对话" : "", Name = folder.Length == 0 ? "" : ProjectName(folder), Recent = folder.Length == 0,
                Note = all.Count > 0 ? "" : query.Length > 0 ? "没有匹配的对话" : "还没有对话",
                Folded = query.Length == 0 && IsFolded(folder), Count = all.Count, Hidden = all.Count - shown.Count,
                Extended = query.Length == 0 && limit > FirstRows && all.Count > FirstRows, Active = all.Any(x => live.GetValueOrDefault(x.Id) is { Length: > 0 })
            };
            parts.Add(group);
            rows.AddRange(shown.Select(x => new SessionRow(x.Id, x.Label, group, live.GetValueOrDefault(x.Id) is { Length: > 0 } state ? state : When(x.Used),
                live.GetValueOrDefault(x.Id) is { Length: > 0 })));
        }
        var view = new ListCollectionView(rows);
        var grouping = new PropertyGroupDescription(nameof(SessionRow.Group));
        foreach (var part in parts) grouping.GroupNames.Add(part);
        view.GroupDescriptions.Add(grouping);
        Sessions.ItemsSource = view;
        Sessions.SelectedItem = rows.Find(x => x.Id == CurrentId);
        if (Sessions.SelectedItem is SessionRow { Group.Folded: false } chosen) Sessions.ScrollIntoView(chosen);
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        loading = before;
    }

    private void Refresh(bool save = false)
    {
        loading = true;
        KeepProjects();
        ShowRows();
        if (renaming == Guid.Empty && namingProject == null) TitleEdit.Text = CurrentLabel ?? "";
        Model.SelectedIndex = Choice.Model;
        Effort.SelectedIndex = Choice.Effort;
        Mode.SelectedIndex = Choice.Mode;
        Native.IsChecked = book.Native;
        AddSession.IsEnabled = book.Items.Count < SessionBook.Limit;
        Limits.Visibility = AddHint.Visibility = Picked == null ? Visibility.Collapsed : Visibility.Visible;
        Commands.Visibility = insert == null ? Visibility.Collapsed : Visibility.Visible;
        DefaultLabel.Text = "新对话默认  ·  " + SessionChoice.Models[book.Defaults.Model] + "  /  " +
            SessionChoice.Levels[book.Defaults.Effort] + "  /  " + SessionChoice.Modes[book.Defaults.Mode];
        Insert.Content = insert == null ? "选中命令文本" : "填入远程输入框，不回车";
        loading = false;
        Preview.Text = template = "";
        Insert.IsEnabled = false;
        Insert.Visibility = Preview.Visibility = Visibility.Collapsed;
        Tell(store == null ? "临时列表，核对服务器后可保存。" : insert == null ? "" : "偏好保存在本机。实际模型、强度和权限以官方界面为准。");
        if (save)
            try { Save(); }
            catch { Tell("无法保存本机对话列表，本次仍可使用。"); }
    }

    private void Tell(string text)
    {
        Note.Text = text;
        Note.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddItem(string label, string? folder)
    {
        var item = new SessionShortcut(Guid.NewGuid(), label, book.Defaults, folder, false, DateTimeOffset.Now);
        book.Items.Insert(0, item);
        book = book with { Current = item.Id };
        drafting = false;
    }

    // A session is recorded only once there is something to start.
    internal void Create(string label, string? folder)
    {
        if (book.Items.Count >= SessionBook.Limit) throw new SetupException("对话列表已满，请先移除不需要的记录。");
        AddItem(label, folder);
        SetFolded(folder ?? "", false);
        Refresh(true);
    }

    internal void Discard(Guid id)
    {
        if (book.Items.RemoveAll(x => x.Id == id) == 0) return;
        if (Picked != null) ChatCache.Delete(id);
        if (book.Current == id)
        {
            book = book with { Current = book.Items.FirstOrDefault()?.Id ?? Guid.Empty };
            drafting = true;
        }
        Refresh(true);
    }

    internal void MarkUsed(Guid id, string? text = null)
    {
        int index = book.Items.FindIndex(x => x.Id == id);
        if (index < 0) return;
        var item = book.Items[index] with { Started = true, Used = DateTimeOffset.Now };
        // The first message names a conversation that was opened without one.
        bool named = book.Items[index].Started == false && Unnamed(item.Label) && !string.IsNullOrWhiteSpace(text) && text[0] != '/';
        if (named) item = item with { Label = TitleFrom(text!) };
        book.Items.RemoveAt(index);
        book.Items.Insert(0, item);
        Refresh(true);
        if (named) Named?.Invoke(id, item.Label);
    }

    // A new result brings a conversation back to the top of its group, like a new message does.
    internal void Bump(Guid id)
    {
        if (book.Items.Find(x => x.Id == id) is not { } item) return;
        book.Items.Remove(item);
        book.Items.Insert(0, item with { Used = DateTimeOffset.Now });
        ShowRows();
        try { Save(); }
        catch { Tell("无法保存本机对话列表，本次仍可使用。"); }
    }

    internal static string TitleFrom(string message)
    {
        // The user's own words name the conversation; a quote only when there is nothing else.
        var lines = message.Split('\n').Select(x => x.Trim()).Where(x => x.Trim('>', ' ').Length > 0).ToArray();
        string line = lines.FirstOrDefault(x => x[0] != '>') ?? lines.FirstOrDefault()?.TrimStart('>', ' ') ?? "";
        line = new string(line.Where(c => !char.IsControl(c)).ToArray());
        if (line.Length > 30) line = line[..(char.IsHighSurrogate(line[28]) ? 28 : 29)] + "…";
        return line.Length == 0 ? "图片对话" : line;
    }

    internal void Draft(string? folder)
    {
        drafting = true;
        draftFolder = folder;
        Refresh();
        Picked?.Invoke(this, EventArgs.Empty);
    }

    internal void SetFolder(string? folder)
    {
        if (!drafting) return;
        draftFolder = folder;
    }

    internal void Pick(Guid id)
    {
        if (!book.Items.Any(x => x.Id == id)) return;
        book = book with { Current = id };
        drafting = false;
        Refresh(true);
        Picked?.Invoke(this, EventArgs.Empty);
    }

    internal void FocusSearch()
    {
        Search.Focus();
        Search.SelectAll();
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        if (Picked != null) StartNew();
        else if (book.Items.Count < SessionBook.Limit) { AddItem($"会话 {book.Items.Count + 1}", null); Refresh(true); }
    }

    internal void StartNew() => Draft(Folder);

    private void AddInGroup(object sender, RoutedEventArgs e)
    {
        string? folder = ((Button)sender).Tag is string { Length: > 0 } value ? value : null;
        if (Picked != null) Draft(folder);
        else if (book.Items.Count < SessionBook.Limit) { AddItem($"会话 {book.Items.Count + 1}", folder); Refresh(true); }
    }

    private void Filter(object sender, TextChangedEventArgs e) { if (!loading) ShowRows(); }

    private void ShowMenu(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: SessionRow row } button) ShowMenu(row, button);
    }

    // A right click opens the menu without switching to that conversation.
    private void RowRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: CollectionViewGroup { Name: SessionGroup { IsProject: true } group } })
        {
            e.Handled = true;
            ShowProjectMenu(group.Folder, null);
            return;
        }
        if (e.OriginalSource is not FrameworkElement { DataContext: SessionRow row }) return;
        e.Handled = true;
        ShowMenu(row, null);
    }

    private void ShowMenu(SessionRow row, Button? button)
    {
        if (book.Items.Find(x => x.Id == row.Id) is not { } item) return;
        var menu = new ContextMenu { PlacementTarget = button ?? (UIElement)Sessions, Placement = button == null ?
            System.Windows.Controls.Primitives.PlacementMode.MousePoint : System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Option(string text, Action run, bool enabled = true)
        {
            var option = new MenuItem { Header = text, IsEnabled = enabled };
            option.Click += (_, _) => run();
            menu.Items.Add(option);
        }
        if (Picked != null)
        {
            Option("打开", () => { Pick(item.Id); Opened?.Invoke(this, EventArgs.Empty); });
            Option(item.Folder == null ? "新对话" : "在这个项目中新建对话", () => Draft(item.Folder));
            menu.Items.Add(new Separator());
        }
        Option("重命名", () => BeginRename(item));
        Option("复制名称", () => { try { Clipboard.SetText(item.Label); } catch { Tell("剪贴板正被占用，请重试。"); } });
        Option("移到项目…", () => { if (ChooseFolder(Window.GetWindow(this)) is { } folder) Move(item.Id, folder); });
        if (item.Folder is { } place)
        {
            Option("移出项目", () => Move(item.Id, null));
            Option("在资源管理器中打开项目", () => OpenProject(place, Tell));
        }
        menu.Items.Add(new Separator());
        bool running = live.ContainsKey(item.Id);
        if (running) Option("停止运行", () => Stopped?.Invoke(item.Id));
        Option(running ? "从列表移除（先停止运行）" : "从列表移除", () => Remove(item), !running);
        if (Erased != null) Option("彻底删除…", () => Erased?.Invoke(item.Id));
        menu.IsOpen = true;
    }

    internal static string? ChooseFolder(Window? owner)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "选择项目文件夹", AddToRecent = false };
        if (dialog.ShowDialog(owner) != true) return null;
        try { return LocalExcerpt.DirectoryPath(LocalExcerpt.WorkstationScope, dialog.FolderName); }
        catch (SetupException ex)
        {
            Floating.Tell(owner, ex.Message, "无法使用这个文件夹");
            return null;
        }
    }

    private void Move(Guid id, string? folder)
    {
        Arrange(id, folder ?? "");
    }

    private string? namingProject;

    private void BeginProjectName(string folder)
    {
        renaming = Guid.Empty;
        namingProject = folder;
        TitleEdit.Text = ProjectName(folder);
        RenameBox.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => { TitleEdit.Focus(); TitleEdit.SelectAll(); });
    }

    private void BeginRename(SessionShortcut item)
    {
        namingProject = null;
        renaming = item.Id;
        TitleEdit.Text = item.Label;
        RenameBox.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => { TitleEdit.Focus(); TitleEdit.SelectAll(); });
    }

    private void EndRename()
    {
        renaming = Guid.Empty;
        namingProject = null;
        RenameBox.Visibility = Visibility.Collapsed;
    }

    private void CancelRename(object sender, RoutedEventArgs e) => EndRename();

    private void RenameKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; EndRename(); }
        else if (e.Key == Key.Enter) { e.Handled = true; Rename(sender, e); }
    }

    private void Rename(object sender, RoutedEventArgs e)
    {
        var label = TitleEdit.Text.Trim();
        if (namingProject is { } project)
        {
            EndRename();
            NameProject(project, label);
            return;
        }
        if (label.Length == 0 || label.Any(char.IsControl)) { Tell("请输入对话名称。"); return; }
        var id = renaming == Guid.Empty ? CurrentId : renaming;
        int index = book.Items.FindIndex(x => x.Id == id);
        EndRename();
        if (index < 0) return;
        book.Items[index] = book.Items[index] with { Label = label };
        Refresh(true);
        if (id == CurrentId) Picked?.Invoke(this, EventArgs.Empty);
    }

    private void Remove(SessionShortcut item)
    {
        if (!Floating.Ask(Window.GetWindow(this),$"从列表移除「{item.Label}」？\n服务器上的历史会保留，但这里不再显示，本机保存的记录会删除。",
            "移除对话", "移除")) return;
        DropEntry(item.Id);
    }

    internal void DropEntry(Guid id)
    {
        bool current = id == CurrentId;
        EndRename();
        Discard(id);
        if (!current) return;
        if (Picked != null) Picked.Invoke(this, EventArgs.Empty);
        else
        {
            drafting = false;
            if (book.Items.Count == 0) AddItem("会话 1", null);
            Refresh(true);
        }
    }

    private void SelectSession(object sender, SelectionChangedEventArgs e)
    {
        if (loading || Sessions.SelectedItem is not SessionRow row || row.Id == CurrentId) return;
        Pick(row.Id);
    }

    private void SessionKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.OriginalSource is not ListBoxItem || CurrentId == Guid.Empty) return;
        e.Handled = true;
        Picked?.Invoke(this, EventArgs.Empty);
        Opened?.Invoke(this, EventArgs.Empty);
    }

    internal void SetChoice(SessionChoice choice)
    {
        if (!choice.Valid || choice == Choice) return;
        if (Selected is { } item) book.Items[book.Items.IndexOf(item)] = item with { Choice = choice };
        else book = book with { Defaults = choice };
        Refresh(true);
    }

    private void ChangeSetting(object sender, SelectionChangedEventArgs e)
    {
        if (!loading) SetChoice(new SessionChoice(Model.SelectedIndex, Effort.SelectedIndex, Mode.SelectedIndex));
    }

    private void ChangePath(object sender, RoutedEventArgs e)
    {
        book = book with { Native = Native.IsChecked == true };
        Refresh(true);
    }

    private void SaveDefaults(object sender, RoutedEventArgs e)
    {
        book = book with { Defaults = Choice };
        Refresh(true);
    }

    internal string LaunchRequest(string project, bool resume, string? link)
    {
        if (store == null) throw new SetupException("请先在设置中核对服务器指纹和工作账户。");
        if (Selected == null) Create("新对话", draftFolder);
        Save();
        var choice = Choice;
        var request = JsonSerializer.SerializeToNode(new {
            project, id = CurrentId, resume, link,
            mode = choice.Mode == 1 ? "plan" : choice.Mode == 2 ? "allpass" : "default",
            model = choice.Model == 0 ? null : SessionChoice.Models[choice.Model].ToLowerInvariant(),
            effort = choice.Effort == 0 ? null : SessionChoice.Levels[choice.Effort]
        })!;
        if (Folder is { } own) request["rule"] = RuleFile.Key(own);
        return request.ToJsonString();
    }

    internal IEnumerable<(string Folder, string Name)> Projects => (book.Projects ?? []).Select(x => (x, ProjectName(x)));

    internal SessionShortcut? Find(Guid id) => book.Items.Find(x => x.Id == id);

    // Only returns to a conversation that is still running. The server starts nothing for this request.
    internal static string JoinRequest(string project, SessionShortcut item) => JsonSerializer.Serialize(new
    {
        project, id = item.Id, resume = true, link = (string?)null, mode = "default", model = (string?)null, effort = (string?)null, join = true
    });

    private void PrepareLaunch(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        if (store != null)
        {
            try { Save(); }
            catch { Tell("无法保存对话列表，请检查本机存储后重试。"); return; }
        }
        var resume = ((Button)sender).Tag as string == "resume";
        var line = Choice.Start(CurrentId, resume, book.Native);
        if (linkCode != null && deviceId != null)
            ShowTemplate($"JUSTCODE_SESSION={linkCode} {line} --mcp-config /etc/justcode/{deviceId}.json",
                "仅限本次回连，需预置 MCP 配置。请在服务器空白终端核对后手动启动。");
        else ShowTemplate(line, "仅用于服务器的空白 Shell 提示符。请确认目标、参数和费用，手动回车。此方式不加载工作机工具。");
    }

    private void Selector(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is string value && value is "/model" or "/effort" or "/resume")
            ShowTemplate(value, "仅用于官方 Claude Code 空白输入框。请手动回车，并在官方选择器中确认。");
    }

    private void ShowTemplate(string value, string hint)
    {
        Insert.Visibility = Preview.Visibility = Visibility.Visible;
        Preview.Text = template = value;
        Tell(hint);
        Insert.IsEnabled = true;
        Dispatcher.BeginInvoke(() => { if (Insert.IsVisible) Insert.BringIntoView(); });
    }

    private void InsertTemplate(object sender, RoutedEventArgs e)
    {
        if (template == "" || Preview.Text != template) return;
        if (insert == null) { Preview.Focus(); Preview.SelectAll(); return; }
        insert(template);
        Insert.IsEnabled = false;
        Tell("请在远程画面核对输入。未自动回车，未验证生效。");
    }
}
