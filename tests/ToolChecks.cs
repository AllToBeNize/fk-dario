using System.Text;
using System.Text.Json;
using JustCode;

internal static class ToolChecks
{
    internal static async Task Terminal()
    {
        var root = Console.ReadLine()!;
        var port = int.Parse(Console.ReadLine()!);
        using var id = ToolIdentity.Open("127.0.0.1",port,"fixture",root,true,Path.Combine(root,"cli"));
        VpsSession.CheckHost(id.Host,port,Console.ReadLine()!,()=>true,root);
        var scenario = Console.ReadLine();
        Console.WriteLine(id.PublicKey);
        var link = new TerminalLink();
        bool active = false;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var bytes = new List<byte>();
        try
        {
            await link.Run(id,root,"{}",()=>{
                active=true;
                if (!link.Resize(96,32) || !link.Input("中文\r")) throw new Exception();
                if (scenario == "terminal-cancel") limit.CancelAfter(350);
            },data=>bytes.AddRange(Convert.FromBase64String(data)),limit.Token);
            if (scenario == "terminal-cancel") throw new Exception("terminal cancellation was not observed");
        }
        catch (OperationCanceledException) when (scenario == "terminal-cancel" && active) { }
        if (!active || System.Text.Encoding.UTF8.GetString(bytes.ToArray()) != "中文\r") throw new Exception();
    }

    internal static async Task Bridge()
    {
        var temp = Console.ReadLine()!;
        int port = int.Parse(Console.ReadLine()!);
        var pin = Console.ReadLine()!;
        var scenario = Console.ReadLine()!;
        using var identity = ToolIdentity.Open("127.0.0.1",port,"fixture",temp,true,Path.Combine(temp,"keys"));
        VpsSession.CheckHost(identity.Host,port,pin,() => true,temp);
        Console.WriteLine(JsonSerializer.Serialize(new {identity.Device,identity.Project,identity.PublicKey,identity.ReversePort}));
        int calls = 0;
        int edits = 0;
        int pipelineCalls = 0;
        var pipelineBoth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool ready = false;
        ToolAttachment? binding = null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        int commands = 0;
        var link = new ToolLink(identity,temp,status => ready |= status.StartsWith("MCP "), async (_,ct) =>
        {
            if (!ready || binding == null || binding.Session != null ||
                !binding.For($"127.0.0.1:{port}/{pin}/fixture") || binding.For($"127.0.0.1:{port}/{pin}/other") ||
                binding.Device != identity.Device || binding.Root != identity.Root)
                throw new Exception("wrong CLI binding or early request");
            calls++;
            if (scenario == "pipeline")
            {
                if (Interlocked.Increment(ref pipelineCalls) == 2) pipelineBoth.TrySetResult();
                await pipelineBoth.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return "fixture sample";
            }
            if (calls == 3)
            {
                Console.WriteLine("approval pending");
                if (scenario == "cancel") deadline.CancelAfter(120);
                await Task.Delay(Timeout.Infinite,ct);
            }
            return calls == 1 ? "fixture sample" : null;
        }, (change,_) =>
        {
            if (!ready || binding == null || binding.Session != null) throw new Exception("early edit");
            edits++;
            bool ok = change.Create
                ? change.Relative == "docs/new.md" && change.NewText == "new"
                : change.Relative == "docs/sample.md" && change.OldText == "fixture" && change.NewText == "changed" && !change.Create;
            if (!ok) throw new Exception("unexpected edit request");
            return Task.FromResult<EditAnswer?>(new EditAnswer(true, change.Create ? "Created" : "Applied"));
        }, (command,_) =>
        {
            if (!ready || binding == null || binding.Session != null) throw new Exception("early command");
            commands++;
            if (command.Command != "Write-Output ok" || command.TimeoutSeconds != 120) throw new Exception("unexpected command");
            return Task.FromResult<CommandAnswer?>(new CommandAnswer(true, "ok"));
        }, attached => binding = attached,
            (globRequest, _) =>
            {
                if (!ready || binding == null || globRequest.Pattern != "**/*.cs") throw new Exception("unexpected glob request");
                return Task.FromResult<SearchAnswer?>(new SearchAnswer(true, "fixture.cs"));
            },
            (grepRequest, _) =>
            {
                if (!ready || binding == null || grepRequest.Pattern != "needle") throw new Exception("unexpected grep request");
                return Task.FromResult<SearchAnswer?>(new SearchAnswer(true, "fixture.cs:1: needle"));
            },
            (imageRequest, _) =>
            {
                if (!ready || binding == null || imageRequest.Id != "img-0123456789abcdef") throw new Exception("unexpected image request");
                return Task.FromResult<ImageAnswer?>(new ImageAnswer(true, "", "image/png", new byte[700_000]));
            });
        try { await link.Run(deadline.Token); throw new Exception("unexpected return"); }
        catch (OperationCanceledException) when (scenario == "cancel" && calls == 3) { }
        catch (EndOfStreamException) when (ready && calls == 3 && !deadline.IsCancellationRequested) { }
        catch (SetupException) when (calls == 0 && !ready && !deadline.IsCancellationRequested) { }
        catch (Exception) when (scenario == "pipeline" && calls == 2 && !deadline.IsCancellationRequested) { }
        if (calls == 3 && (edits != 2 || commands != 1)) throw new Exception("tool routing");
        Console.WriteLine(calls);
    }

    internal static async Task Run(string temp)
    {
        var host = "127.0.0.1";
        string root = Directory.CreateDirectory(Path.Combine(temp, "source")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(temp, "other")).FullName;
        using var a = ToolIdentity.Open(host, 22, "fixture", root, true, Path.Combine(temp,"one"));
        using var b = ToolIdentity.Open(host, 22, "fixture", root, true, Path.Combine(temp,"two"));
        using var c = ToolIdentity.Open(host, 22, "fixture", other, true, Path.Combine(temp,"one"));
        using var again = ToolIdentity.Open(host, 22, "fixture", root, false, Path.Combine(temp,"one"));
        if (a.Device == b.Device || a.Device == c.Device || a.Device != again.Device ||
            a.Project == b.Project || a.Project == c.Project) throw new Exception("project or device reused");
        var first = a.Offer();
        foreach (var invalid in new[] { b.Offer(), c.Offer(), again.Offer(), first with { project = c.Project },
            first with { device = b.Device }, first with { session = b.Offer().session },
            first with { connection = b.Offer().connection }, first with { token = b.Offer().token } })
            if (first.Matches(invalid)) throw new Exception("stale or swapped connection");
        string file = Path.Combine(root, "test.txt");
        File.WriteAllText(file, "fixture 文本");
        string text = LocalExcerpt.Read(root, file);
        if (text != "fixture 文本") throw new Exception("read");
        File.WriteAllText(file, "one\r\ntwo\r\nthree");
        if (LocalExcerpt.Read(root,file,new("test.txt",2,1)) != "two") throw new Exception("range");
        File.WriteAllText(file, string.Join("\n", Enumerable.Repeat(new string('x', 200), 200)));
        if (LocalExcerpt.Read(root,file,new("test.txt",1,200)).Length < 40000) throw new Exception("large range read");
        foreach (var name in new[] { "../test.txt", "sub/../test.txt", "x:y", "/path", "a\\b", "NUL.txt",
            ".git/config", "//server/share", "file.txt:stream", "a\nb", "a\u202e" })
            if (new ReadRequest(name,1,1).Valid) throw new Exception("unsafe path");
        MustBlock(() => LocalExcerpt.Read(root,file,new("different.txt",2,1)));
        foreach (var path in new[] { Path.Combine(other,"outside.txt"), Path.Combine(root,".env"),
            Path.Combine(root,"private.key"), Path.Combine(root,"credentials.json") })
        {
            File.WriteAllText(path, "fixture");
            MustBlock(() => LocalExcerpt.Read(root,path));
        }
        File.WriteAllText(file,"password = fixture");
        MustBlock(() => LocalExcerpt.Read(root,file));
        File.WriteAllText(file,new string('x', 17000));
        MustBlock(() => LocalExcerpt.Read(root,file));

        int count = 0;
        var protocol = new ToolProtocol((_,ct) => Task.FromResult<string?>(++count == 1 ? text : null),
            (_,_) => Task.FromResult<EditAnswer?>(new EditAnswer(false, "Declined")),
            (_,_) => Task.FromResult<CommandAnswer?>(new CommandAnswer(true, "fixture-run")), () => {},
            (_,_) => Task.FromResult<SearchAnswer?>(new SearchAnswer(true, "fixture.cs")),
            (_,_) => Task.FromResult<SearchAnswer?>(new SearchAnswer(true, "fixture.cs:1: fixture")));
        async Task<string> Send(string message) => await protocol.Handle(message, CancellationToken.None) ?? "";
        const string read = """{"jsonrpc":"2.0","method":"tools/call","params":{"name":"request_text","arguments":{}},"id":2}""";
        if (!(await Send(read)).Contains("error") || count != 0) throw new Exception("early call");
        await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""");
        await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        if (!(await Send(read.Replace("request_text","write_server"))).Contains("error") ||
            !(await Send(read.Replace("\"arguments\":{}", "\"arguments\":{\"path\":\"x\"}"))).Contains("error") || count != 0)
            throw new Exception("remote write or path accepted");
        if (!(await Send(read)).Contains("fixture") || count != 1)
            throw new Exception("first request");
        if (!(await Send(read)).Contains("Declined") || count != 2)
            throw new Exception("completed ID reuse");
        if (!(await Send(read.Replace(":2}",":3}"))).Contains("true") || count != 3)
            throw new Exception("denial");
        var listed = await Send("""{"jsonrpc":"2.0","id":5,"method":"tools/list","params":{}}""");
        if (!listed.Contains("\"edit_text\"") || !listed.Contains("\"create_text\"")) throw new Exception("edit tools missing");
        if (!listed.Contains("\"glob\"") || !listed.Contains("\"grep\"")) throw new Exception("search tools missing");
        if (!(await Send("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"edit_text","arguments":{"path":"../secret.txt","old_text":"a","new_text":"b"}}}""")).Contains("error"))
            throw new Exception("unsafe edit path accepted");
        if (!(await Send("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"edit_text","arguments":{"path":"x.txt","old_text":"","new_text":"b"}}}""")).Contains("error"))
            throw new Exception("empty edit accepted");
        var edited = await Send("""{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"edit_text","arguments":{"path":"x.txt","old_text":"a","new_text":"b"}}}""");
        if (!edited.Contains("Declined") || !edited.Contains("\"isError\":true")) throw new Exception("edit denial");
        var created = await Send("""{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"create_text","arguments":{"path":"x.txt","text":"new"}}}""");
        if (!created.Contains("Declined") || !created.Contains("\"isError\":true")) throw new Exception("create denial");
        if (!listed.Contains("\"run_command\"")) throw new Exception("command tool missing");
        var ran = await Send("""{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"run_command","arguments":{"command":"echo ok"}}}""");
        if (!ran.Contains("fixture-run") || ran.Contains("\"isError\":true")) throw new Exception("command routing");
        var globbed = await Send("""{"jsonrpc":"2.0","id":13,"method":"tools/call","params":{"name":"glob","arguments":{"pattern":"**/*.cs"}}}""");
        if (!globbed.Contains("fixture.cs") || globbed.Contains("\"isError\":true")) throw new Exception("glob routing");
        var grepped = await Send("""{"jsonrpc":"2.0","id":14,"method":"tools/call","params":{"name":"grep","arguments":{"pattern":"needle","include":"*.cs"}}}""");
        if (!grepped.Contains("fixture.cs:1: fixture") || grepped.Contains("\"isError\":true")) throw new Exception("grep routing");
        if (!(await Send("""{"jsonrpc":"2.0","id":15,"method":"tools/call","params":{"name":"glob","arguments":{"pattern":"../*.cs"}}}""")).Contains("error"))
            throw new Exception("unsafe glob accepted");
        if (!(await Send("""{"jsonrpc":"2.0","id":12,"method":"tools/call","params":{"name":"run_command","arguments":{"command":" "}}}""")).Contains("error"))
            throw new Exception("empty command accepted");
        EditChecks(temp);
        await CommandChecks(temp);
        await ConcurrentChecks(temp);
        SearchChecks(temp);
        await ImageChecks();
        await WorkstationScopeChecks.Run(temp);
        Console.WriteLine("Device/project, lease replay, range, local boundaries, secrets, tool routing, local edit and command execution passed.");
    }

    private static async Task ConcurrentChecks(string temp)
    {
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int active = 0;
        var protocol = new ToolProtocol(async (_, ct) =>
            {
                if (Interlocked.Increment(ref active) >= 32) both.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Interlocked.Decrement(ref active);
                return "fixture";
            },
            (_, _) => Task.FromResult<EditAnswer?>(new EditAnswer(false, "Declined")),
            (_, _) => Task.FromResult<CommandAnswer?>(new CommandAnswer(false, "Declined")), () => {});
        await protocol.Handle("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""", CancellationToken.None);
        await protocol.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", CancellationToken.None);
        static string Frame(int number) => "{\"jsonrpc\":\"2.0\",\"id\":" + number +
            ",\"method\":\"tools/call\",\"params\":{\"name\":\"read_text\",\"arguments\":{\"path\":\"a.txt\"}}}";
        var calls = Enumerable.Range(1, 300).Select(number => protocol.Handle(Frame(number), CancellationToken.None)).ToArray();
        await both.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (!(await protocol.Handle(Frame(1), CancellationToken.None) ?? "").Contains("\"error\""))
            throw new Exception("duplicate ID accepted while in flight");
        release.TrySetResult();
        var replies = await Task.WhenAll(calls);
        if (replies.Any(reply => reply == null || reply.Contains("\"error\"") ||
                reply.Contains("\"isError\":true") || !reply.Contains("\"fixture\"")) || active != 0)
            throw new Exception("true concurrency or long-session call handling");
    }

    private static async Task ImageChecks()
    {
        static byte[] Png(int width, int height, bool noise)
        {
            var pixels = new byte[width * height * 4];
            if (noise) new Random(7).NextBytes(pixels);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(
                width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, width * 4)));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        static (int Width, int Height) Measure(byte[] data)
        {
            using var stream = new MemoryStream(data);
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(stream);
            return (frame.PixelWidth, frame.PixelHeight);
        }
        var small = SessionImages.Normalize(Png(20, 10, false));
        if (small.MimeType != "image/png" || Measure(small.Data) != (20, 10)) throw new Exception("small image");
        var large = SessionImages.Normalize(Png(3000, 1500, true));
        if (large.MimeType != "image/jpeg" || large.Data.Length > SessionImages.MaxEncodedBytes ||
            Measure(large.Data) != (1568, 784)) throw new Exception("large image");
        MustBlock(() => SessionImages.Normalize([]));
        MustBlock(() => SessionImages.Normalize("not an image"u8.ToArray()));
        MustBlock(() => SessionImages.Normalize(Png(20, 10, false)[..30]));

        var images = new SessionImages();
        if (images.Compose("hi") != "hi") throw new Exception("plain message changed");
        images.Add(small);
        images.Add(small);
        string removed = images.Pending[0].Key, id = images.Pending[1].Key;
        images.Remove(removed);
        string message = images.Compose("hi");
        if (!new ImageRequest(id).Valid || !message.StartsWith("hi\n") || !message.Contains(id) || message.Contains(removed))
            throw new Exception("image message");
        if (images.Find(new ImageRequest(id)).Ok) throw new Exception("unsent image readable");
        images.MarkSent();
        if (!images.Find(new ImageRequest(id)).Ok || images.Find(new ImageRequest(removed)).Ok ||
            new SessionImages().Find(new ImageRequest(id)).Ok) throw new Exception("image scope");
        for (int i = 0; i < SessionImages.MaxPending; i++) images.Add(small);
        MustBlock(() => images.Add(small));

        var protocol = new ToolProtocol((_, _) => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult<EditAnswer?>(null), (_, _) => Task.FromResult<CommandAnswer?>(null), () => {},
            image: (request, _) => Task.FromResult<ImageAnswer?>(images.Find(request)));
        await protocol.Handle("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}""", CancellationToken.None);
        await protocol.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", CancellationToken.None);
        async Task<JsonElement> View(object arguments)
        {
            var reply = await protocol.Handle(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 2, method = "tools/call",
                @params = new { name = "view_image", arguments } }), CancellationToken.None);
            return JsonSerializer.Deserialize<JsonElement>(reply!);
        }
        var viewed = (await View(new { id })).GetProperty("result");
        var content = viewed.GetProperty("content")[0];
        if (viewed.GetProperty("isError").GetBoolean() || content.GetProperty("type").GetString() != "image" ||
            content.GetProperty("mimeType").GetString() != "image/png" ||
            !content.GetProperty("data").GetBytesFromBase64().SequenceEqual(small.Data)) throw new Exception("image content");
        if (!(await View(new { id = removed })).GetProperty("result").GetProperty("isError").GetBoolean())
            throw new Exception("removed image readable");
        foreach (var bad in new object[] { new { id = "../a.png" }, new { id = "C:\\a.png" }, new { id, path = "a.png" }, new { } })
            if (!(await View(bad)).TryGetProperty("error", out _)) throw new Exception("unsafe image request accepted");
        images.Clear();
        if (images.Find(new ImageRequest(id)).Ok || images.Pending.Count != 0) throw new Exception("image retained after session");
    }

    private static void SearchChecks(string temp)
    {
        string root = Directory.CreateDirectory(Path.Combine(temp, "search-source")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "src"));
        Directory.CreateDirectory(Path.Combine(root, "docs"));
        Directory.CreateDirectory(Path.Combine(root, "node_modules"));
        Directory.CreateDirectory(Path.Combine(root, "bin"));
        Directory.CreateDirectory(Path.Combine(root, ".hidden"));
        File.WriteAllText(Path.Combine(root, "src", "a.cs"), "// needle\nclass A {}\n");
        File.WriteAllText(Path.Combine(root, "src", "config.cs"), "password = \"fixture-value\"; // needle\n");
        File.WriteAllText(Path.Combine(root, "src", "secret.cs"), "// needle\n");
        File.WriteAllText(Path.Combine(root, "docs", "readme.md"), "Needle in docs\n");
        File.WriteAllText(Path.Combine(root, "node_modules", "skip.cs"), "// needle\n");
        File.WriteAllText(Path.Combine(root, "bin", "skip.cs"), "// needle\n");
        File.WriteAllText(Path.Combine(root, ".hidden", "skip.cs"), "// needle\n");
        string glob = LocalSearch.Glob(root, new GlobRequest("**/*.cs", ""), CancellationToken.None);
        if (!glob.Contains("src/a.cs") || glob.Contains("secret.cs") || glob.Contains("node_modules") ||
            glob.Contains("bin/skip.cs") || glob.Contains(".hidden") || glob.Contains("readme.md"))
            throw new Exception("glob boundaries");
        if (LocalSearch.Glob(root, new GlobRequest("*.cs", "src"), CancellationToken.None).Contains("a.cs"))
            throw new Exception("glob did not use project-relative paths");
        string grep = LocalSearch.Grep(root, new GrepRequest("NEEDLE", "", "*.cs", false, 100), CancellationToken.None);
        if (!grep.Contains("src/a.cs:1: // needle") || !grep.Contains("src/config.cs:1: [matched line hidden") ||
            grep.Contains("fixture-value") || grep.Contains("secret.cs") || grep.Contains("node_modules") ||
            grep.Contains("readme.md") || grep.Contains("bin/skip.cs"))
            throw new Exception("grep boundaries or sensitive line filter");
        if (LocalSearch.Grep(root, new GrepRequest("absent", "src", "*.md", false, 100), CancellationToken.None) != "No matches found")
            throw new Exception("grep include filter");
        foreach (var bad in new[] { new GlobRequest("../*.cs", ""), new GlobRequest("**/*.cs", "../x") })
        {
            try { LocalSearch.Glob(root, bad, CancellationToken.None); throw new Exception("unsafe search accepted"); }
            catch (SetupException) { }
        }
        try { LocalSearch.Grep(root, new GrepRequest("[", "", "", false, 100), CancellationToken.None); throw new Exception("bad regex accepted"); }
        catch (SetupException) { }
    }

    private static async Task CommandChecks(string temp)
    {
        string root = Directory.CreateDirectory(Path.Combine(temp, "command-source")).FullName;
        string audit = Directory.CreateDirectory(Path.Combine(temp, "command-audit")).FullName;
        File.WriteAllText(Path.Combine(root, "probe.txt"), "中文", new UTF8Encoding(false));
        var ok = await LocalShell.Run(root, new CommandRequest("(Get-Location).Path; Get-Content -Raw -Encoding UTF8 probe.txt", 30),
            null, audit);
        if (!ok.Ok || !ok.Message.Contains(root) || !ok.Message.Contains("中文")) throw new Exception("local command output");
        var timeout = await LocalShell.Run(root, new CommandRequest("Start-Sleep -Seconds 5", 1), null, audit);
        if (timeout.Ok || !timeout.Message.Contains("timed out")) throw new Exception("local command timeout");
        if ((await LocalShell.Run(root, new CommandRequest(" ", 30))).Ok) throw new Exception("blank command accepted");
        string log = File.ReadAllText(Path.Combine(audit, "operations.jsonl"));
        if (!log.Contains("command") || !log.Contains("exit:0") || log.Contains("Get-Content")) throw new Exception("command audit");
    }

    private static void EditChecks(string temp)
    {
        string root = Directory.CreateDirectory(Path.Combine(temp, "edit-source")).FullName;
        string audit = Directory.CreateDirectory(Path.Combine(temp, "audit")).FullName;
        string device = "jct_" + new string('c', 24);
        string file = Path.Combine(root, "a.txt");
        File.WriteAllText(file, "one\r\ntwo\r\nthree\r\n", new UTF8Encoding(true));
        var preview = LocalEdit.Prepare(root, new EditRequest("a.txt", "two", "TWO", false));
        if (!preview.Diff.Contains("- two") || !preview.Diff.Contains("+ TWO") ||
            !preview.Diff.Contains("three") || File.ReadAllText(file).Contains("TWO"))
            throw new Exception("preview wrote or missed context");
        var answer = LocalEdit.Apply(root, preview, device, audit);
        byte[] raw = File.ReadAllBytes(file);
        if (!answer.Applied || answer.Message != "Applied" || raw.Length < 3 || raw[0] != 0xEF || raw[1] != 0xBB || raw[2] != 0xBF ||
            Encoding.UTF8.GetString(raw, 3, raw.Length - 3) != "one\r\nTWO\r\nthree\r\n")
            throw new Exception("edit lost BOM or CRLF");

        var stale = LocalEdit.Prepare(root, new EditRequest("a.txt", "one", "ONE", false));
        File.AppendAllText(file, "four\r\n");
        var rejected = LocalEdit.Apply(root, stale, device, audit);
        if (rejected.Applied || rejected.Message != "FileChanged" || !File.ReadAllText(file).Contains("one"))
            throw new Exception("stale edit overwrote");

        File.WriteAllText(Path.Combine(root, "dup.txt"), "x\nx\n");
        MustEditFail(() => LocalEdit.Prepare(root, new EditRequest("dup.txt", "x", "y", false)), "NoUniqueMatch");
        MustEditFail(() => LocalEdit.Prepare(root, new EditRequest("dup.txt", "missing", "y", false)), "NoMatch");
        var create = LocalEdit.Prepare(root, new EditRequest("new.cs", "", "class New {}\n", true));
        if (File.Exists(Path.Combine(root, "new.cs"))) throw new Exception("create preview wrote");
        var created = LocalEdit.Apply(root, create, device, audit);
        if (!created.Applied || created.Message != "Created" || File.ReadAllText(Path.Combine(root, "new.cs")) != "class New {}\n")
            throw new Exception("create failed");
        if (LocalEdit.Apply(root, create, device, audit).Message != "AlreadyExists")
            throw new Exception("create overwrote");

        File.WriteAllText(Path.Combine(root, "repeat.txt"), "old\nold\n");
        var every = LocalEdit.Prepare(root, new EditRequest("repeat.txt", "old", "new", false, true));
        var everyAnswer = LocalEdit.Apply(root, every, device, audit);
        if (!everyAnswer.Applied || File.ReadAllText(Path.Combine(root, "repeat.txt")) != "new\nnew\n")
            throw new Exception("replace_all edit");
        MustEditFail(() => LocalEdit.Prepare(root, new EditRequest("repeat.txt", "missing", "x", false, true)), "NoMatch");

        File.WriteAllText(Path.Combine(root, "mixed.txt"), "a\r\nb\nc");
        MustEditFail(() => LocalEdit.Prepare(root, new EditRequest("mixed.txt", "b", "B", false)), "UnsupportedFile");
        File.WriteAllBytes(Path.Combine(root, "bad.txt"), new byte[] { 0xFF, 0xFE });
        MustEditFail(() => LocalEdit.Prepare(root, new EditRequest("bad.txt", "a", "b", false)), "UnsupportedFile");
        foreach (var bad in new[] { "../a.txt", "sub/../a.txt", ".git/config", "token.txt", "private.key", "sub/new.txt" })
            MustEditFail(() => LocalEdit.Prepare(root, new EditRequest(bad, "a", "b", false)), "Unavailable");
        MustEditFail(() => LocalEdit.Prepare(root, new EditRequest("a.txt", "one", "a\u0001b", false)), "UnsupportedFile");

        LocalEdit.RecordDenied(root, device, "a.txt", audit);
        string log = File.ReadAllText(Path.Combine(audit, "operations.jsonl"));
        if (!log.Contains("\"edited\"") || !log.Contains("\"stale\"") || !log.Contains("\"created\"") ||
            !log.Contains("\"already-exists\"") || !log.Contains("\"denied\"") ||
            log.Contains("TWO") || log.Contains("class New"))
            throw new Exception("edit audit");
    }

    private static void MustEditFail(Func<EditPreview> action, string code)
    {
        try { action(); }
        catch (EditFailure ex) when (ex.Code == code) { return; }
        throw new Exception("edit boundary: " + code);
    }

    private static void MustBlock(Action action)
    {
        try { action(); }
        catch (SetupException) { return; }
        throw new Exception("unsafe excerpt");
    }
}
