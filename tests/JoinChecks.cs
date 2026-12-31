using System.Text;
using System.Text.Json;
using JustCode;

// Leaving and joining a conversation that runs on the server. The other side is tests/join_loopback.py.
internal static class JoinChecks
{
    internal static async Task Run()
    {
        string root = Console.ReadLine()!;
        int port = int.Parse(Console.ReadLine()!);
        string pin = Console.ReadLine()!;
        using var identity = ToolIdentity.Open("127.0.0.1", port, "fixture", root, true, Path.Combine(root, "keys"));
        VpsSession.CheckHost(identity.Host, port, pin, () => true, root);
        Console.WriteLine(JsonSerializer.Serialize(new { identity.Project, identity.PublicKey }));
        var id = Guid.NewGuid();
        if (identity.SessionFor(id) != identity.SessionFor(id) || identity.SessionFor(id) == identity.SessionFor(Guid.NewGuid()) ||
            !System.Text.RegularExpressions.Regex.IsMatch(identity.SessionFor(id), "^[0-9a-f]{20}$")) throw new Exception("session code");
        string request = JsonSerializer.Serialize(new { project = identity.Project, id });

        async Task<(TerminalLink Link, string Shown, string? Error, bool Ready)> Open(Func<TerminalLink, CancellationTokenSource, string, bool> act)
        {
            var link = new TerminalLink();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string shown = "";
            string? error = null;
            bool ready = false;
            try
            {
                await link.Run(identity, root, request, () => ready = true, data =>
                {
                    shown += Encoding.UTF8.GetString(Convert.FromBase64String(data));
                    act(link, stop, shown);
                }, stop.Token);
            }
            catch (SetupException ex) { error = ex.Message; }
            catch (Exception ex) { error = ex.GetType().Name; }
            return (link, shown, error, ready);
        }
        void Check(bool good, string name, object seen) { if (!good) throw new Exception($"{name}: {seen}"); }

        var older = await Open((_, _, _) => true);
        Check(older is { Ready: true, Error: null, Shown: "older", Link.Lasting: false, Link.Attached: false } && !older.Link.Stop(), "older entry", older);
        var started = await Open((link, _, shown) => shown == "hello" && link.Stop());
        Check(started is { Ready: true, Error: null, Link.Lasting: true, Link.Attached: false }, "started and stopped", started);
        var left = await Open((_, stop, shown) => { if (shown == "screen") stop.Cancel(); return true; });
        Check(left is { Ready: true, Link.Lasting: true, Link.Attached: true, Link.Taken: false, Error: not null }, "attached and left", left);
        var taken = await Open((_, _, _) => true);
        Check(taken is { Link.Taken: true, Error: not null } && taken.Error.Contains("另一个窗口"), "taken", taken);
        var none = await Open((_, _, _) => true);
        Check(none is { Ready: false, Link.Lasting: false, Error: not null } && none.Error.Contains("已经结束"), "none", none);
        var full = await Open((_, _, _) => true);
        Check(full is { Ready: false, Error: not null } && full.Error.Contains("8 个"), "full", full);
        var lost = await Open((_, _, _) => true);
        Check(lost is { Ready: true, Link.Lasting: true, Link.Taken: false, Error: not null }, "lost", lost);
        // Rules go only to an entry that takes them; an older one still opens the conversation.
        request = JsonSerializer.Serialize(new { project = identity.Project, id, rules = "合成规则" });
        var ruled = await Open((_, _, _) => true);
        Check(ruled is { Ready: true, Error: null, Shown: "ruled" } && !TerminalLink.RulesLeft, "rules", ruled);
        ruled = await Open((_, _, _) => true);
        Check(ruled is { Ready: true, Error: null, Shown: "plain" } && TerminalLink.RulesLeft, "rules left out", ruled);
        await TerminalLink.Finish(identity, root, id);
        await TerminalLink.Erase(identity, root, id);
        foreach (var (name, words) in new[] { ("failed", "没有删干净"), ("silent", "旧版"), ("old", "旧版") })
        {
            string? told = null;
            try { await TerminalLink.Erase(identity, root, id); }
            catch (SetupException ex) { told = ex.Message; }
            Check(told?.Contains(words) == true, "erase " + name, told ?? "accepted");
        }
        Console.WriteLine("done");
    }
}
