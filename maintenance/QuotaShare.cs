namespace JustCode;

// Estimated part of the account limits used by one conversation: its part of the growth of the official
// percentages while it was open here. Use elsewhere at the same time is counted too, so this is a rough guess.
internal sealed record QuotaShare(double Five, double Week, double? LastFive, double? LastWeek, DateTimeOffset At)
{
    // The growth values come from AccountMeter and are already limited to this conversation.
    internal static QuotaShare Next(QuotaShare? before, UsageInfo account, double five, double week, DateTimeOffset time)
    {
        var age = before == null ? TimeSpan.Zero : time - before.At;
        var (usedFive, lastFive) = Step(before?.Five ?? 0, before?.LastFive, account.Five, five, age > TimeSpan.FromHours(5));
        var (usedWeek, lastWeek) = Step(before?.Week ?? 0, before?.LastWeek, account.Week, week, age > TimeSpan.FromDays(7));
        return new(usedFive, usedWeek, lastFive, lastWeek, time);
    }

    private static (double Used, double? Last) Step(double used, double? last, double? current, double growth, bool expired)
    {
        // A clear drop means a new window started, so earlier use no longer counts.
        if (expired || current < last - 0.5) used = 0;
        return (used + growth, current ?? (expired ? null : last));
    }

    internal bool Valid => new[] { Five, Week, LastFive ?? 0, LastWeek ?? 0 }.All(x => double.IsFinite(x) && x is >= 0 and <= 10000);

    internal static string Show(double used) => used < 1 ? "<1%" : $"{used:F0}%";
}