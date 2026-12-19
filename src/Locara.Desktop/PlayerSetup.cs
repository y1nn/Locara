using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

// Independent entry point. There is no studio startup, updater or project picker.
internal sealed class PlayerSetup : Window
{
    [STAThread]
    public static void Main() => new Application().Run(new PlayerSetup());

    private bool english, refreshing;
    private bool dark = true;
    private readonly string folder = AppContext.BaseDirectory;
    private readonly IReadOnlyList<PlayerManifest> options = [];
    private readonly PlayerIssue? startupIssue;
    private PlayerManifest? Selected => languages.SelectedIndex < 0 ? null : options[languages.SelectedIndex];
    private readonly ComboBox languages = new() { Padding = new Thickness(10, 7, 10, 7), FontSize = 15 };
    private readonly TextBox path = new() { FlowDirection = FlowDirection.LeftToRight,
        TextWrapping = TextWrapping.Wrap, Padding = new Thickness(10), Margin = new Thickness(0, 5, 0, 8) };
    private readonly TextBlock status = Label(), details = Label(), hint = Label(), languageLabel = Label();
    private readonly Button language = ActionButton(), theme = ActionButton(), browse = ActionButton(),
        install = ActionButton(), restore = ActionButton(), retry = ActionButton(), cancel = ActionButton();
    private readonly ProgressBar busy = new() { Height = 4, Margin = new Thickness(0, 8, 0, 8) };
    private CancellationTokenSource? operation, scan;
    private PlayerCheck? result;
    private string? completed;

    private string L(string ar, string en) => english ? en : ar;
    private static TextBlock Label(string text = "", double size = 15) => new()
        { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 7) };
    private static Button ActionButton() => new()
        { Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 4, 8, 4), FontSize = 15 };

    private string LocaleName(string? code)
    {
        if (code == null) return L("غير مسجلة في هذه الحزمة القديمة", "Not recorded in this older package");
        if (code.Length == 0) return L("اللغة الأصلية (الإنجليزية عادةً)", "Original language (usually English)");
        if (!english) return TargetLanguageSlotService.FormatSlotDisplayLabel(code);
        try { return System.Globalization.CultureInfo.GetCultureInfo(code.Replace('_', '-')).EnglishName + " (" + code + ")"; }
        catch (System.Globalization.CultureNotFoundException) { return code; }
    }

    private PlayerSetup()
    {
        Width = 660;
        Height = 670;
        MinHeight = 390;
        MinWidth = 430;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { options = PlayerPackage.ReadOptions(folder); }
        catch (Exception error) when (PlayerInstallation.PackageReadIssue(error) != null)
        {
            startupIssue = PlayerInstallation.PackageReadIssue(error);
        }
        var body = new StackPanel { Margin = new Thickness(24) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        body.Children.Add(new WrapPanel { Children = { language, theme } });
        var title = Label(options.FirstOrDefault()?.Game ?? "Arabic Setup", 26);
        title.FontWeight = FontWeights.SemiBold;
        body.Children.Add(title);
        body.Children.Add(details);
        body.Children.Add(languageLabel);
        body.Children.Add(languages);
        body.Children.Add(hint);
        body.Children.Add(new WrapPanel { Children = { browse, retry, cancel } });
        body.Children.Add(path);
        body.Children.Add(busy);
        status.FontWeight = FontWeights.SemiBold;
        body.Children.Add(new Border { Child = status, Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(36, 44, 170, 155)), Margin = new Thickness(0, 4, 0, 12) });
        install.FontWeight = FontWeights.SemiBold;
        body.Children.Add(new WrapPanel { Children = { install, restore } });
        language.Click += (_, _) => { english = !english; Refresh(); };
        theme.Click += (_, _) => { dark = !dark; Refresh(); };
        languages.SelectionChanged += async (_, _) => { if (!refreshing) await InspectAsync(); };
        path.TextChanged += async (_, _) => await InspectAsync();
        browse.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = browse.Content.ToString()! };
            if (picker.ShowDialog(this) == true) path.Text = picker.FolderName;
        };
        retry.Click += async (_, _) => await InspectAsync();
        install.Click += async (_, _) => await Run(false);
        restore.Click += async (_, _) => await Run(true);
        cancel.Click += (_, _) => { scan?.Cancel(); operation?.Cancel(); };
        Closing += (_, args) =>
        {
            scan?.Cancel();
            if (operation == null) return;
            args.Cancel = true;
            operation.Cancel();
        };
        Refresh();
    }

    private void Refresh()
    {
        Title = L("تثبيت التعريب", "Arabic localization");
        FlowDirection = english ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        Background = dark ? new SolidColorBrush(Color.FromRgb(22, 32, 49)) : Brushes.WhiteSmoke;
        Foreground = dark ? Brushes.WhiteSmoke : Brushes.MidnightBlue;
        language.Content = L("English", "العربية");
        theme.Content = dark ? L("الوضع الفاتح", "Light mode") : L("الوضع الداكن", "Dark mode");
        AutomationProperties.SetName(path, L("مسار مجلد اللعبة", "Game folder path"));
        AutomationProperties.SetName(busy, L("تقدم العملية", "Operation progress"));
        languageLabel.Text = L("اللغة التي سيحلّ محلها التعريب داخل اللعبة", "In-game language to replace with Arabic");
        AutomationProperties.SetName(languages, languageLabel.Text);
        refreshing = true;
        int previous = languages.SelectedIndex;
        languages.ItemsSource = options.Select(m => LocaleName(m.TargetLocale)).ToArray();
        if (options.Count > 0) languages.SelectedIndex = Math.Max(0, previous);
        refreshing = false;
        browse.Content = L("اختيار مجلد اللعبة", "Choose game folder");
        retry.Content = L("إعادة الفحص", "Check again");
        restore.Content = L("إزالة التعريب واستعادة الأصل", "Remove and restore originals");
        cancel.Content = L("إلغاء", "Cancel");
        ShowState();
    }

    private string PlayHint(string? code) => code == null
        ? L("اسأل المترجم عن اللغة المستبدلة في هذه الحزمة القديمة.", "Ask the translator which language this older package replaces.")
        : L($"اختر «{LocaleName(code)}» داخل اللعبة لعرض العربية.", $"Select {LocaleName(code)} in the game to display Arabic.");

    private string Describe(PlayerCheck check)
    {
        string message = check.Issue switch
        {
            PlayerIssue.Ready => L("غير مثبّت. الملفات متوافقة وجاهزة للتثبيت.", "Not installed. Files match and are ready to install."),
            PlayerIssue.GameRunning => L("أغلق اللعبة ثم اضغط إعادة الفحص.", "Close the game and check again."),
            PlayerIssue.LowSpace => L("وفّر مساحة للملفات والنسخ الاحتياطية.", "Free space for game files and backups."),
            PlayerIssue.AlreadyInstalled => L("التعريب مثبّت وتحقّقنا من ملفاته. ", "Installed and verified. ") + PlayHint(check.InstalledLocale),
            PlayerIssue.Unmanaged => L("ملفات التعريب موجودة دون سجل استعادة لهذا الحساب. ", "Translation present without a local recovery record. ") + PlayHint(check.InstalledLocale),
            PlayerIssue.OtherInstalled when check.SwitchFrom != null =>
                L("يمكن تبديل لغة التعريب بعد التأكيد.", "You can switch the translation language after confirming."),
            PlayerIssue.OtherInstalled when check.InstalledLocale != null =>
                L("التعريب مثبّت. ", "Already installed. ") + PlayHint(check.InstalledLocale)
                + L(" استعد الأصل قبل تبديل اللغة.", " Restore before switching languages."),
            PlayerIssue.OtherInstalled => L("سبق تثبيت تعريب آخر أو لغة أخرى هنا. استعد الأصل قبل تبديل اللغة.", "Another translation or language is installed. Restore before switching."),
            PlayerIssue.WrongVersion => L("نسخة اللعبة تختلف عن الحزمة. اطلب حزمة مبنية من نسختك.", "Game files differ. Use a package built for your version."),
            PlayerIssue.MissingFile => L("ملف مطلوب مفقود. اختر مجلد اللعبة الذي يحتوي المسار التالي.", "Missing file. Select the game folder containing this path."),
            PlayerIssue.ExistingPatch => L("توجد ملفات تعريب أخرى أو تثبيت جزئي. استعد الأصل بالأداة التي ثبّتتها أولًا.", "Another patch or partial install exists. Restore it with the original tool first."),
            PlayerIssue.MissingPackage => L("ملفات الحزمة مفقودة. فكّ ضغط الملف ZIP بالكامل ثم افتح المثبّت من المجلد المستخرج.",
                "Package files are missing. Extract the full ZIP and open Setup from the extracted folder."),
            PlayerIssue.AmbiguousOptions => L("خياران للغة يُجريان التغييرات نفسها. اطلب حزمة بخيارات ملفات مختلفة.",
                "Two language options make identical file changes. Ask for a package with distinct options."),
            PlayerIssue.DamagedPackage => L("الحزمة ناقصة أو تالفة. أعد فك الضغط بالكامل.", "Package incomplete or damaged. Extract the full ZIP again."),
            PlayerIssue.ChangedExternally => L("تغيّرت ملفات بعد التثبيت. حُفظت النسخة الاحتياطية ولن نستبدل ملفاتك.", "Files changed since installation. Backups preserved and overwriting blocked."),
            PlayerIssue.NeedsRestore => check.CanRestore
                ? L("التثبيت غير مكتمل. اختر استعادة الأصل.", "Incomplete installation. Restore originals.")
                : L("تعذّر التحقق من سجل الاستعادة. احتفظ بالنسخ الاحتياطية.", "Cannot verify the recovery record. Keep the backups."),
            _ => L("اختر مجلد لعبة منفصلاً عن الحزمة والنسخ الاحتياطية.", "Choose a separate game folder outside setup and backups.")
        };
        return check.Resource.Length == 0 ? message : message + "\n\u200E" + check.Resource;
    }

    private void ShowState()
    {
        bool active = operation != null, checking = scan != null;
        language.IsEnabled = theme.IsEnabled = browse.IsEnabled = !active;
        path.IsReadOnly = active;
        languages.IsEnabled = !active && options.Count > 1;
        retry.IsEnabled = !active && !checking && path.Text.Trim().Length != 0;
        restore.IsEnabled = !active && !checking && result?.CanRestore == true;
        bool canSwitch = result?.SwitchFrom != null;
        install.Content = canSwitch ? L("تبديل لغة التعريب", "Switch translation language")
            : L("تثبيت التعريب", "Install translation");
        install.IsEnabled = !active && !checking && (result?.Issue == PlayerIssue.Ready || canSwitch);
        busy.IsIndeterminate = active || checking;
        busy.Visibility = cancel.Visibility = busy.IsIndeterminate ? Visibility.Visible : Visibility.Collapsed;
        details.Text = Selected is not { } m ? Describe(new(startupIssue ?? PlayerIssue.DamagedPackage))
            : L($"{m.Translations:N0} نص مترجم", $"{m.Translations:N0} translations") + (m.Translator.Length == 0 ? "" : "   ·   " + m.Translator);
        hint.Text = L("أغلق اللعبة واختر مجلدها الرئيسي. تُحفظ النسخ الاحتياطية محليًا لحسابك على Windows.",
            "Close the game and select its main folder. Backups stay on this PC under your Windows account.");
        if (options.Count == 1)
            hint.Text += "\n" + L("تتضمن هذه الحزمة خيار لغة واحدًا فقط.", "This package includes only one language option.");
        if (result?.InstalledLocale is { } installed && Selected is { } selected)
        {
            hint.Text += "\n" + L($"اللغة المثبّتة: {LocaleName(installed)}. اللغة المختارة: {LocaleName(selected.TargetLocale)}.",
                $"Installed language: {LocaleName(installed)}. Selected language: {LocaleName(selected.TargetLocale)}.");
            if (result.Issue != PlayerIssue.AlreadyInstalled && result.Issue != PlayerIssue.Unmanaged)
                hint.Text += "\n" + PlayHint(installed);
        }
        status.Text = checking ? L("جارٍ فحص الملفات وسجل التثبيت…", "Checking files and installation records…")
            : completed ?? (result != null ? Describe(result) : L("اختر مجلد اللعبة لمعرفة حالة التعريب.", "Choose the game folder to check installation status."));
    }

    private async Task InspectAsync()
    {
        scan?.Cancel();
        scan = null;
        result = null;
        completed = null;
        string target = path.Text.Trim();
        if (!Path.IsPathFullyQualified(target)) { ShowState(); return; }
        using var source = new CancellationTokenSource();
        scan = source;
        var selected = Selected;
        ShowState();
        try
        {
            await Task.Delay(320, source.Token);
            var check = await Task.Run(() => new PlayerInstallation(folder, target).Inspect(selected, source.Token), source.Token);
            if (scan == source) result = check;
        }
        catch (Exception error) { if (scan == source) completed = Failure(error); }
        finally { if (scan == source) { scan = null; ShowState(); } }
    }

    private string Failure(Exception error) => error switch
    {
        OperationCanceledException => L("أُلغيت العملية. اضغط إعادة الفحص.", "Cancelled. Check again."),
        PlayerInstallException failure => Describe(new(failure.Issue)),
        InvalidDataException => L("الملف تالف أو المسار غير آمن.", "Damaged file or unsafe path."),
        UnauthorizedAccessException => L("تحقق من صلاحيات المجلد.", "Check folder permissions."),
        _ => L("تعذّرت العملية. أغلق اللعبة وتحقق من الملفات والمساحة ثم أعد الفحص.",
            "Could not finish. Close the game, check files and space, then check again.")
    };

    private async Task Run(bool remove)
    {
        string target = path.Text.Trim();
        var selected = Selected;
        if (remove && MessageBox.Show(this, L("استعادة ملفات اللعبة الأصلية في هذا المجلد؟", "Restore original files in this folder?") + "\n" + target,
            Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var switchFrom = remove ? null : result?.SwitchFrom;
        if (switchFrom != null && MessageBox.Show(this,
            L($"تبديل التعريب من «{LocaleName(switchFrom.TargetLocale)}» إلى «{LocaleName(selected?.TargetLocale)}»؟",
                $"Switch the translation from {LocaleName(switchFrom.TargetLocale)} to {LocaleName(selected?.TargetLocale)}?")
            + "\n" + target, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        using var source = new CancellationTokenSource();
        operation = source;
        completed = remove ? L("جارٍ استعادة الأصل…", "Restoring originals…") : L("جارٍ التحقق والتثبيت…", "Verifying and installing…");
        ShowState();
        try
        {
            var after = await Task.Run(() =>
            {
                var player = new PlayerInstallation(folder, target);
                if (remove) player.Restore(source.Token);
                else if (switchFrom != null) player.Switch(selected!, switchFrom, source.Token);
                else player.Install(selected!, source.Token);
                return player.Inspect(selected);
            });
            result = after;
            completed = remove ? L("اكتملت الاستعادة. ", "Restore complete. ") + Describe(after)
                : after.Issue == PlayerIssue.AlreadyInstalled
                    ? (switchFrom == null
                        ? L("تم تثبيت التعريب والتحقق من الملفات. ", "Translation installed and files verified. ")
                        : L("تم تبديل لغة التعريب والتحقق من الملفات. ", "Translation language switched and files verified. "))
                        + PlayHint(after.InstalledLocale)
                    : Describe(after);
        }
        catch (Exception error)
        {
            completed = Failure(error);
            result = null;
            try { result = await Task.Run(() => new PlayerInstallation(folder, target).Inspect(selected)); }
            catch (Exception inspectionError) { completed += "\n" + Failure(inspectionError); }
        }
        finally { operation = null; ShowState(); }
        MessageBox.Show(this, status.Text, Title, MessageBoxButton.OK,
            result?.Issue == (remove ? PlayerIssue.Ready : PlayerIssue.AlreadyInstalled) ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
