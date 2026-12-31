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
        var data = Encoding.UTF8.GetBytes(string.Join('\n', lines));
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

    private void Keep(IReadOnlyList<string> items, bool fresh)
    {
        if (fresh) kept.Clear();
        kept.AddRange(items.Where(x => !x.StartsWith("{\"k\": \"live\"") && !x.StartsWith("{\"k\": \"ask")));
        if (kept.Count > 900) kept.RemoveRange(0, kept.Count - 600);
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
