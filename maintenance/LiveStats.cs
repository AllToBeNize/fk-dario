using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace JustCode;

internal readonly record struct Counters(long Ticks, long Idle, long TotalKiB, long AvailableKiB,
    long DiskTotalKiB, long DiskUsedKiB)
{
    internal static Counters Parse(string line)
    {
        var fields = line.Split(' ');
        if (fields.Length != 6) throw new InvalidDataException();
        long Read(int i) => long.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out long n)
            ? n : throw new InvalidDataException();
        var result = new Counters(Read(0), Read(1), Read(2), Read(3), Read(4), Read(5));
        if (result.Idle > result.Ticks || result.TotalKiB <= 0 || result.AvailableKiB > result.TotalKiB ||
            result.DiskUsedKiB > result.DiskTotalKiB)
            throw new InvalidDataException();
        return result;
    }

    internal LiveStats Since(Counters previous, int milliseconds)
    {
        long ticks = Ticks - previous.Ticks, idle = Idle - previous.Idle;
        double? cpu = ticks > 0 && idle >= 0 && idle <= ticks ? 100.0 * (ticks - idle) / ticks : null;
        return new(milliseconds, cpu, TotalKiB - AvailableKiB, TotalKiB, DiskUsedKiB, DiskTotalKiB);
    }
}

internal sealed record LiveStats(int RoundTripMs, double? Cpu, long UsedKiB, long TotalKiB,
    long DiskUsedKiB, long DiskTotalKiB)
{
    internal double Memory => 100.0 * UsedKiB / TotalKiB;
    internal double? Disk => DiskTotalKiB > 0 ? 100.0 * DiskUsedKiB / DiskTotalKiB : null;
}

internal sealed partial class VpsSession
{
    private static string MetricsCommand()
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("metrics.py")
            ?? throw new SetupException("缺少只读状态查询。");
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return "exec /usr/bin/python3 -I -B -u -c 'import base64;exec(base64.b64decode(\"" +
            Convert.ToBase64String(bytes.ToArray()) + "\"))'";
    }

    // One non-privileged SSH channel for all samples. The initial snapshot excludes
    // channel setup and interpreter startup from subsequent round-trip measurements.
    internal async Task MonitorAsync(Action<LiveStats> update, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var command = client.CreateCommand(MetricsCommand());
        var execution = command.ExecuteAsync(limit.Token);
        using var input = command.CreateInputStream();
        var output = command.OutputStream;
        async Task<Counters> Read()
        {
            var bytes = new byte[128];
            int count = 0;
            while (count < bytes.Length)
            {
                int n = await output.ReadAsync(bytes.AsMemory(count), limit.Token)
                    .AsTask().WaitAsync(limit.Token).ConfigureAwait(false);
                if (n == 0) throw new EndOfStreamException();
                count += n;
                if (bytes[count - 1] == 10)
                    return Counters.Parse(Encoding.ASCII.GetString(bytes, 0, count - 1));
            }
            throw new InvalidDataException();
        }
        try
        {
            var prior = await Read().ConfigureAwait(false);
            int delay = 750;
            while (true)
            {
                limit.CancelAfter(Timeout.InfiniteTimeSpan);
                await Task.Delay(delay, stop).ConfigureAwait(false);
                limit.CancelAfter(TimeSpan.FromSeconds(6));
                long start = Stopwatch.GetTimestamp();
                input.Write("?\n"u8);
                var next = await Read().ConfigureAwait(false);
                int elapsed = Math.Max(1, (int)Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds));
                update(next.Since(prior, elapsed));
                prior = next;
                delay = 3000;
            }
        }
        finally
        {
            input.Close();
            try { await execution.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception) when (limit.IsCancellationRequested) { }
        }
    }
}
