using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace JustCode;

// The user's standing instructions: for everything, for one server account, and for one project folder.
// The first two stay on this computer, encrypted for this Windows user. A project's own are its CLAUDE.md or AGENTS.md.
internal static class RuleBook
{
    internal const int Limit = 8000, FileLimit = 36_000;
    internal const string Everything = "all";
    internal static string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "Rules");

    private static readonly UTF8Encoding strict = new(false, true);
    private static byte[] Scope(string key) => SHA256.HashData(Encoding.UTF8.GetBytes("JustCode/Rules/v1/" + key));
    private static string FileOf(string key) => Path.Combine(Root, Convert.ToHexString(Scope(key)) + ".dpapi");

    internal static string Read(string key)
    {
        if (!File.Exists(FileOf(key))) return "";
        try { return strict.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FileOf(key)), Scope(key), DataProtectionScope.CurrentUser)); }
        catch (Exception error) when (error is IOException or CryptographicException or ArgumentException or UnauthorizedAccessException)
        { throw new SetupException("无法读取本机保存的 rule。"); }
    }

    internal static void Write(string key, string text)
    {
        if (text.Length > Limit) throw new SetupException($"最多 {Limit} 个字。");
        Directory.CreateDirectory(Root);
        if (string.IsNullOrWhiteSpace(text)) { File.Delete(FileOf(key)); return; }
        Replace(FileOf(key), ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Scope(key), DataProtectionScope.CurrentUser));
    }

    private static void Replace(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // The same choice as the official one: AGENTS.md counts only without a CLAUDE.md.
    internal static string ProjectFile(string folder)
    {
        string own = Path.Combine(folder, "CLAUDE.md"), shared = Path.Combine(folder, "AGENTS.md");
        return !File.Exists(own) && File.Exists(shared) ? shared : own;
    }

    internal static string ReadProject(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            var info = new FileInfo(path);
            if (info.Length > 1024 * 1024 || info.LinkTarget != null) throw new SetupException("这个文件太大或是链接，不能在这里编辑。");
            return strict.GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { throw new SetupException("无法读取这个项目的 rule 文件，请检查权限和编码（需要 UTF-8）。"); }
    }

    // Keeps the line endings and the byte order mark the file already has.
    internal static void WriteProject(string path, string text)
    {
        try
        {
            string old = ReadProject(path);
            bool mark = File.Exists(path) && File.ReadAllBytes(path).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF });
            bool windows = old.Length == 0 || old.Contains("\r\n");
            text = text.Replace("\r\n", "\n");
            Replace(path, [.. mark ? new byte[] { 0xEF, 0xBB, 0xBF } : [], .. Encoding.UTF8.GetBytes(windows ? text.Replace("\n", "\r\n") : text)]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new SetupException("无法保存，请检查文件夹权限。"); }
    }

    // One level of the official "@file.md" lines, inside the project only.
    private static string WithImports(string folder, string text) => Regex.Replace(text, @"(?m)^@([\w./\\-]{1,200}\.md)[ \t]*\r?$", match =>
    {
        try
        {
            string path = Path.GetFullPath(Path.Combine(folder, match.Groups[1].Value));
            bool inside = path.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            return inside && File.Exists(path) ? ReadProject(path) : match.Value;
        }
        catch (Exception error) when (error is SetupException or ArgumentException or IOException or NotSupportedException) { return match.Value; }
    });

    // What a new conversation starts with, or null without any. A file that cannot be read never stops the conversation.
    internal static string? Compose(string? account, string? folder)
    {
        static string Kept(string key) { try { return Read(key).Trim(); } catch (SetupException) { return ""; } }
        var parts = new List<string>();
        if (Kept(Everything) is { Length: > 0 } all) parts.Add("# 总 rule\n\n" + all);
        if (account != null && Kept(account) is { Length: > 0 } own) parts.Add("# 账号 rule\n\n" + own);
        if (folder != null)
        {
            string path = ProjectFile(folder), text = "";
            try { text = WithImports(folder, ReadProject(path)).Trim(); } catch (SetupException) { }
            if (Encoding.UTF8.GetByteCount(text) > FileLimit) text = "这个文件太长，没有附上内容。开始工作前请先用工具读取它。";
            if (text.Length > 0) parts.Add($"# 项目 rule（{path}）\n\n" + text);
        }
        return parts.Count == 0 ? null : ("以下是用户在 JustCode 里写的 rule，请遵守。有冲突时，以后面更具体的为准。\n\n" + string.Join("\n\n", parts)).Replace("\r\n", "\n").Replace("\0", "");
    }

#if DEBUG
    internal static void Check(string folder)
    {
        static void Require(bool good, string name) { if (!good) throw new InvalidOperationException("rules " + name); }
        string before = Root;
        Root = Path.Combine(folder, "rules");
        string project = Path.Combine(folder, "rule-project");
        Directory.CreateDirectory(project);
        try
        {
            Require(Compose("a", project) == null, "none");
            Write(Everything, "合成总则");
            Write("a", "合成账号");
            Require(Read(Everything) == "合成总则" && Read("b") == "" && !File.ReadAllText(FileOf(Everything)).Contains("合成"), "kept encrypted");
            File.WriteAllText(Path.Combine(project, "AGENTS.md"), "共用规则\n");
            Require(ProjectFile(project).EndsWith("AGENTS.md"), "agents file");
            string own = Path.Combine(project, "CLAUDE.md");
            File.WriteAllText(own, "# 标题\n\n@AGENTS.md\n@../outside.md\n");
            File.WriteAllText(Path.Combine(folder, "outside.md"), "外面");
            string text = Compose("a", project)!;
            Require(text.IndexOf("合成总则") < text.IndexOf("合成账号") && text.IndexOf("合成账号") < text.IndexOf("共用规则") && !text.Contains("外面") && !text.Contains('\r'), "order and imports");
            Require(!Compose("b", null)!.Contains("合成账号"), "other account");
            WriteProject(own, "一\r\n二");
            Require(File.ReadAllText(own) == "一\n二", "line endings stay");
            WriteProject(own, new string('长', 13_000));
            Require(Compose(null, project)!.Contains("没有附上内容"), "long file");
            Write(Everything, " ");
            Require(!File.Exists(FileOf(Everything)), "emptied");
        }
        finally { Root = before; }
    }
#endif
}
