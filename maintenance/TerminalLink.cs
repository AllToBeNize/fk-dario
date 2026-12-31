using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace JustCode;

internal sealed class TerminalLink
{
    private readonly Channel<string> input = Channel.CreateBounded<string>(128);

    internal bool Input(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > 32768) return false;
        return input.Writer.TryWrite(JsonSerializer.Serialize(Convert.ToBase64String(bytes)));
    }

    internal bool Resize(int cols, int rows) => cols is >= 2 and <= 1000 && rows is >= 2 and <= 1000 &&
        input.Writer.TryWrite($"[{cols},{rows}]");

    private async Task Send(Stream stream, CancellationToken ct)
    {
        await foreach (string line in input.Reader.ReadAllAsync(ct))
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\n"), ct);
            await stream.FlushAsync(ct);
        }
    }

    internal static SshClient Client(ToolIdentity identity, PrivateKeyAuthenticationMethod auth) =>
        new(SshPath.Direct.For(identity.Host,identity.Port,identity.User,auth)) { KeepAliveInterval = TimeSpan.FromSeconds(15) };

    // Accepts only the host key the user already confirmed.
    internal static async Task Open(SshClient ssh, ToolIdentity identity, string known, CancellationToken ct, CancellationToken stop)
    {
        bool hostRejected = false;
        ssh.HostKeyReceived += (_,e) =>
        {
            e.CanTrust = false;
            var pin = "SHA256:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = VpsSession.SavedFingerprint(identity.Host,identity.Port,known) == pin;
            hostRejected = !e.CanTrust;
        };
        try { await ssh.ConnectAsync(ct); }
        catch (Exception error) when (!stop.IsCancellationRequested)
        { throw SshPath.ConnectionFailure(error, hostRejected, "终端"); }
    }

    private sealed record Line(SshCommand Command, Task Done, Stream Input, Stream Output);

    // The conversation runs in its own process on the server and outlives this connection.
    internal bool Lasting { get; private set; }
    // It was already running when this window connected.
    internal bool Attached { get; private set; }
    // Another window took it over.
    internal bool Taken { get; private set; }

    // The server entry was too old to take the rules along the last time.
    internal static bool RulesLeft { get; private set; }

    internal bool Stop() => Lasting && input.Writer.TryWrite("{\"stop\":true}");

    // Null when the server entry does not know this command yet. Nothing has been started in that case.
    private static async Task<Line?> Begin(SshClient ssh, string name, string request, bool optional, CancellationToken ct)
    {
        var command = ssh.CreateCommand(name);
        try
        {
            var done = command.ExecuteAsync(ct);
            var stdin = command.CreateInputStream();
            var output = command.OutputStream;
            byte[] expected = Encoding.ASCII.GetBytes(name + "\n"), header = new byte[expected.Length];
            int count = 0;
            try
            {
                await stdin.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"),ct);
                await stdin.FlushAsync(ct);
            }
            catch (Exception error) when (optional && error is SshException or IOException or ObjectDisposedException) { }
            while (count < header.Length)
            {
                int read = await output.ReadAsync(header.AsMemory(count),ct).AsTask().WaitAsync(ct);
                if (read == 0) break;
                count += read;
            }
            if (count == 0 && optional)
            {
                command.Dispose();
                return null;
            }
            if (count < header.Length) throw new EndOfStreamException();
            if (!header.AsSpan().SequenceEqual(expected)) throw new SetupException("终端入口不匹配，已停止传输。");
            return new Line(command, done, stdin, output);
        }
        catch (Exception error)
        {
            try { command.Dispose(); } catch (Exception late) when (late is SshException or IOException or ObjectDisposedException) { }
            if (optional && ssh.IsConnected && !ct.IsCancellationRequested && error is SshException or InvalidOperationException) return null;
            throw;
        }
    }

    private static async Task<string> State(Stream output, CancellationToken ct)
    {
        var raw = new List<byte>();
        var single = new byte[1];
        while (raw.Count < 256)
        {
            await output.ReadExactlyAsync(single,ct).AsTask().WaitAsync(ct);
            if (single[0] == '\n')
            {
                using var doc = JsonDocument.Parse(raw.ToArray());
                return doc.RootElement.GetProperty("state").GetString() ?? "";
            }
            raw.Add(single[0]);
        }
        throw new InvalidDataException();
    }

    // Ends a conversation that runs on the server without a window here.
    internal static async Task Finish(ToolIdentity identity, string known, Guid id)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = Client(identity, auth);
        await Open(ssh, identity, known, limit.Token, CancellationToken.None);
        var line = await Begin(ssh, "justcode-terminal-v2", JsonSerializer.Serialize(new { project = identity.Project, stop = id }), true, limit.Token);
        if (line == null) return;
        try { await State(line.Output, limit.Token); }
        finally { ssh.Disconnect(); }
    }

    // Deletes the records of one conversation on the server. Returns only when the server confirmed it.
    internal static async Task Erase(ToolIdentity identity, string known, Guid id)
    {
        const string old = "服务器上的会话入口还是旧版，不能删除对话。请先点“更新会话入口”。";
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = Client(identity, auth);
        await Open(ssh, identity, known, limit.Token, CancellationToken.None);
        var line = await Begin(ssh, "justcode-terminal-v2", JsonSerializer.Serialize(new { project = identity.Project, delete = id }), true, limit.Token)
            ?? throw new SetupException(old);
        try
        {
            string state;
            try { state = await State(line.Output, limit.Token); }
            catch (EndOfStreamException) { throw new SetupException(old); }
            if (state != "deleted") throw new SetupException("服务器没有删干净，对话仍保留在列表里。请稍后再试。");
        }
        finally { ssh.Disconnect(); }
    }

    internal async Task Run(ToolIdentity identity, string known, string request,
        Action ready, Action<string> render, CancellationToken stop, Action<SshClient, CancellationToken>? opened = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = deadline.Token;
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = Client(identity, auth);
        await Open(ssh, identity, known, ct, stop);
        // Rules need the newest entry. An older one still opens the conversation, without them.
        bool ruled = JsonNode.Parse(request) is JsonObject { } whole && whole.ContainsKey("rules");
        var line = ruled ? await Begin(ssh, "justcode-terminal-v3", request, true, ct) : null;
        if (ruled)
        {
            RulesLeft = line == null;
            var plain = JsonNode.Parse(request)!.AsObject();
            plain.Remove("rules");
            request = plain.ToJsonString();
        }
        line ??= await Begin(ssh, "justcode-terminal-v2", request, true, ct);
        bool lasting = line != null;
        line ??= await Begin(ssh, "justcode-terminal-v1", request, false, ct) ?? throw new IOException();
        using var command = line.Command;
        var (_, done, stdin, output) = line;
        try
        {
            if (lasting)
            {
                string state = await State(output, ct);
                if (state == "full") throw new SetupException("服务器上已有 8 个对话正在处理，请等其中一个完成，或右键停止一个。");
                if (state == "none") throw new SetupException("这个对话在服务器上已经结束，发送消息可以继续。");
                if (state is not ("started" or "attached")) throw new SetupException("终端入口不匹配，已停止传输。");
                Attached = state == "attached";
                Lasting = true;
            }
            deadline.CancelAfter(Timeout.Infinite);
            ready();
            opened?.Invoke(ssh, ct);
            var sending = Send(stdin,ct);
            var buffer = new byte[16384];
            while (true)
            {
                var read = output.ReadAsync(buffer.AsMemory(),ct).AsTask();
                if (await Task.WhenAny(read,sending).WaitAsync(ct) == sending) throw new IOException();
                int count = await read;
                if (count == 0) break;
                render(Convert.ToBase64String(buffer,0,count));
            }
            await done.WaitAsync(TimeSpan.FromSeconds(3),ct);
            if (Lasting && command.ExitStatus == 3)
            {
                Taken = true;
                throw new SetupException("这个对话已在另一个窗口打开。在这里发送消息可以接回来。");
            }
            if (command.ExitStatus != 0) throw new IOException();
        }
        finally
        {
            deadline.Cancel();
            input.Writer.TryComplete();
            try { stdin.Dispose(); }
            catch (Exception error) when (error is SshException or IOException or ObjectDisposedException) { }
            ssh.Disconnect();
            try { await done.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
