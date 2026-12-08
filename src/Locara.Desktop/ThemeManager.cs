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
                SetBrush(res, "BgCanvas", "#171820");
                SetBrush(res, "BgSidebar", "#13141B");
                SetBrush(res, "BgSurface", "#20212B");
                SetBrush(res, "BgSubtle", "#23242F");
                SetBrush(res, "BgElevated", "#2B2C39");
                SetBrush(res, "BgHover", "#383948");
                SetBrush(res, "NavActiveBg", "#2E3040");
                SetBrush(res, "NavHoverBg", "#292A35");
                SetBrush(res, "MenuBg", "#252633");
                SetBrush(res, "MenuBorder", "#484756");
                SetBrush(res, "MenuHoverBg", "#333546");
                SetBrush(res, "MenuSelectedBg", "#413138");
                SetBrush(res, "BgInput", "#191A23");
                SetBrush(res, "BorderSubtle", "#363640");
                SetBrush(res, "CardBorder", "#363640");
                SetBrush(res, "BorderStrong", "#494855");
                SetBrush(res, "TextPrimary", "#F7F3ED");
                SetBrush(res, "Ink", "#F7F3ED");
                SetBrush(res, "TextSecondary", "#C0BAC5");
                SetBrush(res, "TextMuted", "#A29BA8");

                SetBrush(res, "Accent", "#F3B58F");
                SetBrush(res, "AccentHover", "#FFCAA7");
                SetBrush(res, "AccentSoft", "#403035");
                SetBrush(res, "AccentIndicator", "#F5BA95");
                SetBrush(res, "OnAccent", "#2D1E21");

                SetBrush(res, "SuccessFg", "#99D8BB");
                SetBrush(res, "SuccessBg", "#263A33");
                SetBrush(res, "WarningFg", "#E9C47D");
                SetBrush(res, "WarningBg", "#3B3428");
                SetBrush(res, "Danger", "#BA4B56");
                SetBrush(res, "DangerFg", "#F69C9C");
                SetBrush(res, "DangerBg", "#402A31");
                SetBrush(res, "InfoFg", "#ADBAF5");
                SetBrush(res, "InfoBg", "#2D3247");
                SetBrush(res, "FocusRing", "#C9B5FF");
                SetBrush(res, "HudBg", "#111218");
                SetBrush(res, "HudBorder", "#343542");
                SetBrush(res, "HudText", "#F7F3ED");
                SetBrush(res, "HudTitle", "#F6C86E");
                SetBrush(res, "HudSubtle", "#AEA8B5");
            }
            else
            {
                SetBrush(res, "BgCanvas", "#F4F0E9");
                SetBrush(res, "BgSidebar", "#EFEAE2");
                SetBrush(res, "BgSurface", "#FFFDF9");
                SetBrush(res, "BgSubtle", "#F6F2EE");
                SetBrush(res, "BgElevated", "#EBE5E1");
                SetBrush(res, "BgHover", "#E3DBD6");
                SetBrush(res, "NavActiveBg", "#FFFDF9");
                SetBrush(res, "NavHoverBg", "#EFEAE5");
                SetBrush(res, "MenuBg", "#FFFDF9");
                SetBrush(res, "MenuBorder", "#CFC5BE");
                SetBrush(res, "MenuHoverBg", "#F3ECE6");
                SetBrush(res, "MenuSelectedBg", "#F6E2D5");
                SetBrush(res, "BgInput", "#FFFEF9");
                SetBrush(res, "BorderSubtle", "#DAD3CF");
                SetBrush(res, "CardBorder", "#DAD3CF");
                SetBrush(res, "BorderStrong", "#BDB2B1");
                SetBrush(res, "TextPrimary", "#2B252E");
                SetBrush(res, "Ink", "#2B252E");
                SetBrush(res, "TextSecondary", "#584F5A");
                SetBrush(res, "TextMuted", "#6D6371");

                SetBrush(res, "Accent", "#974A35");
                SetBrush(res, "AccentHover", "#7B3627");
                SetBrush(res, "AccentSoft", "#F4DED1");
                SetBrush(res, "AccentIndicator", "#8C402D");
                SetBrush(res, "OnAccent", "#FFFAF4");

                SetBrush(res, "SuccessFg", "#326B50");
                SetBrush(res, "SuccessBg", "#DEEEE3");
                SetBrush(res, "WarningFg", "#845D23");
                SetBrush(res, "WarningBg", "#F5E8CA");
                SetBrush(res, "Danger", "#B34248");
                SetBrush(res, "DangerFg", "#9B333D");
                SetBrush(res, "DangerBg", "#F7DEDD");
                SetBrush(res, "InfoFg", "#465D9B");
                SetBrush(res, "InfoBg", "#E2E6F5");
                SetBrush(res, "FocusRing", "#563B88");
                SetBrush(res, "HudBg", "#171820");
                SetBrush(res, "HudBorder", "#3A3A47");
                SetBrush(res, "HudText", "#F7F3ED");
                SetBrush(res, "HudTitle", "#F6C86E");
                SetBrush(res, "HudSubtle", "#C0BAC5");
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

            int captionColor = ToColorRef(dark ? "#13141B" : "#EFEAE2");
            int textColor = ToColorRef(dark ? "#F7F3ED" : "#2B252E");
            int borderColor = ToColorRef(dark ? "#363640" : "#DAD3CF");
            _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, 36, ref textColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
