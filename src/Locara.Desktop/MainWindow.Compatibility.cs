using System.IO;
using System.Text.Json;
using System.Windows;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private CancellationTokenSource? binaryScan;
    private (string Path, string Destination, string Engine)? scannedGame;
    private bool confirmingCompatibility;
    private DateTime lastCompatibilityCheck;

    private string[] OtherRoots() => RecentProjects.Items.OfType<RecentProject>()
        .Select(p => p.Summary.Source).Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();

    private void ClearCompatibility()
    {
        binaryScan?.Cancel();
        scannedGame = null;
        if (ExecutableWarning != null) ExecutableWarning.Visibility = Visibility.Collapsed;
        if (CompatibilitySummary != null) CompatibilitySummary.Text = "";
    }

    private static UnrealReport? InspectGame(string path, string[] roots, CancellationToken token)
    {
        using var store = new ProjectStore(path);
        var report = UnrealCompatibility.Read(store, token, otherRoots: roots);
        token.ThrowIfCancellationRequested();
        if (report != null) UnrealCompatibility.RecordInitial(store, report);
        return report;
    }

    private async void RefreshCompatibility(string path, string destination, string engine)
    {
        if (scannedGame == (path, destination, engine) && (binaryScan != null ||
            DateTime.UtcNow - lastCompatibilityCheck < TimeSpan.FromMinutes(2))) return;
        ClearCompatibility();
        scannedGame = (path, destination, engine);
        var roots = OtherRoots();
        using var scan = new CancellationTokenSource();
        binaryScan = scan;
        CompatibilitySummary.Text = L("جارٍ فحص التوافق…", "Checking compatibility…");
        try
        {
            var report = await Task.Run(() => InspectGame(path, roots, scan.Token), scan.Token);
            if (scan.IsCancellationRequested || !IsLoaded || projectPath != path) return;
            ShowCompatibility(report);
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!scan.IsCancellationRequested && projectPath == path)
                CompatibilitySummary.Text = L("تعذّر فحص ملفات التشغيل. أعد الفحص من هنا.", "Cannot inspect executable files. Retry here.");
        }
        finally { if (binaryScan == scan) binaryScan = null; }
    }

    private void ShowCompatibility(UnrealReport? report)
    {
        lastCompatibilityCheck = DateTime.UtcNow;
        string warning = CompatibilityWindow.Warning(report);
        ExecutableWarning.Text = warning;
        ExecutableWarning.Visibility = warning.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        CompatibilitySummary.Text = warning.Length > 0 ? warning
            : report is { Files.Length: > 0 }
                ? L("لم يرصد الفحص تغيّرًا في ملفات التشغيل. اختبر اتجاه النص داخل اللعبة.",
                    "No executable change detected. Check the text direction in game.")
                : L("فحص ملفات التشغيل يحتاج مجلد لعبة يحتوي على ملف تشغيل مدعوم.",
                    "Executable checks require a game folder with a supported executable.");
    }

    private async Task<bool> ConfirmCompatibility(string path)
    {
        if (confirmingCompatibility || work != null) return false;
        confirmingCompatibility = true;
        binaryScan?.Cancel();
        try
        {
            var roots = OtherRoots();
            string warning;
            try
            {
                var report = await Task.Run(() => InspectGame(path, roots, CancellationToken.None));
                if (!IsLoaded || projectPath != path || work != null || openingProject) return false;
                ShowCompatibility(report);
                warning = CompatibilityWindow.Warning(report);
                if (warning.Length > 0 && report != null) warning += "\n\n" + report.Root;
            }
            catch (Exception)
            {
                if (!IsLoaded || projectPath != path || work != null || openingProject) return false;
                warning = L("تعذّر إكمال فحص ملفات التشغيل.", "Executable checks could not finish.");
            }
            return warning.Length == 0 || MessageBox.Show(this, warning + "\n\n" +
                L("هل تريد المتابعة؟", "Continue?"), L("توافق اللعبة", "Game compatibility"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        finally { confirmingCompatibility = false; }
    }

    private static string LastSlots(ProjectStore db) => "diagnostic-fonts:" + new ProjectSettings(db).SourceScope;

    private async void OpenCompatibility(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null) return;
        var roots = OtherRoots();
        binaryScan?.Cancel();
        await Run(async token =>
        {
            var info = await Task.Run(() =>
            {
                var report = InspectGame(path, roots, token);
                using var db = new ProjectStore(path);
                var settings = new ProjectSettings(db);
                DiagnosticSlot[] slots = [];
                string raw = db.Get(LastSlots(db));
                if (raw.Length > 0)
                {
                    try { slots = JsonSerializer.Deserialize<DiagnosticSlot[]>(raw) ?? []; }
                    catch (JsonException) { }
                }
                var font = settings.ResolveDisplayFont();
                var metrics = ArabicFontMetrics.Inspect(ArabicFontCatalog.LoadBytes(font));
                return (report, font, metrics, slots, groups: DisplayGroups.Read(db), settings.SourceScope, settings.ScanVersion, settings.ScannedEngine);
            }, token);
            if (projectPath != path || !IsLoaded) return;
            ShowCompatibility(info.report);
            var dialog = new CompatibilityWindow(info.report, info.font, info.metrics, info.groups,
                info.slots, info.ScannedEngine, activePreviewFontFamily) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            var config = dialog.Selection;
            bool remember = dialog.Remember;
            await Task.Run(() =>
            {
                using var db = new ProjectStore(path);
                var settings = new ProjectSettings(db);
                if (settings.SourceScope != info.SourceScope || settings.ScanVersion != info.ScanVersion)
                    throw new InvalidOperationException(L("تغيّر المصدر. أعد فتح التشخيص.", "The source changed. Reopen diagnostics."));
                if (remember && info.report != null)
                {
                    var current = UnrealCompatibility.Read(db, token, false);
                    if (current == null || current.Fingerprint != info.report.Fingerprint)
                        throw new InvalidOperationException(L("تغيّرت ملفات التشغيل. أعد الفحص.", "Executables changed. Check again."));
                    UnrealCompatibility.Remember(db, current);
                }
                config.Save(db);
            }, token);
            if (remember && info.report != null) ShowCompatibility(info.report with { Changed = false });
            Notify(L("حُفظت إعدادات المجموعات للبناء التالي.", "Group settings saved for the next build."), NoticeKind.Success);
        });
    }

    private async void CreateDiagnosticBuild(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !TrySyncSourceAdvancedSettings(path)) return;
        string password = ZipPassword.Password;
        await Run(async token =>
        {
            var languageOptions = await Task.Run(() =>
            {
                using var db = new ProjectStore(path);
                var inspection = PackageInstaller.InspectInPlaceStatus(db, token);
                if (inspection.State != null || inspection.Health is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination)
                    throw new InvalidOperationException(L("استعد الأصل من تبويب التثبيت قبل تجهيز عينة جديدة.", "Restore the originals from Install before building a test."));
                return new ProjectService(db).ResolveTargetLanguageSlot(password, token);
            }, token);
            var dialog = new DiagnosticLanguageWindow(languageOptions) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            string selectedLocale = dialog.SelectedLocale;

            var result = await Task.Run(() =>
            {
                using var db = new ProjectStore(path);
                var service = new ProjectService(db);
                string output = Path.Combine(path, "outputs", "diagnostic-" + Guid.NewGuid().ToString("N"));
                var test = service.BuildDiagnostic(output, password: password, cancellation: token,
                    targetLanguageSlot: selectedLocale);
                db.Set(LastSlots(db), JsonSerializer.Serialize(test.Fonts));
                return test;
            }, token);
            packagePath = result.Package.Directory;
            string language = DiagnosticLanguageWindow.LanguageLabel(result.TargetLanguageSlot);
            ShowExportResult(Path.Combine(result.Package.Directory, "Diagnostic.txt"),
                L($"حزمة فحص منفصلة · اللغة {language} · {result.Samples.Length} عينات · {result.Fonts.Length} خطوط مرقّمة. لم تتغيّر اللعبة أو الترجمة. راجع Diagnostic.txt قبل التجربة على نسخة من اللعبة.",
                  $"Separate test build · Language {language} · {result.Samples.Length} samples · {result.Fonts.Length} numbered fonts. Read Diagnostic.txt before testing on a copy."));
        });
    }
}
