using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace JustCode;

internal sealed partial class VpsSession
{
    internal static (string Command, string Input) AccessRequest(ToolIdentity terminal, ToolIdentity tool)
    {
        using var source = new MemoryStream();
        foreach (string name in new[] { "foundation.py", "provision.py" })
        {
            using var part = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new SetupException("程序缺少授权组件，请重新构建。");
            part.CopyTo(source);
            source.WriteByte(10);
        }
        using var packet = new MemoryStream();
        using (var zlib = new ZLibStream(packet, CompressionLevel.SmallestSize, true)) source.WriteTo(zlib);
        static object Key(ToolIdentity key) => new { device = key.Device, project = key.Project, publicKey = key.PublicKey["ssh-rsa ".Length..] };
        string options = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { mode = "access", user = tool.User, terminal = Key(terminal), tool = Key(tool) }));
        string run = "/usr/bin/python3 -I -B -c 'import base64,zlib;exec(compile(zlib.decompress(base64.b64decode(\"" +
            Convert.ToBase64String(packet.ToArray()) + "\")),\"justcode\",\"exec\"))' " + options;
        string input = JsonSerializer.Serialize(new[] { "status.py", "chat.py", "ask.py", "terminal.py", "link.py" }.ToDictionary(x => x, x => EntryAsset("gateway/" + x)));
        return ("if [ \"$(id -u)\" = 0 ]; then exec " + run + "; else exec sudo -n " + run + "; fi", input);
    }

    // Lets this workstation's two keys in, each for one fixed program. True when something had to be added.
    internal async Task<bool> AccessAsync(ToolIdentity terminal, ToolIdentity tool)
    {
        var (text, request) = AccessRequest(terminal, tool);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var command = client.CreateCommand(text);
        var execution = command.ExecuteAsync(limit.Token);
        using (var input = command.CreateInputStream())
        {
            await input.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), limit.Token).ConfigureAwait(false);
            await input.FlushAsync(limit.Token).ConfigureAwait(false);
        }
        await execution.WaitAsync(limit.Token).ConfigureAwait(false);
        return AccessResult(command.Result, tool.Device);
    }

    internal static bool AccessResult(string output, string device)
    {
        bool? changed = null;
        foreach (string line in output.Split('\n').Where(x => x.StartsWith('{')))
        {
            using var message = JsonDocument.Parse(line);
            var root = message.RootElement;
            string? kind = root.GetProperty("kind").GetString();
            if (kind == "error") throw new SetupException(root.GetProperty("text").GetString() ?? "授权失败。");
            if (kind == "done" && root.GetProperty("item").GetString() == "access" && root.GetProperty("device").GetString() == device)
                changed = root.GetProperty("changed").GetBoolean();
        }
        return changed ?? throw new SetupException("服务器没有返回授权结果，请重新连接后再看。");
    }
}

public partial class MainWindow
{
    // Whoever can sign in as administrator may use this workstation. The host key was confirmed before that login.
    private async Task LetIn(VpsSession ssh)
    {
        if (!permitted || needsCheck || !ssh.Connected) return;
        static string Name(string host) => host.Trim().Trim('[', ']');
        // The conversations may use another server than the one being managed.
        if (!Name(DayHost.Text).Equals(Name(Host.Text), StringComparison.OrdinalIgnoreCase) || DayPort.Text.Trim() != Port.Text.Trim()) return;
        if (Value(actual, "user") == DayUser.Text.Trim() && (Value(actual, "account") != "present" || Value(actual, "claude") == ""))
        {
            CliStatus.Text = "服务器还没有准备好。点「一键配置安全环境」，完成后会自动授权这台电脑。";
            return;
        }
        try
        {
            State.Text = "正在确认这台电脑的授权…";
            using var terminalKey = TerminalKey(true);
            using var toolKey = Identity(true);
            bool changed = await Task.Run(() => ssh.AccessAsync(terminalKey, toolKey));
            CliStatus.Text = "这台电脑已授权，可以直接开始对话。";
            State.Text = CliStatus.Text;
            if (!changed) return;
            Report("已授权这台电脑：登记了会话和工具两把公钥，各自只能运行固定程序。");
            BindShortcuts();
            monitorSoon = joinSoon = true;
        }
        catch (Exception ex)
        {
            string reason = ex is SetupException ? ex.Message : "连接中断，授权结果未知。请重新连接，会再次确认。";
            CliStatus.Text = "这台电脑还没有授权：" + reason;
            Report(CliStatus.Text);
        }
    }
}
