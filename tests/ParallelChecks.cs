using System.Text.Json;
using JustCode;

// Several conversations on one SSH connection. The other side is tests/parallel_loopback.py.
internal static class ParallelChecks
{
    internal static async Task Run()
    {
        string root = Console.ReadLine()!;
        int port = int.Parse(Console.ReadLine()!);
        string pin = Console.ReadLine()!;
        using var identity = ToolIdentity.Open("127.0.0.1", port, "fixture", root, true, Path.Combine(root, "keys"));
        VpsSession.CheckHost(identity.Host, port, pin, () => true, root);
        Console.WriteLine(JsonSerializer.Serialize(new { identity.Device, identity.Project, identity.PublicKey, identity.ReversePort }));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var host = new ToolHost(identity, root);
        await host.Connect(_ => { }, deadline.Token, deadline.Token);

        (Task Run, Task<string> Bound) Open(string name)
        {
            var bound = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var link = new ToolLink(identity, root, _ => { }, (_, _) => Task.FromResult<string?>(name),
                (_, _) => Task.FromResult<EditAnswer?>(null), (_, _) => Task.FromResult<CommandAnswer?>(null),
                value => { if (value?.Session is { } session) bound.TrySetResult(session); }, shared: host);
            return (link.Run(deadline.Token), bound.Task);
        }

        var first = Open("first");
        string one = await first.Bound.WaitAsync(deadline.Token);
        // The server refuses this one before calling back. The first must not notice.
        try { await Open("refused").Run; throw new Exception("refused entry was accepted"); }
        catch (SetupException) { }
        // Started together: callbacks must reach the conversation that asked for them.
        var second = Open("second");
        var third = Open("third");
        var sessions = new[] { one, await second.Bound.WaitAsync(deadline.Token), await third.Bound.WaitAsync(deadline.Token) };
        if (sessions.Distinct().Count() != 3) throw new Exception("sessions are shared");
        Console.WriteLine("open");
        int ended = 0;
        foreach (var run in new[] { first.Run, second.Run, third.Run })
        {
            try { await run; }
            catch (EndOfStreamException) { ended++; }
            if (!host.Connected) throw new Exception("one conversation closed the shared connection");
        }
        Console.WriteLine(ended);
    }
}
