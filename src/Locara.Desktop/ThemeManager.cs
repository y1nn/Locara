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
            foreach (var (key, hex) in ThemePalette.For(dark))
                SetBrush(res, key, hex);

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

            var titleBar = ThemePalette.TitleBarFor(dark);
            int captionColor = ToColorRef(titleBar.Caption);
            int textColor = ToColorRef(titleBar.Text);
            int borderColor = ToColorRef(titleBar.Border);
            _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, 36, ref textColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, 34, ref borderColor, sizeof(int));
        }
        catch { }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
