using System.IO;
using System.Windows;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

/// <summary>Glossary JSON/CSV exchange and light <c>.locara-patch.json</c> translation patch exchange.</summary>
public partial class MainWindow
{
    private async void ExportGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        var dialog = new SaveFileDialog
        {
            Title = StudioStrings.L("تصدير المعجم اليدوي", "Export manual glossary"),
            Filter = StudioStrings.L("ملف JSON (*.json)|*.json|ملف CSV (*.csv)|*.csv", "JSON files (*.json)|*.json|CSV files (*.csv)|*.csv"),
            FileName = "locara-glossary",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        string file = dialog.FileName;
        bool asCsv = Path.GetExtension(file).Equals(".csv", StringComparison.OrdinalIgnoreCase);

        await Run(async ct =>
        {
            int count = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return asCsv ? GlossaryExchange.ExportCsv(store, file) : GlossaryExchange.ExportJson(store, file);
            }, ct);
            if (!IsLoaded) return;
            Notify((StudioStrings.English ? $"Exported {count:N0} terms to {Path.GetFileName(file)}." : $"صُدّر {count:N0} مصطلح من المعجم إلى «{Path.GetFileName(file)}»."));
        });
    }

    private async void ImportGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        var dialog = new OpenFileDialog
        {
            Title = StudioStrings.L("استيراد معجم (JSON أو CSV)", "Import glossary (JSON or CSV)"),
            Filter = StudioStrings.L("ملفات المعجم (*.json;*.csv)|*.json;*.csv|كل الملفات (*.*)|*.*", "Glossaries (*.json;*.csv)|*.json;*.csv|All files (*.*)|*.*")
        };
        if (dialog.ShowDialog(this) != true) return;
        string file = dialog.FileName;

        bool imported = false;
        await Run(async ct =>
        {
            var preview = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return GlossaryExchange.PreviewImport(store, file);
            }, ct);
            if (!IsLoaded || projectPath != path) return;

            GlossaryImportMode? mode = PatchImportWindow.ShowGlossaryPreview(this, preview);
            if (mode is not { } chosenMode)
            {
                Notify(StudioStrings.L("أُلغي استيراد المعجم.", "Glossary import cancelled."), NoticeKind.Cancelled);
                return;
            }

            var result = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return GlossaryExchange.ApplyImport(store, preview, chosenMode);
            }, ct);
            if (!IsLoaded || projectPath != path) return;

            ReloadTerms();
            Notify((StudioStrings.English ? $"Glossary import · {result.Added:N0} added · {result.Updated:N0} updated · {result.Skipped:N0} skipped." : $"اكتمل استيراد المعجم: أُضيف {result.Added:N0} · حُدّث {result.Updated:N0} · تُخطّي {result.Skipped:N0}."));
            imported = true;
            RefreshQaGate();
        });
        if (imported && projectPath == path) await RunGlossaryAuditCoreAsync();
    }

    private async void ExportPatchClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        string ext = LocaraPatchExchange.DefaultFileExtension;
        var dialog = new SaveFileDialog
        {
            Title = StudioStrings.L("تصدير الترجمة لمستخدمي Locara", "Export translation for Locara users"),
            Filter = (StudioStrings.English ? $"Locara translation (*{ext})|*{ext}" : $"ترجمة Locara (*{ext})|*{ext}"),
            FileName = "translation" + ext,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        string file = dialog.FileName;
        if (!file.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                file = file[..^".json".Length];
            file += ext;
        }
        if (file != dialog.FileName && File.Exists(file) && MessageBox.Show(this,
            L("استبدال الملف الموجود؟", "Replace the existing file?") + "\n" + file, dialog.Title,
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        string target = file;

        await Run(async ct =>
        {
            var export = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return LocaraPatchExchange.ExportApprovedPatch(store, target);
            }, ct);
            if (!IsLoaded) return;
            ShowExportResult(export.FilePath, L($"صُدّر {export.ExportedCount:N0} نص أصلي مع ترجمته المعتمدة لمستخدمي Locara.",
                $"Exported {export.ExportedCount:N0} source texts and approved translations for Locara users."));
        });
    }

    private async void ImportPatchClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        string ext = LocaraPatchExchange.DefaultFileExtension;
        var dialog = new OpenFileDialog
        {
            Title = StudioStrings.L("استيراد الترجمة", "Import translation"),
            Filter = StudioStrings.L("ترجمة Locara (*.json)|*.json|كل الملفات (*.*)|*.*", "Locara translation (*.json)|*.json|All files (*.*)|*.*")
        };
        if (dialog.ShowDialog(this) != true) return;
        string file = dialog.FileName;

        await Run(async ct =>
        {
            var initial = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return LocaraPatchExchange.PreviewImport(store, file, PatchMergeMode.FillEmptyOnly);
            }, ct);
            if (!IsLoaded || projectPath != path) return;

            var picked = PatchImportWindow.ShowPatchPreview(this, initial, mode =>
            {
                using var store = new ProjectStore(path);
                return LocaraPatchExchange.PreviewImport(store, file, mode);
            });
            if (picked is not { } choice)
            {
                Notify((StudioStrings.English ? $"Locara translation import cancelled ({ext})." : $"أُلغي استيراد حزمة التعريب ({ext})."), NoticeKind.Cancelled);
                return;
            }

            PatchImportPreview finalPreview = choice.Preview;
            int replacing = finalPreview.Entries.Count(row => row.Include && row.Status == PatchEntryStatus.Ready
                && row.CurrentTarget.Length > 0);
            if (replacing > 0 && MessageBox.Show(this,
                L($"سيُستبدل {replacing:N0} من الترجمات الموجودة في المشروع. هل تريد المتابعة؟",
                    $"Replace {replacing:N0} existing translations in this project?"),
                dialog.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            bool approve = choice.ApproveDirectly;
            var applied = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return LocaraPatchExchange.ApplyImport(store, finalPreview, approve);
            }, ct);
            string state = applied.ApprovedDirectly ? StudioStrings.L("معتمدة مباشرة", "approved immediately") : StudioStrings.L("بحالة «مستوردة» بانتظار المراجعة", "imported for review");
            Notify((StudioStrings.English ? $"Imported {applied.Applied:N0} translations ({state}) · {applied.Skipped:N0} skipped." : $"استُورد {applied.Applied:N0} ترجمة ({state}) · تُخطّي {applied.Skipped:N0}."));

            if (!IsLoaded || projectPath != path) return;
            if (applied is { Applied: > 0, ApprovedDirectly: true })
                SyncProjectApprovedToSharedMemoryBackground(path);
            UpdateOverview();
            RefreshQaGate();
        });
    }
}
