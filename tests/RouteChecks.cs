using System.Net;
using JustCode;

internal static class RouteChecks
{
    internal static void Run()
    {
        var target = new Uri("https://example.test:22/");
        static void Require(bool ok) { if (!ok) throw new Exception("Route or counter assertion"); }
        static void Refused(Action action)
        {
            try { action(); }
            catch (SetupException) { return; }
            throw new Exception("Unexpected route success");
        }
        var proxy = SshPath.Resolve(target, new WebProxy("http://proxy.example.test:8080"))!;
        Require(proxy != null && proxy.Label == "系统代理");
        Require(SshPath.Resolve(new Uri("https://localhost:22"), new WebProxy("http://proxy.example.test")) == null);
        Require(SshPath.Resolve(target, new WebProxy("http://fixture@proxy.example.test:8080")) == null);
        Require(SshPath.Resolve(target, new WebProxy("socks5://proxy.example.test:1080")) != null);
        Require(SshPath.Resolve(target, new WebProxy("https://proxy.example.test:8443")) == null);
        Handshake Time(int ms) => new("fixture", "synthetic", ms);
        var steady = new[] { Time(161), Time(165) };
        var fast = new[] { Time(83), Time(91) };
        Require(PathChoice.Select(steady, proxy, fast).Path == proxy);
        Require(PathChoice.Select(fast, proxy, steady).Path == SshPath.Direct);
        Require(PathChoice.Select(steady, proxy, [Time(94)]).Path == SshPath.Direct);
        Require(PathChoice.Select(steady, proxy, [Time(139),Time(141)]).Path == proxy);
        Require(PathChoice.Select(steady, proxy, steady).Path == SshPath.Direct);
        Require(PathChoice.Select([], proxy, fast).Path == proxy);
        Require(PathChoice.Select(steady, proxy, []).Path == SshPath.Direct);
        Refused(() => PathChoice.Select([], proxy, []));
        Refused(() => PathChoice.Select(steady, proxy, [Time(52) with { Pin = "different" }]));
        Refused(() => PathChoice.Select(steady, proxy, fast).Check("changed"));
        var start = Counters.Parse("1000 820 2048 1024 100 40");
        Require(start.Since(start, 12).Cpu == null);
        Require(start.Since(start, 12).Disk == 40);
        Require(Counters.Parse("1100 819 2048 1024 100 0").Since(start,12).Cpu == null);
        Require(Counters.Parse("1100 830 2048 1024 0 0").Since(start,12).Disk == null);
        Require(Counters.Parse("1100 830 2048 1024 20 0").Since(start,12).Disk == 0);
        foreach (var invalid in new[] { "bad", "1 2 3 1 2 1", "1 0 1 2 2 1", "1 0 0 0 2 1", "2 -1 10 2 2 1",
            "2 1 10 2 3", "2 1 10 2 3 4", "2 1 10 2 0 1", "2 1 10 2 3 -1" })
        {
            try { Counters.Parse(invalid); throw new Exception("Invalid metrics accepted"); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("SSH selection, no proxy credentials, identity and invalid samples passed.");
    }
}
