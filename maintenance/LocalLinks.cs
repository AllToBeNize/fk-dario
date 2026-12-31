using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace JustCode;

internal enum LinkKind { Web, Folder, Document, Text, Reveal }
internal sealed record LinkTarget(LinkKind Kind, string Path, int Line = 0, int Column = 0);

// Opens a link the user clicked in the terminal. The text comes from model output, so it is never trusted:
// only documents that cannot run code are opened directly, everything unknown is only shown in Explorer.
internal static partial class LocalLinks
{
    private static readonly HashSet<string> Documents = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".pdf", ".html", ".htm" };
    private static readonly HashSet<string> Texts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".json", ".jsonl", ".xml", ".xaml", ".yml", ".yaml", ".toml", ".ini", ".csv", ".cs", ".csproj",
        ".sln", ".slnx", ".props", ".targets", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".vue", ".css", ".scss", ".less", ".py", ".ps1",
        ".psm1", ".sh", ".bat", ".cmd", ".c", ".h", ".cc", ".cpp", ".hpp", ".java", ".kt", ".go", ".rs", ".rb", ".php", ".lua",
        ".sql", ".swift", ".dart", ".shader", ".hlsl", ".glsl", ".usf", ".ush", ".uproject", ".uplugin", ".gradle", ".cmake", ".svg",
        ".gitignore", ".editorconfig", ".gitattributes"
    };

    [GeneratedRegex(@"(?::(\d{1,7})(?::(\d{1,5}))?|#L(\d{1,7})(?:-L?\d{1,7})?)$")]
    private static partial Regex Position();

    internal static LinkTarget Resolve(string target, string? project = null)
    {
        target = target.Trim();
        if (target.Length is 0 or > 2048 || target.Any(char.IsControl)) throw new SetupException("链接格式不受支持。");
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var web) || web.UserInfo.Length > 0 || web.Host.Length == 0)
                throw new SetupException("网址格式不受支持。");
            return new(LinkKind.Web, web.AbsoluteUri);
        }
        int line = 0, column = 0;
        var position = Position().Match(target);
        if (position.Success)
        {
            int.TryParse(position.Groups[1].Success ? position.Groups[1].Value : position.Groups[3].Value, out line);
            int.TryParse(position.Groups[2].Value, out column);
            target = target[..position.Index];
        }
        if (target.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var file) || !file.IsFile || file.IsUnc || file.Host.Length > 0)
                throw new SetupException("只能打开本机文件。");
            target = file.LocalPath;
        }
        target = target.Replace('/', '\\');
        bool absolute = target.Length >= 3 && char.IsAsciiLetter(target[0]) && target[1] == ':' && target[2] == '\\';
        if (target.StartsWith('\\') || target.IndexOf(':', absolute ? 2 : 0) >= 0 || (!absolute && project == null))
            throw new SetupException("只能打开本机磁盘上的路径。");
        string path;
        try { path = Path.GetFullPath(absolute ? target : Path.Combine(project!, target)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new SetupException("路径格式不受支持。"); }
        if (!absolute && !path.StartsWith(Path.TrimEndingDirectorySeparator(project!) + "\\", StringComparison.OrdinalIgnoreCase))
            throw new SetupException("相对路径超出了当前项目目录。");
        // Network drives would contact another machine; keep the click local.
        if (new DriveInfo(path[..2]).DriveType is DriveType.Network or DriveType.NoRootDirectory or DriveType.Unknown)
            throw new SetupException("只能打开本机磁盘上的路径。");
        if (Directory.Exists(path)) return new(LinkKind.Folder, path);
        if (!File.Exists(path)) throw new SetupException("找不到这个文件：" + path);
        // Follow no links: the visible extension may differ from the real target.
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return new(LinkKind.Reveal, path);
        string extension = Path.GetExtension(path);
        return new(Documents.Contains(extension) ? LinkKind.Document : Texts.Contains(extension) ? LinkKind.Text : LinkKind.Reveal,
            path, line, column);
    }

    internal static void Open(LinkTarget link)
    {
        var start = new ProcessStartInfo { UseShellExecute = false };
        switch (link.Kind)
        {
            case LinkKind.Web or LinkKind.Document:
                start = new(link.Path) { UseShellExecute = true };
                break;
            case LinkKind.Folder:
                start.FileName = Explorer;
                start.ArgumentList.Add(link.Path);
                break;
            case LinkKind.Reveal:
                start.FileName = Explorer;
                // Windows paths cannot contain quotes, and Explorer needs this exact form.
                start.Arguments = $"/select,\"{link.Path}\"";
                break;
            default:
                if (Editor() is { } editor)
                {
                    start.FileName = editor;
                    start.ArgumentList.Add("--goto");
                    start.ArgumentList.Add(link.Line == 0 ? link.Path : $"{link.Path}:{link.Line}:{Math.Max(1, link.Column)}");
                }
                else
                {
                    start.FileName = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                    start.ArgumentList.Add(link.Path);
                }
                break;
        }
        using var process = Process.Start(start);
    }

    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    // Visual Studio Code from its usual folders or from PATH; its folder is the parent of bin\code.cmd.
    private static string? Editor()
    {
        var folders = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code")
        };
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string bin = Path.TrimEndingDirectorySeparator(entry.Trim().Trim('"'));
            if (Path.IsPathFullyQualified(bin) && File.Exists(Path.Combine(bin, "code.cmd")) && Path.GetDirectoryName(bin) is { } parent)
                folders.Add(parent);
        }
        return folders.Select(folder => Path.Combine(folder, "Code.exe")).FirstOrDefault(File.Exists);
    }
}
