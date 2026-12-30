using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace JustCode;

internal sealed record Login(string Host, int Port, string User, string KeyPath, string Secret, bool Remember = false)
{
    public override string ToString() => "SSH login (redacted)";
}
internal sealed record NetworkRequest(string mode, string source = "", string user = "");
internal sealed record FoundationRequest(string action, string user, string publicKey, bool regionConfirmed)
{
    public string mode => "foundation";
}

internal sealed record Plan(string item, string value, string user, bool regionConfirmed = false)
{
    public string mode => "apply";
}

internal sealed class SetupException(string message) : Exception(message);

// Keep the key owned by the connection, omit legacy SHA-1 signing.
internal sealed class ModernKeys(PrivateKeyFile source) : IPrivateKeySource
{
    public IReadOnlyCollection<Renci.SshNet.Security.HostAlgorithm> HostKeyAlgorithms { get; } =
        source.HostKeyAlgorithms.Where(a => a.Name != "ssh-rsa").ToArray();
    public void Dispose() { }
}

internal sealed class VpsSession : IDisposable
{
    private readonly SshClient client;
    private readonly PrivateKeyFile? privateKey;
    private string? rejection;
    private string? verifiedPin;
    private readonly byte[]? password;
    private readonly AdminPasswords? saveTo;
    private readonly Login? saveTarget;
    internal bool UsedSavedPassword { get; }
    internal bool SavedPassword { get; private set; }
    internal bool SaveFailed { get; private set; }

    internal VpsSession(Login login, Func<string, bool> trust, AdminPasswords? passwords = null)
    {
        AuthenticationMethod method;
        string? requiredPin = null;
        if (login.KeyPath.Length == 0)
        {
            if (login.Remember && passwords == null) throw new SetupException("密码存储不可用。");
            if (login.Secret.Length == 0)
            {
                if (!login.Remember) throw new SetupException("请填写 SSH 登录密码。");
                password = passwords!.ForLogin(login, out requiredPin);
                UsedSavedPassword = true;
            }
            else
            {
                password = Encoding.UTF8.GetBytes(login.Secret);
                if (login.Remember)
                {
                    saveTo = passwords;
                    saveTarget = login with { Secret = "" };
                }
            }
            method = new PasswordAuthenticationMethod(login.User, password);
        }
        else
        {
            try
            {
                privateKey = login.Secret.Length == 0
                    ? new PrivateKeyFile(login.KeyPath)
                    : new PrivateKeyFile(login.KeyPath, login.Secret);
                method = new PrivateKeyAuthenticationMethod(login.User, new ModernKeys(privateKey));
            }
            catch
            {
                throw new SetupException("无法打开私钥。请检查文件格式和私钥口令，勿选择 .pub 公钥。");
            }
        }
        var info = new ConnectionInfo(login.Host, login.Port, login.User, method)
        {
            Timeout = TimeSpan.FromSeconds(90)
        };
        client = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(20) };
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            var sha = Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            try
            {
                string pin = "SHA256:" + sha;
                if (requiredPin != null && requiredPin != pin)
                    throw new SetupException("主机指纹已变化，已阻止使用保存的密码。");
                e.CanTrust = trust(pin);
                if (e.CanTrust) verifiedPin = pin;
                if (!e.CanTrust) rejection = "未确认主机指纹，连接已取消。";
            }
            catch (SetupException ex) { rejection = ex.Message; }
            catch { rejection = "无法读取或保存本机信任记录，已停止连接。"; }
        };
    }

    // Read only the key offered by sshd. Never approve, authenticate, or record trust here.
    internal static (string Algorithm, string Pin) TestHost(string host, int port)
    {
        using var method = new NoneAuthenticationMethod("justcode");
        var info = new ConnectionInfo(host, port, "justcode", method) { Timeout = TimeSpan.FromSeconds(15) };
        using var client = new SshClient(info);
        (string Algorithm, string Pin)? observed = null;
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            observed = (e.HostKeyName, "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('='));
        };
        try { client.Connect(); }
        catch (Exception) when (observed != null) { return observed.Value; }
        catch (System.Net.Sockets.SocketException e) when (e.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused)
        { throw new SetupException("连接被拒绝。请确认 SSH 服务已启动，端口与服务商控制台一致。"); }
        catch (Exception e) when (e is SshOperationTimeoutException or TimeoutException ||
            e is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.TimedOut })
        { throw new SetupException("连接超时。请确认服务器已启动，核对端口及入站规则。尚未登录。"); }
        catch { throw new SetupException("无法完成 SSH 握手。请核对地址、SSH 端口和服务器状态。"); }
        throw new SetupException("没有收到主机指纹，已停止。");
    }

    public void Connect()
    {
        try
        {
            client.Connect();
            if (saveTo != null && saveTarget != null && verifiedPin != null && password != null)
            {
                try
                {
                    saveTo.SaveVerified(saveTarget, verifiedPin, password);
                    SavedPassword = true;
                }
                catch { SaveFailed = true; }
            }
        }
        catch (Exception) when (rejection is not null) { throw new SetupException(rejection); }
        catch (SshAuthenticationException)
        {
            throw new SetupException(UsedSavedPassword ? "已保存的密码未通过认证。请手动输入新密码后再连接。" :
                "SSH 认证失败。请检查管理员用户名、密码或私钥。");
        }
        finally { if (password != null) CryptographicOperations.ZeroMemory(password); }
    }

    private static string FingerprintPath(string host, int port, string directory)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{host.ToLowerInvariant()}:{port}")));
        return Path.Combine(directory, name + ".sha256");
    }

    internal static string? SavedFingerprint(string host, int port, string directory)
    {
        var file = FingerprintPath(host, port, directory);
        return File.Exists(file) ? File.ReadAllText(file) : null;
    }

    public static bool CheckHost(string host, int port, string fingerprint, Func<bool> confirm, string directory)
    {
        var path = FingerprintPath(host, port, directory);
        if (File.Exists(path))
        {
            if (File.ReadAllText(path) != fingerprint)
                throw new SetupException("主机指纹已变化，已阻止连接。请通过 VPS 控制台核实，确认重装后再清理对应的信任记录。");
            return true;
        }
        if (!confirm()) return false;
        Directory.CreateDirectory(directory);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(Encoding.UTF8.GetBytes(fingerprint));
        return true;
    }

    internal static string Command(Plan? plan, bool locate, NetworkRequest? network = null, string user = "justcode", FoundationRequest? setup = null, bool desktop = false)
    {
        if (desktop && (network != null || plan != null || setup != null || locate)) throw new SetupException("维护任务冲突。");
        var script = network == null ? "provision.py" : "network.py";
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(script)
            ?? throw new SetupException("缺少内置维护程序。");
        using var stream = new MemoryStream();
        if (desktop)
        {
            using var screen = Assembly.GetExecutingAssembly().GetManifestResourceStream("desktop.py")
                ?? throw new SetupException("缺少内置桌面程序。");
            screen.CopyTo(stream);
            stream.WriteByte(10);
        }
        if (setup != null || desktop)
        {
            if (plan != null || network != null) throw new SetupException("维护任务冲突。");
            using var actions = Assembly.GetExecutingAssembly().GetManifestResourceStream("foundation.py")
                ?? throw new SetupException("缺少内置环境配置程序。");
            actions.CopyTo(stream);
            stream.WriteByte(10);
        }
        resource.CopyTo(stream);
        // Keep larger embedded desktop requests below SSH transport packet limits.
        string code;
        if (desktop)
        {
            using var packet = new MemoryStream();
            using (var zlib = new ZLibStream(packet, CompressionLevel.SmallestSize, true))
                stream.WriteTo(zlib);
            code = "zlib.decompress(base64.b64decode(\"" + Convert.ToBase64String(packet.ToArray()) + "\"))";
        }
        else code = "base64.b64decode(\"" + Convert.ToBase64String(stream.ToArray()) + "\")";
        string json = desktop ? JsonSerializer.Serialize(new { mode = "desktop", user }) : setup != null ? JsonSerializer.Serialize(setup) : network != null ? JsonSerializer.Serialize(network) : plan == null
            ? JsonSerializer.Serialize(new { mode = "probe", geo = locate, user })
            : JsonSerializer.Serialize(plan);
        string options = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        const string elevate = "if [ \"$(id -u)\" != 0 ]; then set -- sudo -n --; else set --; fi; ";
        bool admin = desktop || setup != null || plan != null || network?.mode is "bind" or "restore";
        return (!admin ? "exec " : elevate + "exec \"$@\" ") +
            "/usr/bin/python3 -I -c 'import base64,zlib;exec(compile(" +
            code + ",\"justcode\",\"exec\"))' " + options;
    }

    internal SshCommand Desktop(string user)
    {
        if (!client.IsConnected) throw new SetupException("管理连接已断开。");
        return client.CreateCommand(Command(null, false, user: user, desktop: true));
    }

    public JsonElement Detect(bool locate, Action<string> progress, string user = "justcode") => Execute(null, locate, progress, user: user);
    public JsonElement Configure(Plan plan, Action<string> progress) => Execute(plan, false, progress);
    public JsonElement Foundation(FoundationRequest request, Action<string> progress) => Execute(null, false, progress, setup: request);
    public JsonElement Network(NetworkRequest request) => Execute(null, false, _ => {}, request);

    private JsonElement Execute(Plan? plan, bool locate, Action<string> progress, NetworkRequest? network = null, string user = "justcode", FoundationRequest? setup = null)
    {
        if (!client.IsConnected) throw new SetupException("连接已断开，请重新检测。");
        using var cmd = client.CreateCommand(Command(plan, locate, network, user, setup));
        cmd.CommandTimeout = TimeSpan.FromMinutes(plan == null && setup == null ? 2 : 90);
        var task = cmd.ExecuteAsync();
        using var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8);
        JsonElement result = default;
        string? error = null;
        while (reader.ReadLine() is { } line)
        {
            if (!line.StartsWith('{') || line.Length > 65536) continue;
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            switch (root.GetProperty("kind").GetString())
            {
                case "error": error = root.GetProperty("text").GetString(); break;
                case "progress": progress(root.GetProperty("text").GetString() ?? ""); break;
                case "network" when network != null:
                case "probe" when setup == null && plan == null && network == null:
                case "done" when setup != null || plan != null: result = root.Clone(); break;
            }
        }
        task.GetAwaiter().GetResult();
        if (error != null) throw new SetupException(error + $"（退出码 {cmd.ExitStatus}）");
        if (cmd.ExitStatus != 0 || result.ValueKind == JsonValueKind.Undefined)
            throw new SetupException($"VPS 未返回有效结果（退出码 {cmd.ExitStatus?.ToString() ?? "未知"}）。请检查 Python 3.10+、系统版本及 sudo 权限。");
        return result;
    }

    public void Dispose()
    {
        if (password != null) CryptographicOperations.ZeroMemory(password);
        client.Dispose();
        privateKey?.Dispose();
    }
}
