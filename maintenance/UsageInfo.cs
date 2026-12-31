using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;

namespace JustCode;

// Numbers from the official status line. Null means the server did not report the value, never zero.
internal sealed record UsageInfo(double? Five, string? FiveLeft, double? Week, string? WeekLeft, int? Context, string? Tokens, double? Cost,
    int? Cpu, int? Memory, int? Disk, string? Model = null, string? Effort = null)
{
    // The official percentage counts toward automatic compaction, which can come well before the model's own limit.
    internal string ContextDetail
    {
        get
        {
            if (Context == null) return "上下文用量暂未提供";
            string text = $"上下文已用 {Context}%";
            var size = System.Text.RegularExpressions.Regex.Match(Tokens ?? "", @"^(\d+)k / (\d+)k$");
            if (!size.Success) return text;
            double used = double.Parse(size.Groups[1].Value), full = double.Parse(size.Groups[2].Value);
            text += $"，{used:F0}k tokens";
            double limit = Context >= 5 ? used / Context.Value * 100 : full;
            return limit < full * 0.9 ? text + $"\n到约 {Math.Round(limit / 10) * 10:F0}k 时自动压缩（按此计算百分比），模型上限 {full:F0}k"
                : text + $"\n上限 {full:F0}k";
        }
    }

    internal static UsageInfo? Parse(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        int? Number(string name) => data.TryGetProperty(name, out var value) && value.TryGetInt32Safe() is >= 0 and <= 1000 and var n ? n : null;
        string? Left(string name) => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 and <= 12 } text ? text.Replace("d", " 天 ").Replace("h", " 小时 ").Replace("m", " 分钟").Trim() : null;
        string? Text(string name) => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
            value.GetString() is { Length: > 0 and <= 40 } text ? text : null;
        double? Share(string name) => data.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetDouble(out double share) && share is >= 0 and <= 1000 ? share : null;
        string? tokens = data.TryGetProperty("tokens", out var size) && size.ValueKind == JsonValueKind.String &&
            size.GetString() is { Length: > 0 and <= 24 } shown ? shown.Replace("/", " / ") : null;
        double? cost = data.TryGetProperty("cost", out var money) && money.ValueKind == JsonValueKind.Number &&
            money.TryGetDouble(out double amount) && amount is >= 0 and < 1e6 ? amount : null;
        return new(Share("five"), Left("fiveLeft"), Share("week"), Left("weekLeft"), Number("context"), tokens, cost,
            Number("cpu"), Number("memory"), Number("disk"), Text("model"), Text("effort"));
    }
}

internal static class JsonNumbers
{
    internal static int? TryGetInt32Safe(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
}

// A share as a small ring: the context window, the account limits and the server load.
internal sealed class ContextRing : FrameworkElement
{
    private readonly Pen track, normal, high;
    private readonly string name;
    private readonly int limit;
    private int? percent;

    internal ContextRing(double size = 18, double thick = 3, string name = "上下文", int limit = 80)
    {
        (this.name, this.limit) = (name, limit);
        track = new Pen(Theme.Of(92, 99, 96), thick);
        normal = new Pen(Theme.Of(143, 187, 255), thick);
        high = new Pen(Theme.Of(240, 163, 94), thick);
        Width = Height = size;
        VerticalAlignment = VerticalAlignment.Center;
        Set(null);
    }

    internal int? Percent => percent;

    internal void Set(int? value)
    {
        percent = value;
        AutomationProperties.SetName(this, value == null ? name + "用量未知" : $"{name}已用 {value}%");
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double center = Width / 2, radius = center - track.Thickness / 2;
        drawing.DrawEllipse(null, track, new Point(center, center), radius, radius);
        if (percent is not > 0) return;
        var pen = percent >= limit ? high : normal;
        if (percent >= 100) { drawing.DrawEllipse(null, pen, new Point(center, center), radius, radius); return; }
        double angle = percent.Value / 100.0 * 2 * Math.PI;
        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(new Point(center, center - radius), false, false);
            path.ArcTo(new Point(center + radius * Math.Sin(angle), center - radius * Math.Cos(angle)),
                new Size(radius, radius), 0, percent > 50, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        drawing.DrawGeometry(null, pen, arc);
    }
}

public partial class MainWindow
{
    private UsageInfo? usage;
    private readonly AccountMeter meter = new();

    private void UsageChanged(UsageInfo? value, LiveSession? from = null)
    {
        usage = value;
        // Account limits stay valid after a session ends; server load does not.
        if (value != null)
        {
            var now = DateTimeOffset.Now;
            var (five, week) = meter.Take(value, now);
            var account = meter.Apply(value);
            // A conversation without a reply yet has no limits; what is shown stays, with its own time.
            if ((value.Five ?? value.Week) != null && !SessionDesk.Synced)
            {
                SessionDesk.ShowLimits(account);
                SessionDesk.KeepLimits(meter.Saved(SessionDesk.LastLimits, now));
            }
            if (from != null) ShareGrowth(from, value, account, five, week, now);
        }
        ShowServerLoad();
    }

    // Conversations running at the same time draw on the same limits, so growth is divided by their estimated cost.
    private void ShareGrowth(LiveSession from, UsageInfo value, UsageInfo account, double five, double week, DateTimeOffset now)
    {
        if (value.Cost is { } cost)
        {
            // Cost from before this start, or before /clear, is not new usage.
            if (from.Cost == null || cost < from.Cost) from.FiveCost = from.WeekCost = cost;
            from.Cost = cost;
        }
        if ((account.Five ?? account.Week) == null) return;
        int reporter = lives.IndexOf(from);
        double[] Parts(double growth, Func<LiveSession, double> settled) =>
            AccountMeter.Split(growth, lives.Select(x => Math.Max(0, (x.Cost ?? 0) - settled(x))).ToArray(), reporter);
        var fives = Parts(five, x => x.FiveCost);
        var weeks = Parts(week, x => x.WeekCost);
        for (int i = 0; i < lives.Count; i++)
        {
            var live = lives[i];
            if (five > 0) live.FiveCost = live.Cost ?? 0;
            if (week > 0) live.WeekCost = live.Cost ?? 0;
            if (live != from && fives[i] == 0 && weeks[i] == 0) continue;
            var share = QuotaShare.Next(SessionDesk.ShareOf(live.Id), account, fives[i], weeks[i], now);
            SessionDesk.SetShare(live.Id, share);
            live.Pane?.ShowShare(share);
        }
    }

    private string? delay;
    private bool slow, pinging;
    private DateTimeOffset pinged;

    // The management connection has finer samples. Without it, use what the running session reports.
    private void ShowServerLoad()
    {
        if (watching != null || monitored) return;
        if (lives.Count == 0) delay = null;
        Vitals.DisplayShares(usage?.Cpu, usage?.Memory, usage?.Disk, delay, slow);
        if (lives.Count > 0) _ = MeasureDelay();
    }

    // One small echo to the user's own server while its load is shown. No extra SSH login is made.
    private async Task MeasureDelay()
    {
        if (pinging || DateTimeOffset.Now - pinged < TimeSpan.FromSeconds(4)) return;
        pinging = true;
        long? time = null;
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(DayHost.Text.Trim().Trim('[', ']'), 2000);
            if (reply.Status == System.Net.NetworkInformation.IPStatus.Success) time = reply.RoundtripTime;
        }
        catch (Exception ex) when (ex is System.Net.NetworkInformation.PingException or InvalidOperationException or ArgumentException) { }
        finally
        {
            pinging = false;
            pinged = DateTimeOffset.Now;
        }
        if (lives.Count == 0 && !monitored) return;
        delay = time == null ? "—" : time < 1 ? "<1 ms" : $"{time} ms";
        slow = time is null or >= 150;
        if (watching != null) return;
        if (!monitored) Vitals.DisplayShares(usage?.Cpu, usage?.Memory, usage?.Disk, delay, slow);
        else if (load.Memory != null) ShowLoad();
    }
}
