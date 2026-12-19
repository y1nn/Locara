using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Locara.Core;

namespace Locara.Desktop;

internal static class ThemeManager
{
    private static readonly string ThemeSettingPath = Path.Combine(LocaraPaths.UserDataDirectory, "ui-theme.txt");
    private static readonly string UiFontsDir = Path.Combine(LocaraPaths.UserDataDirectory, "ui-fonts");
    private static readonly HashSet<Window> AttachedWindows = [];

    public static bool IsDark { get; private set; } = true;
    public static event Action<bool>? ThemeChanged;

    public static void Initialize()
    {
        EnsureUiFont();
        bool preferDark = true;
        try
        {
            if (File.Exists(ThemeSettingPath))
            {
                string raw = File.ReadAllText(ThemeSettingPath).Trim();
                if (raw.Equals("light", StringComparison.OrdinalIgnoreCase))
                    preferDark = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        ApplyTheme(preferDark, persist: false);
    }

    public static void ToggleTheme() => ApplyTheme(!IsDark, persist: true);

    public static void ApplyTheme(bool dark, bool persist = true)
    {
        IsDark = dark;
        var res = Application.Current?.Resources;
        if (res != null)
        {
            if (dark)
            {
                SetBrush(res, "BgCanvas", "#101520");
                SetBrush(res, "BgSidebar", "#121927");
                SetBrush(res, "BgSurface", "#192233");
                SetBrush(res, "BgSubtle", "#202C3E");
                SetBrush(res, "BgElevated", "#253349");
                SetBrush(res, "BgHover", "#33465E");
                SetBrush(res, "NavActiveBg", "#203F47");
                SetBrush(res, "NavHoverBg", "#253349");
                SetBrush(res, "MenuBg", "#1C2739");
                SetBrush(res, "MenuBorder", "#43556D");
                SetBrush(res, "MenuHoverBg", "#2F4259");
                SetBrush(res, "MenuSelectedBg", "#204147");
                SetBrush(res, "BgInput", "#111B2B");
                SetBrush(res, "BorderSubtle", "#324158");
                SetBrush(res, "CardBorder", "#324158");
                SetBrush(res, "BorderStrong", "#586B85");
                SetBrush(res, "TextPrimary", "#F1F6FC");
                SetBrush(res, "Ink", "#F1F6FC");
                SetBrush(res, "TextSecondary", "#C2CEDF");
                SetBrush(res, "TextMuted", "#A5B5CA");

                SetBrush(res, "Accent", "#64E1CB");
                SetBrush(res, "AccentHover", "#91F1DD");
                SetBrush(res, "AccentSoft", "#183C43");
                SetBrush(res, "AccentIndicator", "#76E7D6");
                SetBrush(res, "OnAccent", "#062D2F");

                SetBrush(res, "SuccessFg", "#99D8BB");
                SetBrush(res, "SuccessBg", "#1A3D38");
                SetBrush(res, "WarningFg", "#E9C47D");
                SetBrush(res, "WarningBg", "#3B3428");
                SetBrush(res, "Danger", "#BA4B56");
                SetBrush(res, "DangerFg", "#F69C9C");
                SetBrush(res, "DangerBg", "#402A31");
                SetBrush(res, "InfoFg", "#ADBAF5");
                SetBrush(res, "InfoBg", "#2D3247");
                SetBrush(res, "FocusRing", "#9FCFFF");
                SetBrush(res, "HudBg", "#111218");
                SetBrush(res, "HudBorder", "#343542");
                SetBrush(res, "HudText", "#F1F6FC");
                SetBrush(res, "HudTitle", "#F6C86E");
                SetBrush(res, "HudSubtle", "#AEA8B5");
            }
            else
            {
                SetBrush(res, "BgCanvas", "#F2F6FB");
                SetBrush(res, "BgSidebar", "#E9F1F8");
                SetBrush(res, "BgSurface", "#FFFFFF");
                SetBrush(res, "BgSubtle", "#F1F6FA");
                SetBrush(res, "BgElevated", "#E6EDF5");
                SetBrush(res, "BgHover", "#DAE6F0");
                SetBrush(res, "NavActiveBg", "#FFFFFF");
                SetBrush(res, "NavHoverBg", "#E4EEF6");
                SetBrush(res, "MenuBg", "#FFFFFF");
                SetBrush(res, "MenuBorder", "#C3CFDD");
                SetBrush(res, "MenuHoverBg", "#E8F2FA");
                SetBrush(res, "MenuSelectedBg", "#CDEFE9");
                SetBrush(res, "BgInput", "#FBFDFF");
                SetBrush(res, "BorderSubtle", "#D2DFE9");
                SetBrush(res, "CardBorder", "#D2DFE9");
                SetBrush(res, "BorderStrong", "#95A9BC");
                SetBrush(res, "TextPrimary", "#16253A");
                SetBrush(res, "Ink", "#16253A");
                SetBrush(res, "TextSecondary", "#445672");
                SetBrush(res, "TextMuted", "#556783");

                SetBrush(res, "Accent", "#006E65");
                SetBrush(res, "AccentHover", "#00554E");
                SetBrush(res, "AccentSoft", "#D7F4EE");
                SetBrush(res, "AccentIndicator", "#006D64");
                SetBrush(res, "OnAccent", "#FFFFFF");

                SetBrush(res, "SuccessFg", "#326B50");
                SetBrush(res, "SuccessBg", "#DEEEE3");
                SetBrush(res, "WarningFg", "#845D23");
                SetBrush(res, "WarningBg", "#F5E8CA");
                SetBrush(res, "Danger", "#B34248");
                SetBrush(res, "DangerFg", "#9B333D");
                SetBrush(res, "DangerBg", "#F7DEDD");
                SetBrush(res, "InfoFg", "#465D9B");
                SetBrush(res, "InfoBg", "#E2E6F5");
                SetBrush(res, "FocusRing", "#1B5AA6");
                SetBrush(res, "HudBg", "#101520");
                SetBrush(res, "HudBorder", "#3A3A47");
                SetBrush(res, "HudText", "#F1F6FC");
                SetBrush(res, "HudTitle", "#F6C86E");
                SetBrush(res, "HudSubtle", "#C2CEDF");
            }

            // Override SystemColors inside App resources so native popups/menus never render white-on-white
            res[SystemColors.WindowBrushKey] = res["MenuBg"];
            res[SystemColors.ControlBrushKey] = res["BgSurface"];
            res[SystemColors.WindowTextBrushKey] = res["TextPrimary"];
            res[SystemColors.ControlTextBrushKey] = res["TextPrimary"];
            res[SystemColors.HighlightBrushKey] = res["MenuSelectedBg"];
            res[SystemColors.HighlightTextBrushKey] = res["TextPrimary"];
            res[SystemColors.InactiveSelectionHighlightBrushKey] = res["MenuHoverBg"];
            res[SystemColors.InactiveSelectionHighlightTextBrushKey] = res["TextPrimary"];
        }

        if (persist)
        {
            try
            {
                Directory.CreateDirectory(LocaraPaths.UserDataDirectory);
                File.WriteAllText(ThemeSettingPath, dark ? "dark" : "light");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        foreach (var win in AttachedWindows.ToArray())
            ApplyTitleBarTheme(win, dark);

        ThemeChanged?.Invoke(dark);
    }

    public static void AttachWindow(Window window)
    {
        window.SetResourceReference(ControlBackgroundProperty, "BgCanvas");
        window.SetResourceReference(ControlForegroundProperty, "TextPrimary");
        if (Application.Current?.Resources["StudioFont"] is FontFamily studioFont)
            window.FontFamily = studioFont;

        if (window.Icon == null && Application.Current?.MainWindow?.Icon is { } icon)
            window.Icon = icon;

        if (AttachedWindows.Add(window))
        {
            window.SourceInitialized += (_, _) => ApplyTitleBarTheme(window, IsDark);
            window.Closed += (_, _) => AttachedWindows.Remove(window);
        }
        ApplyTitleBarTheme(window, IsDark);
    }

    private static readonly DependencyProperty ControlBackgroundProperty = System.Windows.Controls.Control.BackgroundProperty;
    private static readonly DependencyProperty ControlForegroundProperty = System.Windows.Controls.Control.ForegroundProperty;

    private static void EnsureUiFont()
    {
        var res = Application.Current?.Resources;
        if (res == null) return;
        try
        {
            Directory.CreateDirectory(UiFontsDir);
            ExtractBuiltInFont("builtin:ibm-plex-medium", "IBMPlexSansArabic-Medium.ttf");
            ExtractBuiltInFont("builtin:ibm-plex-bold", "IBMPlexSansArabic-Bold.ttf");

            string dirWithSlash = UiFontsDir.EndsWith(Path.DirectorySeparatorChar)
                ? UiFontsDir
                : UiFontsDir + Path.DirectorySeparatorChar;
            var baseUri = new Uri(dirWithSlash, UriKind.Absolute);
            var family = new FontFamily(baseUri, "./#IBM Plex Sans Arabic, Segoe UI");
            res["StudioFont"] = family;
        }
        catch
        {
            res["StudioFont"] = new FontFamily("Segoe UI");
        }
    }

    private static void ExtractBuiltInFont(string fontId, string fileName)
    {
        var choice = ArabicFontCatalog.BuiltInFonts.FirstOrDefault(f => f.Id == fontId);
        if (choice == null) return;
        string dest = Path.Combine(UiFontsDir, fileName);
        byte[] bytes = ArabicFontCatalog.LoadBytes(choice);
        if (!File.Exists(dest) || new FileInfo(dest).Length != bytes.Length)
            File.WriteAllBytes(dest, bytes);
    }

    private static void SetBrush(ResourceDictionary dict, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        dict[key] = brush;
    }

    private static int ToColorRef(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        return c.R | (c.G << 8) | (c.B << 16);
    }

    private static void ApplyTitleBarTheme(Window window, bool dark)
    {
        if (SystemParameters.HighContrast) return;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int roundedCorners = 2; // DWMWCP_ROUND; Windows suppresses rounding when maximized.
            _ = DwmSetWindowAttribute(hwnd, 33, ref roundedCorners, sizeof(int));
            int useDark = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, 20, ref useDark, sizeof(int));

            int captionColor = ToColorRef(dark ? "#121927" : "#E9F1F8");
            int textColor = ToColorRef(dark ? "#F1F6FC" : "#16253A");
            int borderColor = ToColorRef(dark ? "#324158" : "#D2DFE9");
            _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, 36, ref textColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
