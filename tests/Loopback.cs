using JustCode;

if (args is ["ssh-failure"])
{
    await SshFailureChecks.Run();
    return;
}
if (args is ["join"])
{
    await JoinChecks.Run();
    return;
}
if (args is ["parallel"])
{
    await ParallelChecks.Run();
    return;
}
if (args is ["terminal"])
{
    await ToolChecks.Terminal();
    return;
}
if (args is ["bridge"])
{
    await ToolChecks.Bridge();
    return;
}
RouteChecks.Run();
if (args is ["tools"])
{
    await ToolChecks.Run(Console.ReadLine()!);
    return;
}
var port = int.Parse(Console.ReadLine()!);
var expected = Console.ReadLine()!;
var temporary = Console.ReadLine()!;
var login = new Login("127.0.0.1", port, "fixture", "", Console.ReadLine()!);
bool Host(string fingerprint, bool approve) =>
    VpsSession.CheckHost(login.Host, port, fingerprint, () => approve, temporary);

var route = await PathChoice.Measure(login.Host, port);
if (route.Key.Pin != expected || route.Path != SshPath.Direct || Directory.EnumerateFiles(temporary).Any())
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
using (var ssh = new VpsSession(login, key => key == expected && Host(key, true), vault, route))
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
    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    var stats = new List<LiveStats>();
    try
    {
        await ssh.MonitorAsync(sample =>
        {
            stats.Add(sample);
            if (stats.Count == 2) stop.Cancel();
        }, stop.Token);
    }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    if (stats.Count != 2 || stats[0].Cpu != 25 || stats[0].Memory != 75 || stats[0].Disk != 25 ||
        stats[1].Cpu != 60 || stats[1].Memory != 25 || stats[1].Disk != 75 || stats.Any(x => x.RoundTripMs <= 0))
        throw new Exception("SSH monitor samples");
    Console.WriteLine("Read-only SSH round trips, CPU, memory, root disk and monitor shutdown passed.");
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
var otherDevice = new AdminPasswords(Path.Combine(temporary, "other-device"), temporary);
if (!reopened.CanReconnect(empty) || otherDevice.CanReconnect(empty) || reopened.CanReconnect(remember) ||
    reopened.CanReconnect(empty with { Remember = false }) || reopened.CanReconnect(empty with { KeyPath = "key" }) ||
    reopened.CanReconnect(empty with { User = "other" }) || reopened.CanReconnect(empty with { Port = port + 1 }) ||
    reopened.CanReconnect(empty with { Host = "example.test" }))
    throw new Exception("Unexpected automatic reconnect eligibility");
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
if (reopened.CanReconnect(empty)) throw new Exception("Startup without a trusted host");
try { using var ignored = new VpsSession(empty, _ => true, reopened); throw new Exception("missing pin"); }
catch (SetupException) { }
File.WriteAllText(pinFile, expected);
reopened.Forget(login.Host, port, login.User);
if (vault.Exists(login.Host, port, login.User) || reopened.CanReconnect(empty))
    throw new Exception("password still exists");
Console.WriteLine("Password opt-in, retry, reload, pin checks, scope and forget passed.");
Console.WriteLine("SSH probe, desktop I/O and EOF, network options, plan, progress, exit code DPAPI, workstation status and host pinning passed.");
