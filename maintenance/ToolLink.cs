using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;

namespace JustCode;

internal sealed record LinkOffer(string device, string project, string session, string connection, string token)
{
    public override string ToString() => "SSH tool lease (redacted)";
    internal bool Matches(LinkOffer other) => device == other.device && project == other.project &&
        session == other.session && connection == other.connection && other.token?.Length == token.Length &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token), Encoding.ASCII.GetBytes(other.token));
}

// UI metadata only. Never pass the callback credential to either desktop or CLI.
internal sealed record ToolAttachment(string Scope, string Root, string? Session, string Device)
{
    public override string ToString() => "Tool attachment (redacted)";
    internal bool For(string scope) => string.Equals(scope, Scope, StringComparison.Ordinal);
}

internal sealed class ToolIdentity : IDisposable
{
    private readonly Workstation key;
    internal string Device => "jct_" + key.Id[4..];
    internal string Project { get; }
    internal string PublicKey => "ssh-rsa " + key.PublicKey;
    internal int ReversePort => 40000 + Convert.ToInt32(Project[..4],16) % 20000;
    internal string Host { get; }
    internal int Port { get; }
    internal string Root { get; }
    internal string User { get; }
    internal string DirectoryPath { get; }

    private ToolIdentity(Workstation key, string host, int port, string user, string root, string directory)
    {
        this.key = key;
        Host = host;
        Port = port;
        Root = root;
        User = user;
        DirectoryPath = directory;
        Project = Hash(key.PublicKey + "\n" + root)[..32];
    }

    private static string Hash(string data) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data)));
    internal static ToolIdentity Open(string host, int port, string user, string root, bool create, string? directory = null)
    {
        root = LocalExcerpt.Root(root);
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "ToolKeys");
        var key = Workstation.Open(host, port, user, create, Path.Combine(directory, Hash(root)),
            missing: "缺少这个项目的工具密钥。请先准备专用公钥，再通过独立维护流程授权。");
        return new ToolIdentity(key, host, port, user, root, directory);
    }

    internal LinkOffer Offer() => new(Device, Project, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10)),
        Guid.NewGuid().ToString("N"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)));
    internal ModernKeys Signer() => key.Signer();
    internal PrivateKeyAuthenticationMethod Authenticate() => new(Device, key.Signer());
    public void Dispose() => key.Dispose();
}

internal sealed class ToolLink(ToolIdentity identity, string knownHosts, Action<string> update,
                               Func<ReadRequest?, CancellationToken, Task<string?>> request,
                               Func<EditRequest, CancellationToken, Task<EditAnswer?>> edit,
                               Func<CommandRequest, CancellationToken, Task<CommandAnswer?>> shellCommand,
                               Action<ToolAttachment?>? onBound = null,
                               Func<GlobRequest, CancellationToken, Task<SearchAnswer?>>? glob = null,
                               Func<GrepRequest, CancellationToken, Task<SearchAnswer?>>? grep = null,
                               Func<ImageRequest, CancellationToken, Task<ImageAnswer?>>? image = null)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static async Task<string> Line(StreamReader reader, int max, CancellationToken stop)
    {
        var line = new StringBuilder();
        var single = new char[1];
        while (line.Length <= max)
        {
            if (await reader.ReadAsync(single.AsMemory(), stop) == 0) throw new EndOfStreamException();
            if (single[0] == '\n') return line.ToString().TrimEnd('\r');
            line.Append(single[0]);
        }
        throw new InvalidDataException();
    }

    internal async Task Run(CancellationToken stop)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lifetime.CancelAfter(TimeSpan.FromSeconds(35));
        var ct = lifetime.Token;
        if (VpsSession.SavedFingerprint(identity.Host, identity.Port, knownHosts) == null)
            throw new SetupException("尚未确认主机指纹。请先在配置页独立核实服务器。");
        using var exclusive = new FileStream(Path.Combine(identity.DirectoryPath,"active.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        using var auth = identity.Authenticate();
        var info = SshPath.Direct.For(identity.Host, identity.Port, identity.Device, auth);
        info.Timeout = TimeSpan.FromSeconds(12);
        using var ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(15) };
        string? verified = null;
        ssh.HostKeyReceived += (_, e) => {
            e.CanTrust = false;
            var pin = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = VpsSession.CheckHost(identity.Host, identity.Port, pin, () => false, knownHosts);
            if (e.CanTrust) verified = pin;
        };
        update("正在核对主机指纹和工具专用公钥…");
        try { await ssh.ConnectAsync(ct); }
        catch (Exception) when (!stop.IsCancellationRequested)
        { throw new SetupException("SSH 验证失败。核对主机指纹和独立工具账户授权，不会改用管理账户。"); }
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.ExclusiveAddressUse = true;
        listener.Start(1);
        using var forward = new ForwardedPortRemote(IPAddress.Loopback, (uint)identity.ReversePort,
            IPAddress.Loopback, (uint)((IPEndPoint)listener.LocalEndpoint).Port);
        ssh.AddForwardedPort(forward);
        update("SSH 已验证。正在验证反向回连、项目和会话…");
        try { forward.Start(); }
        catch { throw new SetupException("反向监听失败。检查专用端口占用和服务端转发授权。"); }
        using var command = ssh.CreateCommand("justcode-tools-v1");
        var completion = command.ExecuteAsync(ct);
        using var input = command.CreateInputStream();
        using var output = new StreamReader(command.OutputStream, Utf8, false, 1024, true);
        var offer = identity.Offer();
        try
        {
            await input.WriteAsync(Utf8.GetBytes(JsonSerializer.Serialize(offer) + "\n"), ct);
            await input.FlushAsync(ct);
            var accept = listener.AcceptTcpClientAsync(ct).AsTask();
            if (await Task.WhenAny(accept, completion) != accept) throw new SetupException("固定工具入口不可用或项目未获授权。");
            using var peer = await accept;
            // Keep the port reserved until the SSH transport closes. Never accept another peer.
            using var stream = peer.GetStream();
            using var reader = new StreamReader(stream, Utf8, false, 4096, true);
            var proof = JsonSerializer.Deserialize<LinkOffer>(await Line(reader, 768, ct));
            if (proof == null || !offer.Matches(proof)) throw new SetupException("回连凭证或项目不匹配。");
            await stream.WriteAsync("verified\n"u8.ToArray(), ct);
            if (await Line(output, 80, ct).WaitAsync(ct) != "ready " + offer.connection) throw new SetupException("服务端回执无效。");
            lifetime.CancelAfter(TimeSpan.FromHours(8));
            if (verified == null) throw new SetupException("没有通过主机指纹验证。");
            var attachment = new ToolAttachment(
                $"{identity.Host.ToLowerInvariant()}:{identity.Port}/{verified}/{identity.User}",
                identity.Root, offer.session, identity.Device);
            onBound?.Invoke(attachment);
            update($"回连已验证 · 现在点「打开 Claude 终端」接入官方 CLI。会话编号 {offer.session}（本次有效）");
            var protocol = new ToolProtocol(request, edit, shellCommand, () =>
            {
                onBound?.Invoke(attachment with { Session = null }); // Discard the one-use launch template.
                update("MCP 已就绪 · 等待请求；本地工具权限由 Claude Code 控制。最长连接 8 小时。");
            }, glob, grep, image);
            var control = Watch(output, ct);
            // Caller cancellation and connection loss are handled by failed.Task and
            // the outer finally; the source intentionally outlives this scope while
            // the detached reader/control tasks unwind after disconnect.
            var run = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var runToken = run.Token;
            var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stopRegistration = ct.Register(() => failed.TrySetException(new OperationCanceledException(ct)));
            using var slots = new SemaphoreSlim(32, 32);
            using var writeGate = new SemaphoreSlim(1, 1);
            var active = new ConcurrentDictionary<Task, bool>();
            async Task Worker(string frame)
            {
                try
                {
                    string? result = await protocol.Handle(frame, runToken);
                    if (result != null)
                    {
                        byte[] bytes = Utf8.GetBytes(result + "\n");
                        await writeGate.WaitAsync(runToken);
                        try
                        {
                            await stream.WriteAsync(bytes, runToken);
                            await stream.FlushAsync(runToken);
                        }
                        finally { writeGate.Release(); }
                    }
                }
                catch (OperationCanceledException) when (runToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    failed.TrySetException(error);
                    _ = run.CancelAsync();
                }
                finally { slots.Release(); }
            }
            async Task Reader()
            {
                try
                {
                    while (true)
                    {
                        string frame = await Line(reader, 262144, runToken);
                        await slots.WaitAsync(runToken);
                        var worker = Worker(frame);
                        active.TryAdd(worker, true);
                        _ = worker.ContinueWith(done => active.TryRemove(done, out _), CancellationToken.None,
                            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    }
                }
                catch (OperationCanceledException) when (runToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    failed.TrySetException(error);
                    _ = run.CancelAsync();
                }
            }
            async Task Control()
            {
                try { await Watch(output, runToken); }
                catch (Exception error) { failed.TrySetException(error); }
                failed.TrySetException(new EndOfStreamException());
                _ = run.CancelAsync();
            }
            async Task Session()
            {
                try { await completion; }
                catch (Exception error) { failed.TrySetException(error); }
                failed.TrySetException(new EndOfStreamException());
                _ = run.CancelAsync();
            }
            _ = Reader();
            _ = Control();
            _ = Session();
            Exception failure = await failed.Task;
            _ = run.CancelAsync();
            if (!active.IsEmpty)
            {
                // Let canceled local operations release their resources; the SSH
                // transport is closed in the outer finally either way.
                await Task.WhenAny(Task.WhenAll(active.Keys), Task.Delay(TimeSpan.FromSeconds(3)));
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            lifetime.Cancel();
            ssh.Disconnect();
            listener.Stop();
            try { await completion.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
        }
    }

    private static async Task Watch(StreamReader output, CancellationToken ct)
    {
        while (true)
        {
            using var expiry = CancellationTokenSource.CreateLinkedTokenSource(ct);
            expiry.CancelAfter(TimeSpan.FromSeconds(35));
            if (await Line(output, 16, expiry.Token).WaitAsync(expiry.Token) != "alive") throw new InvalidDataException();
        }
    }
}
