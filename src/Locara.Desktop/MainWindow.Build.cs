using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool recoveringTrial;
    private string? trialRecoveryMessage;

    private async Task Build(bool final)
    {
        packagePath = null;
        if (projectPath == null || !SaveEdits()) return;
        if (!TrySyncSourceAdvancedSettings(projectPath)) return;
        if (!await ConfirmCompatibility(projectPath)) return;
        if (!await EnsureOriginalsBeforeActionAsync(final ? StudioStrings.L("بناء حزمة نهائية", "building a final package") : StudioStrings.L("بناء حزمة تجربة", "building a preview package"))) return;
        string path = projectPath, password = ZipPassword.Password;
        await Run(async cancellation =>
        {
            var plan = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return new ProjectService(project).Preview(final, password, cancellation);
            }, cancellation);
            int eligible = plan.Resources.Sum(resource => resource.Translations);
            SetBuildDetails(() => (StudioStrings.English ? $"Eligible lines · {eligible}\nFiles to change · {plan.ChangedFiles.Count}" : $"النصوص المؤهلة — {eligible}\nالملفات التي ستتغير — {plan.ChangedFiles.Count}"));
            if (plan.ChangedFiles.Count > 0) SetBuildDetails(() => "\n" + string.Join('\n', plan.ChangedFiles), append: true);
            if (plan.SkippedUnroutableFiles.Count > 0)
                SetBuildDetails(() => (StudioStrings.English ? $"\nExcluded to protect originals (no matching language path) · {plan.SkippedUnroutableFiles.Count}" : $"\nالملفات المستثناة لحماية الأصل (بلا مسار في فتحة اللغة) — {plan.SkippedUnroutableFiles.Count}"), append: true);
            if (plan.Notice.Length > 0) SetBuildDetails(() => "\n" + StudioStrings.Diagnostic(plan.Notice), append: true);
            if (plan.Blocked > 0) SetBuildDetails(() => (StudioStrings.English ? $"\nExcluded lines · {plan.Blocked}" : $"\nالنصوص المستبعدة من البناء — {plan.Blocked}"), append: true);
            if (plan.ChangedFiles.Count == 0)
            {
                DeliveryLog.IsExpanded = true;
                Notify(eligible == 0 ? L("لا توجد ترجمات مؤهلة لهذا البناء.", "No eligible translations for this build.")
                    : L("لا توجد ملفات تحتاج إلى تغيير.", "No files need changing."), NoticeKind.Warning);
                SetBuildDetails(() => plan.SkippedUnroutableFiles.Count > 0 && eligible == 0
                    ? StudioStrings.L("\nاستُثنيت جميع الملفات المترجمة لعدم وجود مسار مقابل في فتحة اللغة المختارة (بقيت الملفات الأصلية سليمة).", "\nAll translated files were excluded because the selected language slot lacks matching paths. Originals remain intact.")
                    : eligible == 0
                        ? StudioStrings.L("\nلا توجد ترجمات مؤهلة لهذا البناء.", "\nNo eligible translations for this build.")
                        : StudioStrings.L("\nتطابق الترجمات المؤهلة محتوى الملفات الحالي.", "\nEligible translations already match the files."), append: true);
                return;
            }
            string destination;
            using (var project = new ProjectStore(path))
            {
                destination = new ProjectSettings(project).AutomaticOutput
                    ? Path.Combine(path, "outputs", (final ? "final-" : "preview-") + Guid.NewGuid().ToString("N"))
                    : "";
            }
            var review = new BuildReviewWindow(plan, destination.Length > 0) { Owner = this };
            if (review.ShowDialog() != true) { Notify(L("أُلغي البناء.", "Build cancelled."), NoticeKind.Cancelled); return; }
            if (destination.Length == 0)
            {
                var dialog = new SaveFileDialog
                {
                    Title = StudioStrings.L("اختر اسم مجلد مخرجات جديد", "Choose a new output folder name"), Filter = "Output folder|*.output", FileName = StudioStrings.L("ترجمة.output", "Translation.output")
                };
                if (dialog.ShowDialog(this) != true) throw new DialogDeclinedException();
                destination = dialog.FileName;
            }
            var result = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var build = new ProjectService(project).Build(destination, final, password, cancellation, plan);
                project.LastOutput = build.Directory;
                return build;
            }, cancellation);
            packagePath = result.Directory;
            Notify(L($"اكتمل بناء الحزمة في {result.Directory}", $"Package created in {result.Directory}"), NoticeKind.Success);
            DeliveryLog.IsExpanded = true;
            SetBuildDetails(() => (StudioStrings.English ? $"{result.Translations} translations / {result.Files} files\n{result.Directory}" : $"{result.Translations} ترجمة / {result.Files} ملفات\n{result.Directory}"));
            if (plan.Notice.Length > 0) SetBuildDetails(() => "\n" + StudioStrings.Diagnostic(plan.Notice), append: true);
        });
    }

    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        if (packagePath == null || !Directory.Exists(packagePath))
        {
            Notify(StudioStrings.L("ابنِ حزمة أولاً.", "Build a package first."));
            return;
        }
        try { Process.Start(new ProcessStartInfo(packagePath) { UseShellExecute = true }); }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void BuildPreview(object sender, RoutedEventArgs e) => await Build(false);
    private async void BuildFinal(object sender, RoutedEventArgs e) => await Build(true);

    private async void ExportXUnity(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        await Run(async cancellation =>
        {
            Notify(StudioStrings.L("جارٍ تصدير حزمة XUnity.AutoTranslator…", "Exporting XUnity.AutoTranslator package…"), NoticeKind.Progress);
            string destination = Path.Combine(path, "outputs", "xunity-" + Guid.NewGuid().ToString("N")[..8]);
            var result = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                using var project = new ProjectStore(path);
                XUnityExportResult exported;
                try { exported = new ProjectService(project).ExportXUnityAutoTranslator(destination, final: false, cancellation); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    throw new InvalidOperationException(L("لم يكتمل تصدير XUnity. لم تتغيّر الحزمة السابقة.",
                        "XUnity export did not finish. The previous package is unchanged.") + " " + StudioStrings.Error(error), error);
                }
                project.LastOutput = exported.OutputDirectory;
                return exported;
            }, cancellation);
            packagePath = result.OutputDirectory;
            string ShapingText() => result.ShapedArabic ? StudioStrings.L("تشكيل مسبق (Visual RTL)", "Pre-shaped (visual RTL)") : StudioStrings.L("عربي منطقي (UTF-8)", "Logical Arabic (UTF-8)");
            SetBuildDetails(() => (StudioStrings.English ? $"Exported {result.ExportedCount} lines for XUnity.AutoTranslator (BepInEx)\n" : $"تم تصدير {result.ExportedCount} نصاً بصيغة XUnity.AutoTranslator (BepInEx)\n") +
                (StudioStrings.English ? $"Shaping · {ShapingText()} · Bundled font · {result.FontFileName}\n" : $"التشكيل: {ShapingText()} · الخط المرفق: {result.FontFileName}\n") +
                (StudioStrings.English ? $"Folder · {result.OutputDirectory}" : $"المجلد: {result.OutputDirectory}"));
            Notify(L("اكتمل تصدير معاينة XUnity.", "XUnity preview exported."), NoticeKind.Success);
        });
    }

    private void DisplayRecovery(string message)
    {
        trialRecoveryMessage = message;
        TrialRecoveryStatus.Text = StudioStrings.Diagnostic(message);
    }

    private async void RetryTrialRecovery(object sender, RoutedEventArgs e) => await RecoverTrial();

    private async Task RecoverTrial()
    {
        if (recoveringTrial)
        {
            Notify(StudioStrings.L("تجري متابعة تجربة Steam السابقة.", "Following up on the previous Steam trial."));
            return;
        }
        recoveringTrial = true;
        var token = recoveryLifetime.Token;
        var progress = new Progress<string>(DisplayRecovery);
        try
        {
            await Task.Run(async () =>
            {
                await StarTruckerTrial.RecoverPending(progress, token);
                await SteamGameTrial.RecoverPending(progress, token);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { DisplayRecovery(ProviderErrorSanitizer.SanitizeUserFacing(error)); }
        finally { recoveringTrial = false; }
    }

    private async void Install(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        var output = new OpenFolderDialog { Title = StudioStrings.L("اختر حزمة الترجمة التي تريد تثبيتها", "Choose the translation package to install") };
        if (packagePath != null && Directory.Exists(packagePath)) output.InitialDirectory = packagePath;
        if (output.ShowDialog(this) != true) return;
        string package = output.FolderName;
        var copy = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد نسخة اللعبة التي ستُعدّل", "Select the game copy to modify") };
        if (copy.ShowDialog(this) != true) return;
        string manifest = Path.Combine(package, "manifest.json");
        string kind = StudioStrings.L("نوع الحزمة غير محدّد", "Unspecified package type");
        try
        {
            if (File.Exists(manifest))
            {
                using var stream = File.OpenRead(manifest);
                using var metadata = JsonDocument.Parse(stream);
                if (metadata.RootElement.TryGetProperty("mode", out var mode))
                    kind = mode.GetString() switch { "final" => StudioStrings.L("حزمة نهائية", "Final package"), "preview" => StudioStrings.L("حزمة تجربة", "Preview package"), "diagnostic" => StudioStrings.L("حزمة تشخيص مؤقتة للاختبار فقط", "Temporary diagnostic package for testing only"), _ => kind };
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(StudioStrings.L("تعذّرت قراءة بيانات الحزمة — ", "Cannot read package metadata. ") + StudioStrings.Error(error), NoticeKind.Error);
            return;
        }
        string message = (StudioStrings.English ? $"{kind}\n{package}\n\nInstall the translation in this game copy\n{copy.FolderName}" : $"{kind}\n{package}\n\nستُثبّت الترجمة على نسخة اللعبة في\n{copy.FolderName}");
        if (MessageBox.Show(this, message, StudioStrings.L("تأكيد تثبيت الترجمة", "Confirm installation"), MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async ct =>
        {
            var result = await Task.Run(() => { using var p = new ProjectStore(path); return PackageInstaller.Install(p, package, copy.FolderName, ct); }, ct);
            SetBuildDetails(() => (StudioStrings.English ? $"Installed translations in {result.Files} files. Recovery folder\n{result.ReceiptDirectory}" : $"ثُبّتت الترجمة في {result.Files} ملفات. مجلد الاستعادة:\n{result.ReceiptDirectory}"));
        });
    }

    private async void RestoreCopy(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) { Notify(StudioStrings.L("افتح المشروع الذي ثبّت الحزمة أولاً.", "Open the project used for installation first.")); return; }
        string path = projectPath;
        var receipt = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد إيصال تثبيت الحزمة على نسخة اللعبة", "Choose the installation receipt folder for the game copy") };
        if (receipt.ShowDialog(this) != true) return;
        var copy = new OpenFolderDialog { Title = StudioStrings.L("لتأكيد الاستعادة، اختر مجلد نسخة اللعبة التي ثُبّتت عليها الحزمة", "To confirm restoration, select the game copy used for installation") };
        if (copy.ShowDialog(this) != true) return;
        string receiptDirectory = receipt.FolderName;
        string destination = copy.FolderName;
        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RestoreCopy(project, receiptDirectory, destination, ct);
            }, ct);
            SetBuildDetails(() => restored == 0 ? StudioStrings.L("الملفات مطابقة للنسخة الأصلية.", "Files already match the originals.") : (StudioStrings.English ? $"Restored {restored} original files." : $"استُعيدت النسخة الأصلية لـ {restored} ملفات."));
        });
    }
}
