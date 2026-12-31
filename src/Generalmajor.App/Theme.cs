using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Roda.Common;

namespace Generalmajor.App;

internal enum RodaTheme { Dark, Light, Glass, MetalLight, MetalDark }

/// <summary>The colours of one theme: the plain ones, then what a button is filled with at rest, under the pointer and pressed.</summary>
internal sealed class Palette
{
    private readonly SolidColorBrush[] plain;
    public readonly Brush Rise, Raised, Sunken, Bar;

    public Palette(int[] plain, uint[] raised, uint[] sunken, uint[]? rise = null, uint[]? bar = null)
    {
        this.plain = [.. plain.Select(c => Plain(Of(0xFF000000 | (uint)c)))];
        (Raised, Sunken) = (Shaded(raised, 0.5), Shaded(sunken, 0.35));
        Rise = rise is null ? this.plain[2] : Shaded(rise, 0.5);
        Bar = bar is null ? this.plain[1] : Shaded(bar, 0.5);
    }

    public SolidColorBrush this[int i] => plain[i];

    public static SolidColorBrush Plain(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Color Of(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    /// <summary>Lit from above: the first colour at the top, the last at the bottom.</summary>
    private static LinearGradientBrush Shaded(uint[] c, double middle)
    {
        var b = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
        for (var i = 0; i < c.Length; i++) b.GradientStops.Add(new(Of(c[i]), i == 0 ? 0 : i == c.Length - 1 ? 1 : middle));
        b.Freeze();
        return b;
    }
}

/// <summary>A typeface at one of Roda's sizes.</summary>
internal sealed record Face(FontFamily Family, double Size, FontWeight Weight)
{
    public void On(TextBlock t) => (t.FontFamily, t.FontSize, t.FontWeight) = (Family, Size, Weight);

    public void On(Control c) => (c.FontFamily, c.FontSize, c.FontWeight) = (Family, Size, Weight);
}

/// <summary>The theme picked in Roda's settings; without Roda, Windows' own choice of light or dark.</summary>
internal static class Theme
{
    // Slate, SlateDark, SlateRise, SlateSel, Line, LineSoft, Amber, AmberDim, Gold, WhiteWarm, Text, TextDim, TextFaint, TextOff, Good, Info, Warn, Bad, other data
    private static readonly Dictionary<RodaTheme, Palette> palettes = new()
    {
        [RodaTheme.Dark] = new([0x171C27, 0x12171F, 0x1E2535, 0x2A3344, 0x313B4F, 0x4A566E, 0xE8A33D, 0xB8812F, 0xF6C76A, 0xFFF6E2, 0xE6E9EF, 0xABB5C5, 0x5A6678, 0xA5ACBA, 0x7FB98A, 0x6AB0C4, 0xE8A33D, 0xD9776B, 0xA098C8],
            [0xFF36415C, 0xFF29334C, 0xFF1F2739], [0xFF1B2232, 0xFF252E42, 0xFF2E3850]),
        [RodaTheme.Light] = new([0xFFFFFF, 0xEEF0F5, 0xF5F6FA, 0xECDFBD, 0xD9DDE7, 0xB9BFCC, 0x8A6410, 0x6F500C, 0x7A580E, 0x12161F, 0x1D2330, 0x636B7D, 0x9AA1B0, 0x9AA1B0, 0x2E7D46, 0x1F6E86, 0x8A6410, 0xB3382C, 0x6A5F9E],
            [0xFFFFFFFF, 0xFFF7F1E3, 0xFFE9DFC6], [0xFFDDCDA4, 0xFFE8DAB5, 0xFFF1E6C9], bar: [0xFFF5F6FA, 0xFFF5F6FA]),
        [RodaTheme.Glass] = new([0x1C212C, 0x14171F, 0x262C3A, 0x303848, 0x4A5468, 0x5E6A80, 0xD4A94F, 0xA8863E, 0xE8C878, 0xF4F6FA, 0xF4F6FA, 0xB8C0D0, 0x8A94A8, 0xA5ACBA, 0x7FB98A, 0x6AB0C4, 0xE8A33D, 0xD9776B, 0xA098C8],
            [0x4DFFFFFF, 0x33FFFFFF, 0x1AFFFFFF], [0x26000000, 0x1AFFFFFF, 0x40FFFFFF]),
        [RodaTheme.MetalLight] = new([0xF0F1F3, 0xD9DCE1, 0xE9EBEE, 0xC9D3DF, 0x8E949C, 0x787F88, 0x3C5F86, 0x2E4A6A, 0x34527A, 0x1D2330, 0x1D2330, 0x4A505B, 0x8E949C, 0x8E949C, 0x26703D, 0x1F6E86, 0x7A570C, 0xA83226, 0x6A5F9E],
            [0xFFFFFFFF, 0xFFF0F1F3, 0xFFCDD1D7], [0xFF9FAFC2, 0xFFB2C0D0, 0xFFC6D1DD], [0xFFF2F3F5, 0xFFD3D6DB], [0xFFE2E4E8, 0xFFCFD2D7]),
        [RodaTheme.MetalDark] = new([0x2C3036, 0x24282D, 0x3A3F46, 0x4A5058, 0x5D636C, 0x747B85, 0x8FB4DE, 0x6E93BC, 0xB5CFEB, 0xE8EAEE, 0xE8EAEE, 0xA9AFB8, 0x7A828D, 0xA5ACBA, 0x7FB98A, 0x6AB0C4, 0xE8A33D, 0xE58B7F, 0xA098C8],
            [0xFF646B75, 0xFF4E545D, 0xFF383D44], [0xFF2C3846, 0xFF3A4859, 0xFF475870], [0xFF474D55, 0xFF363B42], [0xFF3A3F46, 0xFF2A2E34]),
    };

    private static readonly string settings = Environment.GetEnvironmentVariable("GENERALMAJOR_RODA_SETTINGS") is { Length: > 0 } test ? test : RodaSettings.SettingsFile;

    private static DateTime readAt;

    public static RodaTheme Current { get; private set; } = Read() ?? RodaTheme.Dark;

    private static Palette P => palettes[Current];

    public static bool IsLight => Current is RodaTheme.Light or RodaTheme.MetalLight;

    public static SolidColorBrush Slate => P[0];
    public static SolidColorBrush SlateDark => P[1];
    public static SolidColorBrush SlateRise => P[2];
    public static SolidColorBrush SlateSel => P[3];
    public static SolidColorBrush Line => P[4];
    public static SolidColorBrush LineSoft => P[5];
    public static SolidColorBrush Amber => P[6];
    public static SolidColorBrush Gold => P[8];
    public static SolidColorBrush WhiteWarm => P[9];
    public static SolidColorBrush Text => P[10];
    public static SolidColorBrush TextDim => P[11];
    public static SolidColorBrush TextFaint => P[12];
    public static SolidColorBrush TextOff => P[13];
    public static SolidColorBrush Good => P[14];
    public static SolidColorBrush Info => P[15];
    public static SolidColorBrush Warn => P[16];
    public static SolidColorBrush Bad => P[17];

    /// <summary>A data partition that is not NTFS.</summary>
    public static SolidColorBrush DataOther => P[18];

    public static readonly Face Ui = new(RodaFonts.Text, RodaFonts.LargeSize, FontWeights.Normal), UiBold = Ui with { Weight = FontWeights.SemiBold },
        Head = new(RodaFonts.Text, RodaFonts.MediumTitleSize, FontWeights.SemiBold), Small = new(RodaFonts.Small, RodaFonts.NoteSize, FontWeights.Normal),
        Credit = new(RodaFonts.Small, RodaFonts.SmallSize, FontWeights.Normal), Mono = new(RodaFonts.Mono, RodaFonts.MediumSize, FontWeights.Normal);

    /// <summary>True when the theme has changed since the last look. The styles have the new colours then.</summary>
    public static bool Changed()
    {
        if (Read() is not { } now || now == Current) return false;
        Current = now;
        Give(Application.Current.Resources);
        return true;
    }

    /// <summary>The colours under the names that Roda's styles (Roda-Look) and Fields.xaml ask for.</summary>
    public static void Give(ResourceDictionary to)
    {
        to["RodaBarText"] = Text;
        to["RodaBarMuted"] = TextDim;
        to["RodaBarLine"] = Line;
        to["RodaBarAmber"] = to["RodaAccent"] = Amber;
        to["RodaBarRise"] = P.Rise;
        to["RodaBarBack"] = P.Bar;
        to["MenuHeaderButtonRaised"] = P.Raised;
        to["MenuHeaderButtonSunken"] = P.Sunken;
        to["SettingsTextBoxBackground"] = IsLight ? Brushes.White : SlateDark;
        to["RodaBarHoverLine"] = LineSoft;
        to["RodaBarPanel"] = Slate;
        to["RodaListChosen"] = SlateSel;
        to["RodaListHover"] = to["SettingsContentBackground"] = SlateRise;
    }

    private static RodaTheme Named(string? saved) => saved?.Trim().ToLowerInvariant() switch
    {
        "light" or "ianitor light" => RodaTheme.Light, "glass" => RodaTheme.Glass, "metal light" => RodaTheme.MetalLight, "metal dark" => RodaTheme.MetalDark, _ => RodaTheme.Dark,
    };

    /// <summary>Null when nothing new can be said.</summary>
    private static RodaTheme? Read()
    {
        if (Environment.GetEnvironmentVariable("IANITOR_THEME") is { Length: > 0 } wanted) return Named(wanted);
        try
        {
            if (!File.Exists(settings)) return WindowIcon.ProgramsAreLight ? RodaTheme.MetalLight : RodaTheme.Dark;
            var written = File.GetLastWriteTimeUtc(settings);
            if (written == readAt) return null;
            // Shared with everything: Roda must always be able to write it.
            using var file = new StreamReader(new FileStream(settings, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            using var d = JsonDocument.Parse(file.ReadToEnd(), new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (d.RootElement.ValueKind != JsonValueKind.Object) return null;
            readAt = written;
            return Named(d.RootElement.TryGetProperty("Theme", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static SolidColorBrush Mix(SolidColorBrush a, SolidColorBrush b, double part)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * part);
        return Palette.Plain(Color.FromRgb(M(a.Color.R, b.Color.R), M(a.Color.G, b.Color.G), M(a.Color.B, b.Color.B)));
    }

    /// <summary>The colour, seen through.</summary>
    public static SolidColorBrush Clear(SolidColorBrush b, byte alpha) => Palette.Plain(Color.FromArgb(alpha, b.Color.R, b.Color.G, b.Color.B));
}
