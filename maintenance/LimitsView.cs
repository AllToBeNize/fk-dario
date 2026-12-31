using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// Both account limits as one mark: 5 hours outside, the week inside.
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

    internal static Brush ColorOf(double? used, Brush usual) => used >= 80 ? High : usual;

    internal void Set(double? five, double? week)
    {
        static int? Whole(double? used) => used == null ? null : (int)Math.Round(used.Value);
        (Five, Week) = (Whole(five), Whole(week));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        Draw(drawing, 15.4, Five, ColorOf(Five, Outer));
        Draw(drawing, 11.2, Week, ColorOf(Week, Inner));
    }

    private void Draw(DrawingContext drawing, double radius, int? percent, Brush color)
    {
        var center = new Point(Width / 2, Height / 2);
        drawing.DrawEllipse(null, new Pen(track, 2.6), center, radius, radius);
        if (percent is not > 0) return;
        var pen = new Pen(color, 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (percent >= 100) { drawing.DrawEllipse(null, pen, center, radius, radius); return; }
        double angle = percent.Value / 100.0 * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            path.ArcTo(new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle)), new Size(radius, radius), 0, percent > 50, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        drawing.DrawGeometry(null, pen, arc);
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
        Show(null, "打开对话后显示。");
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
        AutomationProperties.SetName(bar, name + "用量");
        var reset = Words(12, BoardParts.Quiet);
        reset.Margin = new Thickness(0, 6, 0, 13);
        foreach (var part in new UIElement[] { head, bar, reset }) Children.Add(part);
        return new(value, bar, reset, usual);
    }

    internal void Show(UsageInfo? info, string about)
    {
        static void Fill(Part part, double? used, string? left)
        {
            part.Value.Text = used == null ? "—" : $"{used:0.#}%";
            part.Value.Foreground = LimitRings.ColorOf(used, BoardParts.Text);
            part.Bar.Value = Math.Min(100, used ?? 0);
            part.Bar.Foreground = LimitRings.ColorOf(used, part.Usual);
            part.Reset.Text = used == null ? "暂无数据" : left == null ? "官方未提供重置时间" : $"约 {left}后重置";
        }
        Fill(five, info?.Five, info?.FiveLeft);
        Fill(week, info?.Week, info?.WeekLeft);
        note.Text = about;
    }
}
