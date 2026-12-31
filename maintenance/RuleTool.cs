using System.Text;
using System.Windows;

namespace JustCode;

// Lets Claude read the user's rules and change them: one project of this workstation, the personal account, or, when the
// user explicitly asks for the global rule, the one for all JustCode projects. No other file can be named.
internal static class RuleTool
{
    internal static async Task<SearchAnswer> Run(RuleRequest request, string? folder, IReadOnlyList<(string Folder, string Name)> projects,
        Func<string, string?, string, Task<RuleFile?>> ask)
    {
        if (request.Project != null)
        {
            var named = projects.Where(x => x.Name.Equals(request.Project, StringComparison.OrdinalIgnoreCase) || x.Folder.Equals(request.Project, StringComparison.OrdinalIgnoreCase)).ToList();
            if (named.Count != 1) return new(false, (named.Count == 0 ? "There is no such project on this workstation." : "Several projects have this name. Use the folder instead.") + Known(projects));
            folder = named[0].Folder;
        }
        bool editing = request.NewText != null;
        if (editing && request.Layer == "project" && folder == null) return new(false, "This conversation is not in a project, so name one." + Known(projects));
        try { return editing ? await Edit(request, request.Layer switch { "account" => "", "all" => "all", _ => RuleFile.Key(folder!) },
                request.Layer switch { "account" => "the account", "all" => "all projects", _ => "project " + Title(folder!, projects) }, ask) : await Read(folder, projects, ask); }
        catch (SetupException) { return new(false, "The server connection is not set up."); }
        catch (Exception) { return new(false, editing ? "Connection lost. The outcome is unknown: read the rule again before trying once more." : "Unavailable"); }
    }

    // The CLAUDE.md the project itself comes with. The official program is on the server and cannot find it there.
    internal static string? OwnFile(string? folder)
    {
        if (folder == null) return null;
        try { return new[] { System.IO.Path.Combine(folder, "CLAUDE.md"), System.IO.Path.Combine(folder, ".claude", "CLAUDE.md") }.FirstOrDefault(System.IO.File.Exists); }
        catch (ArgumentException) { return null; }
    }

    private const string Old = "The server programs are older than this client and are being updated. Try again in a minute.";
    private static string Known(IReadOnlyList<(string Folder, string Name)> projects) => projects.Count == 0 ? "" : " Projects: " + string.Join(", ", projects.Select(x => $"{x.Name} ({x.Folder})"));
    private static string Title(string folder, IReadOnlyList<(string Folder, string Name)> projects) =>
        projects.FirstOrDefault(x => x.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)).Name ?? folder;

    private static async Task<SearchAnswer> Read(string? folder, IReadOnlyList<(string Folder, string Name)> projects, Func<string, string?, string, Task<RuleFile?>> ask)
    {
        var layers = new List<(string Key, string Title)> { ("", "Account (edit_rule with layer account can change this one)"), ("all", "All JustCode projects (edit_rule with layer all, only when the user explicitly asks for the global rule)") };
        if (folder != null) layers.Add((RuleFile.Key(folder), $"Project {Title(folder, projects)} (edit_rule can change this one)"));
        var files = await Task.WhenAll(layers.Select(x => ask(x.Key, null, "")));
        if (files.Any(x => x == null)) return new(false, Old);
        var text = new StringBuilder();
        for (int i = 0; i < layers.Count; i++)
        {
            string content = files[i]!.Text.Replace("\r\n", "\n");
            text.Append("## ").Append(layers[i].Title).Append("\n\n").Append(!files[i]!.Readable ? "(cannot be read)" : content.Length == 0 ? "(empty)" :
                LocalExcerpt.Safe(content, RuleFile.Limit) ? content : "(not shown: it seems to contain a secret)").Append("\n\n");
        }
        if (OwnFile(folder) is { } own) text.Append("## In the project folder\n\nThe project comes with its own ").Append(own).Append(". Read it with read_text and follow it too. It is part of the project: change it with edit_text only when the user means that file.");
        return new(true, text.ToString().TrimEnd());
    }

    private static async Task<SearchAnswer> Edit(RuleRequest request, string key, string whose, Func<string, string?, string, Task<RuleFile?>> ask)
    {
        string old = (request.OldText ?? "").Replace("\r\n", "\n"), add = request.NewText!.Replace("\r\n", "\n");
        var file = await ask(key, null, "");
        if (file == null) return new(false, Old);
        if (!file.Readable) return new(false, "This CLAUDE.md cannot be edited here.");
        string now = file.Text.Replace("\r\n", "\n"), next;
        if (old.Length == 0) next = now.Length == 0 ? add : now.TrimEnd('\n') + "\n" + add;
        else
        {
            int at = now.IndexOf(old, StringComparison.Ordinal);
            if (at < 0) return new(false, "NoMatch. Read the rule first and quote its current text.");
            if (now.IndexOf(old, at + 1, StringComparison.Ordinal) >= 0) return new(false, "NoUniqueMatch. Quote more of the text around it.");
            next = now[..at] + add + now[(at + old.Length)..];
        }
        if (string.IsNullOrWhiteSpace(next)) next = "";
        else next = next.TrimEnd('\n') + "\n";
        if (Encoding.UTF8.GetByteCount(next) > RuleFile.Limit) return new(false, "Too long. A rule file holds up to 40000 bytes.");
        if (next.Length > 0 && !LocalExcerpt.Safe(next, RuleFile.Limit)) return new(false, "Not saved: the text seems to contain a secret.");
        if (next == now) return new(true, "Nothing to change.");
        var saved = await ask(key, next, file.Text);
        return saved is { Ok: true } ? new(true, $"Saved the rule of {whose}. It applies from the user's next message.")
            : new(false, "Not saved: the file changed in the meantime. Read it again.");
    }

#if DEBUG
    internal static async Task Check()
    {
        static void Require(bool good, string name) { if (!good) throw new InvalidOperationException("rule tool " + name); }
        (string, string)[] projects = [(@"D:\One", "合成一"), (@"D:\Two", "合成二")];
        string one = RuleFile.Key(@"D:\One"), two = RuleFile.Key(@"D:\Two");
        var files = new Dictionary<string, string> { [""] = "账号\r\n", ["all"] = "共用" };
        var written = new List<string>();
        bool broken = false;
        Task<RuleFile?> Ask(string key, string? text, string before)
        {
            string now = files.GetValueOrDefault(key, "");
            if (text == null) return Task.FromResult<RuleFile?>(new(now, false, true));
            if (broken) throw new System.IO.IOException();
            written.Add(key);
            files[key] = text;
            return Task.FromResult<RuleFile?>(new(text, now == before, true));
        }
        Task<SearchAnswer> Do(string? project, string? old, string? add, string? folder = @"D:\One") => Run(new(project, old, add), folder, projects, Ask);
        Require(await Do(null, null, "用 GitHub 账号") is { Ok: true } && files[one] == "用 GitHub 账号\n", "first line");
        Require(await Do(null, "", "第二条") is { Ok: true } && files[one] == "用 GitHub 账号\n第二条\n", "added");
        Require(await Do(null, "第二条", "改过") is { Ok: true } && files[one] == "用 GitHub 账号\n改过\n", "replaced");
        Require(await Do(null, "没有", "x") is { Ok: false } && await Do(null, "用", "x", null) is { Ok: false } && await Do("别的", null, "x") is { Ok: false }, "refused");
        Require(await Do("合成二", null, "只给二") is { Ok: true } && files[two] == "只给二\n" && !files[one].Contains("只给二"), "named project");
        var personal = await Run(new(null, "账号", "我的账号", "account"), null, projects, Ask);
        Require(personal.Ok && files[""] == "我的账号\n" && files["all"] == "共用" && written[^1] == "", "account");
        written.Clear();
        var global = await Run(new(null, null, "全局", "all"), null, projects, Ask);
        Require(global.Ok && global.Message.Contains("all projects") && files["all"] == "共用\n全局\n" && written[^1] == "all" && !files[one].Contains("全局"), "global");
        files["all"] = "共用";
        written.Clear();
        // A project's name cannot lead to another layer.
        foreach (string shared in new[] { "", "all", "account", one }) Require(await Do(shared, null, "x") is { Ok: false }, "shared " + shared);
        Require(written.Count == 0 && files["all"] == "共用", "shared files untouched");
        var seen = await Do(null, null, null);
        Require(seen.Ok && seen.Message.Contains("账号") && seen.Message.Contains("共用") && seen.Message.Contains("改过") && !seen.Message.Contains("只给二"), "read");
        string home = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "justcode-own-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(System.IO.Path.Combine(home, ".claude"));
        try
        {
            Require(OwnFile(home) == null && OwnFile(null) == null, "no file of its own");
            string inner = System.IO.Path.Combine(home, ".claude", "CLAUDE.md"), outer = System.IO.Path.Combine(home, "CLAUDE.md");
            System.IO.File.WriteAllText(inner, "x");
            Require(OwnFile(home) == inner, "inner file");
            System.IO.File.WriteAllText(outer, "x");
            Require(OwnFile(home) == outer && (await Do(null, null, null, home)).Message.Contains(outer), "file of its own");
        }
        finally { System.IO.Directory.Delete(home, true); }
        broken = true;
        Require((await Do(null, null, "丢了")).Message.Contains("unknown"), "unknown outcome");
    }
#endif
}

public partial class MainWindow
{
    private async Task<SearchAnswer?> RequestRule(CancellationTokenSource lease, RuleRequest request, CancellationToken ct, string? folder)
    {
        if (ct.IsCancellationRequested || !Serving(lease)) return new SearchAnswer(false, "Declined");
        var answer = await RuleTool.Run(request, folder, [.. SessionDesk.Projects], AskRule);
        if (request.NewText != null && DailyTab.IsChecked == true) State.Text = answer.Ok ? $"Claude 已修改{request.Layer switch { "account" => "账号", "all" => "所有项目的", _ => "项目" }} rule。" : "rule 没有修改。";
        return answer;
    }
}
