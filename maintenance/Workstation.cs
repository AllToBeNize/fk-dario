using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Renci.SshNet;

namespace JustCode;

// No administrator authentication or general command interface on this path.
internal sealed class Workstation : IDisposable
{
    private readonly PrivateKeyFile key;
    private readonly string host;
    private readonly int port;
    private readonly string user;
    internal string PublicKey { get; }
    internal string Id { get; }

    private Workstation(string host, int port, string user, ReadOnlySpan<byte> der)
    {
        this.host = host;
        this.port = port;
        this.user = user;
        using var rsa = RSA.Create();
        rsa.ImportRSAPrivateKey(der, out int used);
        if (used != der.Length || rsa.KeySize != 3072) throw new CryptographicException();
        var chars = PemEncoding.Write("RSA PRIVATE KEY", der);
        var pem = Encoding.ASCII.GetBytes(chars);
        Array.Clear(chars);
        try
        {
            using var stream = new MemoryStream(pem, writable: false);
            key = new PrivateKeyFile(stream);
            PublicKey = Convert.ToBase64String(key.HostKeyAlgorithms.First().Data);
            Id = "jcl_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(user + ":" + PublicKey)))[..24];
        }
        finally { CryptographicOperations.ZeroMemory(pem); }
    }

    internal static Workstation Open(string host, int port, string user, bool create, string? directory = null,
        string missing = "本机没有对应密钥。请核对原连接地址和账户，或在配置页登记本机。")
    {
        if (!Regex.IsMatch(user, @"\A[a-z_][a-z0-9_-]{0,30}\z") || user is "root" or "nobody" ||
            user.StartsWith("jcl_", StringComparison.Ordinal) || port is < 1 or > 65535 ||
            Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new SetupException("请核对服务器地址、端口和普通工作账户。");
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                   "JustCode", "Devices");
        byte[] scope = SHA256.HashData(Encoding.UTF8.GetBytes($"{host.ToLowerInvariant()}:{port}:{user}"));
        string file = Path.Combine(directory, Convert.ToHexString(scope) + ".dpapi");
        byte[]? der = null;
        try
        {
            if (File.Exists(file))
            {
                der = ProtectedData.Unprotect(File.ReadAllBytes(file), scope, DataProtectionScope.CurrentUser);
            }
            else
            {
                if (!create) throw new SetupException(missing);
                Directory.CreateDirectory(directory);
                using var rsa = RSA.Create(3072);
                der = rsa.ExportRSAPrivateKey();
                var protectedKey = ProtectedData.Protect(der, scope, DataProtectionScope.CurrentUser);
                using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(protectedKey);
            }
            return new Workstation(host, port, user, der);
        }
        catch (SetupException) { throw; }
        catch { throw new SetupException("无法读取或保护本机专用密钥。请核对 Windows 用户及存储权限，已有密钥不会被替换。"); }
        finally { if (der != null) CryptographicOperations.ZeroMemory(der); }
    }

    internal FoundationRequest Request(string action) => new(action, user, PublicKey, action != "revoke");

    private static bool Version(string? value) => value != null && Regex.IsMatch(value, @"\A[0-9][0-9A-Za-z.+:~-]{0,79}\z");

    internal string Validate(JsonElement result, string action)
    {
        if (result.GetProperty("item").GetString() != action || result.GetProperty("device").GetString() != Id ||
            result.GetProperty("user").GetString() != user) throw new SetupException("配置回执与本次操作不符。");
        if (action == "revoke") return "";
        string? package = result.GetProperty("package").GetString();
        string? version = result.GetProperty("cliVersion").GetString();
        if (!Version(package) || version == null || !Regex.IsMatch(version, @"\A[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Regex.IsMatch(package!, "^" + Regex.Escape(version) + @"(?:$|[-+~])"))
            throw new SetupException("Claude Code 版本复查未通过。");
        return package!;
    }

    internal string Check(string knownHosts, string? expectedPackage = null, PathChoice? route = null)
    {
        string? rejected = null;
        using var auth = new PrivateKeyAuthenticationMethod(Id, new ModernKeys(key));
        var info = (route?.Path ?? SshPath.Direct).For(host, port, Id, auth);
        info.Timeout = TimeSpan.FromSeconds(15);
        using var client = new SshClient(info);
        client.HostKeyReceived += (_, e) =>
        {
            e.CanTrust = false;
            var pin = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            try
            {
                route?.Check(pin);
                e.CanTrust = VpsSession.CheckHost(host, port, pin, () => false, knownHosts);
                if (!e.CanTrust) rejected = "未找到已确认的服务器指纹，请先通过配置页核对。";
            }
            catch (SetupException ex) { rejected = ex.Message; }
            catch { rejected = "读取服务器指纹失败。"; }
        };
        try
        {
            client.Connect();
            using var command = client.CreateCommand("justcode-status-v1");
            command.CommandTimeout = TimeSpan.FromSeconds(15);
            string raw = command.Execute();
            if (command.ExitStatus != 0 || raw.Length > 1024) throw new SetupException("受限状态查询失败。");
            using var response = JsonDocument.Parse(raw);
            var data = response.RootElement;
            string? package = data.GetProperty("version").GetString();
            if (data.GetProperty("protocol").GetInt32() != 1 || data.GetProperty("id").GetString() != Id ||
                data.GetProperty("user").GetString() != user || !Version(package) ||
                (expectedPackage != null && package != expectedPackage))
                throw new SetupException("服务器返回的设备、账户或版本不匹配。");
            return package!;
        }
        catch (SetupException) { throw; }
        catch { throw new SetupException(rejected ?? "未能验证工作机通道，请检查 SSH 地址、公钥登记与服务端登录策略。"); }
    }

    public void Dispose() => key.Dispose();

    internal ModernKeys Signer() => new(key);
}
