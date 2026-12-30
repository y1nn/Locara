using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

/// <summary>Glossary management/exchange, project backup, Review CSV, and <c>.locara-patch.json</c> exchange.</summary>
public partial class MainWindow
{
    private void ReloadTerms()
    {
        if (projectPath == null) return;
        using var project = new ProjectStore(projectPath);
        var glossary = project.Glossary();
        cachedManualGlossary = new Dictionary<string, string>(glossary, StringComparer.OrdinalIgnoreCase);
        Terms.ItemsSource = glossary.OrderBy(pair => pair.Key).ToList();
        PopulateEditorInspector(Rows.SelectedItem as Unit);
    }

    private void OpenTerm(object sender, SelectionChangedEventArgs e)
    {
        if (Terms.SelectedItem is not KeyValuePair<string, string> term || term.Key == null) return;
        TermSource.Text = term.Key;
        TermTarget.Text = term.Value;
    }

    private void SaveTerm(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || string.IsNullOrWhiteSpace(TermSource.Text) || string.IsNullOrWhiteSpace(TermTarget.Text)) return;
        try
        {
            using var project = new ProjectStore(projectPath);
            project.Glossary(TermSource.Text.Trim(), TermTarget.Text.Trim());
            ReloadTerms();
            Notify(StudioStrings.L("حُفظ المصطلح.", "Term saved."), NoticeKind.Success);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void DeleteTerm(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || Terms.SelectedItem is not KeyValuePair<string, string> term || term.Key == null) return;
        try
        {
            using var project = new ProjectStore(projectPath);
            project.RemoveTerm(term.Key);
            TermSource.Clear();
            TermTarget.Clear();
            ReloadTerms();
            Notify(StudioStrings.L("حُذف المصطلح المحدد.", "Deleted selected term."));
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void BackupProject(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || !SaveEdits()) return;
        var dialog = new SaveFileDialog { Title = StudioStrings.L("حفظ نسخة مستقلة من المشروع", "Save a standalone project copy"), Filter = "Locara|*.locara", FileName = "Locara-backup.locara" };
        if (dialog.ShowDialog(this) != true) return;
        string path = projectPath, destination = dialog.FileName;
        var choice = MessageBox.Show(this,
            StudioStrings.L("هل تريد تضمين مفاتيح Unreal المحفوظة في النسخة؟ ستبقى قابلة للقراءة. اختر «لا» لإنشاء نسخة من دون المفاتيح. تحتفظ النسختان بالنصوص ومسارات المصدر.", "Include saved Unreal keys in this copy? They will be readable. Choose No to omit keys. Both copies contain text and source paths."),
            StudioStrings.L("خصوصية نسخة المشروع", "Project copy privacy"), MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.No);
        if (choice == MessageBoxResult.Cancel) return;
        await Run(async cancellation =>
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.Backup(destination, includeSecrets: choice == MessageBoxResult.Yes);
            }, cancellation);
            MessageBox.Show(this, (StudioStrings.English ? $"Use Open project to restore this copy.\n{dialog.FileName}" : $"افتح هذه النسخة من «فتح مشروع» عند الاستعادة.\n{dialog.FileName}"), StudioStrings.L("نسخة المشروع", "Project copy"));
        });
    }

    private async void ExportReview(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || !SaveEdits()) return;
        var dialog = new SaveFileDialog { Title = StudioStrings.L("تصدير نتائج البحث للمراجعة", "Export search results for review"), Filter = "CSV|*.csv", FileName = "Locara-review.csv" };
        if (dialog.ShowDialog(this) != true) return;
        string path = projectPath, search = Search.Text, status = ReviewStatus;
        ContentCategory editorCategory = ReadEditorCategoryFilter();
        HashSet<string>? editorFilterIds = CaptureEditorUnitIdFilter(status);
        await Run(cancellation => Task.Run(() =>
        {
            using var project = new ProjectStore(path);
            string engine = new ProjectSettings(project).ScannedEngine;
            var rows = project.FilteredUnits(search, status, editorFilterIds, editorCategory, engine, offset: 0, limit: -1);
            new ReviewExchange(project).Export(dialog.FileName, rows);
        }, cancellation));
    }

    private async void ImportReview(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || !SaveEdits()) return;
        var dialog = new OpenFileDialog { Title = StudioStrings.L("اختر ملف مراجعة Locara", "Select a Locara review file"), Filter = "CSV|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        string path = projectPath;
        await Run(async cancellation =>
        {
            var changes = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return new ReviewExchange(project).Preview(dialog.FileName);
            }, cancellation);
            if (changes.Count == 0)
            {
                MessageBox.Show(this, StudioStrings.L("لا توجد تغييرات في هذا الملف.", "This file contains no changes."), StudioStrings.L("مراجعة CSV", "CSV review"));
                return;
            }
            if (new ReviewExchangeWindow(changes) { Owner = this }.ShowDialog() != true) return;
            await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                new ReviewExchange(project).Apply(changes);
            }, cancellation);
        });
    }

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
