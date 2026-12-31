using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace JustCode;

// Last known text of a conversation, so it can be shown before the server answers. Encrypted for this Windows account.
// The server keeps the real history; this copy is only displayed and is dropped after the same 30 days.
internal static class ChatCache
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "History");
    private static readonly Lock gate = new();

    private static string Name(string root, Guid id) => Path.Combine(root, id.ToString("N") + ".dpapi");
    private static byte[] Scope(Guid id) => SHA256.HashData(Encoding.UTF8.GetBytes("JustCode/History/v1/" + id.ToString("N")));

    internal static void Write(Guid id, IReadOnlyList<string> lines, string? root = null)
    {
        root ??= folder;
        // A long conversation keeps its newest part.
        int from = lines.Count, size = 0;
        while (from > 0 && (size += Encoding.UTF8.GetByteCount(lines[from - 1]) + 1) <= MaxBytes) from--;
        var data = Encoding.UTF8.GetBytes(string.Join('\n', lines.Skip(from)));
        if (id == Guid.Empty || data.Length is 0 or > MaxBytes) return;
        lock (gate)
        {
            string path = Name(root, id), temp = path + ".new";
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllBytes(temp, ProtectedData.Protect(data, Scope(id), DataProtectionScope.CurrentUser));
                File.Move(temp, path, true);
            }
            catch { /* The conversation then opens without a preview. */ }
            finally { try { File.Delete(temp); } catch { } }
        }
    }

    internal static string[] Read(Guid id, string? root = null)
    {
        lock (gate)
        {
            try
            {
                var data = ProtectedData.Unprotect(File.ReadAllBytes(Name(root ?? folder, id)), Scope(id), DataProtectionScope.CurrentUser);
                var lines = Encoding.UTF8.GetString(data).Split('\n');
                foreach (string line in lines) using (JsonDocument.Parse(line)) { }
                return lines;
            }
            catch { return []; }
        }
    }

    // Where the part not shown yet starts in the history the server sent. -1 when what is shown is not simply its beginning.
    internal static int Unseen(IReadOnlyList<string> shown, IReadOnlyList<string> sent)
    {
        if (shown.Count == 0) return 0;
        for (int end = sent.Count - 1; end >= 0; end--)
        {
            if (sent[end] != shown[^1]) continue;
            // The server may send less of the beginning than is shown, but not more.
            if (end >= shown.Count) return -1;
            int back = 1;
            while (back <= end && sent[end - back] == shown[shown.Count - 1 - back]) back++;
            return back > end ? end + 1 : -1;
        }
        return -1;
    }

    internal static void Delete(Guid id, string? root = null)
    {
        lock (gate) try { File.Delete(Name(root ?? folder, id)); } catch { }
    }

    internal static void Prune()
    {
        try
        {
            foreach (var file in new DirectoryInfo(folder).GetFiles("*.dpapi"))
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30)) file.Delete();
        }
        catch { }
    }

#if DEBUG
    internal static void Check()
    {
        string root = Path.Combine(Path.GetTempPath(), "justcode-history-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        if (Unseen([], ["a"]) != 0 || Unseen(["a", "b"], ["a", "b"]) != 2 || Unseen(["a", "b"], ["a", "b", "c"]) != 2 || Unseen(["a", "b", "c"], ["b", "c", "d"]) != 2 ||
            Unseen(["b"], ["a", "b"]) != -1 || Unseen(["a", "x"], ["a", "b"]) != -1 || Unseen(["x", "b"], ["a", "b"]) != -1 || Unseen(["a"], []) != -1)
            throw new InvalidOperationException("history overlap");
        try
        {
            Write(id, ["{\"k\":\"user\",\"t\":\"合成\"}", "{\"k\":\"text\"}"], root);
            bool hidden = !Encoding.UTF8.GetString(File.ReadAllBytes(Name(root, id))).Contains("user");
            if (!hidden || Read(id, root).Length != 2 || Read(Guid.NewGuid(), root).Length != 0) throw new InvalidOperationException("history cache");
            Delete(id, root);
            if (Read(id, root).Length != 0) throw new InvalidOperationException("history delete");
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
#endif
}

internal sealed partial class TerminalPane
{
    private readonly List<string> kept = [];
    internal Guid HistoryId { get; set; }
    internal bool Resuming { get; set; }
    // Connects the tools and completes the launch request while the conversation is already on screen.
    internal Func<Task<string>>? Pending { get; set; }
    internal bool HasHistory { get; private set; }

    // History the server is still sending. Nothing changes on screen until it is complete.
    private List<string>? arriving;

    private void Keep(IEnumerable<string> items)
    {
        kept.AddRange(items.Where(x => !IsLive(x) && !x.StartsWith("{\"k\": \"ask")));
        // As much as the server sends again.
        if (kept.Count > 2000) kept.RemoveRange(0, kept.Count - 1500);
    }

    private static bool IsLive(string line) => line.StartsWith("{\"k\": \"live\"");

    // What the page still has to show, and whether it has to start over. Null while history is arriving.
    private (List<string> Items, bool Reset)? Settle(IReadOnlyList<string> items, bool fresh)
    {
        if (fresh) arriving = [];
        if (arriving == null) { Keep(items); return ([.. items], false); }
        arriving.AddRange(items);
        int end = arriving.FindIndex(IsLive);
        if (end < 0) return null;
        var sent = arriving;
        arriving = null;
        int from = ChatCache.Unseen(kept, sent.GetRange(0, end));
        if (from < 0) kept.Clear();
        var rest = sent.GetRange(Math.Max(0, from), sent.Count - Math.Max(0, from));
        Keep(rest);
        return (rest, from < 0);
    }

    private void SaveHistory()
    {
        if (kept.Count == 0) return;
        var copy = kept.ToArray();
        var id = HistoryId;
        _ = Task.Run(() => ChatCache.Write(id, copy));
    }

    private async Task ShowOpening()
    {
        var web = view.CoreWebView2;
        web.PostWebMessageAsJson(JsonSerializer.Serialize(new { loading = Resuming ? "正在恢复对话…" : "正在打开新对话…" }));
        if (!Resuming) return;
        var id = HistoryId;
        var lines = await Task.Run(() => ChatCache.Read(id));
        if (lines.Length == 0 || closing) return;
        HasHistory = true;
        kept.Clear();
        kept.AddRange(lines);
        web.PostWebMessageAsJson("{\"chat\":[{\"k\":\"reset\"}," + string.Join(',', lines) + ",{\"k\":\"live\"}]}");
    }

    private void StopOpening() => view.CoreWebView2?.PostWebMessageAsJson("{\"loading\":\"\"}");
}

public partial class MainWindow
{
    private const double DeskWidth = 270;
    private static readonly string deskFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "sidebar-width.txt");

    private void LoadDeskWidth()
    {
        try { if (double.TryParse(File.ReadAllText(deskFile), System.Globalization.CultureInfo.InvariantCulture, out double width)) SetDeskWidth(width); }
        catch { }
    }

    private void SetDeskWidth(double width) => SessionDesk.Width = Math.Clamp(width, 200, Math.Max(200, Math.Min(520, ActualWidth > 0 ? ActualWidth * 0.5 : 520)));

    private void DeskDragged(object sender, DragDeltaEventArgs e) => SetDeskWidth(SessionDesk.Width + e.HorizontalChange);

    private void DeskDropped(object sender, DragCompletedEventArgs e) => SaveDeskWidth();

    private void DeskReset(object sender, MouseButtonEventArgs e)
    {
        SetDeskWidth(DeskWidth);
        SaveDeskWidth();
    }

    private void SaveDeskWidth()
    {
        try { File.WriteAllText(deskFile, SessionDesk.Width.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        catch { }
    }
}
