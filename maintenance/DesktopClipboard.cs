using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace JustCode;

internal enum TextMode { Off, ToServer, Both }

// The only retained clipboard metadata is a sequence number. A delayed remote
// copy must never replace something the user just copied on Windows.
internal sealed class TextTransfer(Func<uint> sequence, Func<string?> read, Action<string> write)
{
    internal const int Limit = 128 * 1024;
    internal TextMode Mode { get; private set; }
    private uint? localVersion;
    private long deadline;

    internal void Select(TextMode mode)
    {
        Cancel();
        Mode = mode;
    }

    internal void Cancel() => deadline = 0;

    internal bool RequestCopy(bool foreground)
    {
        Cancel();
        if (!foreground || Mode == TextMode.Off) return false;
        localVersion = sequence();
        if (Mode != TextMode.Both || localVersion == 0) return false;
        deadline = Environment.TickCount64 + 4000;
        return true;
    }

    private static string Normalize(string text)
    {
        if (text.Length > Limit || text.Contains('\0')) throw new InvalidDataException();
        string plain = text.ReplaceLineEndings("\r\n");
        if (Encoding.UTF8.GetByteCount(plain) > Limit) throw new InvalidDataException();
        return plain;
    }

    internal bool Receive(string text, bool foreground)
    {
        var until = deadline;
        Cancel();
        if (!foreground || Mode != TextMode.Both || until == 0 || Environment.TickCount64 > until ||
            text.Length == 0 || sequence() != localVersion) return false;
        write(Normalize(text));
        localVersion = sequence();
        return true;
    }

    // null preserves native remote paste, including clipboard items copied in one-way mode.
    internal string? ForPaste(bool foreground)
    {
        Cancel();
        if (!foreground || Mode == TextMode.Off) return null;
        uint before = sequence();
        if (before != 0 && before == localVersion) return null;
        string? value = read();
        if (string.IsNullOrEmpty(value)) throw new InvalidDataException();
        string result = Normalize(value);
        if (before != sequence()) throw new InvalidOperationException();
        return result.Replace("\r\n", "\n");
    }
}

internal sealed partial class DesktopWindow
{
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private static string ModePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "DesktopClipboard.txt");
    private readonly ComboBox sharing = new()
    {
        MinWidth = 168, Margin = new Thickness(8, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center,
        FontSize = 14, Padding = new Thickness(10, 4, 10, 4),
        ToolTip = "只传纯文本，最多 128 KiB。按 Ctrl+V 发送本机文本，双向模式下 Ctrl+C 或 Ctrl+X 回传。终端加 Shift。"
    };
    private TextTransfer transfer = null!;
    private bool testingClipboard;
    private string NormalStatus => $"XFCE   ·   {user}    /    SSH 已连接";

    private static string? ReadPlainText()
    {
        var data = Clipboard.GetDataObject();
        if (data == null || data.GetDataPresent(DataFormats.FileDrop, false) ||
            !data.GetDataPresent(DataFormats.UnicodeText, false)) return null;
        return data.GetData(DataFormats.UnicodeText, false) as string;
    }

    private void AddClipboard(DockPanel bar, bool testing)
    {
        testingClipboard = testing;
        transfer = testing ? new TextTransfer(() => 1, () => null, _ => { }) :
            new TextTransfer(GetClipboardSequenceNumber, ReadPlainText,
                text => Clipboard.SetText(text, TextDataFormat.UnicodeText));
        sharing.Items.Add("剪贴板  ·  关闭");
        sharing.Items.Add("剪贴板  ·  本机 → VPS");
        sharing.Items.Add("剪贴板  ·  双向");
        System.Windows.Automation.AutomationProperties.SetName(sharing, "纯文本剪贴板");
        System.Windows.Automation.AutomationProperties.SetAutomationId(sharing, "DesktopClipboard");
        var mode = TextMode.Both;
        if (!testing)
        {
            try
            {
                if (File.Exists(ModePath)) mode = File.ReadAllText(ModePath) switch
                {
                    "Both" => TextMode.Both, "ToServer" => TextMode.ToServer, _ => TextMode.Off
                };
            }
            catch { mode = TextMode.Off; }
        }
        sharing.SelectedIndex = (int)mode;
        sharing.IsEnabled = false;
        sharing.SelectionChanged += (_, _) =>
        {
            if (!connected || closing || sharing.SelectedIndex < 0) return;
            SetClipboardMode();
            status.Text = NormalStatus;
            if (testingClipboard) return;
            try { File.WriteAllText(ModePath, transfer.Mode.ToString()); }
            catch { status.Text = "本次切换生效，无法记住设置"; }
        };
        sharing.DropDownClosed += (_, _) => { if (IsActive && connected && !closing) viewer.Focus(); };
        Deactivated += (_, _) =>
        {
            transfer.Cancel();
            PostClipboard(new { cancel = true });
        };
        DockPanel.SetDock(sharing, Dock.Right);
        bar.Children.Add(sharing);
        status.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    private void SetClipboardMode()
    {
        sharing.IsEnabled = true;
        transfer.Select((TextMode)sharing.SelectedIndex);
        PostClipboard(new { mode = sharing.SelectedIndex });
    }

    private void PostClipboard(object message)
    {
        if (!closing && connected && viewer.CoreWebView2?.Source == ViewerAssets.Page)
            viewer.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private void HandleClipboard(string packet)
    {
        if (!connected || closing) return;
        bool foreground = testingClipboard || (IsActive && !sharing.IsDropDownOpen);
        try
        {
            if (packet == "clip:unicode")
            {
                System.Windows.Automation.AutomationProperties.SetItemStatus(sharing, "Unicode 文本通道已就绪");
            }
            else if (packet == "clip:copy")
            {
                // Authorize at most one RFB request, before any remote text is fetched.
                PostClipboard(new { armCopy = transfer.RequestCopy(foreground) });
            }
            else if (packet.StartsWith("clip:data:", StringComparison.Ordinal))
            {
                if (transfer.Receive(packet[10..], foreground)) status.Text = NormalStatus;
            }
            else if (packet == "clip:paste" && foreground && transfer.Mode != TextMode.Off)
            {
                var text = transfer.ForPaste(foreground);
                if (!testingClipboard && !IsActive) return;
                PostClipboard(new { paste = true, text });
                status.Text = NormalStatus;
            }
            else if (packet == "clip:unsupported") status.Text = "当前连接尚未支持 Unicode 剪贴板";
            else if (packet == "clip:large") status.Text = "文本超过 128 KiB，未共享";
        }
        catch (Exception ex)
        {
            transfer.Cancel();
            status.Text = ex is InvalidDataException ? "仅支持 128 KiB 以内的纯文本" : "剪贴板正忙，请重试";
            PostClipboard(new { cancel = true });
        }
    }
}
