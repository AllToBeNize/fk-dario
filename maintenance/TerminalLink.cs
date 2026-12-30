using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Renci.SshNet;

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

    internal async Task Run(ToolIdentity identity, string known, string request,
        Action ready, Action<string> render, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        var ct = deadline.Token;
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = new SshClient(SshPath.Direct.For(identity.Host,identity.Port,identity.User,auth))
            { KeepAliveInterval = TimeSpan.FromSeconds(15) };
        ssh.HostKeyReceived += (_,e) =>
        {
            e.CanTrust = false;
            var pin = "SHA256:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = VpsSession.SavedFingerprint(identity.Host,identity.Port,known) == pin;
        };
        try { await ssh.ConnectAsync(ct); }
        catch when (!stop.IsCancellationRequested) { throw new SetupException("SSH 未通过。请核对指纹、直连网络和项目终端公钥授权。"); }
        using var command = ssh.CreateCommand("justcode-terminal-v1");
        var done = command.ExecuteAsync(ct);
        using var stdin = command.CreateInputStream();
        var output = command.OutputStream;
        try
        {
            await stdin.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"),ct);
            await stdin.FlushAsync(ct);
            byte[] header = new byte["justcode-terminal-v1\n"u8.Length];
            await output.ReadExactlyAsync(header,ct).AsTask().WaitAsync(ct);
            if (!header.AsSpan().SequenceEqual("justcode-terminal-v1\n"u8))
                throw new SetupException("终端入口不匹配，已停止传输。");
            deadline.CancelAfter(Timeout.Infinite);
            ready();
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
            if (command.ExitStatus != 0) throw new IOException();
        }
        finally
        {
            deadline.Cancel();
            input.Writer.TryComplete();
            ssh.Disconnect();
            try { await done.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }
}
