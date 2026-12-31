using System.IO;
using System.Text.Json;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// One color table for the whole client. Every fixed color is a key; a theme only decides what is drawn for it.
// Meaning stays: success, warnings and errors keep their hue in every theme, darker on light paper.
internal static class Theme
{
    // Ramp: what replaces the grays of the default theme, by their lightness, from the window background to the text.
    private sealed record Skin(string Name, bool Light, string Ramp, string Accent, string OnAccent);
    private static readonly double[] steps = [0.098, 0.125, 0.155, 0.175, 0.206, 0.22, 0.25, 0.30, 0.35, 0.51, 0.67, 0.776, 0.93];
    private static readonly Skin[] skins =
    [
        new("石墨（默认）", false, "", "8FBBFF", "142238"),
        new("黑", false, "000000 0B0B0B 141414 181818 1C1C1C 232323 2C2C2C 3A3A3A 484848 868686 A0A0A0 C8C8C8 F2F2F2", "8FBBFF", "142238"),
        new("白", true, "FFFFFF F7F8F9 FFFFFF EFF1F4 F0F2F5 E6E9EE DCE0E6 CDD2D9 B8BFC8 69717B 5A626C 424A53 1F2328", "2059C9", "FFFFFF"),
        new("奶白橙", true, "FAF9F5 F3F1EA FFFFFF ECE9DE EFECE2 E6E2D5 DDD8CA CFC9BA BBB4A4 6F695D 625E54 47443C 262521", "AB4B28", "FFFFFF"),
        new("暖奶茶", true, "FBF5EA F4E9D8 FFFAF1 F0E2CC F3E5D0 ECDAC0 E2CFB0 D3BE9C BFA985 735F47 665540 55452F 33281C", "A2451B", "FFFFFF"),
        new("暖夜", false, "262624 1F1E1D 2D2C2A 31302D 363431 393733 43413C 504D47 5F5B53 938F84 AFACA1 CFCCC0 F5F4ED", "E48F6F", "1F1512")
    ];
    internal static readonly string[] Names = [.. skins.Select(x => x.Name)];
    internal static bool Light => skins[Current].Light;
    private static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "appearance.json");
    private const string Keys = "2A2D2C 454A48 142238 171A1F 181A19 181C22 1B1D1C 1B283B 1C293A 1D2633 1F2120 1F2228 232830 262928 282E38 283B55 28558B 292F3A 2A3C55 2B2E2D 303433 313741 324968 333635 343837 363A38 365883 373B44 384961 3C413F 3E4341 40454C 424644 454B48 455975 474D4A 4A504D 565C59 565D5A 596375 656F80 6A726F 8B9390 8FBBFF 90BFFF 91B9EB 9CC8FF 9EC6FF A3A9A6 A7D6FF A9AFAC A9CEFF B1BACA B1BCCD B9D5FA BAD4FF BBC5D5 BCC5D3 BCC8DA BDCCDF BFD8FF C0C9D7 C3C9C6 C4CDDA CDE2FF DDE1DF DDE7F5 DEE6F2 E7EDF5 EBEFF5 ECEEED F1F3F2 F1F6FF FFB7B0 FFCD82";
    private const string PageKeys = "17301f 181a19 202322 202833 262928 2a2d2c 2b3644 2c302e 2f3a4b 313534 333635 343837 3a1f1d 3a485e 3d4240 3d5f8f 3e4341 454a48 4a504d 4cc38a 565d5a 7d8581 8a918d 8fbbff a9afac a9caff b9bfbc c3c9c6 e6e9e7 eceeed ff8b7e ff9c90 e4eaf3 99beff";
    private static readonly Dictionary<Color, SolidColorBrush> brushes = [];
    internal static int Current { get; private set; }

    // Fonts are family names; null keeps the built-in choice. Size scales the conversation, its composer and the terminal.
    internal sealed record Look(int Theme = 0, string? Font = null, string? Code = null, double Size = 1);
    internal static Look Chosen { get; private set; } = new();
    internal const string DefaultFont = "Microsoft YaHei UI", DefaultCode = "Consolas";
    internal static readonly (string Name, double Scale)[] Sizes = [("小", 0.92), ("标准", 1), ("大", 1.13), ("特大", 1.27)];
    private static readonly string[] fonts = [DefaultFont, "DengXian", "Source Han Sans SC", "Noto Sans SC", "HarmonyOS Sans SC", "MiSans", "OPPOSans", "PingFang SC",
        "LXGW WenKai", "SimHei", "SimSun", "KaiTi", "FangSong"];
    private static readonly string[] codes = [DefaultCode, "Cascadia Code", "Cascadia Mono", "JetBrains Mono", "Fira Code", "Source Code Pro", "Maple Mono", "Sarasa Mono SC", "Courier New"];

    internal static bool Installed(string? name) => name != null && System.Windows.Media.Fonts.SystemFontFamilies.Any(x => x.Source == name);
    internal static IReadOnlyList<string> TextFonts => fonts.Where(x => x == DefaultFont || Installed(x)).ToArray();
    internal static IReadOnlyList<string> CodeFonts => codes.Where(x => x == DefaultCode || Installed(x)).ToArray();

    // The name Windows shows for a font, such as 等线.
    internal static string Label(string name)
    {
        var names = new FontFamily(name).FamilyNames;
        return names.TryGetValue(XmlLanguage.GetLanguage("zh-cn"), out string? local) ? local : name;
    }
    internal static event Action? Changed;

    // Shared and never frozen, so a switch reaches everything already on screen.
    internal static SolidColorBrush Of(Color color)
    {
        if (!brushes.TryGetValue(color, out var brush)) brushes[color] = brush = new SolidColorBrush(Map(color));
        return brush;
    }

    internal static SolidColorBrush Of(byte r, byte g, byte b) => Of(Color.FromRgb(r, g, b));

    private static Color Read(string hex) => (Color)ColorConverter.ConvertFromString("#" + hex);

    internal static void Load()
    {
        var saved = new Look();
        try { saved = JsonSerializer.Deserialize<Look>(File.ReadAllText(file)) ?? saved; } catch { }
        Apply(Valid(saved));
    }

    private static Look Valid(Look look) => new(look.Theme >= 0 && look.Theme < Names.Length ? look.Theme : 0,
        Installed(look.Font) ? look.Font : null, Installed(look.Code) ? look.Code : null, Sizes.Any(x => x.Scale == look.Size) ? look.Size : 1);

    internal static void Choose(Look look)
    {
        look = Valid(look);
        if (look == Chosen) return;
        Apply(look);
        try { File.WriteAllText(file, JsonSerializer.Serialize(look)); } catch { }
    }

    internal static void Apply(Look look)
    {
        Chosen = look;
        Application.Current.Resources["UiFont"] = new FontFamily(look.Font == null ? DefaultFont : look.Font + ", " + DefaultFont);
        Application.Current.Resources["ComposerSize"] = Math.Round(15 * look.Size * 2) / 2;
        Apply(look.Theme);
    }

    internal static void Apply(int index)
    {
        Current = index;
        foreach (string key in Keys.Split(' '))
        {
            var brush = new SolidColorBrush(Map(Read(key)));
            brush.Freeze();
            Application.Current.Resources["C" + key] = brush;
        }
        foreach (var (color, brush) in brushes) brush.Color = Map(color);
        foreach (var window in Application.Current.Windows.OfType<MainWindow>()) Dress(window);
        Changed?.Invoke();
    }

    // Colors for the conversation page, by the name of its variables.
    internal static Dictionary<string, string> Page() => PageKeys.Split(' ').Distinct().ToDictionary(x => x, x =>
    {
        var color = Map(Read(x));
        return $"#{color.R:x2}{color.G:x2}{color.B:x2}";
    });

    internal static Color Map(Color color)
    {
        var skin = skins[Current];
        if (Current == 0) return color;
        // Text on the accent color.
        if (color == Read("142238") || color == Read("1B283B")) return Read(skin.OnAccent);
        var (hue, saturation, light) = Split(color);
        int spread = Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));
        bool surface = light < 0.42, bluish = hue is >= 195 and <= 240;
        if (spread <= 14 || !surface && bluish && spread <= 34) return Gray(skin, light);
        if (bluish)
        {
            var accent = Read(skin.Accent);
            // A tinted surface, the accent itself, or text in a hint of it.
            return surface ? Mix(Gray(skin, 0.098), accent, Math.Clamp((light - 0.09) * 1.1, 0.04, 0.4))
                : light <= 0.8 ? accent : Mix(accent, Gray(skin, 0.93), Math.Clamp((light - 0.8) * 3, 0, 0.7));
        }
        if (!skin.Light) return color;
        if (surface) return Join(hue, 0.5, 0.91);
        var paper = Gray(skin, 0.22);
        Color ink = color;
        for (double x = Math.Min(light, 0.6); x > 0.1 && Contrast(ink, paper) < 4.6; x -= 0.01) ink = Join(hue, Math.Min(saturation, 0.8), x);
        return ink;
    }

    private static Color Gray(Skin skin, double light)
    {
        var ramp = skin.Ramp.Split(' ');
        if (light <= steps[0]) return Read(ramp[0]);
        for (int i = 1; i < steps.Length; i++)
            if (light <= steps[i]) return Mix(Read(ramp[i - 1]), Read(ramp[i]), (light - steps[i - 1]) / (steps[i] - steps[i - 1]));
        return Read(ramp[^1]);
    }

    private static Color Mix(Color from, Color to, double part)
    {
        byte At(byte a, byte b) => (byte)Math.Round(a + (b - a) * part);
        return Color.FromRgb(At(from.R, to.R), At(from.G, to.G), At(from.B, to.B));
    }

    private static double Contrast(Color a, Color b)
    {
        static double Part(byte x) => x / 255d <= 0.03928 ? x / 255d / 12.92 : Math.Pow((x / 255d + 0.055) / 1.055, 2.4);
        static double Bright(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        return (Math.Max(Bright(a), Bright(b)) + 0.05) / (Math.Min(Bright(a), Bright(b)) + 0.05);
    }

    // The system's own menus, scroll bars and text boxes follow as well.
    internal static void Dress(Window window)
    {
#pragma warning disable WPF0001
        var mode = Light ? ThemeMode.Light : ThemeMode.Dark;
        if (window.ThemeMode != mode) window.ThemeMode = mode;
#pragma warning restore WPF0001
    }

    private static (double Hue, double Saturation, double Light) Split(Color color)
    {
        double r = color.R / 255d, g = color.G / 255d, b = color.B / 255d, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double light = (max + min) / 2, range = max - min;
        if (range == 0) return (0, 0, light);
        double hue = max == r ? (g - b) / range % 6 : max == g ? (b - r) / range + 2 : (r - g) / range + 4;
        return ((hue * 60 + 360) % 360, range / (1 - Math.Abs(2 * light - 1)), light);
    }

    private static Color Join(double hue, double saturation, double light)
    {
        light = Math.Clamp(light, 0, 1);
        double range = (1 - Math.Abs(2 * light - 1)) * Math.Clamp(saturation, 0, 1), low = light - range / 2;
        byte Part(double shift)
        {
            double at = (hue / 60 + shift) % 6;
            return (byte)Math.Round(255 * (low + range * Math.Clamp(Math.Min(at, 4 - at), 0, 1)));
        }
        return Color.FromRgb(Part(2), Part(0), Part(4));
    }

#if DEBUG
    internal static void Check(Func<string, Color> shown)
    {
        var before = Chosen;
        var accent = Of(143, 187, 255);
        try
        {
            for (int i = 0; i < Names.Length; i++)
            {
                Apply(i);
                foreach (string ink in new[] { "ECEEED", "A9AFAC", "8FBBFF", "F0A35E", "7BDBAF", "FF8B7E", "C3C9C6", "BFD8FF" })
                    foreach (string paper in new[] { "181A19", "1F2120", "262928", "2B2E2D", "333635", "202833" })
                        if (Contrast(Map(Read(ink)), Map(Read(paper))) < 4.5) throw new InvalidOperationException($"theme {i} contrast {ink} on {paper}");
                if (Contrast(Map(Read("142238")), Map(Read("8FBBFF"))) < 4.5 || Contrast(Map(Read("ECEEED")), Map(Read("28558B"))) < 4.5) throw new InvalidOperationException($"theme {i} buttons");
                if (accent.Color != Map(Read("8FBBFF")) || shown("1F2120") != Map(Read("1F2120"))) throw new InvalidOperationException($"theme {i} not applied");
                if (i == 0 && shown("1F2120") != Read("1F2120") || i > 0 && Map(Read("181A19")) == Read("181A19")) throw new InvalidOperationException($"theme {i} colors");
                if (!Light && Map(Read("F0A35E")) != Read("F0A35E")) throw new InvalidOperationException("warning color changed");
            }
        }
        finally { Apply(before); }
    }
#endif
}

internal sealed partial class TerminalPane
{
    private void SendTheme()
    {
        if (disposed || view.CoreWebView2 is not { } web) return;
        var paper = Theme.Map(Color.FromRgb(24, 26, 25));
        view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(paper.R, paper.G, paper.B);
        web.PostWebMessageAsJson(System.Text.Json.JsonSerializer.Serialize(new
        {
            theme = Theme.Page(), ui = Theme.Chosen.Font ?? "", code = Theme.Chosen.Code ?? "", light = Theme.Light, scale = Theme.Chosen.Size
        }));
    }
}

public partial class MainWindow
{
    // Stays open while trying things out, so themes and fonts can be compared.
    private void ShowLook(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = LookButton, Placement = PlacementMode.Right };
        var marks = new List<Action>();
        void Option(ItemsControl parent, string text, Func<Theme.Look, Theme.Look> change, string? font = null)
        {
            var item = new MenuItem { Header = text, StaysOpenOnClick = true };
            if (font != null) item.FontFamily = new System.Windows.Media.FontFamily(font);
            item.Click += (_, _) =>
            {
                Theme.Choose(change(Theme.Chosen));
                foreach (var mark in marks) mark();
            };
            marks.Add(() => item.IsChecked = change(Theme.Chosen) == Theme.Chosen);
            parent.Items.Add(item);
        }
        MenuItem Group(string text)
        {
            var group = new MenuItem { Header = text };
            menu.Items.Add(group);
            return group;
        }
        for (int i = 0; i < Theme.Names.Length; i++)
        {
            int index = i;
            Option(menu, Theme.Names[i], x => x with { Theme = index });
        }
        menu.Items.Add(new Separator());
        var text = Group("界面字体");
        foreach (string name in Theme.TextFonts) Option(text, Theme.Label(name), x => x with { Font = name == Theme.DefaultFont ? null : name }, name);
        var code = Group("代码字体");
        foreach (string name in Theme.CodeFonts) Option(code, Theme.Label(name), x => x with { Code = name == Theme.DefaultCode ? null : name }, name);
        var size = Group("对话字号");
        foreach (var (name, scale) in Theme.Sizes) Option(size, name, x => x with { Size = scale });
        foreach (var mark in marks) mark();
        menu.IsOpen = true;
    }
}
