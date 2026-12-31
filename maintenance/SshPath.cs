using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace JustCode;

// Proxy endpoints are never persisted, shown or passed to the VPS.
internal sealed class SshPath(ProxyTypes type, string? address = null, int port = 0)
{
    internal static readonly SshPath Direct = new(ProxyTypes.None);
    internal string Label => type == ProxyTypes.None ? "直连" : "系统代理";

    internal ConnectionInfo For(string host, int sshPort, string user, AuthenticationMethod auth) =>
        type == ProxyTypes.None ? new(host, sshPort, user, auth) :
        new(host, sshPort, user, type, address, port, "", "", auth);

    // Do not expose raw SSH exceptions: they can contain endpoint/account details.
    // In particular a timeout is not evidence that a saved key was rejected.
    internal static SetupException ConnectionFailure(Exception error, bool hostRejected, string keyKind) => new(
        hostRejected ? "SSH 主机指纹不匹配。连接已停止，请先独立核实服务器。" :
        error is SshAuthenticationException ? $"SSH 公钥认证失败。请核对服务器上的{keyKind}公钥授权和账户状态。" :
        error is SshOperationTimeoutException or OperationCanceledException or TimeoutException
            ? "SSH 连接超时，尚未完成身份验证。请检查服务器地址、端口和直连网络；本机密钥已保留。" :
        error is SocketException || error.InnerException is SocketException
            ? "无法连接 SSH 服务器。请检查服务器地址、端口和直连网络。" :
        "SSH 握手未完成。请检查服务器状态和网络连接，本机密钥已保留。");

    internal static SshPath? Resolve(Uri target, IWebProxy proxy)
    {
        if (target.IsLoopback || proxy.IsBypassed(target)) return null;
        var uri = proxy.GetProxy(target);
        if (uri == null || !uri.IsAbsoluteUri || uri == target || uri.Port is < 1 or > 65535 ||
            uri.UserInfo.Length != 0 || uri.IdnHost.Length == 0 ||
            (uri.IdnHost == target.IdnHost && uri.Port == target.Port)) return null;
        return uri.Scheme switch
        {
            "http" when target.HostNameType != UriHostNameType.IPv6 => new(ProxyTypes.Http, uri.IdnHost, uri.Port),
            "socks5" or "socks5h" => new(ProxyTypes.Socks5, uri.IdnHost, uri.Port),
            "socks4" when target.HostNameType != UriHostNameType.IPv6 => new(ProxyTypes.Socks4, uri.IdnHost, uri.Port),
            _ => null
        };
    }

    // Stop at the server key, before sending a username, password or client key.
    internal async Task<Handshake?> Sample(string host, int sshPort, TimeSpan budget)
    {
        using var deadline = new CancellationTokenSource(budget);
        using var auth = new NoneAuthenticationMethod("justcode");
        var info = For(host, sshPort, "justcode", auth);
        info.Timeout = budget;
        using var client = new SshClient(info);
        Handshake? measured = null;
        long start = Stopwatch.GetTimestamp();
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            int ms = Math.Max(1, (int)Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds));
            measured = new Handshake(e.HostKeyName,
                "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('='), ms);
        };
        try { await client.ConnectAsync(deadline.Token).ConfigureAwait(false); }
        catch (Exception) { return measured; } // expected rejection, or no usable measurement
        return null;
    }

    internal async Task<List<Handshake>> Measure(string host, int port, int attempts)
    {
        var results = new List<Handshake>();
        for (int i = 0; i < attempts; ++i)
        {
            var sample = await Sample(host, port, TimeSpan.FromSeconds(attempts == 1 ? 8 : 3)).ConfigureAwait(false);
            if (sample != null) results.Add(sample);
        }
        return results;
    }
}

internal sealed record Handshake(string Algorithm, string Pin, int Milliseconds)
{
    public override string ToString() => $"{Algorithm} · {Milliseconds} ms";
}

internal sealed record PathChoice(SshPath Path, Handshake Key, string Comparison)
{
    internal void Check(string pin)
    {
        if (pin != Key.Pin) throw new SetupException("正式连接与测速的 SSH 主机指纹不符，已停止。");
    }

    internal static PathChoice Select(IReadOnlyList<Handshake> direct, SshPath? proxy,
        IReadOnlyList<Handshake> via, string unavailable = "未启用或已绕过")
    {
        if (direct.Count == 0 && (proxy == null || via.Count == 0))
            throw new SetupException("没有可用的 SSH 线路。请核对入口、端口和网络，尚未登录。");
        var key = direct.Count != 0 ? direct[0] : via[0];
        if (direct.Concat(via).Any(x => x.Pin != key.Pin))
            throw new SetupException("SSH 测速收到不一致的主机指纹。已停止登录，请核实服务器和代理。");

        // Prefer a reliable path. Compare the slower sample to avoid one lucky handshake.
        static int Cost(IReadOnlyList<Handshake> list) => list.Max(x => x.Milliseconds);
        bool useProxy = proxy != null && (via.Count > direct.Count ||
            (via.Count == direct.Count && Cost(via) < Cost(direct)));
        int attempts = proxy == null ? 1 : 2;
        string Detail(IReadOnlyList<Handshake> list) => list.Count == 0 ? "不可用" :
            $"{Cost(list)} ms" + (list.Count < attempts ? $"（{list.Count}/{attempts}）" : "");
        var chosen = useProxy ? proxy! : SshPath.Direct;
        var viaText = proxy == null ? unavailable : Detail(via);
        return new(chosen, useProxy ? via[0] : direct[0],
            $"登录前 SSH 握手耗时    直连 {Detail(direct)}     系统代理 {viaText}     选用{chosen.Label}");
    }

    internal static async Task<PathChoice> Measure(string host, int port)
    {
        var target = new UriBuilder(Uri.UriSchemeHttps, host, port).Uri;
        SshPath? proxy = null;
        string reason = "未启用或已绕过";
        try
        {
            proxy = await Task.Run(() => SshPath.Resolve(target, HttpClient.DefaultProxy))
                .WaitAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false);
        }
        catch (TimeoutException) { reason = "解析超时"; }
        catch { reason = "无法使用"; }

        var direct = SshPath.Direct.Measure(host, port, proxy == null ? 1 : 2);
        var via = proxy?.Measure(host, port, 2) ?? Task.FromResult(new List<Handshake>());
        await Task.WhenAll(direct, via).ConfigureAwait(false);
        return Select(await direct, proxy, await via, reason);
    }
}
