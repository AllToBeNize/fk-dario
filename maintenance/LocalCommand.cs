using System.Diagnostics;
using System.IO;
using System.Text;

namespace JustCode;

internal sealed record CommandRequest(string Command, int TimeoutSeconds, string? WorkingDirectory = null);
internal sealed record CommandAnswer(bool Ok, string Message);

// Runs a local PowerShell command with the user's Windows permissions and selected working directory.
internal static class LocalShell
{
    private const int MaxCommand = 8192;
    private const int MaxStream = 32 * 1024;

    internal static async Task<CommandAnswer> Run(string workspace, CommandRequest request, string? device = null,
        string? auditDirectory = null, CancellationToken stop = default)
    {
        if (request.TimeoutSeconds is < 1 or > 600 || request.Command.Trim().Length == 0 ||
            Encoding.UTF8.GetByteCount(request.Command) > MaxCommand)
            return new CommandAnswer(false, "Unavailable");
        string directory;
        try { directory = LocalExcerpt.DirectoryPath(workspace, request.WorkingDirectory ?? ""); }
        catch (Exception ex) when (ex is SetupException or IOException or UnauthorizedAccessException or ArgumentException)
        { return new CommandAnswer(false, "本地工作目录不可用：" + ex.Message); }
        var start = new ProcessStartInfo("powershell.exe")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command",
                     "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false); $OutputEncoding=[Console]::OutputEncoding; " +
                     request.Command })
            start.ArgumentList.Add(argument);
        Process? process = null;
        try
        {
            process = new Process { StartInfo = start };
            if (!process.Start()) return new CommandAnswer(false, "无法启动本地命令。");
            var stdout = ReadLimited(process.StandardOutput, MaxStream);
            var stderr = ReadLimited(process.StandardError, MaxStream);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds));
            bool finished = false, timedOut = false, canceled = false;
            try
            {
                await process.WaitForExitAsync(deadline.Token);
                finished = true;
            }
            catch (OperationCanceledException)
            {
                timedOut = !stop.IsCancellationRequested;
                canceled = stop.IsCancellationRequested;
                try { process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }
            var (outText, outTruncated) = await Wait(stdout);
            var (errText, errTruncated) = await Wait(stderr);
            if (canceled || stop.IsCancellationRequested)
            {
                LocalEdit.RecordCommand(workspace, device, "canceled", auditDirectory);
                return new CommandAnswer(false, "Declined");
            }
            if (!finished || timedOut)
            {
                LocalEdit.RecordCommand(workspace, device, "timeout", auditDirectory);
                return new CommandAnswer(false, "Command timed out after " + request.TimeoutSeconds + " seconds." +
                    Output(outText, outTruncated, errText, errTruncated, -1));
            }
            int exit = process.ExitCode;
            LocalEdit.RecordCommand(workspace, device, "exit:" + exit, auditDirectory);
            return new CommandAnswer(true, Output(outText, outTruncated, errText, errTruncated, exit));
        }
        catch (Exception)
        {
            try { process?.Kill(entireProcessTree: true); } catch { }
            LocalEdit.RecordCommand(workspace, device, "failed", auditDirectory);
            return new CommandAnswer(false, "Local command failed to start or finish.");
        }
        finally { process?.Dispose(); }
    }

    private static async Task<(string Text, bool Truncated)> ReadLimited(StreamReader reader, int limit)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        bool truncated = false;
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory());
            if (count == 0) break;
            if (text.Length < limit)
            {
                int take = Math.Min(count, limit - text.Length);
                text.Append(buffer, 0, take);
                if (take < count) truncated = true;
            }
            else truncated = true;
        }
        return (text.ToString(), truncated);
    }

    private static async Task<(string Text, bool Truncated)> Wait(Task<(string Text, bool Truncated)> task)
    {
        try { return await task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch { return ("", false); }
    }

    private static string Output(string stdout, bool outTruncated, string stderr, bool errTruncated, int exit)
    {
        var text = new StringBuilder();
        if (exit >= 0) text.Append("Exit code: ").Append(exit).Append('\n');
        if (stdout.Length > 0 || outTruncated)
        {
            text.Append("[stdout]\n").Append(stdout);
            if (outTruncated) text.Append("\n… stdout truncated.");
            text.Append('\n');
        }
        if (stderr.Length > 0 || errTruncated)
        {
            text.Append("[stderr]\n").Append(stderr);
            if (errTruncated) text.Append("\n… stderr truncated.");
            text.Append('\n');
        }
        if (text.Length == 0) text.Append("(no output)");
        return text.ToString();
    }
}
