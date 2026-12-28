using System.Globalization;

namespace Locara.Desktop;

internal readonly record struct TitleBarColors(string Caption, string Text, string Border);

internal static class ThemePalette
{
    public static IReadOnlyList<(string Key, string Hex)> Dark { get; } =
    [
        ("BgCanvas", "#101520"),
        ("BgSidebar", "#121927"),
        ("BgSurface", "#192233"),
        ("BgSubtle", "#202C3E"),
        ("BgElevated", "#253349"),
        ("BgHover", "#33465E"),
        ("NavActiveBg", "#203F47"),
        ("NavHoverBg", "#253349"),
        ("MenuBg", "#1C2739"),
        ("MenuBorder", "#43556D"),
        ("MenuHoverBg", "#2F4259"),
        ("MenuSelectedBg", "#204147"),
        ("BgInput", "#111B2B"),
        ("BorderSubtle", "#324158"),
        ("CardBorder", "#324158"),
        ("BorderStrong", "#586B85"),
        ("TextPrimary", "#F1F6FC"),
        ("Ink", "#F1F6FC"),
        ("TextSecondary", "#C2CEDF"),
        ("TextMuted", "#A5B5CA"),
        ("Accent", "#64E1CB"),
        ("AccentHover", "#91F1DD"),
        ("AccentSoft", "#183C43"),
        ("AccentIndicator", "#76E7D6"),
        ("OnAccent", "#062D2F"),
        ("SuccessFg", "#99D8BB"),
        ("SuccessBg", "#1A3D38"),
        ("WarningFg", "#E9C47D"),
        ("WarningBg", "#3B3428"),
        ("Danger", "#BA4B56"),
        ("DangerFg", "#F69C9C"),
        ("DangerBg", "#402A31"),
        ("InfoFg", "#ADBAF5"),
        ("InfoBg", "#2D3247"),
        ("FocusRing", "#9FCFFF"),
        ("HudBg", "#111218"),
        ("HudBorder", "#343542"),
        ("HudText", "#F1F6FC"),
        ("HudTitle", "#F6C86E"),
        ("HudSubtle", "#AEA8B5"),
    ];

    public static IReadOnlyList<(string Key, string Hex)> Light { get; } =
    [
        ("BgCanvas", "#F2F6FB"),
        ("BgSidebar", "#E9F1F8"),
        ("BgSurface", "#FFFFFF"),
        ("BgSubtle", "#F1F6FA"),
        ("BgElevated", "#E6EDF5"),
        ("BgHover", "#DAE6F0"),
        ("NavActiveBg", "#FFFFFF"),
        ("NavHoverBg", "#E4EEF6"),
        ("MenuBg", "#FFFFFF"),
        ("MenuBorder", "#C3CFDD"),
        ("MenuHoverBg", "#E8F2FA"),
        ("MenuSelectedBg", "#CDEFE9"),
        ("BgInput", "#FBFDFF"),
        ("BorderSubtle", "#D2DFE9"),
        ("CardBorder", "#D2DFE9"),
        ("BorderStrong", "#95A9BC"),
        ("TextPrimary", "#16253A"),
        ("Ink", "#16253A"),
        ("TextSecondary", "#445672"),
        ("TextMuted", "#556783"),
        ("Accent", "#006E65"),
        ("AccentHover", "#00554E"),
        ("AccentSoft", "#D7F4EE"),
        ("AccentIndicator", "#006D64"),
        ("OnAccent", "#FFFFFF"),
        ("SuccessFg", "#326B50"),
        ("SuccessBg", "#DEEEE3"),
        ("WarningFg", "#845D23"),
        ("WarningBg", "#F5E8CA"),
        ("Danger", "#B34248"),
        ("DangerFg", "#9B333D"),
        ("DangerBg", "#F7DEDD"),
        ("InfoFg", "#465D9B"),
        ("InfoBg", "#E2E6F5"),
        ("FocusRing", "#1B5AA6"),
        ("HudBg", "#101520"),
        ("HudBorder", "#3A3A47"),
        ("HudText", "#F1F6FC"),
        ("HudTitle", "#F6C86E"),
        ("HudSubtle", "#C2CEDF"),
    ];

    public static IReadOnlyList<(string Key, string Hex)> For(bool dark) => dark ? Dark : Light;

    public static TitleBarColors TitleBarFor(bool dark) => dark
        ? new("#121927", "#F1F6FC", "#324158")
        : new("#E9F1F8", "#16253A", "#D2DFE9");

    public static (byte R, byte G, byte B) ParseHex(string hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length != 7 || hex[0] != '#')
            throw new FormatException($"Expected #RRGGBB color, got '{hex}'.");
        byte r = byte.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte g = byte.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte b = byte.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return (r, g, b);
    }

    public static double ContrastRatio(string foregroundHex, string backgroundHex)
    {
        double l1 = RelativeLuminance(foregroundHex);
        double l2 = RelativeLuminance(backgroundHex);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        var (r, g, b) = ParseHex(hex);
        return (0.2126 * Linearize(r)) + (0.7152 * Linearize(g)) + (0.0722 * Linearize(b));
    }

    private static double Linearize(byte channel)
    {
        double s = channel / 255.0;
        return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
