using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace JustCode;

// The last known account limits, so they can be shown before any conversation has had a reply. Percentages and times only.
internal sealed record SavedLimits(double? Five, DateTimeOffset? FiveReset, double? Week, DateTimeOffset? WeekReset, DateTimeOffset At)
{
    private bool Valid => (Five ?? Week) != null && Five is null or (>= 0 and <= 1000) && Week is null or (>= 0 and <= 1000);

    // Past its reset the old number says nothing about the new window.
    internal bool FiveDue(DateTimeOffset now) => FiveReset <= now;
    internal bool WeekDue(DateTimeOffset now) => WeekReset <= now;

    internal static string? Left(DateTimeOffset? reset, DateTimeOffset now)
    {
        if (reset is not { } end || end <= now) return null;
        var left = end - now;
        return left.TotalDays >= 1 ? $"{(int)left.TotalDays} 天 {left.Hours} 小时" : $"{left.Hours} 小时 {left.Minutes} 分钟";
    }

    // The server keeps the numbers of the last reply in any conversation of the account, whichever workstation it came from.
    // It sends durations, so the clocks of the two machines need not agree.
    internal static SavedLimits? FromServer(JsonElement item, DateTimeOffset now)
    {
        if (!item.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Object) return null;
        (double? Used, DateTimeOffset? Reset) Part(string name)
        {
            if (!limits.TryGetProperty(name, out var part) || part.ValueKind != JsonValueKind.Array || part.GetArrayLength() != 2 ||
                part[0].ValueKind != JsonValueKind.Number) return (null, null);
            return (part[0].GetDouble(), part[1].TryGetInt32Safe() is { } seconds ? now.AddSeconds(seconds) : null);
        }
        var (five, week) = (Part("five"), Part("week"));
        int age = limits.TryGetProperty("age", out var since) && since.TryGetInt32Safe() is >= 0 and var value ? value : 0;
        return new SavedLimits(five.Used, five.Reset, week.Used, week.Reset, now.AddSeconds(-age)) is { Valid: true } found ? found : null;
    }

    internal static SavedLimits? Load(string path, byte[] scope)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var data = ProtectedData.Unprotect(File.ReadAllBytes(path), scope, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<SavedLimits>(data) is { Valid: true } saved ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { return null; }
    }

    // Only a convenience: when it cannot be written, the next start shows no numbers until a reply.
    internal void Store(string path, byte[] scope)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), scope, DataProtectionScope.CurrentUser));
            File.Move(temp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            try { File.Delete(temp); }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
        }
    }
}
