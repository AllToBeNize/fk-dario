using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace JustCode;

// Shows the official next-prompt suggestion in the composer. It is read from the screen, never requested,
// and nothing is sent until the user presses Enter.
internal sealed partial class TerminalPane
{
    private static readonly Brush hintKey = Theme.Of(163, 169, 166);
    private string suggestion = "";

    private void ShowSuggestion(JsonElement report)
    {
        string next = report.TryGetProperty("suggestion", out var data) && data.ValueKind == JsonValueKind.String ? data.GetString()! : "";
        if (next == suggestion) return;
        suggestion = next;
        ShowHint();
    }

    private void ShowHint()
    {
        placeholder.Inlines.Clear();
        if (suggestion.Length == 0) placeholder.Inlines.Add(new Run(Asleep ? "发送消息，继续这个对话" : "继续提问或补充要求"));
        else
        {
            placeholder.Inlines.Add(new Run(suggestion));
            placeholder.Inlines.Add(new Run("   Tab 采用") { FontSize = 12, Foreground = hintKey });
        }
        AutomationProperties.SetHelpText(input, suggestion.Length == 0 ? "" : "建议：" + suggestion + "。按 Tab 采用。");
    }

    private bool TakeSuggestion()
    {
        if (suggestion.Length == 0 || input.Text.Length > 0 || !input.IsEnabled) return false;
        input.Text = suggestion;
        input.CaretIndex = input.Text.Length;
        return true;
    }

    private void RestoreText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        input.Text = input.Text.Length == 0 ? text : text + "\n" + input.Text;
        input.CaretIndex = input.Text.Length;
    }

    private const string LeftoverNote = "终端的输入行里还有没发送的文字，会和下一条消息一起发出。可点右上角“终端”查看或删除。";

    private void ShowLeftover(bool found)
    {
        if (found) ShowNote(LeftoverNote);
        else if (note.Text == LeftoverNote) ShowNote("");
    }

    // The shared field style centers its text, which looks wrong in a tall composer. This one starts at the top.
    private static readonly ControlTemplate composerFace = (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""
        <ControlTemplate TargetType="TextBox" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Border Background="{TemplateBinding Background}">
            <ScrollViewer x:Name="PART_ContentHost" Focusable="False"/>
          </Border>
        </ControlTemplate>
        """);

    // Puts the hint exactly where typed text and the caret appear.
    internal static void AlignHint(TextBox box, TextBlock hint)
    {
        box.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        hint.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        box.SetResourceReference(Control.FontSizeProperty, "ComposerSize");
        hint.SetResourceReference(TextBlock.FontSizeProperty, "ComposerSize");
        hint.VerticalAlignment = VerticalAlignment.Top;
        box.VerticalContentAlignment = VerticalAlignment.Top;
        box.Template = composerFace;
        // Once more after layout has settled; the first measurement can come too early.
        void Place()
        {
            PlaceHint(box, hint);
            box.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => PlaceHint(box, hint));
        }
        box.SizeChanged += (_, _) => Place();
        box.Loaded += (_, _) => Place();
        // Another font or size.
        hint.SizeChanged += (_, _) => Place();
        box.IsVisibleChanged += (_, _) => Place();
        Place();
        box.TextChanged += (_, _) => { if (box.Text.Length == 0) PlaceHint(box, hint); };
    }

    private static void PlaceHint(TextBox box, TextBlock hint)
    {
        var caret = box.GetRectFromCharacterIndex(0);
        if (caret.IsEmpty || double.IsInfinity(caret.X) || box.Text.Length > 0) return;
        var place = new Thickness(caret.X, Math.Max(0, caret.Y + (caret.Height - box.FontFamily.LineSpacing * box.FontSize) / 2), 12, 0);
        if (hint.Margin != place) hint.Margin = place;
    }

#if DEBUG
    // A real Tab key press in a shown window takes the suggestion instead of moving the focus.
    internal static void CheckTab(Panel host)
    {
        var pane = new TerminalPane(null, "", "", false) { accepting = true };
        pane.Loaded -= pane.Start;
        pane.UpdateComposer();
        host.Children.Add(pane);
        host.UpdateLayout();
        using var data = JsonDocument.Parse("{\"state\":{\"working\":false,\"mode\":\"default\"},\"suggestion\":\"把测试也跑一遍\"}");
        pane.ShowState(data.RootElement.GetProperty("state"), data.RootElement);
        var press = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(host), 0, System.Windows.Input.Key.Tab)
            { RoutedEvent = UIElement.PreviewKeyDownEvent };
        pane.input.RaiseEvent(press);
        string why = $"enabled {pane.input.IsEnabled}, handled {press.Handled}, suggestion {pane.suggestion.Length}, text {pane.input.Text.Length}, modifiers {System.Windows.Input.Keyboard.Modifiers}";
        bool good = press.Handled && pane.input.Text == "把测试也跑一遍";
        host.Children.Remove(pane);
        pane.DisposeView();
        if (!good) throw new InvalidOperationException("suggestion tab: " + why);
    }

    private static void CheckSuggestion(TerminalPane pane)
    {
        static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("suggestion " + name); }
        void Report(string text)
        {
            using var data = JsonDocument.Parse(JsonSerializer.Serialize(new { state = new { working = false, mode = "plan" }, suggestion = text }));
            pane.ShowState(data.RootElement.GetProperty("state"), data.RootElement);
        }
        void Layout()
        {
            pane.Measure(new Size(640, 420));
            pane.Arrange(new Rect(0, 0, 640, 420));
            pane.UpdateLayout();
        }
        void Shot(string name)
        {
            if (Environment.GetEnvironmentVariable("JUSTCODE_SHOT") is not { Length: > 0 } folder) return;
            Layout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(1280, 840, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(pane);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var file = System.IO.File.Create(System.IO.Path.Combine(folder, name + ".png"));
            encoder.Save(file);
        }
        Require(!pane.TakeSuggestion(), "empty");
        Report("把测试也跑一遍");
        Layout();
        PlaceHint(pane.input, pane.placeholder);
        Layout();
        var caret = pane.input.GetRectFromCharacterIndex(0);
        var hint = pane.placeholder.TransformToAncestor(pane.input.Parent as Visual ?? pane).Transform(new Point());
        Require(Math.Abs(hint.X - caret.X) < 1.5 && Math.Abs(hint.Y - caret.Y) < 1.5, $"position {hint} {caret}");
        Shot("hint");
        Require(pane.TakeSuggestion() && pane.input.Text == "把测试也跑一遍", "take");
        Shot("typed");
        Require(!pane.TakeSuggestion(), "over text");
        pane.input.Text = "新的";
        pane.RestoreText("原来的");
        Require(pane.input.Text == "原来的\n新的", "restore");
        pane.input.Clear();
        pane.ShowLeftover(true);
        pane.ShowLeftover(false);
        Require(pane.note.Text.Length == 0, "note");
        Report("");
    }
#endif
}
