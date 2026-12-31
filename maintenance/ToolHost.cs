using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace JustCode;

// One authenticated SSH connection with the single reverse port this workstation is allowed to use.
// Every conversation runs its own fixed entry on it and proves its own one-use offer, so nothing is shared
// between conversations except the transport.
internal sealed class ToolHost(ToolIdentity identity, string knownHosts) : IDisposable
{
    private FileStream? exclusive;
    private PrivateKeyAuthenticationMethod? auth;
    private SshClient? ssh;
    private ForwardedPortRemote? forward;
    private TcpListener? listener;

    // Pairing one callback at a time keeps each accepted connection with the entry that opened it.
    internal SemaphoreSlim Pairing { get; } = new(1, 1);
    internal string Pin { get; private set; } = "";
    internal bool Connected => ssh is { IsConnected: true } && forward is { IsStarted: true };
    internal SshCommand Command() => ssh!.CreateCommand("justcode-tools-v1");
    internal Task<TcpClient> Accept(CancellationToken ct) => listener!.AcceptTcpClientAsync(ct).AsTask();

    internal async Task Connect(Action<string> update, CancellationToken ct, CancellationToken stop)
    {
        if (VpsSession.SavedFingerprint(identity.Host, identity.Port, knownHosts) == null)
            throw new SetupException("尚未确认主机指纹。请先在配置页独立核实服务器。");
        exclusive = new FileStream(Path.Combine(identity.DirectoryPath, "active.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        auth = identity.Authenticate();
        var info = SshPath.Direct.For(identity.Host, identity.Port, identity.Device, auth);
        info.Timeout = TimeSpan.FromSeconds(12);
        ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(15) };
        bool hostRejected = false;
        ssh.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            var pin = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            e.CanTrust = VpsSession.SavedFingerprint(identity.Host, identity.Port, knownHosts) == pin;
            hostRejected = !e.CanTrust;
            if (e.CanTrust) Pin = pin;
        };
        update("正在核对主机指纹和工具专用公钥…");
        try { await ssh.ConnectAsync(ct); }
        catch (Exception error) when (!stop.IsCancellationRequested)
        { throw SshPath.ConnectionFailure(error, hostRejected, "工具"); }
        if (Pin.Length == 0) throw new SetupException("没有通过主机指纹验证。");
        listener = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        listener.Start(1);
        forward = new ForwardedPortRemote(IPAddress.Loopback, (uint)identity.ReversePort,
            IPAddress.Loopback, (uint)((IPEndPoint)listener.LocalEndpoint).Port);
        ssh.AddForwardedPort(forward);
        update("SSH 已验证。正在验证反向回连、项目和会话…");
        try { forward.Start(); }
        catch { throw new SetupException("反向监听失败。检查专用端口占用和服务端转发授权。"); }
    }

    public void Dispose()
    {
        // Closing a broken transport must not hide the original failure.
        static void Quiet(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is SshException or IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
        }
        Quiet(() => ssh?.Disconnect());
        Quiet(() => listener?.Stop());
        Quiet(() => forward?.Dispose());
        Quiet(() => ssh?.Dispose());
        auth?.Dispose();
        exclusive?.Dispose();
    }
}
