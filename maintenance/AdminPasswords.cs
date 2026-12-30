using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace JustCode;

// The file name identifies the account, so a password can still be forgotten after host replacement.
// The pin also participates in DPAPI protection. Without the original trusted pin, ask for a new login.
internal sealed class AdminPasswords(string directory, string knownHosts)
{
    private static string Id(string host, int port, string user) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"JustCode SSH v1\n{host.ToLowerInvariant()}\n{port}\n{user}")));

    private string FileName(string host, int port, string user) =>
        Path.Combine(directory, Id(host, port, user) + ".dpapi");

    private static byte[] Scope(Login login, string pin) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(Id(login.Host, login.Port, login.User) + "\n" + pin));

    internal bool Exists(string host, int port, string user) => File.Exists(FileName(host, port, user));

    internal bool CanReconnect(Login login) =>
        login.Remember && login.Secret.Length == 0 && login.KeyPath.Length == 0 &&
        Exists(login.Host, login.Port, login.User) &&
        VpsSession.SavedFingerprint(login.Host, login.Port, knownHosts) is { Length: > 0 };

    internal void Forget(string host, int port, string user) => File.Delete(FileName(host, port, user));

    internal byte[] ForLogin(Login login, out string pin)
    {
        if (!login.Remember || login.KeyPath != "" || login.Secret.Length != 0)
            throw new SetupException("当前登录方式不能使用已保存密码。");
        try
        {
            pin = VpsSession.SavedFingerprint(login.Host, login.Port, knownHosts) ??
                  throw new SetupException("未找到已核对的主机指纹。请重新输入密码并核对主机。");
            var file = FileName(login.Host, login.Port, login.User);
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Scope(login, pin), DataProtectionScope.CurrentUser);
            if (bytes.Length == 0) throw new CryptographicException();
            return bytes;
        }
        catch (SetupException) { throw; }
        catch { throw new SetupException("已保存的密码不可用。请核对主机和 Windows 账户，重新输入密码或选择忘记密码。"); }
    }

    internal void SaveVerified(Login login, string pin, byte[] password)
    {
        if (!login.Remember || login.KeyPath != "" || password.Length == 0 || pin.Length == 0 ||
            VpsSession.SavedFingerprint(login.Host, login.Port, knownHosts) != pin)
            throw new SetupException("主机或登录方式已变化，未保存密码。");
        var scope = Scope(login, pin);
        var bytes = ProtectedData.Protect(password, scope, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(directory);
        var target = FileName(login.Host, login.Port, login.User);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                output.Write(bytes);
            var check = ProtectedData.Unprotect(File.ReadAllBytes(temp), scope, DataProtectionScope.CurrentUser);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(password, check)) throw new CryptographicException();
            }
            finally { CryptographicOperations.ZeroMemory(check); }
            File.Move(temp, target, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
