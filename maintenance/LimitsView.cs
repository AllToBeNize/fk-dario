using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// Both account limits as one ring: the upper half is the 5 hours, the lower half the week. Both show what is left:
// full after a reset, empty when used up.
internal sealed class LimitRings : FrameworkElement
{
    internal static readonly Brush Outer = Theme.Of(143, 187, 255), Inner = Theme.Of(111, 143, 189), High = Theme.Of(240, 163, 94);
    private static readonly Brush track = Theme.Of(60, 65, 63);
    internal int? Five { get; private set; }
    internal int? Week { get; private set; }

    internal LimitRings()
    {
        Width = Height = 34;
        VerticalAlignment = VerticalAlignment.Center;
    }

    internal static double? Left(double? used) => used == null ? null : Math.Clamp(100 - used.Value, 0, 100);

    internal static Brush ColorOf(double? used, Brush usual) => used >= 80 ? High : usual;

    // Takes the used share, as the official status reports it.
    internal void Set(double? five, double? week)
    {
        static int? Whole(double? used) => used == null ? null : (int)Math.Round(used.Value);
        (Five, Week) = (Whole(Left(five)), Whole(Left(week)));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        // Degrees clockwise from the right-hand side. A small gap on both sides keeps the halves apart.
        Draw(drawing, 192, 156, Five, ColorOf(100 - Five, Outer));
        Draw(drawing, 168, -156, Week, ColorOf(100 - Week, Inner));
    }

    private void Draw(DrawingContext drawing, double start, double sweep, int? percent, Brush color)
    {
        void Arc(double share, Brush brush)
        {
            const double radius = 14.5;
            Point At(double degrees) => new(Width / 2 + radius * Math.Cos(degrees * Math.PI / 180), Height / 2 + radius * Math.Sin(degrees * Math.PI / 180));
            var arc = new StreamGeometry();
            using (var path = arc.Open())
            {
                path.BeginFigure(At(start), false, false);
                path.ArcTo(At(start + sweep * share), new Size(radius, radius), 0, false, sweep > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
            }
            arc.Freeze();
            drawing.DrawGeometry(null, new Pen(brush, 3.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
        }
        Arc(1, track);
        if (percent is > 0) Arc(Math.Min(100, percent.Value) / 100.0, color);
    }
}

// The hover card of the limits: a bar for each, and when it starts again.
internal sealed class LimitsDetails : StackPanel
{
    private sealed record Part(TextBlock Value, ProgressBar Bar, TextBlock Reset, Brush Usual);
    private readonly Part five, week;
    private readonly TextBlock note;

    private static TextBlock Words(double size, Brush color) => new() { FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap };

    internal LimitsDetails()
    {
        Width = 210;
        Margin = new Thickness(3, 4, 3, 2);
        five = Add("5 小时", LimitRings.Outer);
        week = Add("本周", LimitRings.Inner);
        note = Words(11.5, BoardParts.Quiet);
        Children.Add(new Border { BorderBrush = Theme.Of(60, 65, 63), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Child = note });
        Show(null, "收到第一条回复后显示。");
    }

    private Part Add(string name, Brush usual)
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var value = Words(13, BoardParts.Text);
        DockPanel.SetDock(value, Dock.Right);
        var label = Words(13, BoardParts.Text);
        label.Text = name;
        head.Children.Add(value);
        head.Children.Add(label);
        var bar = new ProgressBar { Height = 4, MinHeight = 4, Maximum = 100, Background = Theme.Of(60, 65, 63), Foreground = usual, BorderThickness = new Thickness(0), Focusable = false };
        AutomationProperties.SetName(bar, name + "剩余");
        var reset = Words(12, BoardParts.Quiet);
        reset.Margin = new Thickness(0, 6, 0, 13);
        foreach (var part in new UIElement[] { head, bar, reset }) Children.Add(part);
        return new(value, bar, reset, usual);
    }

    internal void Show(UsageInfo? info, string about, bool fiveDue = false, bool weekDue = false)
    {
        static void Fill(Part part, double? used, string? left, bool due)
        {
            part.Value.Text = used == null ? "—" : $"剩余 {LimitRings.Left(used):0.#}%";
            part.Value.Foreground = LimitRings.ColorOf(used, BoardParts.Text);
            part.Bar.Value = LimitRings.Left(used) ?? 0;
            part.Bar.Foreground = LimitRings.ColorOf(used, part.Usual);
            part.Reset.Text = due ? "已到重置时间，待刷新" : used == null ? "暂无数据" : left == null ? "官方未提供重置时间" : $"约 {left}后重置";
        }
        Fill(five, info?.Five, info?.FiveLeft, fiveDue);
        Fill(week, info?.Week, info?.WeekLeft, weekDue);
        note.Text = about;
    }
}
