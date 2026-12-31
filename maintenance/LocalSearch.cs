using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace JustCode;

internal sealed record GlobRequest(string Pattern, string Path);
internal sealed record GrepRequest(string Pattern, string Path, string Include, bool CaseSensitive, int MaxResults);
internal sealed record SearchAnswer(bool Ok, string Message);

// Local directory search for workstation scope, or bounded search for legacy project scopes.
// Results use the same text allowlist; hidden, link and build directories are skipped.
internal static class LocalSearch
{
    private const int MaxOutput = 16000;
    private const int MaxSource = 2 * 1024 * 1024;
    private static readonly Regex GlobCharacters = new(
        @"\A[\p{L}\p{N} _()./\-*?\[\]]+\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", ".vs", ".idea", ".vscode", "node_modules", "bin", "obj", "dist", "out",
        "target", "packages", "TestResults", "__pycache__"
    };

    internal static bool ValidPattern(string pattern) => pattern.Length is > 0 and <= 260 &&
        GlobCharacters.IsMatch(pattern) && pattern.Split('/').All(part =>
            part.Length > 0 && !part.StartsWith('.') && part == part.Trim(' ', '.') &&
            part is not "." and not "..");

    internal static string Glob(string workspace, GlobRequest request, CancellationToken ct)
    {
        if (!ValidPattern(request.Pattern)) throw new SetupException("无效的 glob 模式。");
        bool all = workspace == LocalExcerpt.WorkstationScope;
        string start = LocalExcerpt.DirectoryPath(workspace, request.Path);
        string root = all ? start : LocalExcerpt.Root(workspace);
        var matcher = Pattern(request.Pattern);
        var found = new List<string>();
        foreach (string relative in Files(root, start, ct))
            if (matcher.IsMatch(relative)) found.Add(all ? Path.Combine(root, relative.Replace('/', '\\')).Replace('\\', '/') : relative);
        found.Sort(StringComparer.OrdinalIgnoreCase);
        if (found.Count == 0) return "No files found";
        var output = new StringBuilder();
        int used = 0;
        bool truncated = false;
        foreach (string relative in found)
        {
            int bytes = Encoding.UTF8.GetByteCount(relative) + 1;
            if (used + bytes > MaxOutput) { truncated = true; break; }
            output.Append(relative).Append('\n');
            used += bytes;
        }
        if (truncated) output.Append("… more files not shown.\n");
        return output.ToString().TrimEnd('\n');
    }

    internal static string Grep(string workspace, GrepRequest request, CancellationToken ct)
    {
        Regex expression;
        try
        {
            expression = new Regex(request.Pattern,
                RegexOptions.CultureInvariant | (request.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase),
                TimeSpan.FromMilliseconds(500));
        }
        catch (ArgumentException) { throw new SetupException("无效的正则表达式。"); }
        if (request.Include.Length > 0 && !ValidPattern(request.Include))
            throw new SetupException("无效的 include 模式。");
        bool all = workspace == LocalExcerpt.WorkstationScope;
        string start = LocalExcerpt.DirectoryPath(workspace, request.Path);
        string root = all ? start : LocalExcerpt.Root(workspace);
        Regex? include = request.Include.Length == 0 ? null : Pattern(request.Include);
        bool basename = request.Include.Length > 0 && !request.Include.Contains('/');
        var output = new StringBuilder();
        int count = 0;
        int used = 0;
        bool truncated = false;
        foreach (string relative in Files(root, start, ct))
        {
            if (include != null)
            {
                string target = basename ? relative[(relative.LastIndexOf('/') + 1)..] : relative;
                if (!include.IsMatch(target)) continue;
            }
            string text;
            try
            {
                byte[] raw = LocalExcerpt.ReadChecked(workspace, all ? Path.Combine(root, relative.Replace('/', '\\')) : relative, MaxSource);
                text = new UTF8Encoding(false, true).GetString(raw).TrimStart('\uFEFF');
            }
            catch (SetupException) { continue; }
            catch (DecoderFallbackException) { continue; }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            if (text.Contains('\0')) continue;
            string[] lines = text.ReplaceLineEndings("\n").Split('\n');
            for (int line = 0; line < lines.Length; line++)
            {
                ct.ThrowIfCancellationRequested();
                bool matched;
                try { matched = expression.IsMatch(lines[line]); }
                catch (RegexMatchTimeoutException) { throw new SetupException("正则表达式匹配超时。"); }
                if (!matched) continue;
                string content = lines[line].Length is > 0 and <= 4000 && LocalExcerpt.Safe(lines[line])
                    ? lines[line] : "[matched line hidden: sensitive or unsupported content]";
                string resultPath = all ? Path.Combine(root, relative.Replace('/', '\\')).Replace('\\', '/') : relative;
                string item = $"{resultPath}:{line + 1}: {content}";
                int bytes = Encoding.UTF8.GetByteCount(item) + 1;
                if (count >= request.MaxResults || used + bytes > MaxOutput)
                {
                    truncated = true;
                    break;
                }
                output.Append(item).Append('\n');
                count++;
                used += bytes;
            }
            if (truncated) break;
        }
        if (count == 0) return truncated ? "Matches found, but output is too large." : "No matches found";
        if (truncated) output.Append("… more matches not shown.\n");
        return output.ToString().TrimEnd('\n');
    }

    private static IEnumerable<string> Files(string root, string start, CancellationToken ct)
    {
        var pending = new Stack<string>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string directory = pending.Pop();
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(directory); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            foreach (string entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try { attributes = File.GetAttributes(entry); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                string name = Path.GetFileName(entry);
                if (name.StartsWith('.') || name != name.TrimEnd(' ', '.')) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!Skipped.Contains(name)) pending.Push(entry);
                    continue;
                }
                string relative = Path.GetRelativePath(root, entry).Replace('\\', '/');
                if (LocalExcerpt.AllowedTextPath(relative)) yield return relative;
            }
        }
    }

    private static Regex Pattern(string pattern)
    {
        var expression = new StringBuilder("^");
        for (int index = 0; index < pattern.Length; index++)
        {
            char value = pattern[index];
            if (value == '*')
            {
                if (index + 1 < pattern.Length && pattern[index + 1] == '*')
                {
                    index++;
                    if (index + 1 < pattern.Length && pattern[index + 1] == '/')
                    {
                        expression.Append("(?:.*/)?");
                        index++;
                    }
                    else expression.Append(".*");
                }
                else expression.Append("[^/]*");
            }
            else if (value == '?') expression.Append("[^/]");
            else if (value == '[')
            {
                int end = pattern.IndexOf(']', index + 1);
                if (end > index + 1 && !pattern[(index + 1)..end].Contains('['))
                {
                    expression.Append('[').Append(pattern[(index + 1)..end]).Append(']');
                    index = end;
                }
                else expression.Append("\\[");
            }
            else expression.Append(Regex.Escape(value.ToString()));
        }
        expression.Append('$');
        return new Regex(expression.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
    }
}
