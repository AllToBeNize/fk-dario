using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace JustCode;

// New conversation page and switching between the session list and the embedded terminal.
public partial class MainWindow
{
    private sealed record ProjectOption(string Name, string? Folder, bool Browse = false)
    {
        public override string ToString() => Name;
    }

    private readonly Dictionary<Guid, string> drafts = [];
    private Guid shownId;
    private bool loadingHome;
    private readonly Dictionary<Guid, SessionImages> homeImages = [];
    private ImageTray? homeGallery;

    private void SessionPicked(object? sender, EventArgs e)
    {
        if (busy || startingSession) return;
        if (DailyTab.IsChecked != true) DailyTab.IsChecked = true;
        RefreshHome();
        ChangeTab(this, new RoutedEventArgs());
        if (!TerminalSelected) FocusHome();
    }

    private void FocusHome() => Dispatcher.BeginInvoke(() =>
    {
        if (DailyTab.IsChecked != true || TerminalSelected || !HomeInput.IsVisible) return;
        HomeInput.Focus();
        HomeInput.CaretIndex = HomeInput.Text.Length;
    });

    private string? MissingSetup()
    {
        try
        {
            using (var key = TerminalKey(false)) { }
            using (var key = Identity(false)) { }
            return null;
        }
        catch (SetupException ex) { return ex.Message; }
        catch { return "无法读取本机密钥，请检查本机存储及连接设置。"; }
    }

    private SessionImages ImagesFor(Guid id) =>
        homeImages.TryGetValue(id, out var images) ? images : homeImages[id] = new SessionImages();

    private void SaveHome()
    {
        if (HomeInput.Text.Length > 0) drafts[shownId] = HomeInput.Text;
        else drafts.Remove(shownId);
    }

    private void HomeAttachClick(object sender, RoutedEventArgs e) => homeGallery?.Pick();

    // Opens the history of a conversation the user clicked. Nothing is sent to Claude.
    private async void SessionOpened(object? sender, EventArgs e)
    {
        if (busy || startingSession || TerminalSelected || !SessionDesk.CanResume || HomeNote.Text.Length > 0 && MissingSetup() != null) return;
        await StartSessionAsync(true);
    }

    private void RefreshHome()
    {
        if (!IsInitialized) return;
        SaveHome();
        shownId = SessionDesk.CurrentId;
        loadingHome = true;
        HomeInput.Text = drafts.GetValueOrDefault(shownId, "");
        CurrentChoice.Fill(HomeModel, SessionChoice.Models, "模型");
        CurrentChoice.Fill(HomeEffort, SessionChoice.Levels, "强度");
        HomeMode.ItemsSource ??= SessionChoice.Modes;
        CurrentChoice.Show(HomeModel, SessionChoice.Models, SessionDesk.Choice.Model, null, CurrentChoice.Last.Model ?? "模型");
        CurrentChoice.Show(HomeEffort, SessionChoice.Levels, SessionDesk.Choice.Effort, null, CurrentChoice.Last.Effort ?? "强度");
        HomeMode.SelectedIndex = SessionDesk.Choice.Mode;
        ColorMode();
        ListProjects();
        loadingHome = false;
        bool draft = shownId == Guid.Empty;
        HomeProjectBar.Visibility = draft ? Visibility.Visible : Visibility.Collapsed;
        HomeTitle.Text = !draft ? SessionDesk.CurrentLabel : SessionDesk.Folder is { } folder
            ? $"我们应该在 {SessionDesk.ProjectName(folder)} 中做些什么？" : "我们应该做些什么？";
        HomePlaceholder.Text = draft || !SessionDesk.CanResume ? "随心输入" : "输入消息，发送时恢复这个对话";
        if (homeGallery == null)
        {
            TerminalPane.AlignHint(HomeInput, HomePlaceholder);
            SendButton.Dress(HomeNewSession);
        }
        homeGallery ??= new ImageTray(() => null, TellHome, ShowHomeState, FocusHome);
        homeQuotes ??= new QuoteTray(ShowHomeState, FocusHome, TellHome);
        HomeQuotes.Child = homeQuotes;
        HomeQuotes.Visibility = draft ? Visibility.Visible : Visibility.Collapsed;
        HomeThumbs.Child = homeGallery;
        homeGallery.Images = ImagesFor(shownId);
        HomeNote.Text = MissingSetup() ?? "";
        ShowHomeState();
    }

    private void ListProjects()
    {
        var options = new List<ProjectOption> { new("不指定项目", null) };
        options.AddRange(SessionDesk.Folders.Select(x => new ProjectOption(SessionDesk.ProjectName(x), x)));
        options.Add(new("选择文件夹…", null, true));
        HomeProject.ItemsSource = options;
        HomeProject.SelectedItem = options.Find(x => !x.Browse &&
            string.Equals(x.Folder, SessionDesk.Folder, StringComparison.OrdinalIgnoreCase));
        HomeProject.ToolTip = SessionDesk.Folder ?? "可选。用于分组，并作为命令的默认目录。";
    }

    private void ProjectChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingHome || HomeProject.SelectedItem is not ProjectOption option) return;
        if (!option.Browse) SessionDesk.SetFolder(option.Folder);
        else if (SessionPanel.ChooseFolder(this) is { } folder) SessionDesk.SetFolder(folder);
        // Replacing the list while its own selection event runs would reopen the previous choice.
        Dispatcher.BeginInvoke(() => { RefreshHome(); FocusHome(); });
    }

    private void HomeChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingHome) return;
        SessionDesk.SetChoice(new SessionChoice(HomeModel.SelectedIndex, HomeEffort.SelectedIndex, HomeMode.SelectedIndex));
        ColorMode();
    }

    private void ColorMode() => HomeMode.Foreground = HomeMode.SelectedIndex == 2 ? TerminalPane.Warning : Foreground;

    private void ShowHomeState()
    {
        HomePlaceholder.Visibility = HomeInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeNote.Visibility = HomeNote.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        HomeBox.IsEnabled = HomeProjectBar.IsEnabled = !startingSession;
        HomeNewSession.IsEnabled = HomeBox.IsEnabled && homeGallery is not { Adding: true } &&
            (!string.IsNullOrWhiteSpace(HomeInput.Text) || homeGallery?.Images.Pending.Count > 0 || shownId == Guid.Empty && homeQuotes?.Count > 0);
    }

    private void TellHome(string text)
    {
        HomeNote.Text = text;
        ShowHomeState();
    }

    private void HomeTyped(object sender, TextChangedEventArgs e) { if (IsInitialized) ShowHomeState(); }

    private void HomeKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control) { homeGallery?.Paste(e); return; }
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        NewSessionClick(sender, e);
    }

    private void WindowKey(object sender, KeyEventArgs e)
    {
        // Ctrl+N and Ctrl+K keep their meaning inside the official terminal.
        if (Keyboard.Modifiers != ModifierKeys.Control || busy || e.OriginalSource is Microsoft.Web.WebView2.Wpf.WebView2) return;
        if (e.Key == Key.N) { e.Handled = true; if (SessionDesk.IsEnabled) SessionDesk.StartNew(); }
        else if (e.Key == Key.K)
        {
            e.Handled = true;
            if (DailyTab.IsChecked != true) DailyTab.IsChecked = true;
            Dispatcher.BeginInvoke(SessionDesk.FocusSearch);
        }
    }

    private async void NewSessionClick(object sender, RoutedEventArgs e)
    {
        if (busy || startingSession) return;
        if (MissingSetup() is { } problem) { TellHome(problem); return; }
        string text = HomeInput.Text.Trim();
        if (SessionDesk.CurrentId == Guid.Empty && homeQuotes != null) text = homeQuotes.Compose(text);
        if (homeGallery is { Adding: true }) return;
        if (text.Length == 0 && homeGallery is not { Images.Pending.Count: > 0 }) { TellHome("请先输入消息。"); return; }
        if (Encoding.UTF8.GetByteCount(text) > 27000) { TellHome("消息过长，请分多次发送。"); return; }
        if (SessionDesk.Folder is { } folder)
        {
            try { LocalExcerpt.DirectoryPath(LocalExcerpt.WorkstationScope, folder); }
            catch (Exception ex) when (ex is SetupException or System.IO.IOException or UnauthorizedAccessException)
            { TellHome("项目文件夹不可用：" + ex.Message); return; }
        }
        await StartSessionAsync(SessionDesk.CanResume, text);
        ShowHomeState();
    }

    // The project line is plain text in the user's own message, so the official session shows exactly what was sent.
    internal static string FirstMessage(string text, string? folder) => folder == null || text.Length > 0 && text[0] is '/' or '!' or '#' ||
        text.StartsWith("项目目录：", StringComparison.Ordinal) ? text : $"项目目录：{folder}（未指定目录的命令默认在此运行{(RuleTool.OwnFile(folder) is { } own ? $"；开始前先用 read_text 读取项目自带的 {own} 并遵守" : "")}）\n\n{text}";
}
