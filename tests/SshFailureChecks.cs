using System.Text.Json;
using JustCode;

internal static class SshFailureChecks
{
    internal static async Task Run()
    {
        string root = Console.ReadLine()!;
        int port = int.Parse(Console.ReadLine()!);
        string pin = Console.ReadLine()!;
        string kind = Console.ReadLine()!;
        string scenario = Console.ReadLine()!;
        using var identity = ToolIdentity.Open("127.0.0.1", port, "fixture", root, true, Path.Combine(root, "keys"));
        VpsSession.CheckHost(identity.Host, port, pin, () => true, root);
        Console.WriteLine(JsonSerializer.Serialize(new { user = kind == "terminal" ? identity.User : identity.Device, identity.PublicKey }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        if (scenario == "cancel") deadline.CancelAfter(400);
        try
        {
            if (kind == "terminal")
                await new TerminalLink().Run(identity, root, "{}", () => throw new Exception("unexpected ready"), _ => { }, deadline.Token);
            else
                await new ToolLink(identity, root, _ => { }, (_, _) => Task.FromResult<string?>(null),
                    (_, _) => Task.FromResult<EditAnswer?>(null), (_, _) => Task.FromResult<CommandAnswer?>(null)).Run(deadline.Token);
            throw new Exception("connection unexpectedly succeeded");
        }
        catch (OperationCanceledException) when (scenario == "cancel") { }
        catch (SetupException error) when (scenario != "cancel")
        {
            string expected = scenario switch {
                "timeout" => "连接超时", "refused" => "无法连接 SSH", "pin" => "主机指纹不匹配", "auth" => "公钥认证失败", _ => throw new Exception("unknown scenario")
            };
            if (!error.Message.Contains(expected)) throw new Exception("Wrong classification for " + kind + "/" + scenario);
        }
        Console.WriteLine("passed");
    }
}
