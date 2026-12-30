using System.IO;
using System.Text;
using System.Text.Json;

namespace JustCode;

// One initialized MCP peer per SSH lease. Fixed tools with validated arguments.
internal sealed class ToolProtocol(
    Func<ReadRequest?, CancellationToken, Task<string?>> request,
    Func<EditRequest, CancellationToken, Task<EditAnswer?>> edit,
    Func<CommandRequest, CancellationToken, Task<CommandAnswer?>> command,
    Action initialized,
    Func<GlobRequest, CancellationToken, Task<SearchAnswer?>>? glob = null,
    Func<GrepRequest, CancellationToken, Task<SearchAnswer?>>? grep = null,
    Func<ImageRequest, CancellationToken, Task<ImageAnswer?>>? image = null)
{
    private readonly HashSet<string> calls = new(StringComparer.Ordinal);
    private readonly object gate = new();
    private int phase;

    internal async Task<string?> Handle(string frame, CancellationToken stop)
    {
        using var doc = JsonDocument.Parse(frame, new JsonDocumentOptions { MaxDepth = 12 });
        var obj = doc.RootElement;
        var method = obj.GetProperty("method").GetString();
        if (obj.GetProperty("jsonrpc").GetString() != "2.0") throw new InvalidDataException();
        if (!obj.TryGetProperty("id", out var id))
        {
            bool notify = false;
            if (method == "notifications/initialized")
            {
                lock (gate)
                {
                    if (phase == 1) { phase = 2; notify = true; }
                }
            }
            if (notify) initialized();
            return null;
        }
        if (id.ValueKind is not (JsonValueKind.Number or JsonValueKind.String) || id.GetRawText().Length > 128)
            throw new InvalidDataException();
        string Ok(object result) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, result });
        string Error(int code) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, error = new { code, message = "Unavailable" } });
        if (method == "ping") return Ok(new {});
        obj.TryGetProperty("params", out var args);
        if (method == "initialize")
        {
            lock (gate)
            {
                if (phase != 0) return Error(-32600);
                phase = 1;
            }
            string? version = args.GetProperty("protocolVersion").GetString();
            return Ok(new {
                protocolVersion = version is "2024-11-05" or "2025-03-26" or "2025-06-18" ? version : "2025-11-25",
                capabilities = new { tools = new { listChanged = false } },
                serverInfo = new { name = "justcode", version = "1.0.0" }
            });
        }
        lock (gate) { if (phase != 2) return Error(-32600); }
        if (method == "tools/list")
            return Ok(new { tools = new object[] { new {
                name = "request_text",
                description = "Ask the user to select one small source or documentation file on their workstation. Returns only the text. No path arguments. Do not retry a denial.",
                inputSchema = new { type = "object", properties = new {}, additionalProperties = false },
                annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }
            }, new {
                name = "read_text",
                description = "Read a UTF-8 source or documentation excerpt from the current workstation project. Use a relative path with forward slashes. 1-based lines, up to 2000 lines and 64 KiB per call. Claude Code's permission rules apply before this tool is called.",
                inputSchema = new { type = "object", required = new[] { "path" }, additionalProperties = false,
                    properties = new {
                        path = new { type = "string", maxLength = 260 },
                        first = new { type = "integer", minimum = 1, maximum = 200000 },
                        count = new { type = "integer", minimum = 1, maximum = 2000 }
                    } },
                annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }
            }, new {
                name = "edit_text",
                description = "Replace old_text with new_text in one allowed project text file on the workstation. By default old_text must match exactly once; set replace_all to true to replace every occurrence. Read the file first and quote the exact current text. The file is changed on the workstation. No extra JustCode confirmation is shown; Claude Code's permission rules apply.",
                inputSchema = new { type = "object", required = new[] { "path", "old_text", "new_text" }, additionalProperties = false,
                    properties = new {
                        path = new { type = "string", maxLength = 260 },
                        old_text = new { type = "string", minLength = 1, maxLength = 65536 },
                        new_text = new { type = "string", maxLength = 65536 },
                        replace_all = new { type = "boolean" }
                    } },
                annotations = new { readOnlyHint = false, destructiveHint = true, openWorldHint = false }
            }, new {
                name = "create_text",
                description = "Create one new small UTF-8 text file in the current workstation project. The parent directory must already exist and the path must not exist. The file is written on the workstation. Claude Code's permission rules apply.",
                inputSchema = new { type = "object", required = new[] { "path", "text" }, additionalProperties = false,
                    properties = new {
                        path = new { type = "string", maxLength = 260 },
                        text = new { type = "string", maxLength = 65536 }
                    } },
                annotations = new { readOnlyHint = false, destructiveHint = false, openWorldHint = false }
            }, new {
                name = "run_command",
                description = "Run one PowerShell command on the user's Windows workstation with the current project directory as the working directory. The command runs with the user's Windows permissions and its output and exit code are returned. Claude Code's permission rules apply before this tool is called. Prefer glob for finding files and grep for searching their contents; use run_command for building, testing and running programs. Avoid interactive or indefinite processes. Do not use it to access servers.",
                inputSchema = new { type = "object", required = new[] { "command" }, additionalProperties = false,
                    properties = new {
                        command = new { type = "string", minLength = 1, maxLength = 8192 },
                        timeout_seconds = new { type = "integer", minimum = 1, maximum = 600 }
                    } },
                annotations = new { readOnlyHint = false, destructiveHint = true, openWorldHint = true }
            }, new {
                name = "glob",
                description = "Find files in the current workstation project using a glob pattern relative to the project root. Supports **, *, ? and [abc]. Use this instead of shell commands to locate files. Returns project-relative paths of source and documentation files; hidden, link and build directories are skipped.",
                inputSchema = new { type = "object", required = new[] { "pattern" }, additionalProperties = false,
                    properties = new {
                        pattern = new { type = "string", minLength = 1, maxLength = 260 },
                        path = new { type = "string", maxLength = 260 }
                    } },
                annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }
            }, new {
                name = "grep",
                description = "Search text in the current workstation project with a regular expression. Returns project-relative path, 1-based line number and matching line. Use this for code search. Optional path limits the directory; include is a glob such as *.cs or src/**/*.ts; max_results is 1-200. Matching lines that look sensitive are hidden.",
                inputSchema = new { type = "object", required = new[] { "pattern" }, additionalProperties = false,
                    properties = new {
                        pattern = new { type = "string", minLength = 1, maxLength = 500 },
                        path = new { type = "string", maxLength = 260 },
                        include = new { type = "string", maxLength = 260 },
                        case_sensitive = new { type = "boolean" },
                        max_results = new { type = "integer", minimum = 1, maximum = 200 }
                    } },
                annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }
            }, new {
                name = "view_image",
                description = "View one image the user attached to a message in this session. Pass the exact img- ID shown in the user's message. File paths are not accepted. Large images are already scaled down.",
                inputSchema = new { type = "object", required = new[] { "id" }, additionalProperties = false,
                    properties = new {
                        id = new { type = "string", pattern = "^img-[0-9a-f]{16}$" }
                    } },
                annotations = new { readOnlyHint = true, destructiveHint = false, openWorldHint = false }
            } } });
        if (method != "tools/call") return Error(-32601);
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("name", out var name) ||
            name.ValueKind != JsonValueKind.String) return Error(-32602);
        string tool = name.GetString()!;
        bool hasArgs = args.TryGetProperty("arguments", out var values);
        if (hasArgs && values.ValueKind != JsonValueKind.Object) return Error(-32602);
        ReadRequest? range = null;
        EditRequest? change = null;
        CommandRequest? commandRequest = null;
        GlobRequest? globRequest = null;
        GrepRequest? grepRequest = null;
        ImageRequest? imageRequest = null;
        if (tool == "read_text")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name is not ("path" or "first" or "count")) ||
                !values.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String) return Error(-32602);
            int Number(string field, int fallback) => !values.TryGetProperty(field, out var prop) ? fallback :
                prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int n) ? n : -1;
            range = new(path.GetString()!, Number("first", 1), Number("count", 2000));
            if (!range.Valid) return Error(-32602);
        }
        else if (tool == "request_text")
        {
            if (hasArgs && values.EnumerateObject().Any()) return Error(-32602);
        }
        else if (tool == "edit_text")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name is not ("path" or "old_text" or "new_text" or "replace_all")) ||
                !values.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                !values.TryGetProperty("old_text", out var oldText) || oldText.ValueKind != JsonValueKind.String ||
                !values.TryGetProperty("new_text", out var newText) || newText.ValueKind != JsonValueKind.String)
                return Error(-32602);
            string relative = path.GetString()!, before = oldText.GetString()!, after = newText.GetString()!;
            bool replaceAll = false;
            if (values.TryGetProperty("replace_all", out var replaceAllValue))
            {
                if (replaceAllValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Error(-32602);
                replaceAll = replaceAllValue.GetBoolean();
            }
            if (!new ReadRequest(relative, 1, 1).Valid || before.Length == 0 ||
                Encoding.UTF8.GetByteCount(before) > 65536 || Encoding.UTF8.GetByteCount(after) > 65536)
                return Error(-32602);
            change = new EditRequest(relative, before, after, false, replaceAll);
        }
        else if (tool == "create_text")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name is not ("path" or "text")) ||
                !values.TryGetProperty("path", out var path) || path.ValueKind != JsonValueKind.String ||
                !values.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                return Error(-32602);
            string relative = path.GetString()!, content = text.GetString()!;
            if (!new ReadRequest(relative, 1, 1).Valid || Encoding.UTF8.GetByteCount(content) > 65536)
                return Error(-32602);
            change = new EditRequest(relative, "", content, true);
        }
        else if (tool == "run_command")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name is not ("command" or "timeout_seconds")) ||
                !values.TryGetProperty("command", out var commandValue) || commandValue.ValueKind != JsonValueKind.String)
                return Error(-32602);
            string commandText = commandValue.GetString()!;
            int timeout = 120;
            if (values.TryGetProperty("timeout_seconds", out var timeoutValue) &&
                (timeoutValue.ValueKind != JsonValueKind.Number || !timeoutValue.TryGetInt32(out timeout) ||
                 timeout is < 1 or > 600))
                return Error(-32602);
            if (commandText.Trim().Length == 0 || Encoding.UTF8.GetByteCount(commandText) > 8192)
                return Error(-32602);
            commandRequest = new CommandRequest(commandText, timeout);
        }
        else if (tool == "glob")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name is not ("pattern" or "path")) ||
                !values.TryGetProperty("pattern", out var pattern) || pattern.ValueKind != JsonValueKind.String)
                return Error(-32602);
            string expression = pattern.GetString()!, directory = "";
            if (!LocalSearch.ValidPattern(expression)) return Error(-32602);
            if (values.TryGetProperty("path", out var pathValue))
            {
                if (pathValue.ValueKind != JsonValueKind.String) return Error(-32602);
                directory = pathValue.GetString()!;
                if (directory.Length > 0 && !new ReadRequest(directory, 1, 1).Valid) return Error(-32602);
            }
            globRequest = new GlobRequest(expression, directory);
        }
        else if (tool == "grep")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name is not ("pattern" or "path" or "include" or "case_sensitive" or "max_results")) ||
                !values.TryGetProperty("pattern", out var pattern) || pattern.ValueKind != JsonValueKind.String)
                return Error(-32602);
            string expression = pattern.GetString()!, directory = "", include = "";
            int maxResults = 100;
            bool caseSensitive = false;
            if (expression.Length == 0 || expression.Length > 500 || expression.Any(char.IsControl)) return Error(-32602);
            if (values.TryGetProperty("path", out var pathValue))
            {
                if (pathValue.ValueKind != JsonValueKind.String) return Error(-32602);
                directory = pathValue.GetString()!;
                if (directory.Length > 0 && !new ReadRequest(directory, 1, 1).Valid) return Error(-32602);
            }
            if (values.TryGetProperty("include", out var includeValue))
            {
                if (includeValue.ValueKind != JsonValueKind.String) return Error(-32602);
                include = includeValue.GetString()!;
                if (include.Length > 0 && !LocalSearch.ValidPattern(include)) return Error(-32602);
            }
            if (values.TryGetProperty("case_sensitive", out var caseValue))
            {
                if (caseValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return Error(-32602);
                caseSensitive = caseValue.GetBoolean();
            }
            if (values.TryGetProperty("max_results", out var maxValue) &&
                (maxValue.ValueKind != JsonValueKind.Number || !maxValue.TryGetInt32(out maxResults) ||
                 maxResults is < 1 or > 200))
                return Error(-32602);
            grepRequest = new GrepRequest(expression, directory, include, caseSensitive, maxResults);
        }
        else if (tool == "view_image")
        {
            if (!hasArgs || values.EnumerateObject().Any(p => p.Name != "id") ||
                !values.TryGetProperty("id", out var imageId) || imageId.ValueKind != JsonValueKind.String)
                return Error(-32602);
            imageRequest = new ImageRequest(imageId.GetString()!);
            if (!imageRequest.Valid) return Error(-32602);
        }
        else return Error(-32602);
        string key = id.ValueKind == JsonValueKind.String ? "s" + id.GetString() : "n" + id.GetInt64();
        lock (gate) { if (!calls.Add(key)) return Error(-32600); }
        try
        {
            using var expiry = CancellationTokenSource.CreateLinkedTokenSource(stop);
            expiry.CancelAfter(TimeSpan.FromSeconds(commandRequest != null ? 900 : 90));
            if (imageRequest != null)
            {
                ImageAnswer? answer = null;
                try { answer = image == null ? null : await image(imageRequest, expiry.Token).WaitAsync(expiry.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                stop.ThrowIfCancellationRequested();
                if (answer == null || expiry.IsCancellationRequested) answer = new ImageAnswer(false, "Declined");
                if (answer is { Ok: true, Data: not null, MimeType: not null })
                    return Ok(new { isError = false, content = new[] { new {
                        type = "image", data = Convert.ToBase64String(answer.Data), mimeType = answer.MimeType } } });
                return Ok(new { isError = true, content = new[] { new { type = "text", text = answer.Message } } });
            }
            if (globRequest != null || grepRequest != null)
            {
                SearchAnswer? answer = null;
                try
                {
                    answer = globRequest != null
                        ? (glob == null ? null : await glob(globRequest, expiry.Token).WaitAsync(expiry.Token))
                        : (grep == null ? null : await grep(grepRequest!, expiry.Token).WaitAsync(expiry.Token));
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                stop.ThrowIfCancellationRequested();
                if (answer == null || expiry.IsCancellationRequested || !LocalExcerpt.Safe(answer.Message))
                    answer = new SearchAnswer(false, "Declined");
                return Ok(new { isError = !answer.Ok, content = new[] { new { type = "text", text = answer.Message } } });
            }
            if (change != null)
            {
                EditAnswer? answer = null;
                try { answer = await edit(change, expiry.Token).WaitAsync(expiry.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                stop.ThrowIfCancellationRequested();
                if (answer == null || expiry.IsCancellationRequested) answer = new EditAnswer(false, "Declined");
                return Ok(new { isError = !answer.Applied, content = new[] { new { type = "text", text = answer.Message } } });
            }
            if (commandRequest != null)
            {
                CommandAnswer? answer = null;
                try { answer = await command(commandRequest, expiry.Token).WaitAsync(expiry.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
                stop.ThrowIfCancellationRequested();
                if (answer == null || expiry.IsCancellationRequested) answer = new CommandAnswer(false, "Declined");
                return Ok(new { isError = !answer.Ok, content = new[] { new { type = "text", text = answer.Message } } });
            }
            string? result = null;
            try { result = await request(range, expiry.Token).WaitAsync(expiry.Token); }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            stop.ThrowIfCancellationRequested();
            int limit = range != null ? 64 * 1024 : LocalExcerpt.MaxTextBytes;
            bool denied = expiry.IsCancellationRequested || result == null || !LocalExcerpt.Safe(result, limit);
            return Ok(new { isError = denied, content = new[] { new { type = "text", text = denied ? "Declined" : result } } });
        }
        finally
        {
            // JSON-RPC IDs must be unique only while a request is in flight. A long
            // interactive Claude session can issue far more than any fixed total.
            lock (gate) calls.Remove(key);
        }
    }
}
