using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace JustCode;

// Debug build only. Exercise the same WPF controls with synthetic data and no SSH session.
public partial class MainWindow
{
    // Resolves synthetic links only. Nothing is opened.
    private static void CheckLinks(string folder)
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("link " + name); }
        static bool Rejected(string target, string? project = null)
        {
            try { LocalLinks.Resolve(target, project); return false; }
            catch (SetupException) { return true; }
        }
        foreach (var name in new[] { "a.cs", "tool.exe", "macro.docm", "图 1.png" }) File.WriteAllText(Path.Combine(folder, name), "fixture");
        string At(string name) => Path.Combine(folder, name);
        var code = LocalLinks.Resolve(At("a.cs").Replace('\\', '/') + ":12:3");
        Require(code == new LinkTarget(LinkKind.Text, At("a.cs"), 12, 3), "position");
        Require(LocalLinks.Resolve(At("a.cs") + "#L7").Line == 7, "anchor");
        Require(LocalLinks.Resolve("./a.cs:4", folder).Path == At("a.cs"), "relative");
        Require(LocalLinks.Resolve(new Uri(At("图 1.png")).AbsoluteUri) == new LinkTarget(LinkKind.Document, At("图 1.png")), "file uri");
        Require(LocalLinks.Resolve(At("tool.exe")).Kind == LinkKind.Reveal, "program");
        Require(LocalLinks.Resolve(At("macro.docm")).Kind == LinkKind.Reveal, "macro");
        Require(LocalLinks.Resolve(folder).Kind == LinkKind.Folder, "folder");
        Require(LocalLinks.Resolve("http://localhost:5173/a").Kind == LinkKind.Web, "web");
        foreach (var bad in new[] { @"\\server\share\a.txt", "//server/share/a.txt", @"\\?\C:\Windows", "file://server/share/a.txt",
                     "/etc/passwd", "javascript:alert(1)", "ms-settings:display", "https://user@example.test/", "a.cs", At("a.cs") + ":stream", At("missing.cs"), "" })
            Require(Rejected(bad), "accepted " + bad);
        Require(Rejected("../outside.cs", folder), "escape");
    }

    // A real card over the off-screen window: it covers the window, and each way out gives the right answer.
    private async Task CheckFloating()
    {
        async Task<bool> Answer(Action<Floating> act)
        {
            string problem = "not shown";
            _ = Dispatcher.BeginInvoke(async () =>
            {
                await Task.Delay(150);
                if (OwnedWindows.OfType<Floating>().SingleOrDefault() is not { } layer) return;
                var face = (FrameworkElement)Content;
                problem = Math.Abs(layer.ActualWidth - face.ActualWidth) > 2 || Math.Abs(layer.ActualHeight - face.ActualHeight) > 2 ? $"size {layer.RenderSize} {face.RenderSize}" : "";
                try { act(layer); } catch (Exception ex) { problem = ex.Message; }
                layer.Away();
            });
            bool answer = Floating.Ask(this, "合成内容", "合成标题", "确定");
            await Task.Delay(50);
            if (problem.Length > 0) throw new InvalidOperationException("floating " + problem);
            return answer;
        }
        static Border CardOf(Floating layer) => (Border)((Grid)layer.Content).Children[1];
        static Button Choice(Floating layer, int index) => ((DockPanel)CardOf(layer).Child).Children.OfType<StackPanel>().Single().Children.OfType<Button>().ElementAt(index);
        if (!await Answer(layer => Choice(layer, 1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)))) throw new InvalidOperationException("floating yes");
        if (await Answer(layer => Choice(layer, 0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)))) throw new InvalidOperationException("floating no");
        if (await Answer(layer =>
            {
                if (CardOf(layer).ActualWidth is < 200 or > 490 || CardOf(layer).ActualHeight > 300) throw new InvalidOperationException("card " + CardOf(layer).RenderSize);
                ((Border)((Grid)layer.Content).Children[0]).RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = MouseLeftButtonDownEvent });
                if (layer.IsVisible) throw new InvalidOperationException("outside click");
            })) throw new InvalidOperationException("floating outside");
    }

    // A conversation joined in the background starts without ever having been visible. Then what the server reports is applied.
    private async Task CheckJoined()
    {
        var pane = new TerminalPane(null, "", "", false) { Visibility = Visibility.Hidden };
        if (TerminalHost.IsVisible) throw new InvalidOperationException("the start page should be shown");
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pane.Ended += _ => ended.TrySetResult();
        TerminalHost.Children.Add(pane);
        try { await ended.Task.WaitAsync(TimeSpan.FromSeconds(25)); }
        catch (TimeoutException) { throw new InvalidOperationException("a hidden conversation did not load"); }
        if (pane.Result != "verified") throw new InvalidOperationException("hidden conversation: " + pane.Result);
        TerminalHost.Children.Remove(pane);
        pane.DisposeView();
        var id = Guid.NewGuid();
        rested.Add(id);
        dropped.Add(Guid.NewGuid());
        SeenRunning([id]);
        if (!remote.SetEquals([id]) || !rested.Contains(id) || dropped.Count != 0 || lives.Count != 0) throw new InvalidOperationException("running report");
        SeenRunning([]);
        if (remote.Count != 0 || rested.Count != 0) throw new InvalidOperationException("ended report");
        // Deleting is refused before anything happens for a conversation that is not in the list.
        EraseRequested(id);
        if (erasing.Count != 0 || OwnedWindows.OfType<Floating>().Any()) throw new InvalidOperationException("erase unknown");
        using var request = JsonDocument.Parse(SessionPanel.JoinRequest("p", new SessionShortcut(id, "合成", new SessionChoice(0, 0, 2))));
        if (request.RootElement.EnumerateObject().Count() != 8 || !request.RootElement.GetProperty("join").GetBoolean() ||
            request.RootElement.GetProperty("mode").GetString() != "default") throw new InvalidOperationException("join request");
    }

    private static async Task CheckOrder(SessionPanel panel, Func<Task<int>> settle, Action<bool, string> require)
    {
        panel.Bind(null, null);
        foreach (string name in new[] { "丁", "丙", "乙", "甲" }) { panel.Create(name, null); await Task.Delay(20); }
        SessionRow[] rows() => [.. panel.Sessions.Items.Cast<SessionRow>()];
        string order(string folder) => string.Concat(rows().Where(x => x.Group.Folder == folder).Select(x => x.Label));
        Guid id(string name) => rows().Single(x => x.Label == name).Id;
        require(order("") == "甲乙丙丁", "by last use " + order(""));
        panel.MarkUsed(id("丁"));
        require(order("") == "丁甲乙丙", "used one first");
        panel.Arrange(id("丁"), "", id("乙"), true);
        require(order("") == "甲乙丁丙", "arranged " + order(""));
        panel.MarkUsed(id("丙"));
        require(order("") == "丙甲乙丁", "new message on top");
        panel.Bump(id("乙"));
        require(order("") == "乙丙甲丁", "new result on top");
        panel.AddProject("D:\\two");
        panel.AddProject("D:\\one");
        panel.NameProject("D:\\one", "名称");
        panel.Arrange(id("乙"), "D:\\one");
        panel.Arrange(id("甲"), "D:\\one", id("乙"), true);
        require(order("D:\\one") == "乙甲" && order("") == "丙丁" && panel.ProjectName("d:\\ONE") == "名称", "into a project " + order("D:\\one"));
        require(panel.Folders[0] == "D:\\one", "newest project first");
        panel.ArrangeProject("D:\\one", "D:\\two", true);
        require(panel.Folders[1] == "D:\\one", "projects arranged");
        await settle();
        ListBoxItem item(string name) => (ListBoxItem)Find(panel.Sessions, x => x is ListBoxItem { DataContext: SessionRow row } && row.Label == name)!;
        static DependencyObject? Find(DependencyObject from, Func<DependencyObject, bool> wanted)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            {
                var child = VisualTreeHelper.GetChild(from, i);
                if (wanted(child)) return child;
                if (Find(child, wanted) is { } found) return found;
            }
            return null;
        }
        var target = item("丙");
        var low = panel.SpotAt(target.TranslatePoint(new Point(60, target.ActualHeight - 4), panel.Sessions), id("甲"), null);
        require(low is { Folder: "", After: true } && low.Row == id("丙"), "spot beside a conversation");
        var head = (Button)Find(panel.Sessions, x => x is Button { Uid: "Project", Tag: SessionGroup { Name: "名称" } })!;
        var into = panel.SpotAt(head.TranslatePoint(new Point(60, 10), panel.Sessions), id("丙"), null);
        require(into is { Folder: "D:\\one", Row: null }, "spot on a project");
        require(panel.SpotAt(head.TranslatePoint(new Point(60, 4), panel.Sessions), Guid.Empty, "D:\\two") is { Project: "D:\\one", After: false }, "spot for a project");
        using (var ghost = new SessionPanel.DragGhost(panel.Sessions, "合成对话"))
        {
            ghost.Follow();
            require(ghost.Shown, "ghost");
        }
        // Pressing alone must not switch; releasing on the same row opens it.
        int opened = 0;
        EventHandler count = (_, _) => opened++;
        panel.Opened += count;
        var before = panel.CurrentId;
        void Mouse(RoutedEvent kind) => Find(item("丁"), x => x is TextBlock)!.Dispatcher.Invoke(() =>
            ((UIElement)Find(item("丁"), x => x is TextBlock)!).RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = kind }));
        require(before != id("丁"), "another one is open");
        Mouse(System.Windows.Input.Mouse.PreviewMouseDownEvent);
        require(panel.CurrentId == before, "pressing does not switch");
        Mouse(System.Windows.Input.Mouse.PreviewMouseUpEvent);
        await settle();
        require(panel.CurrentId == id("丁") && opened == 1, "releasing opens " + opened);
        panel.Opened -= count;
        panel.Place(id("丙"), AppContext.BaseDirectory.TrimEnd('\\'), "JustCode");
        require(rows().Single(x => x.Label == "丙").Group.Name == "JustCode", "placed");
    }

    private async Task CheckBoards()
    {
        await RuleBoard.Check();
        await RuleTool.Check();
        await SkillBoard.Check();
        // The page itself, without a server behind it.
        rulePage = new RuleBoard((_, _, _) => Task.FromResult<RuleFile?>(null));
        RuleTab.IsChecked = true;
        UpdateLayout();
        if (Board.Visibility != Visibility.Visible || Board.Child is not RuleBoard || Body.Visibility != Visibility.Collapsed || FooterBar.Visibility != Visibility.Collapsed || SessionDesk.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("rule tab");
        DailyTab.IsChecked = true;
        if (Board.Visibility != Visibility.Collapsed || Board.Child != null) throw new InvalidOperationException("rule tab left");
        rulePage = null;
    }

    private async Task CheckPictures()
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("pictures " + name); }
        static byte[] Synthetic(int width, int height)
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, new byte[width * height], width)));
            using var output = new System.IO.MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        byte[]?[] all = [Synthetic(40, 30), Synthetic(6000, 3000), null];
        var shown = PictureWindow.Open(this, all.Length, 1, x => Task.FromResult(all[x]));
        await Task.Delay(150);
        var layer = OwnedWindows.OfType<Floating>().Single();
        Require(shown.Ready && shown.Zoom < 1, "large one fits " + shown.Zoom);
        double fit = shown.Zoom;
        shown.Toggle();
        Require(shown.Zoom == 1, "actual size");
        shown.ZoomTo(shown.Zoom * 1.25);
        Require(shown.Zoom == 1.25, "larger");
        shown.Toggle();
        Require(shown.Zoom == fit, "fits again");
        shown.Step(-1);
        await Task.Delay(60);
        Require(shown.Index == 0 && shown.Ready && shown.Zoom == 1, "small one is not stretched");
        shown.Step(-1);
        Require(shown.Index == 0, "first");
        shown.Step(2);
        await Task.Delay(60);
        Require(shown.Index == 2 && !shown.Ready, "missing one");
        layer.Away();
    }

    // Folding a project and showing more of it, with real clicks in a shown list.
    private async Task CheckGroups()
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("groups " + name); }
        static IEnumerable<T> All<T>(DependencyObject from) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            {
                var child = VisualTreeHelper.GetChild(from, i);
                if (child is T found) yield return found;
                foreach (var inner in All<T>(child)) yield return inner;
            }
        }
        var panel = new SessionPanel { Width = 270, Height = 700 };
        panel.Picked += (_, _) => { };
        panel.Bind(null, null);
        for (int i = 0; i < 18; i++) panel.Create("甲" + i, "D:\\one");
        for (int i = 0; i < 3; i++) panel.Create("乙" + i, i == 0 ? "D:\\TWO" : "D:\\two");
        panel.Create("丙", null);
        var layer = new Window { Content = panel, Left = Left, Top = Top, Width = 300, Height = 740, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
        layer.Show();
        async Task<int> Rows() { await Task.Delay(60); return All<ListBoxItem>(panel).Count(x => x.IsVisible && x.ActualHeight > 10); }
        async Task Click(string text, int index = 0)
        {
            static string NameOf(Button x) => System.Windows.Automation.AutomationProperties.GetName(x);
            Require(All<Button>(panel).Any(x => x.IsVisible && ((x.Content as string)?.StartsWith(text) == true || NameOf(x) == text)),
                "button " + text + " among " + string.Join(",", All<Button>(panel).Where(x => x.IsVisible).Select(x => NameOf(x) + "/" + (x.Content as string))));
            All<Button>(panel).Where(x => x.IsVisible && ((x.Content as string)?.StartsWith(text) == true || System.Windows.Automation.AutomationProperties.GetName(x) == text)).ElementAt(index).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(60);
        }
        try
        {
            Require(await Rows() == 5 + 3 + 1 && All<GroupItem>(panel).Count() == 4, $"first {await Rows()} {All<GroupItem>(panel).Count()}");
            await Click("展开更多（13）");
            Require(await Rows() == 15 + 3 + 1, "more");
            await Click("展开更多（3）");
            Require(await Rows() == 18 + 3 + 1 && !All<Button>(panel).Any(x => x.IsVisible && (x.Content as string)?.StartsWith("展开更多") == true), "all");
            await Click("收起更多");
            Require(await Rows() == 9, "fewer");
            await Click("one");
            Require(await Rows() == 4 && All<GroupItem>(panel).Count() == 4, "folded");
            panel.Search.Text = "甲1";
            Require(await Rows() == 9, "search shows folded ones " + await Rows());
            panel.Search.Text = "";
            Require(await Rows() == 4, "folded again");
            panel.Create("甲新", "D:\\one");
            Require(await Rows() == 9, "a new conversation opens its project");
            await Click("最近对话");
            Require(await Rows() == 8, "without a project");
            bool Shows(string text) => All<TextBlock>(panel).Any(x => x.IsVisible && x.Text.StartsWith(text));
            panel.AddProject("D:\\three");
            Require(await Rows() == 8 && Shows("three") && Shows("还没有对话") && panel.Folders.Count == 3, "empty project");
            panel.DropProject("D:\\one");
            await Rows();
            await Click("最近对话");
            Require(await Rows() == 3 + 5 && !Shows("one") && panel.Folders.Count == 2 && panel.Sessions.Items.Count == 8, "removed project " + await Rows());
            await CheckOrder(panel, Rows, Require);
            panel.Bind(null, null);
            Require(await Rows() == 0 && Shows("项目") && Shows("还没有项目") && Shows("最近对话"), "titles without anything");
        }
        finally { layer.Close(); }
        var book = JsonSerializer.Deserialize<SessionBook>("{\"Defaults\":{\"Model\":0,\"Effort\":0,\"Mode\":2},\"Native\":true,\"Items\":[],\"Current\":\"00000000-0000-0000-0000-000000000000\"}")!;
        book.Validate();
        Require(book.Folded == null, "older list");
    }

    // Shows the real window off screen and opens each choice the way a click does. No connection is made.
    internal async Task CheckPopups()
    {
        SessionDesk.OpenSession = null;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.VirtualScreenLeft - 4096;
        Top = SystemParameters.VirtualScreenTop - 4096;
        ShowActivated = ShowInTaskbar = false;
        DailyTab.IsChecked = true;
        Show();
        BindShortcuts();
        await Task.Delay(300);
        // One top row: content starts at the window edge and the buttons end at the right one.
        var corner = CloseWindow.TransformToAncestor(this).TransformBounds(new Rect(CloseWindow.RenderSize));
        if (corner.Top > 2 || corner.Height < 38 || Math.Abs(corner.Right - ActualWidth) > 2) throw new InvalidOperationException($"window buttons {corner} {ActualWidth}");
        AskInNew("合成引用");
        UpdateLayout();
        if (homeQuotes is not { Count: 1, ActualHeight: > 40 } || !HomeNewSession.IsEnabled) throw new InvalidOperationException("home quote");
        homeQuotes.Clear();
        // The gear stays exclusive with the other pages and sits at the bottom, with the look button above it.
        double At(FrameworkElement part) => part.TransformToAncestor(this).Transform(new Point()).Y;
        if (DailyTab.IsChecked != true || ConfigTab.IsChecked == true || !(At(DailyTab) < At(NetworkTab) && At(NetworkTab) < At(LookButton) && At(LookButton) < At(ConfigTab)) ||
            At(ConfigTab) < ActualHeight - 130) throw new InvalidOperationException("rail");
        await CheckFloating();
        await CheckJoined();
        await CheckGroups();
        await CheckPictures();
        await CheckBoards();
        TerminalPane.CheckTab(TerminalHost);
        var look = Theme.Chosen;
        Theme.Apply(new Theme.Look(3, null, null, 1.27));
        UpdateLayout();
        if (HomeInput.FontSize != 19 || HomePlaceholder.FontSize != 19 || Theme.TextFonts.Count == 0 || Theme.CodeFonts.Count == 0) throw new InvalidOperationException("font size");
        await Task.Delay(100);
        var large = HomeInput.GetRectFromCharacterIndex(0);
        var largeHint = HomePlaceholder.TransformToVisual(HomeInput).Transform(new Point());
        if (Math.Abs(largeHint.X - large.X) > 1.5 || Math.Abs(largeHint.Y + HomePlaceholder.ActualHeight / 2 - large.Y - large.Height / 2) > 1.5) throw new InvalidOperationException("large hint");
        Theme.Apply(look);
        LookButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(200);
        Theme.Check(key => ((System.Windows.Media.SolidColorBrush)(key == "1F2120" ? SessionDesk.Background : FindResource("C" + key))).Color);
        // The hint must sit where the caret is, without any help from the test.
        var caret = HomeInput.GetRectFromCharacterIndex(0);
        var hint = HomePlaceholder.TransformToVisual(HomeInput).Transform(new Point());
        if (HomeInput.Text.Length > 0 || caret.IsEmpty || Math.Abs(hint.X - caret.X) > 1.5 || Math.Abs(hint.Y + HomePlaceholder.ActualHeight / 2 - caret.Y - caret.Height / 2) > 1.5)
            throw new InvalidOperationException($"hint {hint} {HomePlaceholder.ActualHeight} caret {caret}");
        foreach (var choice in new[] { HomeMode, HomeModel, HomeEffort, HomeProject })
        {
            var hit = InputHitTest(choice.TransformToAncestor(this).Transform(
                new Point(choice.ActualWidth / 2, choice.ActualHeight / 2))) as DependencyObject;
            string path = "";
            System.Windows.Controls.Primitives.ToggleButton? toggle = null;
            while (hit != null && hit != choice)
            {
                path += hit.GetType().Name + "<";
                toggle ??= hit as System.Windows.Controls.Primitives.ToggleButton;
                hit = VisualTreeHelper.GetParent(hit);
            }
            if (hit == null || toggle == null) throw new InvalidOperationException($"{choice.Name} blocked: {path}");
            toggle.IsChecked = true;
            await Task.Delay(300);
            var popup = (System.Windows.Controls.Primitives.Popup)choice.Template.FindName("PART_Popup", choice);
            var item = choice.ItemContainerGenerator.ContainerFromIndex(1) as FrameworkElement;
            if (!choice.IsDropDownOpen || !popup.IsOpen || item is not { ActualHeight: > 10, ActualWidth: > 10 })
                throw new InvalidOperationException($"{choice.Name}: open {choice.IsDropDownOpen}, popup {popup.IsOpen}, item {item?.RenderSize}");
            choice.IsDropDownOpen = false;
            await Task.Delay(50);
        }
        // An image alone can start a conversation, and it stays with its own draft.
        homeGallery!.Images.Add(SessionImages.Normalize(File.ReadAllBytes(Path.GetFullPath("tests/obj/visual/connect.png"))));
        homeGallery.Refresh();
        await Task.Delay(100);
        if (!HomeNewSession.IsEnabled || homeGallery.ActualHeight < 64 || !HomeAttach.IsEnabled) throw new InvalidOperationException("home image");
        var moved = new SessionImages();
        string imageId = homeGallery.Images.Pending[0].Key;
        homeGallery.Images.MovePendingTo(moved);
        if (moved.Pending.Single().Key != imageId || moved.Find(new ImageRequest(imageId)).Ok || homeGallery.Images.Pending.Count != 0)
            throw new InvalidOperationException("image transfer");
        homeGallery.Refresh();
        UsageChanged(new UsageInfo(23, "2 小时 13 分钟", 85, null, 35, "71k / 200k", 1.2, 7, 40, 51));
        await Task.Delay(100);
        if (SessionDesk.FiveText.Text != "剩 77%" || SessionDesk.Rings.Five != 77 || SessionDesk.Rings.Week != 15 || SessionDesk.Limits.ActualHeight is < 44 or > 60 ||
            Vitals.Visibility != Visibility.Visible || !System.Windows.Automation.AutomationProperties.GetName(Vitals).Contains("磁盘 51%"))
            throw new InvalidOperationException($"usage display: {SessionDesk.FiveText.Text}, {SessionDesk.Rings.Week}, " +
                $"{SessionDesk.Limits.ActualHeight}, {Vitals.Visibility}, {System.Windows.Automation.AutomationProperties.GetName(Vitals)}");
        // The numbers end at the right edge of the button, one exactly below the other.
        var narrow = SessionDesk.WeekText.TransformToAncestor(SessionDesk).TransformBounds(new Rect(SessionDesk.WeekText.RenderSize));
        var above = SessionDesk.FiveText.TransformToAncestor(SessionDesk).TransformBounds(new Rect(SessionDesk.FiveText.RenderSize));
        if (narrow.Right > SessionDesk.ActualWidth - 8 || Math.Abs(narrow.Right - above.Right) > 1 || above.Bottom > narrow.Top + 1) throw new InvalidOperationException($"limits width {narrow} {SessionDesk.ActualWidth}");
        void Hover(RoutedEvent type) => SessionDesk.Limits.RaiseEvent(new System.Windows.Input.MouseEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = type });
        Hover(System.Windows.Input.Mouse.MouseEnterEvent);
        await Task.Delay(100);
        if (!SessionDesk.LimitsCard.IsOpen || !SessionDesk.LimitsCard.Text.Contains("剩余 77%，约 2 小时 13 分钟后重置")) throw new InvalidOperationException("limits hover");
        Hover(System.Windows.Input.Mouse.MouseLeaveEvent);
        if (SessionDesk.LimitsCard.IsOpen) throw new InvalidOperationException("limits hover stays");
        UsageChanged(null);
        if (Vitals.Visibility != Visibility.Collapsed || SessionDesk.FiveText.Text != "剩 77%") throw new InvalidOperationException("stale load");
        HomeModel.SelectedIndex = 2;
        HomeMode.SelectedIndex = 1;
        await Task.Delay(50);
        if (SessionDesk.Choice.Model != 2 || SessionDesk.Choice.Mode != 1) throw new InvalidOperationException("choice not saved");
    }

    // The limits of the last time are there after a restart, belong to one account, and expire at their reset.
    // The request that lets this workstation in: complete, small enough for one SSH command, and read strictly.
    private static void CheckAccess(string profile)
    {
        static void Require(bool value, string what) { if (!value) throw new InvalidOperationException("Access: " + what); }
        string root = Path.Combine(profile, "access");
        Directory.CreateDirectory(root);
        using var terminal = ToolIdentity.Open("127.0.0.1", 22, "fixture", root, true, Path.Combine(root, "a"));
        using var tool = ToolIdentity.Open("127.0.0.1", 22, "fixture", root, true, Path.Combine(root, "b"));
        var (command, input) = VpsSession.AccessRequest(terminal, tool);
        Require(command.Length < 100_000 && !command.Contains('\n') && !input.Contains('\n'), "size " + command.Length);
        using (var files = JsonDocument.Parse(input))
            Require(files.RootElement.EnumerateObject().Count() == 5 && files.RootElement.EnumerateObject().All(x => x.Value.GetString()!.Length > 500), "files");
        using (var options = JsonDocument.Parse(Convert.FromBase64String(command[(command.LastIndexOf(' ', command.Length - 5) + 1)..].Split(';')[0])))
        {
            var key = options.RootElement.GetProperty("tool");
            Require(options.RootElement.GetProperty("mode").GetString() == "access" && key.GetProperty("publicKey").GetString()!.Length == 544 &&
                key.GetProperty("device").GetString() == tool.Device && key.GetProperty("project").GetString()!.Length == 32, "options");
        }
        string done = "{\"kind\":\"done\",\"item\":\"access\",\"device\":\"" + tool.Device + "\",\"changed\":true}\n";
        Require(VpsSession.AccessResult("{\"kind\":\"step\",\"text\":\"x\"}\n" + done, tool.Device), "result");
        foreach (string bad in new[] { "", done.Replace("jct_", "jct-"), "{\"kind\":\"error\",\"text\":\"no\"}\n" + done })
        {
            bool refused = false;
            try { VpsSession.AccessResult(bad, tool.Device); }
            catch (SetupException) { refused = true; }
            Require(refused, "refusal");
        }
    }

    private void CheckSavedLimits(string profile)
    {
        void Require(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"saved limits {name}: {SessionDesk.FiveText.Text}, {SessionDesk.WeekText.Text}, {SessionDesk.LimitsCard.Text}");
        }
        var now = DateTimeOffset.Now;
        Require(SessionDesk.FiveText.Text == "—" && SessionDesk.LimitsCard.Text.Contains("第一条回复"), "none");
        meter.Restore(null, now);
        UsageChanged(new UsageInfo(null, null, null, null, 1, null, null, null, null, null));
        Require(SessionDesk.LastLimits == null && SessionDesk.LimitsCard.Text.Contains("第一条回复"), "before a reply");
        UsageChanged(new UsageInfo(40, "2 小时 0 分钟", 30, "3 天 0 小时", null, null, null, null, null, null));
        Require(SessionDesk.FiveText.Text == "剩 60%" && File.Exists(SessionDesk.LimitsStore), "live");
        SessionDesk.Bind("device-b/project-a", null, profile);
        Require(SessionDesk.FiveText.Text == "—" && SessionDesk.LastLimits == null, "other account");
        SessionDesk.Bind("device-a/project-a", null, profile);
        Require(SessionDesk.FiveText.Text == "剩 60%" && SessionDesk.WeekText.Text == "剩 70%" && SessionDesk.LimitsCard.Text.Contains("上次更新于"), "restart");
        // An idle conversation that reports older numbers does not replace the saved ones.
        meter.Restore(SessionDesk.LastLimits, now);
        UsageChanged(new UsageInfo(20, "1 小时 59 分钟", 29, "2 天 23 小时", null, null, null, null, null, null));
        Require(SessionDesk.FiveText.Text == "剩 60%" && SessionDesk.LimitsCard.Text.Contains("后重置"), "older report");
        SessionDesk.ShowSaved(now.AddHours(3));
        Require(SessionDesk.FiveText.Text == "—" && SessionDesk.WeekText.Text == "剩 70%" && SessionDesk.LimitsCard.Text.Contains("5 小时：已到重置时间"), "past reset");
        // Numbers another workstation caused arrive from the server and win over what this one last saw, also when lower.
        using (var item = JsonDocument.Parse("""{"k":"load","limits":{"five":[25.5,3600],"week":[31,-5],"age":120}}"""))
        {
            var found = SavedLimits.FromServer(item.RootElement, now);
            Require(found is { Five: 25.5, Week: 31 } && found.At == now.AddMinutes(-2) && found.FiveReset == now.AddHours(1), "server numbers");
            SessionDesk.SyncLimits(found!, DateTimeOffset.Now);
        }
        Require(SessionDesk.Synced && SessionDesk.FiveText.Text is "剩 74%" or "剩 75%" && SessionDesk.WeekText.Text == "—" && SessionDesk.LimitsCard.Text.Contains("各电脑同步"), "synced");
        string shown = SessionDesk.FiveText.Text;
        UsageChanged(new UsageInfo(45, "1 小时 0 分钟", 32, "2 天 23 小时", null, null, null, null, null, null));
        Require(SessionDesk.FiveText.Text == shown, "own report while synced");
        foreach (string none in new[] { "{}", """{"limits":null}""", """{"limits":{"five":["x",1],"age":-1}}""", """{"limits":{"five":[-4,null]}}""" })
            using (var item = JsonDocument.Parse(none)) Require(SavedLimits.FromServer(item.RootElement, now) == null, "nothing from the server");
        File.WriteAllText(SessionDesk.LimitsStore!, "broken");
        SessionDesk.Bind("device-b/project-a", null, profile);
        SessionDesk.Bind("device-a/project-a", null, profile);
        Require(SessionDesk.LastLimits == null && SessionDesk.FiveText.Text == "—", "unreadable file");
        UsageChanged(null);
        meter.Restore(null, now);
    }

    internal void CheckLayout()
    {
        SessionDesk.OpenSession = null;
        workspace = LocalExcerpt.WorkstationScope;
        var root = (FrameworkElement)Content;
        var output = Path.GetFullPath("tests/obj/visual");
        Directory.CreateDirectory(output);
        void Render(string stage, int width = 1018, int height = 747)
        {
            var bounds = new Size(width, height);
            root.Measure(bounds);
            root.Arrange(new Rect(bounds));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, stage + ".png"));
            encoder.Save(file);
        }

        Host.Text = "192.0.2.10";
        InitialExit.Text = "192.0.2.20";
        Render("connect");
        TerminalPane.CheckComposer(File.ReadAllBytes(Path.Combine(output, "connect.png")));
        DailyTab.IsChecked = true;
        Render("daily", 810, 555);
        if (!OpenCli.IsTabStop || !PrepareCli.Focusable || !ResumeCli.IsTabStop) throw new InvalidOperationException();
        OpenCli.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!CliStatus.Text.Contains("指纹") || terminal != null) throw new InvalidOperationException();
        Render("terminalMissingAuthorization",810,555);
        DayHost.Text = "192.0.2.10";
        var profile = Directory.CreateDirectory(Path.Combine(output,Guid.NewGuid().ToString("N"))).FullName;
        SessionDesk.Bind("device-a/project-a",null,profile);
        CheckLinks(profile);
        if (SessionDesk.Sessions.Items.Count != 0 || SessionDesk.CurrentId != Guid.Empty)
            throw new InvalidOperationException("new conversation must not be recorded before sending");
        SessionDesk.Create("会话 1", null);
        SessionDesk.Model.SelectedIndex = 1;
        SessionDesk.Effort.SelectedIndex = 3;
        SessionDesk.Mode.SelectedIndex = 1;
        SessionDesk.TitleEdit.Text = "本机示例";
        void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(SessionDesk.RenameShortcut);
        Click(SessionDesk.Defaults);
        Click(SessionDesk.AddSession);
        if (SessionDesk.Sessions.Items.Count != 1 || SessionDesk.CurrentId != Guid.Empty || SessionDesk.CanResume)
            throw new InvalidOperationException("draft");
        HomeInput.Text = "合成草稿";
        SessionDesk.Sessions.SelectedIndex = 0;
        if (HomeInput.Text != "" || HomeTitle.Text != "本机示例") throw new InvalidOperationException("draft leaked");
        Click(SessionDesk.AddSession);
        if (HomeInput.Text != "合成草稿") throw new InvalidOperationException("draft lost");
        // No saved fingerprint for this synthetic host: sending fails, keeps the text and records nothing.
        Click(HomeNewSession);
        if (HomeInput.Text != "合成草稿" || !HomeNote.Text.Contains("指纹") || HomeNote.Visibility != Visibility.Visible ||
            SessionDesk.Sessions.Items.Count != 1 || terminal != null) throw new InvalidOperationException("failed start");
        SessionDesk.Draft(profile);
        if (!HomeTitle.Text.Contains(Path.GetFileName(profile)) || HomeProject.SelectedItem?.ToString() != Path.GetFileName(profile))
            throw new InvalidOperationException("project");
        foreach (var (width, height) in new[] { (810, 555), (1120, 805) })
        {
            Render("home" + width, width, height);
            foreach (FrameworkElement part in new FrameworkElement[] { HomeInput, HomeMode, HomeModel, HomeEffort, HomeNewSession, HomeProject })
            {
                var area = part.TransformToAncestor(root).TransformBounds(new Rect(part.RenderSize));
                if (area.Width < 24 || area.Height < 24 || area.Left < 0 || area.Right > width || area.Bottom > height)
                    throw new InvalidOperationException($"{part.Name} outside {width}: {area}");
            }
            var input = HomeBox.TransformToAncestor(root).TransformBounds(new Rect(HomeBox.RenderSize));
            if (input.Bottom < height - 60) throw new InvalidOperationException("composer is not at the bottom");
        }
        if (SessionPanel.TitleFrom("\n 第一行\n第二行") != "第一行" || SessionPanel.TitleFrom(new string('长', 80)).Length > 36 ||
            FirstMessage("/model", profile) != "/model" || !FirstMessage("改一下", profile).EndsWith("\n改一下") ||
            FirstMessage("改一下", null) != "改一下") throw new InvalidOperationException("first message");
        HomeInput.Clear();
        SessionDesk.Create("会话 2", profile);
        if (SessionDesk.CanResume) throw new InvalidOperationException("never started");
        SessionDesk.MarkUsed(SessionDesk.CurrentId);
        if (!SessionDesk.CanResume) throw new InvalidOperationException("started");
        SessionDesk.SetLive(new() { [SessionDesk.CurrentId] = "● 处理中", [Guid.NewGuid()] = "● 处理中" });
        if (SessionDesk.Sessions.Items.Cast<SessionRow>().Count(x => x.Live) != 1) throw new InvalidOperationException("live row");
        SessionDesk.Create("新对话", null);
        var unnamed = SessionDesk.CurrentId;
        SessionDesk.MarkUsed(unnamed, "帮我改一下登录页\n第二行");
        SessionDesk.SuggestTitle(unnamed, "不应覆盖");
        if (SessionDesk.CurrentLabel != "帮我改一下登录页") throw new InvalidOperationException("first message title: " + SessionDesk.CurrentLabel);
        SessionDesk.Discard(unnamed);
        SessionDesk.Sessions.SelectedIndex = 0;
        SessionDesk.SetLive([]);
        Click(SessionDesk.Launch);
        using (var launch = JsonDocument.Parse(SessionDesk.LaunchRequest(new string('a',32),true,null)))
        {
            if (!launch.RootElement.GetProperty("resume").GetBoolean() ||
                launch.RootElement.GetProperty("link").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("unexpected terminal request");
        }
        string proposed = SessionDesk.Preview.Text;
        if (!proposed.Contains("--model sonnet --effort high --permission-mode plan") ||
            proposed.Contains("本机示例") || !SessionDesk.Insert.Focusable || !AllowText.IsTabStop)
            throw new InvalidOperationException("shortcut settings");
        SessionDesk.Bind("device-a/project-b",null,profile);
        if (SessionDesk.Sessions.Items.Count != 0 || SessionDesk.Model.SelectedIndex != 0)
            throw new InvalidOperationException("cross project");
        SessionDesk.Bind("device-b/project-a",null,profile);
        if (SessionDesk.Sessions.Items.Count != 0) throw new InvalidOperationException("cross device");
        SessionDesk.Bind("device-a/project-a",null,profile);
        if (SessionDesk.Sessions.Items.Count != 2 || SessionDesk.CurrentId != Guid.Empty || SessionDesk.Folders.Single() != profile)
            throw new InvalidOperationException("reload");
        SessionDesk.Sessions.SelectedIndex = 0;
        Click(SessionDesk.Launch);
        if (SessionDesk.Preview.Text != proposed || SessionDesk.Sessions.Items.Count != 2)
            throw new InvalidOperationException("shortcut reload");
        Click(SessionDesk.Resume);
        if (!SessionDesk.Preview.Text.Contains("--resume")) throw new InvalidOperationException("resume");
        SessionDesk.Sessions.SelectedIndex = 1;
        if (SessionDesk.TitleEdit.Text != "本机示例" || SessionDesk.Insert.IsEnabled)
            throw new InvalidOperationException("stale preview");
        SessionDesk.SetLink("01234567890123456789","jct_012345678901234567890123");
        Click(SessionDesk.Launch);
        if (!SessionDesk.Preview.Text.Contains("--mcp-config")) throw new InvalidOperationException("tool command");
        SessionDesk.SetLink(null,null);
        if (SessionDesk.Preview.Text != "") throw new InvalidOperationException("expired command");
        CheckSavedLimits(profile);
        CheckAccess(profile);
        SessionDesk.ShowLimits(new UsageInfo(17, "3 小时 39 分钟", 3, "1 天 14 小时", 60, "240k / 1000k", 12.24, 3, 27, 17));
        DisplayStats("直连", new LiveStats(52, 4.1, 1084000, 4096000, 6710886, 39531315));
        Render("sessions", 1120, 805);
        void Header(int width)
        {
            StatusName.Visibility = Visibility.Visible;
            root.UpdateLayout();
            var area = Vitals.TransformToAncestor(root).TransformBounds(new Rect(Vitals.RenderSize));
            var state = StatusName.TransformToAncestor(root).TransformBounds(new Rect(StatusName.RenderSize));
            double right = 0;
            foreach (FrameworkElement cell in Vitals.Children)
            {
                var part = cell.TransformToAncestor(root).TransformBounds(new Rect(cell.RenderSize));
                if (part.Width < 24 || part.Left < right || part.Bottom > 40) throw new InvalidOperationException($"header cell {width}: {part}");
                right = part.Right;
            }
            if (area.Left < 150 || right > state.Left || area.Height > 24) throw new InvalidOperationException($"header {width}: {area} {state}");
        }
        // The conversation's name is one readable line at the top of the conversation itself.
        void Head(int width)
        {
            var pane = new TerminalPane(null, "", "", false);
            var name = pane.Head.Children.OfType<TextBlock>().Single();
            var buttons = pane.Head.Children.OfType<Button>().ToList();
            name.Text = "合成的很长的会话名称 合成的很长的会话名称 合成的很长的会话名称";
            foreach (var button in buttons) button.Visibility = Visibility.Visible;
            pane.Measure(new Size(width, 500));
            pane.Arrange(new Rect(0, 0, width, 500));
            var line = name.TransformToAncestor(pane).TransformBounds(new Rect(name.RenderSize));
            if (buttons.Count != 2 || line.Height > 26 || line.Width < 110 || line.Bottom > 50) throw new InvalidOperationException($"head {width}: {line}");
            pane.DisposeView();
        }
        Header(1120);
        Head(830);
        Render("sessionsNarrow", 810, 555);
        Header(810);
        Head(480);
        using (var sizes = System.Text.Json.JsonDocument.Parse("""{"size":{"cores":2,"model":"Synthetic CPU","memory":[1097728,3984588],"disk":[6710886,39531315]}}"""))
            Vitals.DisplayShares(3, 27, 17, "52 ms", false, ServerSize.Parse(sizes.RootElement));
        string vitals = System.Windows.Automation.AutomationProperties.GetName(Vitals);
        if (!vitals.Contains("2 核") || !vitals.Contains("1/3.8G") || !vitals.Contains("6.4/37.7G")) throw new InvalidOperationException("vitals " + vitals);
        Render("sessionsDelay", 810, 555);
        var alone = new ServerStatus();
        int asked = 0;
        alone.EnableRequested += () => asked++;
        alone.DisplayShares(1, 2, 3, "5 ms", offer: true);
        if (!System.Windows.Automation.AutomationProperties.GetName(alone).Contains("点击启用")) throw new InvalidOperationException("offer");
        Header(810);
        if (!System.Windows.Automation.AutomationProperties.GetName(Vitals).Contains("延迟 52 ms")) throw new InvalidOperationException("delay");
        DisplayStats(null, null);
        ToggleTools(true);
        ToolStatus.Text = "MCP 已就绪 · 等待请求，逐次审批。";
        ApprovalPane.Visibility = Visibility.Visible;
        Excerpt.Text = "fixture sample";
        AllowText.IsEnabled = true;
        Render("approval", 1018, 747);
        Body.ScrollToEnd();
        Render("approvalScrolled", 1018, 747);
        ClearRequest();
        ToggleTools(false);
        HidePublicKey();
        ConfigTab.IsChecked = true;
        Host.Text = "192.0.2.10";
        KeyMode.IsChecked = true;
        Manual.IsChecked = true;
        Render("manual", 810, 600);
        PasswordMode.IsChecked = Geo.IsChecked = true;
        using var probe = JsonDocument.Parse("""
        {"addresses":["192.0.2.10"], "os":"Ubuntu 24.04 LTS", "arch":"x86_64","memory":3990,"free":21504,
         "lang":"en_US.UTF-8","cpu":2,"active":false,"reboot":false,"ingress":{"ip":"192.0.2.10","port":22},
         "desktop":false,"claude":"","current":"UTC","privileged":true,"geo":{"ip":"192.0.2.20","country":"JP","city":"Tokyo"},
         "engines":[],"configured":[],"profileKnown":true,"account":"present","user":"justcode",
         "git":"2.43.0","tmux":"","inputs":{"ja_JP":"Mozc · JP 键盘","en_US":"US 键盘"},
         "suggestion":{"zone":"Asia/Tokyo","locale":"ja_JP","ambiguous":false},"zones":["Asia/Tokyo","UTC"],
         "profiles":{"ja_JP":"日语  (ja_JP)","en_US":"美式英语  (en_US)"}}
        """);
        ShowProbe(probe.RootElement, Host.Text);
        RouteInfo.Text = "登录前 SSH 握手耗时    直连 182 ms     系统代理 96 ms     选用系统代理";
        RouteInfo.Visibility = Visibility.Visible;
        DisplayStats("系统代理", new LiveStats(47, 22, 1584000, 4096000, 11010048, 33554432));
        observedAt = "10:26:35";
        ShowOverview(probe.RootElement);
        Render("detected");
        InitialExit.Text = "192.0.2.40";
        ShowOverview(probe.RootElement);
        Render("otherExit", 820, 610);
        InitialExit.Text = "192.0.2.20";
        ShowOverview(probe.RootElement);
        NetworkTab.IsChecked = true;
        Render("network");
        ConfigTab.IsChecked = true;
        var plan = new Plan("input","ja_JP","justcode");
        using var done = JsonDocument.Parse("""
        {"current":"Asia/Tokyo","lang":"ja_JP.UTF-8","inputVerified":"Mozc · JP 键盘","git":"2.43.0","free":19865,
         "configured":["Mozc · JP 键盘"],"item":"input","value":"ja_JP","profileKnown":true,"user":"justcode",
         "account":"present","tmux":"3.4","reboot":false,"desktop":true,"desktopReady":true,"screenReady":true,"screenVersion":"1.13.1","claude":"2.1.0","engines":["Mozc"]}
        """);
        Verified(plan, done.RootElement);
        DisplayStats("直连", new LiveStats(164, 94, 3614000, 4096000, 31981568, 33554432));
        RouteInfo.Text = "登录前 SSH 握手耗时    直连 178 ms     系统代理 不可用     选用直连";
        State.Text = "输入法与键盘 · 已配置，VPS 复查通过。下次登录 X11 桌面后生效。";
        LinkState.Text = "只读验证通过  ·  Claude Code 2.1.0  ·  10:26:45";
        LinkState.Foreground = Green;
        Render("verified");
        using (var link = new CancellationTokenSource())
        {
            toolStop = link;
            activeDesktop = new DesktopWindow(null, "fixture", testing:true);
            ToggleTools(true);
            approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ToolStatus.Text = "MCP 已就绪 · 等待请求，逐次审批。";
            ApprovalPane.Visibility = Visibility.Visible;
            ConfigTab.IsChecked = true;
            RefreshControls();
            Render("desktopPending", 820, 555);
            DailyTab.IsChecked = true;
            Render("desktopDaily", 820, 555);
            ClearRequest();
            activeDesktop = null;
            toolStop = null;
            ToggleTools(false);
            ConfigTab.IsChecked = true;
        }
        AcceptState(probe.RootElement);
        StopWatching();
        Unconfirmed("连接中断，请重新核实服务器状态。");
        Render("interrupted", 880, 620);
    }
}
