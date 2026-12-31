using System.Text.RegularExpressions;

namespace JustCode;

// Account limits seen by several conversations. Each official session only knows the numbers of its own last
// reply, so an idle one keeps reporting old values. The newest window with the highest number is the real one.
internal sealed partial class AccountMeter
{
    private sealed class Window(TimeSpan tolerance)
    {
        internal double? Used;
        internal string? Left;
        private DateTimeOffset? reset;
        internal DateTimeOffset? Reset => reset;

        internal void Restore(double? used, DateTimeOffset? end, DateTimeOffset now) => (Used, reset, Left) = (used, end, SavedLimits.Left(end, now));

        // Returns how much of the limit was used since the previous accepted value.
        internal double Take(double? value, string? left, bool counting, DateTimeOffset now)
        {
            if (value is not { } used) return 0;
            DateTimeOffset? next = Remaining(left) is { } wait ? now + wait : null;
            bool renewed = Used != null && (reset is { } old && next is { } later ? later > old + tolerance
                : reset is { } passed ? now > passed : used < Used - 0.5);
            bool stale = !renewed && Used is { } known && (used < known || reset is { } current && next is { } earlier && earlier < current - tolerance);
            if (stale) return 0;
            double growth = !counting || Used is not { } before ? 0 : renewed ? used : used - before;
            (Used, Left) = (used, left);
            if (next != null || renewed) reset = next;
            return growth;
        }
    }

    private readonly Window five = new(TimeSpan.FromMinutes(10)), week = new(TimeSpan.FromHours(3));
    private bool counting;

    // Usage while no conversation is open here belongs to none of them.
    internal void Pause() => counting = false;

    // Starts from the numbers saved for this account, so an idle conversation cannot bring back older ones.
    internal void Restore(SavedLimits? saved, DateTimeOffset now)
    {
        counting = false;
        five.Restore(saved?.Five, saved?.FiveReset, now);
        week.Restore(saved?.Week, saved?.WeekReset, now);
    }

    // After a reset an idle conversation repeats its old number without a time. The known time stays with it.
    internal SavedLimits Saved(SavedLimits? before, DateTimeOffset now) => new(
        five.Used, five.Reset ?? (five.Used == before?.Five ? before?.FiveReset : null),
        week.Used, week.Reset ?? (week.Used == before?.Week ? before?.WeekReset : null), now);

    internal (double Five, double Week) Take(UsageInfo value, DateTimeOffset now)
    {
        if ((value.Five ?? value.Week) == null) return (0, 0);
        var growth = (five.Take(value.Five, value.FiveLeft, counting, now), week.Take(value.Week, value.WeekLeft, counting, now));
        counting = true;
        return growth;
    }

    internal UsageInfo Apply(UsageInfo value) => value with
    { Five = five.Used, FiveLeft = five.Left, Week = week.Used, WeekLeft = week.Left };

    internal static TimeSpan? Remaining(string? left)
    {
        if (left == null) return null;
        int Part(string unit) => Regex.Match(left, @"(\d+) " + unit) is { Success: true } found ? int.Parse(found.Groups[1].Value) : 0;
        return new TimeSpan(Part("天"), Part("小时"), Part("分钟"), 0);
    }

    // Splits growth by what each conversation cost since the last split. Without costs, the reporting one gets it.
    internal static double[] Split(double growth, double[] costs, int reporter)
    {
        double total = costs.Sum();
        return costs.Select((cost, i) => total > 0 ? growth * cost / total : i == reporter ? growth : 0).ToArray();
    }
}
