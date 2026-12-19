using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Locara.Core;
using Microsoft.Win32;
using Microsoft.Data.Sqlite;

namespace Locara.Desktop;

public partial class MainWindow
{
    private static string CustomFontsDir => Path.Combine(UserData, "fonts");
    private static string FontPreviewCacheDir => Path.Combine(UserData, "font-preview-cache");
    private bool loadingDisplayFont;
    private FontFamily? activePreviewFontFamily;

    private const string DefaultFontSpecimen = "هل أنت مستعد لبدء الرحلة؟ تأكد من تجهيز معداتك قبل عبور البوابة الشمالية (100%).";
    private int fontSampleRequest;

    private async void FontPreviewVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) await RefreshFontPreviewSampleAsync();
    }

    private async Task RefreshFontPreviewSampleAsync()
    {
        int request = ++fontSampleRequest;
        FontPreviewBody.Text = DefaultFontSpecimen;
        if (projectPath is not { } path) return;
        try
        {
            string? sample = await Task.Run(() =>
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(path, "project.db"),
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false
                }.ToString());
                connection.Open();
                using var query = connection.CreateCommand();
                query.CommandText = """
                    SELECT target FROM units
                    WHERE active = 1 AND status IN ('approved', 'translated', 'imported')
                      AND target GLOB '*[ء-ي]*'
                    LIMIT 1
                    """;
                return query.ExecuteScalar() as string;
            });
            if (request == fontSampleRequest && projectPath == path && sample != null)
                FontPreviewBody.Text = sample;
        }
        catch (SqliteException)
        {
            // The specimen remains available if the project is temporarily unreadable.
        }
    }

    private static ArabicFontChoice DisplayFont(ArabicFontChoice font) => English ? font with
    {
        DisplayName = font.IsCustom ? Path.GetFileNameWithoutExtension(font.FilePath) ?? font.DisplayName
            : font.DisplayName.Split(" — ")[0] + (font.Id == ArabicFontCatalog.DefaultFontId ? " (default)" : ""),
        Category = font.IsCustom ? "Custom" : font.ResourceName != null ? "Built-in" : "Windows"
    } : font;

    private static string FontStatus(FontCompatibility result) => !English ? result.Summary :
        !result.IsValidFont ? "Invalid TrueType or OpenType font." :
        (result.FullyCompatible ? "Compatible" : "Limited support") + $" · {result.PresentationFormsCount}/141 Arabic forms";

    private void LoadDisplayFontSelector(string? savedFontId, string? savedUnityWrap = null, string? savedUnityScale = null, string? savedUnityShaping = null, string? savedUnityContrast = null)
    {
        loadingDisplayFont = true;
        try
        {
            var all = ArabicFontCatalog.All(CustomFontsDir).Select(DisplayFont).ToList();
            DisplayFontSelector.ItemsSource = all;
            var chosen = ArabicFontCatalog.Resolve(savedFontId, CustomFontsDir);
            DisplayFontSelector.SelectedItem = all.FirstOrDefault(f => f.Id.Equals(chosen.Id, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault();
            if (DisplayFontSelector.SelectedItem is ArabicFontChoice selected)
                UpdateFontPreview(selected);

            if (savedUnityWrap != null || savedUnityScale != null || savedUnityShaping != null || savedUnityContrast != null)
                LoadUnityArabicDisplayControls(savedUnityWrap, savedUnityScale, savedUnityShaping, savedUnityContrast);
        }
        finally { loadingDisplayFont = false; }
    }

    private void LoadUnityArabicDisplayControls(string? savedUnityWrap, string? savedUnityScale, string? savedUnityShaping, string? savedUnityContrast = null)
    {
        var opts = UnityArabicDisplayOptions.Parse(savedUnityWrap, savedUnityScale, savedUnityShaping, savedUnityContrast);
        string wrapTag = opts.WrapMode;
        UnityWrapModeSelector.SelectedItem = UnityWrapModeSelector.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag?.ToString(), wrapTag, StringComparison.OrdinalIgnoreCase))
            ?? UnityWrapModeSelector.Items.OfType<ComboBoxItem>().FirstOrDefault();

        string scaleTag = opts.FontScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        UnityFontScaleSelector.SelectedItem = UnityFontScaleSelector.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag?.ToString(), scaleTag, StringComparison.OrdinalIgnoreCase))
            ?? UnityFontScaleSelector.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(i => string.Equals(i.Tag?.ToString(), "0.80", StringComparison.OrdinalIgnoreCase));

        UnityArabicShapingToggle.IsChecked = opts.ShapeArabic;
        if (UnityContrastBoostToggle != null) UnityContrastBoostToggle.IsChecked = opts.ContrastBoost;
        UnityWrapModeSelector.IsEnabled = opts.ShapeArabic;
    }

    private void SelectUnityArabicSettings(object sender, RoutedEventArgs e)
    {
        if (loadingDisplayFont || projectPath == null) return;
        string wrap = (UnityWrapModeSelector.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "auto";
        string scale = (UnityFontScaleSelector.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "0.80";
        bool shape = UnityArabicShapingToggle.IsChecked != false;
        bool contrast = UnityContrastBoostToggle?.IsChecked == true;
        UnityWrapModeSelector.IsEnabled = shape;
        try
        {
            var opts = UnityArabicDisplayOptions.Parse(wrap, scale, shape ? "1" : "0", contrast ? "1" : "0");
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).SaveUnityDisplayOptions(opts);
            string contrastLabel = opts.ContrastBoost ? StudioStrings.L(" · تباين معزّز", " · Enhanced contrast") : "";
            Notify((StudioStrings.English ? $"Saved Unity Arabic display settings (wrap {opts.WrapMode} · size {opts.ScaleLabel}{contrastLabel})." : $"تم حفظ إعدادات العرض العربي لـ Unity (الالتفاف: {opts.WrapLabel} · الحجم: {opts.ScaleLabel}{contrastLabel})."), NoticeKind.Success);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void SelectDisplayFont(object sender, SelectionChangedEventArgs e)
    {
        if (loadingDisplayFont || DisplayFontSelector.SelectedItem is not ArabicFontChoice chosen) return;
        UpdateFontPreview(chosen);
        if (projectPath == null) return;
        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).DisplayFont = chosen.Id;
            Notify((StudioStrings.English ? $"Selected {chosen.DisplayName}. The font will apply to trials and builds." : $"تم اختيار الخط «{chosen.DisplayName}» — سيُطبّق تلقائياً عند التجربة أو بناء الحزمة."));
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void AddCustomFont(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = StudioStrings.L("اختر ملف خط عربي (.ttf أو .otf)", "Select an Arabic font (.ttf or .otf)"),
            Filter = StudioStrings.L("ملفات الخطوط (*.ttf;*.otf)|*.ttf;*.otf", "Fonts (*.ttf;*.otf)|*.ttf;*.otf")
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            byte[] bytes = File.ReadAllBytes(dialog.FileName);
            var compat = ArabicFontCatalog.Inspect(bytes);
            if (!compat.IsValidFont)
            {
                MessageBox.Show(this, FontStatus(compat), StudioStrings.L("ملف خط غير صالح", "Invalid font file"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!compat.FullyCompatible)
            {
                string warning = FontStatus(compat) + StudioStrings.L("\n\nهل تريد إضافته على أي حال؟ (يفضّل اختيار خط يدعم 115+ شكلاً عربياً حتى لا تختفي أي حروف داخل اللعبة.)", "\n\nAdd it anyway? A font with full Arabic coverage is recommended.");
                if (MessageBox.Show(this, warning, StudioStrings.L("فحص توافق الخط العربي", "Arabic font compatibility"), MessageBoxButton.YesNo,
                    MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
            }

            Directory.CreateDirectory(CustomFontsDir);
            string fileName = Path.GetFileName(dialog.FileName);
            string destination = Path.Combine(CustomFontsDir, fileName);
            File.Copy(dialog.FileName, destination, overwrite: true);

            string newId = "custom:" + fileName;
            if (projectPath != null)
            {
                using var project = new ProjectStore(projectPath);
                new ProjectSettings(project).DisplayFont = newId;
            }
            LoadDisplayFontSelector(newId);
            Notify((StudioStrings.English ? $"Added {Path.GetFileNameWithoutExtension(fileName)} to your project fonts." : $"أُضيف الخط الخاص «{Path.GetFileNameWithoutExtension(fileName)}» وحُفظ لمشاريعك."), NoticeKind.Success);
        }
        catch (Exception error)
        {
            Notify(StudioStrings.L("تعذّرت إضافة الخط. ", "Cannot add font. ") + StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void DeleteCustomFont(object sender, RoutedEventArgs e)
    {
        if (DisplayFontSelector.SelectedItem is not ArabicFontChoice { IsCustom: true } chosen || string.IsNullOrEmpty(chosen.FilePath))
            return;
        if (MessageBox.Show(this, (StudioStrings.English ? $"Remove {chosen.DisplayName} from your font library?" : $"هل تريد حذف الخط الخاص «{chosen.DisplayName}» من مكتبتك؟"),
            StudioStrings.L("حذف خط خاص", "Delete custom font"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            if (File.Exists(chosen.FilePath)) File.Delete(chosen.FilePath);
            if (projectPath != null)
            {
                using var project = new ProjectStore(projectPath);
                new ProjectSettings(project).DisplayFont = ArabicFontCatalog.DefaultFontId;
            }
            LoadDisplayFontSelector(ArabicFontCatalog.DefaultFontId);
            Notify(StudioStrings.L("حُذف الخط الخاص وأُعيد الخط الافتراضي.", "Deleted custom font and restored the default."));
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void UpdateFontPreview(ArabicFontChoice choice)
    {
        DeleteCustomFontButton.IsEnabled = choice.IsCustom;
        try
        {
            byte[] bytes = ArabicFontCatalog.LoadBytes(choice);
            var compat = ArabicFontCatalog.Inspect(bytes);
            FontCompatibilityStatus.Text = $"[{choice.Category}]  {FontStatus(compat)}";
            FontCompatibilityStatus.SetResourceReference(TextBlock.ForegroundProperty, compat.FullyCompatible ? "SuccessFg" : "WarningFg");

            string previewPath = FontPreviewCacheHelper.ResolveIsolatedCachePath(FontPreviewCacheDir, bytes, choice.FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);
            if (!File.Exists(previewPath) || new FileInfo(previewPath).Length != bytes.Length)
                File.WriteAllBytes(previewPath, bytes);

            FontFamily? family = TryLoadWpfFontFamily(previewPath, choice.FontFamilyName);
            if (family != null)
            {
                var typeface = family.FamilyTypefaces.FirstOrDefault();
                FontWeight weight = typeface?.Weight ?? FontWeights.Normal;
                FontStyle style = typeface?.Style ?? FontStyles.Normal;
                FontPreviewTitle.FontFamily = family;
                FontPreviewTitle.FontWeight = weight;
                FontPreviewTitle.FontStyle = style;
                FontPreviewBody.FontFamily = family;
                FontPreviewBody.FontWeight = weight;
                FontPreviewBody.FontStyle = style;
                FontPreviewMenu.FontFamily = family;
                FontPreviewMenu.FontWeight = weight;
                FontPreviewMenu.FontStyle = style;
                activePreviewFontFamily = family;
            }
        }
        catch (Exception error)
        {
            FontCompatibilityStatus.Text = StudioStrings.L("تعذّرت معاينة الخط: ", "Cannot preview font. ") + StudioStrings.Error(error);
            FontCompatibilityStatus.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        RefreshEditorLivePreview();
    }

    private static FontFamily? TryLoadWpfFontFamily(string fontFilePath, string fallbackFamilyName)
    {
        try
        {
            string? dir = Path.GetDirectoryName(fontFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                string normalizedDir = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var dirUri = new Uri(normalizedDir, UriKind.Absolute);
                var families = Fonts.GetFontFamilies(dirUri);
                var first = families.FirstOrDefault();
                if (first != null) return first;
            }
        }
        catch { }
        return string.IsNullOrWhiteSpace(fallbackFamilyName) ? null : new FontFamily(fallbackFamilyName);
    }
}
