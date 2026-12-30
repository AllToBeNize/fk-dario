using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace JustCode;

internal sealed record EditRequest(string Relative, string OldText, string NewText, bool Create, bool ReplaceAll = false);
internal sealed record EditAnswer(bool Applied, string Message, string? LocalNote = null);
internal sealed class EditFailure(string code, string message) : Exception(message)
{
    internal string Code { get; } = code;
}
internal sealed record EditPreview(EditRequest Request, string Relative, string Diff, string OldHash, bool Create);

// Prepare reads only allowlisted project files; Apply writes one allowed UTF-8 file after a version check.
internal static class LocalEdit
{
    private const int MaxFile = 2 * 1024 * 1024;
    private const int MaxChange = 64 * 1024;
    private static readonly object AuditLock = new();

    private sealed record Snapshot(string Text, bool Bom, bool Crlf, string RawHash);

    internal static EditPreview Prepare(string workspace, EditRequest request)
    {
        string oldText = request.Create ? "" : Normalize(request.OldText);
        string newText = Normalize(request.NewText);
        if (!request.Create && (oldText.Length == 0 || Encoding.UTF8.GetByteCount(oldText) > MaxChange))
            throw new EditFailure("TooLarge", "要替换的原文为空或超过 64 KiB。");
        if (Encoding.UTF8.GetByteCount(newText) > MaxChange)
            throw new EditFailure("TooLarge", "替换文本超过 64 KiB，请拆成多次修改。");
        if (request.Create)
        {
            string file;
            try { file = LocalExcerpt.EditPath(workspace, request.Relative); }
            catch (SetupException ex) { throw new EditFailure("Unavailable", ex.Message); }
            if (File.Exists(file) || Directory.Exists(file))
                throw new EditFailure("AlreadyExists", "目标文件已存在，请用 edit_text 修改。");
            return new EditPreview(request, request.Relative, Diff(request.Relative, "", newText, true), "", true);
        }
        Snapshot snap = ReadSnapshot(workspace, request.Relative);
        string after;
        if (request.ReplaceAll)
        {
            if (!snap.Text.Contains(oldText, StringComparison.Ordinal))
                throw new EditFailure("NoMatch", "没有找到要替换的原文。");
            after = snap.Text.Replace(oldText, newText, StringComparison.Ordinal);
        }
        else
        {
            int index = FindUnique(snap.Text, oldText);
            after = snap.Text[..index] + newText + snap.Text[(index + oldText.Length)..];
        }
        if (Encoding.UTF8.GetByteCount(after) > MaxFile)
            throw new EditFailure("TooLarge", "修改后的文件超过 2 MiB。");
        return new EditPreview(request, request.Relative, Diff(request.Relative, snap.Text, after, false), snap.RawHash, false);
    }

    internal static EditAnswer Apply(string workspace, EditPreview preview, string? device = null, string? auditDirectory = null)
    {
        string oldHash = preview.OldHash;
        try
        {
            if (preview.Create)
            {
                string file = LocalExcerpt.EditPath(workspace, preview.Relative);
                if (File.Exists(file) || Directory.Exists(file))
                    return Finish(workspace, device, preview.Relative, "already-exists", "", "",
                        new EditAnswer(false, "AlreadyExists", "目标文件已存在，未写入。"), auditDirectory);
                byte[] bytes = Encoding.UTF8.GetBytes(Normalize(preview.Request.NewText));
                WriteNew(file, bytes);
                return Finish(workspace, device, preview.Relative, "created", "", Hash(bytes),
                    new EditAnswer(true, "Created", "已新建文件。"), auditDirectory);
            }
            Snapshot current = ReadSnapshot(workspace, preview.Relative);
            if (current.RawHash != preview.OldHash)
                return Finish(workspace, device, preview.Relative, "stale", preview.OldHash, "",
                    new EditAnswer(false, "FileChanged", "文件在预览后已变化，未写入；请重新读取后修改。"), auditDirectory);
            string oldText = Normalize(preview.Request.OldText);
            string newText = Normalize(preview.Request.NewText);
            string after;
            if (preview.Request.ReplaceAll)
            {
                if (!current.Text.Contains(oldText, StringComparison.Ordinal))
                    return Finish(workspace, device, preview.Relative, "rejected", preview.OldHash, "",
                        new EditAnswer(false, "NoMatch", "没有找到要替换的原文，未写入。"), auditDirectory);
                after = current.Text.Replace(oldText, newText, StringComparison.Ordinal);
            }
            else
            {
                int index = FindUnique(current.Text, oldText);
                after = current.Text[..index] + newText + current.Text[(index + oldText.Length)..];
            }
            if (Encoding.UTF8.GetByteCount(after) > MaxFile)
                return Finish(workspace, device, preview.Relative, "too-large", preview.OldHash, "",
                    new EditAnswer(false, "TooLarge", "修改后的文件过大，未写入。"), auditDirectory);
            byte[] content = Encode(after, current.Bom, current.Crlf);
            string target = LocalExcerpt.EditPath(workspace, preview.Relative);
            WriteReplace(target, content);
            return Finish(workspace, device, preview.Relative, "edited", preview.OldHash, Hash(content),
                new EditAnswer(true, "Applied", "已应用本次修改。"), auditDirectory);
        }
        catch (EditFailure ex)
        {
            return Finish(workspace, device, preview.Relative, "rejected", oldHash, "",
                new EditAnswer(false, ex.Code, ex.Message), auditDirectory);
        }
        catch (SetupException ex)
        {
            return Finish(workspace, device, preview.Relative, "rejected", oldHash, "",
                new EditAnswer(false, "Unavailable", ex.Message), auditDirectory);
        }
        catch (IOException)
        {
            return Finish(workspace, device, preview.Relative, "failed", oldHash, "",
                new EditAnswer(false, "Unavailable", "写入失败，文件可能未改变。"), auditDirectory);
        }
        catch (UnauthorizedAccessException)
        {
            return Finish(workspace, device, preview.Relative, "failed", oldHash, "",
                new EditAnswer(false, "Unavailable", "没有写入权限，文件未改变。"), auditDirectory);
        }
    }

    internal static void RecordDenied(string workspace, string? device, string relative, string? auditDirectory = null) =>
        Audit(workspace, device, relative, "denied", "", "", auditDirectory);

    internal static void RecordCommand(string workspace, string? device, string result, string? auditDirectory = null) =>
        Audit(workspace, device, "command", result, "", "", auditDirectory);

    private static EditAnswer Finish(string workspace, string? device, string relative, string result,
        string oldHash, string newHash, EditAnswer answer, string? auditDirectory)
    {
        if (Audit(workspace, device, relative, result, oldHash, newHash, auditDirectory)) return answer;
        return answer with { LocalNote = (answer.LocalNote ?? "") + "（操作记录写入失败）" };
    }

    private static bool Audit(string workspace, string? device, string relative, string result,
        string oldHash, string newHash, string? directory)
    {
        try
        {
            directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "JustCode", "Edits");
            string project = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(workspace.ToLowerInvariant())))[..16];
            string line = JsonSerializer.Serialize(new
            {
                time = DateTime.UtcNow.ToString("O"), project, device, path = relative, result, oldHash, newHash
            });
            lock (AuditLock)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "operations.jsonl"), line + "\n", new UTF8Encoding(false));
            }
            return true;
        }
        catch { return false; }
    }

    private static string Normalize(string value)
    {
        string text = value.Replace("\r\n", "\n");
        if (text.Any(c => c == '\r' || (char.IsControl(c) && c != '\n' && c != '\t')))
            throw new EditFailure("UnsupportedFile", "文本包含不支持的控制字符。");
        return text;
    }

    private static Snapshot ReadSnapshot(string workspace, string relative)
    {
        byte[] raw;
        try { raw = LocalExcerpt.ReadChecked(workspace, relative, MaxFile); }
        catch (SetupException ex) { throw new EditFailure("Unavailable", ex.Message); }
        bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
        string text;
        try { text = new UTF8Encoding(false, true).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0)); }
        catch { throw new EditFailure("UnsupportedFile", "仅支持 UTF-8 文本。"); }
        if (text.Contains('\0')) throw new EditFailure("UnsupportedFile", "文件包含 NUL 字节。");
        int crlf = 0, lf = 0, cr = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (i > 0 && text[i - 1] == '\r') crlf++;
                else lf++;
            }
            else if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')) cr++;
        }
        if (cr > 0 || (crlf > 0 && lf > 0))
            throw new EditFailure("UnsupportedFile", "不支持混合或旧式换行符，请先统一换行符。");
        bool useCrlf = crlf > 0;
        return new Snapshot(useCrlf ? text.Replace("\r\n", "\n") : text, bom, useCrlf, Hash(raw));
    }

    private static int FindUnique(string text, string oldText)
    {
        int index = text.IndexOf(oldText, StringComparison.Ordinal);
        if (index < 0) throw new EditFailure("NoMatch", "旧文本在文件中未找到；请重新读取后重试。");
        if (text.IndexOf(oldText, index + 1, StringComparison.Ordinal) >= 0)
            throw new EditFailure("NoUniqueMatch", "旧文本出现不止一次；请给出更长且唯一的片段。");
        return index;
    }

    private static byte[] Encode(string text, bool bom, bool crlf)
    {
        byte[] body = Encoding.UTF8.GetBytes(crlf ? text.Replace("\n", "\r\n") : text);
        if (!bom) return body;
        var result = new byte[body.Length + 3];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        Buffer.BlockCopy(body, 0, result, 3, body.Length);
        return result;
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static string TempPath(string target) =>
        Path.Combine(Path.GetDirectoryName(target)!, ".justcode-" + Guid.NewGuid().ToString("N") + ".tmp");

    private static void WriteNew(string target, byte[] content)
    {
        string temp = TempPath(target);
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                file.Write(content);
                file.Flush(true);
            }
            File.Move(temp, target, false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void WriteReplace(string target, byte[] content)
    {
        string temp = TempPath(target);
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                file.Write(content);
                file.Flush(true);
            }
            File.Replace(temp, target, null, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string Diff(string relative, string before, string after, bool create)
    {
        var a = before.Length == 0 ? Array.Empty<string>() : before.Split('\n');
        var b = after.Length == 0 ? Array.Empty<string>() : after.Split('\n');
        var text = new StringBuilder();
        text.Append("文件: ").Append(relative).AppendLine();
        text.AppendLine("仅本机预览，批准后才会写入。");
        text.AppendLine();
        if (create)
        {
            text.AppendLine("新建文件：");
            foreach (var line in b) text.Append("+ ").AppendLine(line);
        }
        else
        {
            int prefix = 0;
            while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix]) prefix++;
            int suffix = 0;
            while (suffix < a.Length - prefix && suffix < b.Length - prefix &&
                a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]) suffix++;
            int aStart = prefix, aEnd = a.Length - suffix, bStart = prefix, bEnd = b.Length - suffix;
            text.AppendLine($"修改位置：第 {Math.Min(aStart + 1, Math.Max(1, a.Length))} 行起");
            text.AppendLine();
            for (int i = Math.Max(0, aStart - 3); i < aStart; i++) text.Append("  ").AppendLine(a[i]);
            for (int i = aStart; i < aEnd; i++) text.Append("- ").AppendLine(a[i]);
            for (int i = bStart; i < bEnd; i++) text.Append("+ ").AppendLine(b[i]);
            for (int i = aEnd; i < Math.Min(a.Length, aEnd + 3); i++) text.Append("  ").AppendLine(a[i]);
        }
        const int limit = 32000;
        if (text.Length > limit) return text.ToString(0, limit) + "\n… 预览过长，已截断；批准前请自行确认。";
        return text.ToString();
    }
}
