using System.IO;
using System.Text.Json;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace JustCode;

// One color table for the whole client. Every fixed color is a key; a theme only decides what is drawn for it.
// Meaning stays: success, warnings and errors keep their colors in every theme.
internal static class Theme
{
    internal static readonly string[] Names = ["石墨（默认）", "纯黑", "深蓝", "墨绿", "淡紫", "微黄（Claude 风格）", "暖黄"];
    private static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JustCode", "appearance.json");
    private const string Keys = "142238 171A1F 181A19 181C22 1B1D1C 1B283B 1C293A 1D2633 1F2120 1F2228 232830 262928 282E38 283B55 28558B 292F3A 2A3C55 2B2E2D 303433 313741 324968 333635 343837 363A38 365883 373B44 384961 3C413F 3E4341 40454C 424644 454B48 455975 474D4A 4A504D 565C59 565D5A 596375 656F80 6A726F 8B9390 8FBBFF 90BFFF 91B9EB 9CC8FF 9EC6FF A3A9A6 A7D6FF A9AFAC A9CEFF B1BACA B1BCCD B9D5FA BAD4FF BBC5D5 BCC5D3 BCC8DA BDCCDF BFD8FF C0C9D7 C3C9C6 C4CDDA CDE2FF DDE1DF DDE7F5 DEE6F2 E7EDF5 EBEFF5 ECEEED F1F3F2 F1F6FF FFB7B0 FFCD82";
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
        if (Current == 0) return color;
        var (hue, saturation, light) = Split(color);
        int spread = Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));
        bool gray = spread <= 14, blue = !gray && hue is >= 195 and <= 240;
        if (!gray && !blue) return color;
        bool surface = light < 0.42;
        return Current switch
        {
            1 => gray && surface ? Join(hue, saturation, Math.Max(0, (light - 0.095) * 1.1)) : color,
            2 => gray && surface ? Join(220, 0.24, light * 1.05) : color,
            3 => gray ? surface ? Join(155, 0.10, light) : color : Join(156, saturation * 0.5, light * 0.95),
            // Warm gray with a clay accent, then a stronger yellow with an amber accent.
            5 => gray ? surface ? Join(50, 0.045, light + 0.035) : Join(48, 0.14, light) : Join(17, saturation * 0.66, surface ? light * 0.9 : Math.Min(light, 0.71 + (1 - saturation) * 0.2)),
            6 => gray ? surface ? Join(43, 0.17, light * 1.08) : Join(46, 0.28, light) : Join(43, saturation * 0.78, surface ? light * 0.85 : Math.Min(light, 0.69 + (1 - saturation) * 0.2)),
            _ => gray ? surface ? Join(262, 0.09, light * 1.03) : color : Join(262, saturation * 0.8, Math.Min(0.84, light * 1.03))
        };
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
        static double Bright(Color c)
        {
            static double Part(byte x) => x / 255d <= 0.03928 ? x / 255d / 12.92 : Math.Pow((x / 255d + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        static double Contrast(Color a, Color b) => (Math.Max(Bright(a), Bright(b)) + 0.05) / (Math.Min(Bright(a), Bright(b)) + 0.05);
        var before = Chosen;
        var accent = Of(143, 187, 255);
        try
        {
            for (int i = 0; i < Names.Length; i++)
            {
                Apply(i);
                foreach (string ink in new[] { "ECEEED", "A9AFAC", "8FBBFF", "F0A35E" })
                    foreach (string paper in new[] { "181A19", "1F2120", "333635", "202833" })
                        if (Contrast(Map(Read(ink)), Map(Read(paper))) < 4.5) throw new InvalidOperationException($"theme {i} contrast {ink} on {paper}");
                if (accent.Color != Map(Read("8FBBFF")) || shown("1F2120") != Map(Read("1F2120"))) throw new InvalidOperationException($"theme {i} not applied");
                if (i == 0 && shown("1F2120") != Read("1F2120") || i > 0 && Map(Read("181A19")) == Read("181A19")) throw new InvalidOperationException($"theme {i} colors");
                if (Map(Read("F0A35E")) != Read("F0A35E")) throw new InvalidOperationException("warning color changed");
            }
        }
        finally { Apply(before); }
        if (Environment.GetEnvironmentVariable("JUSTCODE_SHOT") is { Length: > 0 } folder)
        {
            var lines = new List<string>();
            foreach (int i in new[] { 5, 6 })
            {
                Apply(i);
                lines.Add(Names[i] + ": " + string.Join(" ", "181A19 1F2120 333635 202833 ECEEED A9AFAC 8FBBFF 28558B 142238 BCC8DA".Split(' ').Select(x => x + ">" + Map(Read(x)).ToString()[3..])));
            }
            Apply(before);
            File.WriteAllLines(Path.Combine(folder, "theme-colors.txt"), lines);
        }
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
            theme = Theme.Page(), ui = Theme.Chosen.Font ?? "", code = Theme.Chosen.Code ?? "", scale = Theme.Chosen.Size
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
