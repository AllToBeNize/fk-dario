using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace JustCode;

// Follows the official transcript of the open conversation over the terminal's own SSH connection. Read-only.
internal static class ChatLink
{
    internal const int Version = 9;
    // The server's programs are older than this client. They are updated without asking; Manual only after that failed.
    internal static bool Stale, Manual;

    internal static bool Outdated(string line)
    {
        using var item = JsonDocument.Parse(line);
        return item.RootElement.GetProperty("k").GetString() == "live" &&
            !(item.RootElement.TryGetProperty("v", out var version) && version.TryGetInt32(out int number) && number >= Version);
    }

    // Load of the server with the conversation key, so it needs neither a conversation nor the administrator login.
    internal static async Task<bool> Load(ToolIdentity identity, string known, Action<int?, int?, int?, ServerSize?, Guid[]?, SavedLimits?> show, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(25));
        using var auth = new PrivateKeyAuthenticationMethod(identity.User, identity.Signer());
        using var ssh = TerminalLink.Client(identity, auth);
        await TerminalLink.Open(ssh, identity, known, limit.Token, stop);
        bool offered = await Follow(ssh, JsonSerializer.Serialize(new { project = identity.Project, load = true }), lines =>
        {
            using var item = JsonDocument.Parse(lines[^1]);
            Stale = !(item.RootElement.TryGetProperty("v", out var version) && version.TryGetInt32(out int number) && number >= Version);
            int? Read(string name) => item.RootElement.TryGetProperty(name, out var value) ? value.TryGetInt32Safe() : null;
            show(Read("cpu"), Read("memory"), Read("disk"), ServerSize.Parse(item.RootElement),
                item.RootElement.TryGetProperty("running", out var running) && running.ValueKind == JsonValueKind.Array
                    ? running.EnumerateArray().Select(x => Guid.TryParse(x.GetString(), out var id) ? id : Guid.Empty).Where(x => x != Guid.Empty).ToArray() : null,
                SavedLimits.FromServer(item.RootElement, DateTimeOffset.Now));
        }, stop);
        if (!offered) Stale = true;
        return offered;
    }

    // Returns false when the server entry does not offer the view.
    internal static async Task<bool> Follow(SshClient ssh, string request, Action<IReadOnlyList<string>> show, CancellationToken stop)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var command = ssh.CreateCommand("justcode-chat-v1");
        var done = command.ExecuteAsync(ended.Token);
        var stdin = command.CreateInputStream();
        bool seen = false;
        try
        {
            await stdin.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), stop);
            await stdin.FlushAsync(stop);
            using var reader = new StreamReader(command.OutputStream, new UTF8Encoding(false));
            var batch = new List<string>();
            while (true)
            {
                var next = reader.ReadLineAsync();
                // Send what has arrived before waiting for more.
                if (batch.Count > 0 && (batch.Count >= 200 || await Task.WhenAny(next, Task.Delay(30, stop)) != next))
                {
                    show(batch);
                    batch = [];
                }
                if (await next.WaitAsync(stop) is not { } line) break;
                using (var item = JsonDocument.Parse(line))
                    if (item.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                seen = true;
                batch.Add(line);
            }
            if (batch.Count > 0) show(batch);
        }
        finally
        {
            ended.Cancel();
            try { stdin.Dispose(); }
            catch (Exception error) when (error is SshException or IOException or ObjectDisposedException) { }
            try { await done.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None); } catch { }
        }
        return seen;
    }
}

internal sealed partial class TerminalPane
{
    private readonly Button upgrade = new()
    {
        Content = "更新服务器", Visibility = Visibility.Collapsed, FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 4, 10, 4),
        ToolTip = "把服务器上 JustCode 自己的程序更新到和客户端一致。\n点一下就开始，原文件会备份，不影响正在运行的对话和 Claude 登录。"
    };
    private TaskCompletionSource? chatRetry;
    internal event Action<TerminalPane>? Upgrade;

    private (SshClient Ssh, string Project, string Id, CancellationToken Stop)? history;
    private readonly SemaphoreSlim fetching = new(1, 1);

    private async void FollowChat(SshClient ssh, CancellationToken ct)
    {
        try
        {
            using var launch = JsonDocument.Parse(request);
            history = (ssh, launch.RootElement.GetProperty("project").GetString()!, launch.RootElement.GetProperty("id").GetString()!, ct);
            string ask = JsonSerializer.Serialize(new
            {
                project = launch.RootElement.GetProperty("project").GetString(), id = launch.RootElement.GetProperty("id").GetString()
            });
            for (int tries = 0; tries < 20 && !ct.IsCancellationRequested; tries++)
            {
                bool offered = true, fresh = true;
                try
                {
                    offered = await Task.Run(() => ChatLink.Follow(ssh, ask, items => Dispatcher.Invoke(() =>
                    {
                        ShowChat(items, fresh);
                        fresh = false;
                    }), ct), ct);
                }
                catch (Exception error) when (error is SshException or IOException or JsonException or InvalidDataException) { }
                if (ct.IsCancellationRequested) return;
                if (offered) { await Task.Delay(3000, ct); continue; }
                chatRetry = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Dispatcher.Invoke(() => { ReportOld(true); HasHistory = false; StopOpening(); });
                await chatRetry.Task.WaitAsync(ct);
            }
        }
        catch { /* The terminal stays usable without this view. */ }
    }

    private void ShowChat(IReadOnlyList<string> items, bool fresh)
    {
        if (closing || view.CoreWebView2 == null) return;
        if (Settle(items, fresh) is not { } next) return;
        items = next.Items;
        HasHistory = true;
        if (items.FirstOrDefault(x => x.Length < 64 && x.Contains("\"live\"")) is { } live)
            ReportOld(ChatLink.Outdated(live));
        foreach (string line in items.Where(x => x.StartsWith("{\"k\": \"ask"))) ReadQuestions(line);
        view.CoreWebView2.PostWebMessageAsJson("{\"chat\":[" + (next.Reset ? "{\"k\":\"reset\"}," : "") + string.Join(',', items) + "]}");
    }

    internal event Action? Behind;

    internal void ReportOld(bool old)
    {
        upgrade.Visibility = old && ChatLink.Manual ? Visibility.Visible : Visibility.Collapsed;
        if (old && !ChatLink.Manual) Behind?.Invoke();
    }

    internal void RetryChat()
    {
        upgrade.Visibility = Visibility.Collapsed;
        chatRetry?.TrySetResult();
    }

    internal void Tell(string text) => ShowNote(text);

    // Preview of an attached image: from memory while this window keeps it, otherwise from the conversation's own transcript.
    private async void SendPicture(string? id)
    {
        if (id == null) return;
        var ask = new ImageRequest(id);
        string? data = null;
        try
        {
            if (!ask.Valid) return;
            byte[]? raw = images.Find(ask) is { Ok: true, Data: { } kept } ? kept : await FetchPicture(id);
            if (raw != null) data = "data:image/png;base64," + Convert.ToBase64String(await Task.Run(() => Preview(raw)));
        }
        catch { /* Shown as a label instead. */ }
        if (!disposed) view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { picture = id, data }));
    }

    private bool disposed;

    private async Task<byte[]?> FetchPicture(string id)
    {
        if (history is not { } from || Asleep || finished) return null;
        await fetching.WaitAsync(from.Stop);
        try
        {
            string? found = null;
            string request = JsonSerializer.Serialize(new { project = from.Project, id = from.Id, picture = id });
            await Task.Run(() => ChatLink.Follow(from.Ssh, request, lines =>
            {
                using var item = JsonDocument.Parse(lines[0]);
                if (item.RootElement.GetProperty("k").GetString() == "picture") found = item.RootElement.GetProperty("data").GetString();
            }, from.Stop), from.Stop);
            return found == null ? null : Convert.FromBase64String(found);
        }
        finally { fetching.Release(); }
    }

    private static byte[] Preview(byte[] raw)
    {
        // Enough for the shown size on a screen with a scale of 250%. Smaller pictures are never stretched.
        BitmapSource bitmap = PictureWindow.Read(raw);
        double scale = Math.Min(900.0 / bitmap.PixelWidth, 600.0 / bitmap.PixelHeight);
        if (scale < 1)
        {
            var smaller = new BitmapImage();
            smaller.BeginInit();
            smaller.CacheOption = BitmapCacheOption.OnLoad;
            smaller.DecodePixelWidth = Math.Max(1, (int)(bitmap.PixelWidth * scale));
            smaller.StreamSource = new MemoryStream(raw, false);
            smaller.EndInit();
            bitmap = smaller;
        }
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    // Lives in the title row, so it never covers the conversation.
    private readonly Button swap = new()
    {
        Content = ">_", Visibility = Visibility.Collapsed, Background = Brushes.Transparent, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13, FontWeight = FontWeights.SemiBold,
        Width = 32, Height = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0)
    };

    private void ShowView(string? shown)
    {
        swap.Visibility = string.IsNullOrEmpty(shown) ? Visibility.Collapsed : Visibility.Visible;
        bool terminal = shown != "chat";
        swap.Background = terminal ? Theme.Of(54, 58, 56) : Brushes.Transparent;
        swap.Foreground = terminal ? Accent : Theme.Of(195, 201, 198);
        swap.ToolTip = terminal ? "返回对话" : "切换到官方终端";
        System.Windows.Automation.AutomationProperties.SetName(swap, (string)swap.ToolTip);
    }
}

// The real model and effort instead of "default". The last ones reported for default settings are kept for new conversations.
internal sealed record CurrentChoice(string? Model, string? Effort)
{
    private static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "current-choice.json");
    private static CurrentChoice? last;

    internal static CurrentChoice Last
    {
        get
        {
            if (last != null) return last;
            try { last = JsonSerializer.Deserialize<CurrentChoice>(File.ReadAllText(file)); } catch { }
            return last ??= new(null, null);
        }
    }

    internal static void Remember(CurrentChoice value)
    {
        if (value == Last) return;
        last = value;
        try { File.WriteAllText(file, JsonSerializer.Serialize(value)); } catch { }
    }

    // The first entry only shows the current value while nothing else is chosen; it is not offered in the list.
    internal static void Fill(ComboBox box, string[] names, string unknown)
    {
        if (box.ItemsSource != null) return;
        box.ItemsSource = names.Select((x, i) => new ComboBoxItem
        {
            Content = i == 0 ? unknown : x, Visibility = i == 0 ? Visibility.Collapsed : Visibility.Visible
        }).ToArray();
    }

    internal static void Label(ComboBox box, int index, string text) => ((ComboBoxItem)box.Items[index]).Content = text;

    // Selects the entry the reported value belongs to and shows its full name.
    internal static void Show(ComboBox box, string[] names, int chosen, string? actual, string unknown)
    {
        for (int i = 1; i < names.Length; i++) Label(box, i, names[i]);
        int index = actual == null ? chosen : Math.Max(0, Array.FindIndex(names, 1, x => (actual + " ").StartsWith(x + " ", StringComparison.OrdinalIgnoreCase)));
        Label(box, index, actual ?? (index == 0 ? unknown : names[index]));
        // The selection box keeps the old text unless the selection really changes.
        box.SelectedIndex = -1;
        box.SelectedIndex = index;
    }
}
