using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace JustCode;

// Details shown while the pointer rests on an element. The text may change while it is open, which a normal
// tooltip does not handle, and it opens in its own window so the embedded terminal cannot cover it.
internal sealed class HoverCard
{
    private readonly FrameworkElement target;
    private readonly TextBlock text = new()
    {
        TextWrapping = TextWrapping.Wrap, MaxWidth = 380, FontSize = 13, LineHeight = 21,
        FontFamily = new FontFamily("Microsoft YaHei UI"), Foreground = Theme.Of(236, 238, 237)
    };
    private readonly Popup popup;

    // With a body of its own, the text only serves screen readers.
    internal HoverCard(FrameworkElement target, PlacementMode placement, UIElement? body = null)
    {
        this.target = target;
        popup = new Popup
        {
            PlacementTarget = target, Placement = placement, AllowsTransparency = true, Focusable = false, IsHitTestVisible = false,
            VerticalOffset = placement == PlacementMode.Top ? -6 : 6,
            Child = new Border
            {
                Background = Theme.Of(38, 41, 40), BorderBrush = Theme.Of(86, 93, 90),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 9), Child = body ?? text
            }
        };
        target.MouseEnter += (_, _) => popup.IsOpen = text.Text.Length > 0;
        target.MouseLeave += (_, _) => popup.IsOpen = false;
        // The same for the keyboard, on what it can reach.
        target.GotKeyboardFocus += (_, _) => popup.IsOpen = text.Text.Length > 0;
        target.LostKeyboardFocus += (_, _) => popup.IsOpen = target.IsMouseOver && text.Text.Length > 0;
        target.IsVisibleChanged += (_, _) => { if (!target.IsVisible) popup.IsOpen = false; };
        target.Unloaded += (_, _) => popup.IsOpen = false;
    }

    internal bool IsOpen => popup.IsOpen;
    internal void Open() => popup.IsOpen = text.Text.Length > 0;

    internal string Text
    {
        get => text.Text;
        set
        {
            text.Text = value;
            AutomationProperties.SetHelpText(target, value);
        }
    }
}
