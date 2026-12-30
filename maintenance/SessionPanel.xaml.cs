using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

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

internal record SessionShortcut(Guid Id, string Label, SessionChoice Choice)
{
    public string Summary => $"{SessionChoice.Models[Choice.Model]}  ·  {Id.ToString("N")[..8]}";
}

internal record SessionBook(SessionChoice Defaults, bool Native, List<SessionShortcut> Items, Guid Current)
{
    internal static SessionBook Empty()
    {
        var item = new SessionShortcut(Guid.NewGuid(), "会话 1", new(0,0,2));
        return new(item.Choice, true, [item], item.Id);
    }

    internal void Validate()
    {
        if (!Defaults.Valid || Items.Count is < 1 or > 64 || Items.Select(x => x.Id).Distinct().Count() != Items.Count ||
            !Items.Any(x => x.Id == Current) || Items.Any(x => x.Id == Guid.Empty || !x.Choice.Valid ||
                x.Label.Length is < 1 or > 36 || x.Label.Any(char.IsControl))) throw new InvalidDataException();
    }
}

public partial class SessionPanel : UserControl
{
    internal Action<bool>? OpenSession;
    private SessionBook book = SessionBook.Empty();
    private bool loading = true;
    private string? store;
    private byte[]? scope;
    private Action<string>? insert;
    private string? linkCode, deviceId;
    private string template = "";
    private SessionShortcut Selected => book.Items.Single(x => x.Id == book.Current);

    public SessionPanel()
    {
        InitializeComponent();
        Model.ItemsSource = SessionChoice.Models;
        Effort.ItemsSource = SessionChoice.Levels;
        Mode.ItemsSource = SessionChoice.Modes;
        Refresh();
    }

    internal void Bind(string? identity, Action<string>? action, string? directory = null)
    {
        insert = action;
        linkCode = deviceId = null;
        book = SessionBook.Empty();
        store = null;
        scope = null;
        if (identity != null)
        {
            scope = SHA256.HashData(Encoding.UTF8.GetBytes("JustCode/CLI/v1/" + identity));
            directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "Shortcuts");
            store = Path.Combine(directory, Convert.ToHexString(scope) + ".dpapi");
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
                Refresh();
                Note.Text = "无法读取本机快捷方式。仅本次可用，不覆盖原记录。";
                return;
            }
        }
        Refresh();
    }

    internal void SetLink(string? code, string? device)
    {
        linkCode = code;
        deviceId = device;
        Refresh();
    }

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

    private void Refresh(bool save = false)
    {
        loading = true;
        Sessions.ItemsSource = book.Items;
        Sessions.Items.Refresh();
        Sessions.SelectedItem = Selected;
        Sessions.ScrollIntoView(Selected);
        TitleEdit.Text = Selected.Label;
        Model.SelectedIndex = Selected.Choice.Model;
        Effort.SelectedIndex = Selected.Choice.Effort;
        Mode.SelectedIndex = Selected.Choice.Mode;
        Native.IsChecked = book.Native;
        AddSession.IsEnabled = book.Items.Count < 64;
        DefaultLabel.Text = "新会话默认  ·  " + SessionChoice.Models[book.Defaults.Model] + "  /  " +
            SessionChoice.Levels[book.Defaults.Effort] + "  /  " + SessionChoice.Modes[book.Defaults.Mode];
        Insert.Content = insert == null ? "选中命令文本" : "填入远程输入框，不回车";
        loading = false;
        Preview.Text = template = "";
        Insert.IsEnabled = false;
        Insert.Visibility = Preview.Visibility = Visibility.Collapsed;
        Note.Text = (store == null ? "临时偏好，选择已验证的项目后可保存。" : "偏好保存在本机。") +
                    "实际模型、强度和权限以官方界面为准。";
        if (save)
            try { Save(); }
            catch { Note.Text = "无法保存本机偏好，本次仍可使用。"; }
    }

    private void Add(object sender, RoutedEventArgs e) => AddShortcut(true);

    internal void StartNew() => AddShortcut(true);

    private void AddShortcut(bool start)
    {
        if (book.Items.Count >= 64) return;
        var item = new SessionShortcut(Guid.NewGuid(), $"会话 {book.Items.Count + 1}", book.Defaults);
        book.Items.Insert(0, item);
        book = book with { Current = item.Id };
        Refresh(true);
        if (start) OpenSession?.Invoke(false);
    }

    private void OpenSelectedClick(object sender, RoutedEventArgs e) => OpenSession?.Invoke(true);

    private void Rename(object sender, RoutedEventArgs e)
    {
        var label = TitleEdit.Text.Trim();
        if (label.Length == 0 || label.Any(char.IsControl)) { Note.Text = "请输入本机显示名称。"; return; }
        book.Items[book.Items.IndexOf(Selected)] = Selected with { Label = label };
        Refresh(true);
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this),"仅移除本机快捷方式，保留服务器会话。继续吗？",
            "移除快捷方式", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        book.Items.Remove(Selected);
        if (book.Items.Count == 0) AddShortcut(false);
        else { book = book with { Current = book.Items[0].Id }; Refresh(true); }
    }

    private void SelectSession(object sender, SelectionChangedEventArgs e)
    {
        if (loading || Sessions.SelectedItem is not SessionShortcut item || item.Id == book.Current) return;
        book = book with { Current = item.Id };
        Refresh(true);
    }

    private void ChangeSetting(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var choice = new SessionChoice(Model.SelectedIndex, Effort.SelectedIndex, Mode.SelectedIndex);
        if (!choice.Valid) return;
        book.Items[book.Items.IndexOf(Selected)] = Selected with { Choice = choice };
        Refresh(true);
    }

    private void ChangePath(object sender, RoutedEventArgs e)
    {
        book = book with { Native = Native.IsChecked == true };
        Refresh(true);
    }

    private void SaveDefaults(object sender, RoutedEventArgs e)
    {
        book = book with { Defaults = Selected.Choice };
        Refresh(true);
    }

    internal string LaunchRequest(string project, bool resume, string? link)
    {
        if (store == null) throw new SetupException("请先核对服务器指纹并选择项目。");
        Save();
        var choice = Selected.Choice;
        return JsonSerializer.Serialize(new {
            project, id = Selected.Id, resume, link,
            mode = choice.Mode == 1 ? "plan" : choice.Mode == 2 ? "allpass" : "default",
            model = choice.Model == 0 ? null : SessionChoice.Models[choice.Model].ToLowerInvariant(),
            effort = choice.Effort == 0 ? null : SessionChoice.Levels[choice.Effort]
        });
    }

    private void PrepareLaunch(object sender, RoutedEventArgs e)
    {
        if (store != null)
        {
            try { Save(); }
            catch { Note.Text = "无法保存快捷方式，请检查本机存储后重试。"; return; }
        }
        var resume = ((Button)sender).Tag as string == "resume";
        var line = Selected.Choice.Start(Selected.Id, resume, book.Native);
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
        Note.Text = hint;
        Insert.IsEnabled = true;
        Dispatcher.BeginInvoke(() => { if (Insert.IsVisible) Note.BringIntoView(); });
    }

    private void InsertTemplate(object sender, RoutedEventArgs e)
    {
        if (template == "" || Preview.Text != template) return;
        if (insert == null) { Preview.Focus(); Preview.SelectAll(); return; }
        insert(template);
        Insert.IsEnabled = false;
        Note.Text = "请在远程画面核对输入。未自动回车，未验证生效。";
    }
}
