using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace JustCode;

// Order in the conversation list: as the user dragged it, and whatever has something new goes to the top of its group.
// Dragging also moves a conversation into or out of a project. Only the local list changes.
public partial class SessionPanel
{
    private const string DragFormat = "JustCode.SessionList";
    private Guid pressedRow;
    private string? pressedProject;
    private Point pressedAt;
    private DropMark? mark;
    private FrameworkElement? pressedItem;
    private string pressedName = "";
    private bool dragging, stale;

    // Next to another conversation, or without one: only into that project.
    internal void Arrange(Guid id, string folder, Guid? beside = null, bool after = false)
    {
        if (id == beside || book.Items.Find(x => x.Id == id) is not { } item) return;
        bool same = folder.Equals(item.Folder ?? "", StringComparison.OrdinalIgnoreCase);
        if (beside == null && same) return;
        var list = book.Items.Where(x => x.Id != id && folder.Equals(x.Folder ?? "", StringComparison.OrdinalIgnoreCase)).ToList();
        int at = beside == null ? 0 : list.FindIndex(x => x.Id == beside);
        if (at < 0) return;
        list.Insert(beside != null && after ? at + 1 : at, same ? item : item with { Folder = folder.Length == 0 ? null : folder });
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
        if (button is { Uid: "Project", Tag: SessionGroup group }) (pressedProject, pressedItem, pressedName) = (group.Folder, Above<GroupItem>(button), group.Name);
        else if (button == null && Above<ListBoxItem>(e.OriginalSource) is { DataContext: SessionRow row } item)
        {
            (pressedRow, pressedItem, pressedName) = (row.Id, item, row.Label);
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
        // The name follows the mouse, and what is being moved stays behind faintly.
        var source = pressedItem;
        using var ghost = new DragGhost(Sessions, pressedName);
        GiveFeedbackEventHandler follow = (_, x) =>
        {
            x.UseDefaultCursors = false;
            x.Handled = true;
            Mouse.SetCursor(x.Effects == DragDropEffects.None ? Cursors.No : Cursors.Arrow);
            ghost.Follow();
        };
        dragging = true;
        if (source != null) source.Opacity = 0.35;
        Sessions.GiveFeedback += follow;
        try { DragDrop.DoDragDrop(Sessions, data, DragDropEffects.Move); }
        finally
        {
            Sessions.GiveFeedback -= follow;
            EndDrag();
            if (source != null) source.Opacity = 1;
        }
    }

    private void EndDrag()
    {
        ShowMark(null);
        dragging = false;
        if (!stale) return;
        stale = false;
        ShowRows();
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
        EndDrag();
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

    // A small card beside the mouse. It lets the mouse through, or the list below would never see the drop.
    internal sealed class DragGhost : IDisposable
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Dot { public int X, Y; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out Dot at);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetStyle(nint window, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetStyle(nint window, int index, nint value);

        private readonly System.Windows.Controls.Primitives.Popup popup;
        private readonly Visual near;

        internal DragGhost(Visual near, string name)
        {
            this.near = near;
            var text = new TextBlock { Text = name, FontSize = 13, MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.Of(236, 238, 237) };
            popup = new()
            {
                AllowsTransparency = true, Focusable = false, IsHitTestVisible = false, Placement = System.Windows.Controls.Primitives.PlacementMode.AbsolutePoint,
                Child = new Border
                {
                    Child = text, Padding = new Thickness(12, 7, 12, 7), CornerRadius = new CornerRadius(9), Background = Theme.Of(54, 58, 56), BorderBrush = Theme.Of(86, 93, 90),
                    BorderThickness = new Thickness(1), Opacity = 0.95, Margin = new Thickness(0, 0, 8, 8),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 2, Opacity = 0.35 }
                }
            };
            Follow();
            popup.IsOpen = true;
            if (PresentationSource.FromVisual(popup.Child) is System.Windows.Interop.HwndSource window)
                SetStyle(window.Handle, -20, GetStyle(window.Handle, -20) | 0x20 | 0x08000000);
        }

        internal bool Shown => popup.IsOpen;

        internal void Follow()
        {
            if (!GetCursorPos(out var dot) || PresentationSource.FromVisual(near)?.CompositionTarget is not { } target) return;
            var at = target.TransformFromDevice.Transform(new Point(dot.X, dot.Y));
            (popup.HorizontalOffset, popup.VerticalOffset) = (at.X + 14, at.Y + 10);
        }

        public void Dispose() => popup.IsOpen = false;
    }

    private sealed class DropMark : Adorner
    {
        private Rect? rect;
        internal DropMark(UIElement over) : base(over) => (IsHitTestVisible, IsClipEnabled) = (false, true);
        internal void Show(Rect? value) { rect = value; InvalidateVisual(); }
        protected override void OnRender(DrawingContext drawing)
        {
            if (rect is not { } box) return;
            var color = ((SolidColorBrush)TerminalPane.Accent).Color;
            if (box.Height <= 2)
            {
                drawing.DrawRoundedRectangle(TerminalPane.Accent, null, box, 1, 1);
                drawing.DrawEllipse(Theme.Of(31, 33, 32), new Pen(TerminalPane.Accent, 2), new Point(box.X + 3, box.Y + 1), 3.5, 3.5);
            }
            else drawing.DrawRoundedRectangle(new SolidColorBrush(color) { Opacity = 0.14 }, new Pen(TerminalPane.Accent, 1.5), Rect.Inflate(box, -2, -1), 8, 8);
        }
    }
}
