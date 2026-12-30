using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace JustCode;

internal sealed record ReadRequest(string Relative, int First, int Count)
{
    internal bool Valid => First is >= 1 and <= 200000 && Count is >= 1 and <= 2000 &&
        Relative.Length is > 0 and <= 260 && Relative.Split('/').All(p =>
            p.Length > 0 && !p.StartsWith('.') && p == p.Trim(' ','.') &&
            Regex.IsMatch(p, @"\A[\p{L}\p{N} _().-]+\z") &&
            !Regex.IsMatch(p, @"(?i)\A(?:CON|PRN|AUX|NUL|COM\d|LPT\d)(?:\.|\z)"));
}

// All reads are bounded to the bound project. Check the final handle before reading.
internal static class LocalExcerpt
{
    internal const int MaxTextBytes = 16384;
    private const int MaxBytes = MaxTextBytes;
    private const int MaxRangeBytes = 64 * 1024;
    private static readonly Regex Sensitive = new(
        @"-----BEGIN [^\n]*PRIVATE KEY|(?i:password|passwd|secret|token|api[_-]?key|authorization|connectionstring|access[_-]?key|credential)[\s""']*[:=]|(?i:bearer)\s+\S+|(?:sk-|gh[pousr]_|github_pat_|AKIA|xox[baprs]-)[\w-]{8,}|://[^\s/]+:[^\s/]+@|(?i:[a-z]:[\\/]users[\\/]|/home/)|[\u202a-\u202e\u2066-\u2069\u200b-\u200f]",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
    private static readonly Regex SensitiveName = new(
        @"(?i)secret|credential|passwd|password|token|private[_-]?key|appsettings|id_rsa|known_hosts",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex TextFile = new(
        @"(?i)\.(txt|md|cs|py|js|ts|tsx|jsx|cpp|cc|c|h|hpp|rs|go|java|css|xaml|html|json)\z",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static bool Safe(string text, int maxBytes = MaxBytes) => !string.IsNullOrWhiteSpace(text) &&
        Encoding.UTF8.GetByteCount(text) <= maxBytes &&
        !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')) && !Sensitive.IsMatch(text);

    internal static bool AllowedTextPath(string relative) => relative.Length is > 0 and <= 260 &&
        new ReadRequest(relative, 1, 1).Valid && !SensitiveName.IsMatch(relative) && TextFile.IsMatch(relative);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder name, uint size, uint flags);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoNative info);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoNative
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, High, Low, Links, IndexHigh, IndexLow;
    }

    internal static string Root(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith('\\') || path.Contains('/') ||
            path.AsSpan(2).Contains(':')) throw new SetupException("请选择本地项目目录。");
        var dir = new DirectoryInfo(path);
        if (dir.Parent == null || new DriveInfo(dir.Root.FullName).DriveType != DriveType.Fixed)
            throw new SetupException("请选择本机磁盘上的项目子目录。");
        for (var part = dir; part != null; part = part.Parent)
            if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new SetupException("目录不可用或包含重解析点。");
        return Path.TrimEndingDirectorySeparator(dir.FullName);
    }

    // Edits reuse the read allowlist: project source/docs only, no links, hidden paths or credential-like names.
    internal static string EditPath(string root, string relative)
    {
        root = Root(root);
        if (!AllowedTextPath(relative))
            throw new SetupException("仅允许项目内不含链接的 UTF-8 源码或文档。");
        var file = Path.Combine(root, relative.Replace('/', '\\'));
        if (!file.StartsWith(root + "\\", StringComparison.Ordinal))
            throw new SetupException("路径不在当前项目内。");
        Root(Path.GetDirectoryName(file)!);
        return file;
    }

    internal static string DirectoryPath(string root, string relative)
    {
        root = Root(root);
        if (relative.Length == 0) return root;
        if (relative.Length > 260 || !new ReadRequest(relative, 1, 1).Valid)
            throw new SetupException("仅允许项目内不含链接的目录。");
        string directory = Path.Combine(root, relative.Replace('/', '\\'));
        if (!directory.StartsWith(root + "\\", StringComparison.Ordinal) || !Directory.Exists(directory))
            throw new SetupException("目录不在当前项目内。");
        Root(directory);
        return directory;
    }

    internal static byte[] ReadChecked(string root, string relative, int maxBytes)
    {
        var file = EditPath(root, relative);
        if (!File.Exists(file) || (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new SetupException("目标不是可编辑的项目文本文件。");
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var final = new StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(input.SafeFileHandle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity || !final.ToString().Equals(@"\\?\" + file, StringComparison.Ordinal) ||
            !GetFileInformationByHandle(input.SafeFileHandle, out var info) || info.Links != 1 ||
            input.Length <= 0 || input.Length > maxBytes)
            throw new SetupException("目标不是项目内的单个可编辑普通文件，或文件过大。");
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return data;
    }

    internal static string Read(string root, string file, ReadRequest? range = null)
    {
        var error = new SetupException("仅允许项目内不含链接的 UTF-8 源码或文档；按行读取单次最多 64 KiB，整文件请求最大 16 KiB。");
        root = Root(root);
        if (range != null && (!range.Valid || file != Path.Combine(root, range.Relative.Replace('/','\\'))))
            throw error;
        if (!Path.IsPathFullyQualified(file) || file.StartsWith('\\') || file.Contains('/') ||
            file.AsSpan(2).Contains(':') || !file.StartsWith(root + "\\", StringComparison.Ordinal)) throw error;
        var relative = file[(root.Length + 1)..];
        if (relative.Split('\\').Any(p => p.Length == 0 || p.StartsWith('.') || p != p.TrimEnd(' ', '.')) ||
            !AllowedTextPath(relative.Replace('\\', '/')))
            throw error;
        Root(Path.GetDirectoryName(file)!);
        if ((File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw error;
        using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var final = new StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(input.SafeFileHandle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity || !final.ToString().Equals(@"\\?\" + file, StringComparison.Ordinal) ||
            !GetFileInformationByHandle(input.SafeFileHandle, out var info) || info.Links != 1 ||
            input.Length <= 0 || input.Length > (range == null ? MaxBytes : 2 * 1024 * 1024)) throw error;
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        var text = new UTF8Encoding(false, true).GetString(data).TrimStart('\uFEFF');
        if (range != null)
        {
            if (text.Contains('\0')) throw error;
            text = string.Join("\n", text.ReplaceLineEndings("\n").Split('\n').Skip(range.First - 1).Take(range.Count));
        }
        if (!Safe(text, range == null ? MaxBytes : MaxRangeBytes))
            throw new SetupException("内容为空、超过大小上限、含控制字符或疑似敏感信息，已阻止外发。");
        return text;
    }
}
