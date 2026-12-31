using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace JustCode;

// Order in the conversation list: by last use until the user drags something, then as arranged.
// Dragging also moves a conversation into or out of a project. Only the local list changes.
public partial class SessionPanel
{
    private const string DragFormat = "JustCode.SessionList";
    private Guid pressedRow;
    private string? pressedProject;
    private Point pressedAt;
    private DropMark? mark;

    private bool IsManual(string folder) => book.Manual?.Contains(folder, StringComparer.OrdinalIgnoreCase) == true;

    private void SetManual(string folder, bool manual)
    {
        var others = (book.Manual ?? []).Where(x => !x.Equals(folder, StringComparison.OrdinalIgnoreCase));
        book = book with { Manual = manual ? [.. others, folder] : [.. others] };
    }

    private IEnumerable<SessionShortcut> Ordered(string folder, IEnumerable<SessionShortcut> items) =>
        IsManual(folder) ? items : items.OrderByDescending(x => x.Used ?? DateTimeOffset.MinValue);

    // Next to another conversation, or without one: only into that project.
    internal void Arrange(Guid id, string folder, Guid? beside = null, bool after = false)
    {
        if (id == beside || book.Items.Find(x => x.Id == id) is not { } item) return;
        bool same = folder.Equals(item.Folder ?? "", StringComparison.OrdinalIgnoreCase);
        if (beside == null && same) return;
        var list = Ordered(folder, book.Items.Where(x => folder.Equals(x.Folder ?? "", StringComparison.OrdinalIgnoreCase))).Where(x => x.Id != id).ToList();
        int at = beside == null ? 0 : list.FindIndex(x => x.Id == beside);
        if (at < 0) return;
        list.Insert(beside != null && after ? at + 1 : at, same ? item : item with { Folder = folder.Length == 0 ? null : folder });
        if (beside != null) SetManual(folder, true);
        var moved = list.Select(x => x.Id).ToHashSet();
        book.Items.RemoveAll(x => moved.Contains(x.Id));
        book.Items.AddRange(list);
        Refresh(true);
    }

    // Without a neighbor the project goes to the end.
    internal void ArrangeProject(string folder, string? beside, bool after)
    {
        var list = (book.Projects ?? []).ToList();
        int from = list.FindIndex(x => x.Equals(folder, StringComparison.OrdinalIgnoreCase));
        if (from < 0 || folder.Equals(beside, StringComparison.OrdinalIgnoreCase)) return;
        string moving = list[from];
        list.RemoveAt(from);
        int at = beside == null ? list.Count : list.FindIndex(x => x.Equals(beside, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return;
        list.Insert(beside != null && after ? at + 1 : at, moving);
        book = book with { Projects = list };
        Refresh(true);
    }

    // Used once by a restart: puts a listed conversation into a named project.
    internal void Place(Guid id, string folder, string name)
    {
        try { folder = LocalExcerpt.DirectoryPath(LocalExcerpt.WorkstationScope, folder); }
        catch (SetupException) { return; }
        AddProject(folder);
        NameProject(folder, name);
        Arrange(id, folder);
    }

    internal string ProjectName(string? folder) => folder != null && book.Names?.Find(x => x.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) is { } named
        ? named.Name : FolderName.Of(folder);

    // An empty name returns to the name of the folder.
    internal void NameProject(string folder, string name)
    {
        name = name.Trim();
        if (name.Length > 36 || name.Any(char.IsControl)) return;
        var others = (book.Names ?? []).Where(x => !x.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase));
        book = book with { Names = name.Length == 0 || name == FolderName.Of(folder) ? [.. others] : [.. others, new ProjectLabel(folder, name)] };
        Refresh(true);
    }

    private static T? Above<T>(object? from) where T : DependencyObject
    {
        for (var x = from as Visual as DependencyObject; x != null; x = VisualTreeHelper.GetParent(x)) if (x is T found) return found;
        return null;
    }

    private static SessionGroup? GroupOf(GroupItem? item) => (item?.DataContext as CollectionViewGroup)?.Name as SessionGroup;

    // A conversation opens on release, so that pressing it to drag does not switch to it.
    private void PressRow(object sender, MouseButtonEventArgs e)
    {
        (pressedRow, pressedProject, pressedAt) = (Guid.Empty, null, e.GetPosition(Sessions));
        var button = Above<Button>(e.OriginalSource);
        if (button is { Uid: "Project", Tag: SessionGroup group }) pressedProject = group.Folder;
        else if (button == null && Above<ListBoxItem>(e.OriginalSource) is { DataContext: SessionRow row })
        {
            pressedRow = row.Id;
            e.Handled = true;
        }
    }

    private void ReleaseRow(object sender, MouseButtonEventArgs e)
    {
        var id = pressedRow;
        (pressedRow, pressedProject) = (Guid.Empty, null);
        if (id == Guid.Empty || Above<ListBoxItem>(e.OriginalSource) is not { DataContext: SessionRow row } || row.Id != id) return;
        e.Handled = true;
        if (id != CurrentId) Pick(id);
        else Picked?.Invoke(this, EventArgs.Empty);
        // Pick rebuilds the list, so open after this event has finished.
        Dispatcher.BeginInvoke(() => { if (CurrentId == id) Opened?.Invoke(this, EventArgs.Empty); });
    }

    private void DragRow(object sender, MouseEventArgs e)
    {
        if (pressedRow == Guid.Empty && pressedProject == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { (pressedRow, pressedProject) = (Guid.Empty, null); return; }
        var by = e.GetPosition(Sessions) - pressedAt;
        if (Math.Abs(by.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(by.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        // Search results are only a part of the list, so their order means nothing.
        if (Search.Text.Trim().Length > 0) return;
        var data = new DataObject(DragFormat, pressedRow != Guid.Empty ? pressedRow.ToString("D") : "project " + pressedProject);
        (pressedRow, pressedProject) = (Guid.Empty, null);
        try { DragDrop.DoDragDrop(Sessions, data, DragDropEffects.Move); }
        finally { ShowMark(null); }
    }

    // Where something dragged would land. Rect is what the list shows for it: a line, or the project it goes into.
    internal sealed record Spot(string Folder, Guid? Row, string? Project, bool After, Rect Rect);

    internal Spot? SpotAt(Point at, Guid id, string? project)
    {
        var under = Sessions.InputHitTest(at);
        var part = Above<GroupItem>(under);
        if (GroupOf(part) is not { } group) return null;
        Rect Around(FrameworkElement x) => new(x.TranslatePoint(new Point(), Sessions), new Size(x.ActualWidth, x.ActualHeight));
        static Rect Line(Rect box, bool after) => new(box.X + 4, (after ? box.Bottom : box.Top) - 1, Math.Max(0, box.Width - 8), 2);
        if (project != null)
        {
            if (!group.IsProject) return new("", null, null, !group.Recent, Line(Around(part!), !group.Recent));
            var box = Around(part!);
            bool below = at.Y > box.Top + box.Height / 2;
            return new("", null, group.Folder, below, Line(box, below));
        }
        if (Above<ListBoxItem>(under) is { DataContext: SessionRow row } item)
        {
            var box = Around(item);
            bool below = at.Y > box.Top + box.Height / 2;
            return row.Id == id ? null : new(group.Folder, row.Id, null, below, Line(box, below));
        }
        return group.IsProject || group.Recent ? new(group.Folder, null, null, false, Around(part!)) : null;
    }

    private (Spot? Spot, Guid Id, string? Project) Read(DragEventArgs e)
    {
        if (e.Data.GetData(DragFormat) is not string text) return default;
        string? project = text.StartsWith("project ", StringComparison.Ordinal) ? text["project ".Length..] : null;
        Guid.TryParse(text, out var id);
        return (SpotAt(e.GetPosition(Sessions), id, project), id, project);
    }

    private void DragOverList(object sender, DragEventArgs e)
    {
        var (spot, _, _) = Read(e);
        e.Effects = spot == null ? DragDropEffects.None : DragDropEffects.Move;
        e.Handled = true;
        ShowMark(spot?.Rect);
        double y = e.GetPosition(Sessions).Y;
        if (y < 24) Scroller(Sessions)?.LineUp();
        else if (y > Sessions.ActualHeight - 24) Scroller(Sessions)?.LineDown();
    }

    private void DragLeaveList(object sender, DragEventArgs e) => ShowMark(null);

    private void DropOnList(object sender, DragEventArgs e)
    {
        var (spot, id, project) = Read(e);
        e.Handled = true;
        ShowMark(null);
        if (spot == null) return;
        if (project == null) Arrange(id, spot.Folder, spot.Row, spot.After);
        // Above the first project, or below the last one.
        else if (spot.Project == null) ArrangeProject(project, spot.After ? book.Projects?.FirstOrDefault() : null, false);
        else ArrangeProject(project, spot.Project, spot.After);
    }

    private static ScrollViewer? Scroller(DependencyObject from)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = VisualTreeHelper.GetChild(from, i);
            if ((child as ScrollViewer ?? Scroller(child)) is { } found) return found;
        }
        return null;
    }

    private void ShowMark(Rect? rect)
    {
        if (mark == null)
        {
            if (rect == null || AdornerLayer.GetAdornerLayer(Sessions) is not { } layer) return;
            layer.Add(mark = new DropMark(Sessions));
        }
        mark.Show(rect);
    }

    private sealed class DropMark : Adorner
    {
        private Rect? rect;
        internal DropMark(UIElement over) : base(over) => (IsHitTestVisible, IsClipEnabled) = (false, true);
        internal void Show(Rect? value) { rect = value; InvalidateVisual(); }
        protected override void OnRender(DrawingContext drawing)
        {
            if (rect is not { } box) return;
            if (box.Height <= 2) drawing.DrawRoundedRectangle(TerminalPane.Accent, null, box, 1, 1);
            else drawing.DrawRoundedRectangle(null, new Pen(TerminalPane.Accent, 1.5), Rect.Inflate(box, -2, -1), 8, 8);
        }
    }
}
