using JustCode;

var port = int.Parse(Console.ReadLine()!);
var expected = Console.ReadLine()!;
var temporary = Console.ReadLine()!;
var login = new Login("127.0.0.1", port, "fixture", "", Console.ReadLine()!);
bool Host(string fingerprint, bool approve) =>
    VpsSession.CheckHost(login.Host, port, fingerprint, () => approve, temporary);

if (VpsSession.TestHost(login.Host, port).Pin != expected || Directory.EnumerateFiles(temporary).Any())
    throw new Exception("handshake wrote a pin or received the wrong key");
const string user = "justcode";
using var device = Workstation.Open(login.Host, port, user, true, temporary);
using var other = Workstation.Open(login.Host, port, "other", true, temporary);
if (device.Id == other.Id || device.PublicKey.Length != 544) throw new Exception("device isolation");
try
{
    using var missing = Workstation.Open(login.Host, port, "missing", false, temporary);
    throw new Exception("unregistered device created by daily mode");
}
catch (SetupException) { }
string package;
if (Host(expected, false)) throw new Exception("unapproved host");
var passwordDir = Path.Combine(temporary, "admin");
var vault = new AdminPasswords(passwordDir, temporary);
if (login.ToString().Contains(login.Secret)) throw new Exception("login details not redacted");
using (var ssh = new VpsSession(login, key => key == expected && Host(key, true), vault))
{
    ssh.Connect();
    if (Directory.Exists(passwordDir)) throw new Exception("one-time password saved");
    var messages = new List<string>();
    var data = ssh.Detect(true, messages.Add);
    if (data.GetProperty("zone").GetString() != "Asia/Tokyo")
        throw new Exception("probe result");
    var network = ssh.Network(new NetworkRequest("check", "192.0.2.1"));
    if (network.GetProperty("score").GetInt32() != 0)
        throw new Exception("network result");
    if (!ssh.Network(new NetworkRequest("bind", "192.0.2.1", "justcode")).GetProperty("active").GetBoolean())
        throw new Exception("network binding");
    if (ssh.Network(new NetworkRequest("restore")).GetProperty("active").GetBoolean())
        throw new Exception("network restore");
    var plan = new Plan("input", "ja_JP", "justcode");
    var final = ssh.Configure(plan, messages.Add);
    if (final.GetProperty("item").GetString() != plan.item ||
        final.GetProperty("inputVerified").GetString() != "Mozc · JP 键盘")
        throw new Exception("missing verified details");
    if (!messages.SequenceEqual(new[] { "检测", "配置" })) throw new Exception("progress");
    try
    {
        ssh.Configure(new Plan("git", "", "justcode"), messages.Add);
        throw new Exception("failed command marked successful");
    }
    catch (SetupException e) when (e.Message.Contains("退出码 2") && e.Message.Contains("测试中止")) { }
    var receipt = ssh.Foundation(device.Request("install"), messages.Add);
    package = device.Validate(receipt, "install");
    using (var desktop = ssh.Desktop(user))
    {
        desktop.CommandTimeout = TimeSpan.FromSeconds(12);
        var done = desktop.ExecuteAsync();
        using (var keyboard = desktop.CreateInputStream())
        {
            int b;
            while ((b = desktop.OutputStream.ReadByte()) is not (-1 or 10)) { }
            var buf = new byte[65536];
            var n = desktop.OutputStream.Read(buf, 0, buf.Length);
            if (n != 12 || System.Text.Encoding.ASCII.GetString(buf, 0, n) != "RFB 003.008\n")
                throw new Exception("desktop read");
            keyboard.Write(buf, 0, n);
        }
        done.GetAwaiter().GetResult();
        if (desktop.ExitStatus != 0) throw new Exception("desktop shutdown");
    }
    try { other.Validate(receipt, "install"); throw new Exception("wrong user"); }
    catch (SetupException) { }
}
using (var saved = Workstation.Open(login.Host, port, user, false, temporary))
{
    if (saved.Id != device.Id || saved.Check(temporary, package) != "2.1.0-1")
        throw new Exception("independent SSH verification");
    try { saved.Check(temporary); throw new Exception("wrong server accepted by workstation"); }
    catch (SetupException e) when (e.Message.Contains("指纹已变化")) { }
}
if (!Host(expected, false)) throw new Exception("saved pin");
using (var changed = new VpsSession(login, key => Host(key, true)))
{
    try { changed.Connect(); throw new Exception("key mismatch was accepted"); }
    catch (SetupException e) when (e.Message.Contains("指纹已变化")) { }
}
var remember = login with { Remember = true };
using (var first = new VpsSession(remember, key => Host(key, false), vault))
{
    first.Connect();
    if (!first.SavedPassword || first.SaveFailed || first.UsedSavedPassword) throw new Exception("credential save");
}
if (vault.Exists(login.Host, port, "other") || vault.Exists(login.Host, port + 1, login.User) ||
    vault.Exists("localhost", port, login.User)) throw new Exception("credential scope");
var ciphertext = File.ReadAllBytes(Directory.GetFiles(passwordDir).Single());
if (ciphertext.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(login.Secret)) >= 0)
    throw new Exception("clear text");
using (var failed = new VpsSession(remember with { Secret = Guid.NewGuid().ToString() }, key => Host(key, false), vault))
{
    try { failed.Connect(); throw new Exception("wrong password accepted"); }
    catch (SetupException) { }
}
if (!File.ReadAllBytes(Directory.GetFiles(passwordDir).Single()).SequenceEqual(ciphertext))
    throw new Exception("failed login overwrote password");
var empty = remember with { Secret = "" };
var reopened = new AdminPasswords(passwordDir, temporary);
using (var saved = new VpsSession(empty, key => Host(key, false), reopened))
{
    saved.Connect();
    if (!saved.UsedSavedPassword || saved.SavedPassword) throw new Exception("stored login");
}
using (var mismatch = new VpsSession(empty, _ => true, reopened))
{
    try { mismatch.Connect(); throw new Exception("password shared with replaced host"); }
    catch (SetupException ex) when (ex.Message.Contains("指纹已变化")) { }
}
var pinFile = Directory.GetFiles(temporary, "*.sha256").Single();
File.WriteAllText(pinFile, "changed");
try { using var ignored = new VpsSession(empty, _ => true, reopened); throw new Exception("wrong DPAPI scope"); }
catch (SetupException) { }
File.Delete(pinFile);
try { using var ignored = new VpsSession(empty, _ => true, reopened); throw new Exception("missing pin"); }
catch (SetupException) { }
reopened.Forget(login.Host, port, login.User);
if (vault.Exists(login.Host, port, login.User)) throw new Exception("password still exists");
Console.WriteLine("Password opt-in, retry, reload, pin checks, scope and forget passed.");
Console.WriteLine("SSH probe, desktop I/O and EOF, network options, plan, progress, exit code DPAPI, workstation status and host pinning passed.");
