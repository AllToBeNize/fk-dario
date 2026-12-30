using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace JustCode;

public partial class MainWindow
{
    private readonly TextBox User = new() { Text = "justcode", MaxLength = 31 };
    private readonly ComboBox Zone = Picker();
    private readonly ComboBox LocaleBox = Picker();
    private readonly ComboBox InputBox = Picker();
    private readonly Dictionary<string, ItemRow> rows = [];
    private JsonElement actual;
    private bool updating;
    private bool needsCheck;
    private string? lastError;

    private sealed record ItemRow(string Name, Ellipse Dot, TextBlock Status, TextBlock Detail, Button Action)
    {
        public bool Ready { get; set; }
    }

    private static ComboBox Picker() => new()
    {
        DisplayMemberPath = "Value", SelectedValuePath = "Key",
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private static Grid Line(double height)
    {
        var grid = new Grid { MinHeight = height, Margin = new Thickness(15,0,15,0) };
        foreach (var width in new[] { new GridLength(111), new GridLength(1, GridUnitType.Star),
                                        new GridLength(155), new GridLength(86) })
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    private static void Cell(Grid row, int column, FrameworkElement element)
    {
        Grid.SetColumn(element, column);
        row.Children.Add(element);
    }

    private void AddItem(string key, string name, FrameworkElement control)
    {
        var line = Line(52);
        Cell(line, 0, Label(name, Ink, 14, true));
        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(0,5,16,5);
        Cell(line, 1, control);
        var status = Label("", Ink, 13, true);
        var detail = Label("", Muted, 12);
        detail.Margin = new Thickness(0,2,0,0);
        detail.TextTrimming = TextTrimming.CharacterEllipsis;
        detail.TextWrapping = TextWrapping.NoWrap;
        var dot = new Ellipse { Width = 7, Height = 7, Margin = new Thickness(0,6,7,0),
                                VerticalAlignment = VerticalAlignment.Top };
        var info = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,5,8,5) };
        info.Children.Add(dot);
        var labels = new StackPanel();
        labels.Children.Add(status);
        labels.Children.Add(detail);
        info.Children.Add(labels);
        Cell(line, 2, info);
        var button = new Button { Tag = key, VerticalAlignment = VerticalAlignment.Center,
                                  Padding = new Thickness(5,8,5,8), FontSize = 13, FontWeight = FontWeights.SemiBold };
        button.Click += RunItem;
        Cell(line, 3, button);
        rows.Add(key, new ItemRow(name, dot, status, detail, button));
        System.Windows.Automation.AutomationProperties.SetName(control, name);
        var list = key is "account" or "zone" or "locale" or "claude" ? InstallList : ExtrasList;
        list.Children.Add(new Border { BorderBrush = ColorOf("#353B44"),
            BorderThickness = new Thickness(0,1,0,0), Child = line });
    }

    private void BuildList()
    {
        var header = Line(36);
        Cell(header, 0, Label("配置项目", Muted, 12));
        Cell(header, 1, Label("目标设置", Muted, 12));
        Cell(header, 2, Label("VPS 当前状态", Muted, 12));
        var title = Label("操作", Muted, 12);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        Cell(header, 3, title);
        InstallList.Children.Add(new Border { Background = ColorOf("#252931"), CornerRadius = new CornerRadius(10,10,0,0), Child = header });
        AddItem("account", "工作账户", User);
        AddItem("zone", "系统时区", Zone);
        AddItem("locale", "系统语言", LocaleBox);
        AddItem("input", "输入法与键盘", InputBox);
        AddItem("git", "Git", Label("版本控制", Muted, 13));
        AddItem("tmux", "tmux", Label("终端会话管理", Muted, 13));
        AddItem("desktop", "XFCE", Label("图形桌面组件", Muted, 13));
        AddItem("chrome", "Chrome", Label("Google 官方稳定版", Muted, 13));
        AddItem("claude", "Claude Code", Label("官方稳定版 · APT", Muted, 13));
        rows.Add("screen", new ItemRow("远程桌面组件", ScreenDot, ScreenStatus, ScreenVersion, InstallScreen));
        User.TextChanged += SelectionEdited;
        Zone.SelectionChanged += SelectionEdited;
        LocaleBox.SelectionChanged += SelectionEdited;
        InputBox.SelectionChanged += SelectionEdited;
    }

    private void SelectionEdited(object sender, RoutedEventArgs e)
    {
        if (updating || busy || actual.ValueKind != JsonValueKind.Object) return;
        if (sender == User)
        {
            testedSource = "";
            BindAddress.IsEnabled = false;
            ResetLink();
            ShowOverview(actual);
        }
        UpdateRows();
    }

    private void Paint(string key, string status, string detail, string action, bool ready = false, bool enabled = true)
    {
        var row = rows[key];
        row.Ready = ready;
        bool error = lastError == key;
        row.Status.Text = error ? "操作未完成" : needsCheck ? "待复查" : status;
        row.Detail.Text = detail;
        row.Detail.ToolTip = detail;
        row.Detail.Visibility = detail == "" ? Visibility.Collapsed : Visibility.Visible;
        row.Dot.Fill = row.Status.Foreground = error ? Red : needsCheck ? Amber : ready ? Green : enabled ? Ink : Muted;
        if (!ready && !error && !needsCheck) row.Dot.Fill = ColorOf(enabled ? "#F0C47A" : "#9EA9B5");
        bool check = ready || needsCheck || action == "检测";
        row.Action.Content = check ? (action == "检测" ? "检测" : "复查") : action;
        row.Action.IsEnabled = needsCheck || (enabled && (check || permitted));
        row.Action.Background = check ? ColorOf("#303640") : ColorOf("#324968");
        row.Action.Foreground = check ? Ink : ColorOf("#CDE2FF");
        row.Action.ToolTip = check ? $"读取 VPS 上的{row.Name}状态" :
            !permitted ? "需要 root 或免密 sudo" : $"{action} · {row.Name}";
        System.Windows.Automation.AutomationProperties.SetName(row.Action, row.Action.Content + " " + row.Name);
    }

    private static bool Flag(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    private string Choice(string key) => (key switch
    {
        "zone" => Zone.SelectedValue,
        "locale" => LocaleBox.SelectedValue,
        "input" => InputBox.SelectedValue,
        _ => ""
    }) as string ?? "";

    private void UpdateRows()
    {
        var data = actual;
        RefreshActions();
        string account = User.Text.Trim() == Value(data,"user") ? Value(data,"account") : "unknown";
        bool present = account == "present";
        string need = account == "missing" ? "先创建工作账户" : "先检测工作账户";
        if (present) Paint("account", "已创建", Value(data,"user"), "", true);
        else if (account == "missing") Paint("account", "未创建", "普通账户", "创建");
        else Paint("account", account == "invalid" ? "账户不适用" : "待检测", "先验证账户名", "检测");

        bool hasDesktop = Flag(data, "desktopReady");
        bool transport = Flag(data, "screenReady");
        Paint("screen", transport ? "已安装" : "未安装", Value(data, "screenVersion"),
              "安装组件", transport, hasDesktop || transport);
        OpenScreen.IsEnabled = permitted && !needsCheck && present && hasDesktop && transport &&
            User.Text.Trim() != Admin.Text.Trim();
        ScreenNote.Foreground = Muted;
        ScreenNote.Text = !hasDesktop ? "先在可选组件中安装 XFCE。" :
            !present ? "先在工作账户行创建或核对独立普通账户。" :
            !permitted ? "桌面仅限已验证的管理员使用。" :
            $"以 {User.Text.Trim()} 打开临时桌面。仅经 SSH 传输，不开放桌面端口。";

        var zone = Choice("zone");
        var language = Choice("locale");
        var input = Choice("input");
        string current = Value(data, "current");
        string lang = Value(data, "lang");
        bool zoneOk = zone != "" && current == zone;
        bool languageOk = language != "" && lang == language + ".UTF-8";
        Paint("zone", zoneOk ? "已设置" : "当前时区", current, "设置", zoneOk, zone != "");
        Paint("locale", languageOk ? "已设置" : "当前语言", lang == "" ? "未设置" : lang, "设置", languageOk, language != "");

        var method = Value(detected.GetProperty("inputs"), input);
        bool configured = present && method != "" && data.GetProperty("configured").EnumerateArray().Any(x => x.GetString() == method);
        bool installed = method != "" && data.GetProperty("engines").EnumerateArray().Any(x => method.StartsWith(x.GetString() + " ·", StringComparison.Ordinal));
        var state = !present ? "需要工作账户" : configured ? "已配置" : !Flag(data,"profileKnown") ? "配置未知" :
                    installed ? "已安装引擎" : "未检测到配置";
        Paint("input", state, !present ? need : Value(data,"inputVerified") is { Length: > 0 } label ? label :
              installed ? "已检测到引擎" : "X11 桌面", "配置", configured, present && input != "");
        foreach (var key in new[] {"git", "tmux", "desktop", "chrome", "claude"})
        {
            var ver = Value(data, key == "desktop" ? "desktopVersion" : key);
            bool ready = key == "desktop" ? Flag(data, "desktopReady") : ver != "";
            bool other = key == "claude" && Flag(data, "otherClaude");
            bool partial = key == "desktop" && !ready && ver != "";
            bool blocked = key is "claude" or "chrome" && !ready && !present;
            if (key == "chrome" && !ready && Value(detected, "arch") != "x86_64")
            {
                Paint(key, "当前架构不支持", "仅适用 amd64", "安装", false, false);
                continue;
            }
            Paint(key, other ? "其他安装方式" : ready ? "已安装" : partial ? "部分安装" : key == "claude" ? "未检测到 APT 版" : "未安装",
                  other ? "保留现有版本" : blocked ? need : ver,
                  partial ? "补齐" : "安装", ready || other, !blocked || other);
        }
    }

    private string SelectedUser()
    {
        var name = User.Text.Trim();
        if (!Regex.IsMatch(name, @"^[a-z_][a-z0-9_-]{0,30}$") || name is "root" or "nobody" || name.StartsWith("jcl_", StringComparison.Ordinal))
            throw new SetupException("请输入有效的普通工作账户名称，使用小写字母、数字、下划线或短横线。");
        return name;
    }

    private void AcceptState(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object || Value(data,"current") == "" ||
            Value(data,"user") != User.Text.Trim() || !data.TryGetProperty("configured", out _))
            throw new SetupException("未收到当前工作账户的完整检测结果，请重新检测。");
        if (Value(actual,"claude") != Value(data,"claude") || Value(actual,"user") != Value(data,"user")) ResetLink();
        actual = data;
        needsCheck = false;
        lastError = null;
        ShowOverview(data);
        UpdateRows();
        Existing.Text = $"当前时区  {Value(data, "current")}     语言  {Value(data, "lang")}     Claude Code（APT）  " +
            (Value(data, "claude") is { Length: > 0 } version ? version : "未检测到");
        Stage("已检测", Green);
    }

    private void Verified(Plan plan, JsonElement data)
    {
        if (Value(data, "item") != plan.item || Value(data, "value") != plan.value ||
            Value(data, "user") != plan.user || (plan.item is "chrome" or "claude" && Value(data, "cliVersion") == ""))
            throw new SetupException("回传项目与本次操作不符。");
        AcceptState(data);
        if (!rows[plan.item].Ready) throw new SetupException("本项复查未通过。");
    }

    private async Task InspectAgain(string? item = null)
    {
        if (session is not { } ssh) return;
        string user = SelectedUser();
        SetBusy(true, "正在重新读取 VPS 当前状态…");
        var data = await Task.Run(() => ssh.Detect(false, Report, user));
        permitted = data.GetProperty("privileged").GetBoolean();
        Policy.IsEnabled = permitted;
        AcceptState(data);
        State.Text = item == null ? "已重新检测全部配置。" : rows[item].Name + " · " + rows[item].Status.Text;
        State.Foreground = Green;
    }

    private void Unconfirmed(string reason)
    {
        needsCheck = true;
        ResetLink();
        Stage("待复查", Amber);
        OverviewTitle.Text = "上次检测";
        UpdateRows();
        State.Foreground = Red;
        State.Text = reason;
    }

    private static string ClaudeStatus(JsonElement result) =>
        $"Claude Code {Value(result, "cliVersion")} · 安装已复查，未检查登录状态。会话未开放。";

    private async void RunItem(object sender, RoutedEventArgs e)
    {
        if (busy || session is not { } ssh || sender is not Button { Tag: string key }) return;
        var row = rows[key];
        bool sent = false;
        try
        {
            if (needsCheck || row.Ready || row.Action.Content as string == "检测")
            {
                await InspectAgain(key);
                return;
            }
            if (!permitted) return;
            string user = SelectedUser();
            if (key == "claude" && MessageBox.Show(this,
                $"将在 {Host.Text} 安装 Claude Code 官方稳定版，使用 {user} 核实版本。不会自动登录。\n\n是否已确认本人使用地点和 VPS 所在地均在 Anthropic 支持地区，并继续安装？",
                "确认安装 Claude Code", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            var plan = new Plan(key, Choice(key), user, key == "claude");
            SetBusy(true, $"正在处理{row.Name}…");
            Stage("执行中", Amber);
            row.Status.Text = "执行中";
            row.Detail.Text = "";
            row.Action.Content = "请稍候";
            sent = true;
            Report($"开始处理 · {row.Name}");
            var result = await Task.Run(() => ssh.Configure(plan, Report));
            Verified(plan, result);
            string note = key switch
            {
                "input" => "下次登录 X11 桌面后生效。",
                "locale" => "下次登录后生效。",
                "desktop" => "未开放远程桌面端口。",
                "screen" => "点击「打开桌面」建立临时会话。",
                "chrome" => "已核对普通账户下的浏览器版本。",
                _ => ""
            };
            string text = key == "claude" ? ClaudeStatus(result) : $"{row.Name} · {row.Status.Text}，VPS 复查通过。{note}";
            Report(text);
            State.Foreground = Green;
            State.Text = text;
        }
        catch (Exception ex)
        {
            string reason = ex is SetupException ? ex.Message : "连接中断，结果未知。请重新连接核实。";
            if (sent)
            {
                Report(reason);
                // Re-read only. Do not replay a write when the outcome is uncertain.
                try
                {
                    await InspectAgain();
                    lastError = key;
                    UpdateRows();
                    State.Text = $"{row.Name} · {reason} 已刷新服务器状态。";
                    State.Foreground = Red;
                }
                catch { Unconfirmed(reason + " 状态未确认，请重新连接。"); }
            }
            else if (busy) Unconfirmed(reason);
            else { State.Text = reason; State.Foreground = Red; }
        }
        finally { SetBusy(false); }
    }
}
