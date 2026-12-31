using System.Text.Json;
using JustCode;

internal static class WorkstationScopeChecks
{
    internal static async Task Run(string temp)
    {
        const string scope = LocalExcerpt.WorkstationScope;
        string one = Directory.CreateDirectory(Path.Combine(temp, "whole-one")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(temp, "whole-two")).FullName;
        string audit = Path.Combine(temp, "whole-audit");
        string first = Path.Combine(one, "sample.txt"), second = Path.Combine(two, "sample.txt");
        File.WriteAllText(first, "first fixture");
        File.WriteAllText(second, "second fixture");
        foreach (var file in new[] { first, second })
        {
            string path = file.Replace('\\', '/');
            if (!new ReadRequest(path, 1, 1).Valid ||
                LocalExcerpt.Read(scope, path, new(path, 1, 1)) != File.ReadAllText(file))
                throw new Exception("whole-workstation read failed");
        }
        MustBlock(() => LocalExcerpt.Read(one, second));
        MustBlock(() => LocalExcerpt.EditPath(one, second));
        MustBlock(() => LocalExcerpt.DirectoryPath(one, two));
        foreach (string invalid in new[] { "/etc/hosts", "//server/share/file.txt", @"\\server\share\file.txt",
                     @"\\?\C:\file.txt", "C:/file.txt:stream", "C:relative.txt", "C:/../file.txt", "C:/CON.txt" })
        {
            if (new ReadRequest(invalid, 1, 1).Valid) throw new Exception("remote/special path accepted");
            MustBlock(() => LocalExcerpt.EditPath(scope, invalid));
        }
        if (LocalExcerpt.DirectoryPath(scope, Path.GetPathRoot(one)!) != Path.GetPathRoot(one))
            throw new Exception("local drive root rejected");

        var edit = LocalEdit.Prepare(scope, new(second, "second", "updated", false));
        if (!LocalEdit.Apply(scope, edit, auditDirectory: audit).Applied || File.ReadAllText(second) != "updated fixture")
            throw new Exception("cross-directory edit failed");
        string created = Path.Combine(two, "new.md");
        if (!LocalEdit.Apply(scope, LocalEdit.Prepare(scope, new(created, "", "new fixture", true)),
                auditDirectory: audit).Applied || File.ReadAllText(created) != "new fixture")
            throw new Exception("cross-directory create failed");
        string glob = LocalSearch.Glob(scope, new("**/*.txt", two), CancellationToken.None);
        if (!glob.Contains(second.Replace('\\', '/')) || glob.Contains(first.Replace('\\', '/')))
            throw new Exception("absolute search scope failed");
        string grep = LocalSearch.Grep(scope, new("updated", two, "*.txt", false, 10), CancellationToken.None);
        if (!grep.Contains(second.Replace('\\', '/') + ":1: updated fixture"))
            throw new Exception("absolute grep failed");
        var command = await LocalShell.Run(scope, new("Get-Content -Raw sample.txt", 10, two), auditDirectory: audit);
        if (!command.Ok || !command.Message.Contains("updated fixture") || !command.Message.Contains("Exit code: 0"))
            throw new Exception("explicit local working directory failed");
        var defaultCommand = await LocalShell.Run(scope, new(
            "if ((Get-Location).Path -eq [Environment]::GetFolderPath('UserProfile')) { 'default-ok' } else { exit 3 }", 10),
            auditDirectory: audit);
        if (!defaultCommand.Ok || !defaultCommand.Message.Contains("default-ok"))
            throw new Exception("default command directory failed");
        if ((await LocalShell.Run(scope, new("Write-Output forbidden", 10, "/etc"), auditDirectory: audit)).Ok)
            throw new Exception("server command directory accepted");

        using var a = ToolIdentity.Open("192.0.2.10", 22, "fixture", scope, true, Path.Combine(temp, "machine-a"));
        using var again = ToolIdentity.Open("192.0.2.10", 22, "fixture", scope, false, Path.Combine(temp, "machine-a"));
        using var b = ToolIdentity.Open("192.0.2.10", 22, "fixture", scope, true, Path.Combine(temp, "machine-b"));
        using var legacy = ToolIdentity.Open("192.0.2.10", 22, "fixture", one, true, Path.Combine(temp, "machine-a"));
        using var otherAccount = ToolIdentity.Open("192.0.2.10", 22, "other", scope, true, Path.Combine(temp, "machine-a"));
        using var otherHost = ToolIdentity.Open("192.0.2.11", 22, "fixture", scope, true, Path.Combine(temp, "machine-a"));
        if (a.Device != again.Device || a.Project != again.Project ||
            new[] { b, legacy, otherAccount, otherHost }.Any(x => x.Device == a.Device || x.Project == a.Project) ||
            a.Offer().Matches(b.Offer())) throw new Exception("workstation authorization isolation failed");

        int calls = 0;
        var protocol = new ToolProtocol((range, ct) =>
            {
                calls++;
                return Task.FromResult<string?>(LocalExcerpt.Read(scope, range!.Relative, range));
            }, (_, _) => Task.FromResult<EditAnswer?>(null),
            (request, ct) => LocalShell.Run(scope, request, auditDirectory: audit, stop: ct)
                .ContinueWith<CommandAnswer?>(t => t.GetAwaiter().GetResult(), ct), () => {});
        await protocol.Handle("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""", CancellationToken.None);
        await protocol.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", CancellationToken.None);
        async Task<string> Call(string name, object arguments) => await protocol.Handle(JsonSerializer.Serialize(new
            { jsonrpc = "2.0", id = 2, method = "tools/call", @params = new { name, arguments } }), CancellationToken.None) ?? "";
        if (!(await Call("read_text", new { path = second })).Contains("updated fixture") || calls != 1)
            throw new Exception("absolute path protocol routing failed");
        if (!(await Call("run_command", new { command = "Get-Content -Raw sample.txt", working_directory = two })).Contains("updated fixture"))
            throw new Exception("command directory protocol routing failed");
        if (!(await Call("write_server", new { path = "/etc/file", text = "no" })).Contains("error") || calls != 1)
            throw new Exception("server write tool accepted");
        Console.WriteLine("Whole-workstation paths, local command directory, legacy boundaries and two-device isolation passed.");
    }

    private static void MustBlock(Action action)
    {
        try { action(); }
        catch (SetupException) { return; }
        throw new Exception("expected local path rejection");
    }
}
