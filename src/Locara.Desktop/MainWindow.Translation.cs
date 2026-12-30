using System.IO;
using System.Windows;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private async void Estimate(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || !SaveEdits()) return;
        string search = Search.Text, status = ReviewStatus;
        ContentCategory editorCategory = ReadEditorCategoryFilter();
        HashSet<string>? editorFilterIds = CaptureEditorUnitIdFilter(status);
        try
        {
            var result = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                string engine = new ProjectSettings(project).ScannedEngine;
                var rows = project.FilteredUnits(search, status, editorFilterIds, editorCategory, engine, offset: 0, limit: -1)
                    .Where(row => row.Status == "pending")
                    .ToList();
                return (rows.Count, Characters: rows.Sum(row => row.Source.Length));
            });
            if (projectPath == path && Search.Text == search && ReviewStatus == status && ReadEditorCategoryFilter() == editorCategory)
                Notify((StudioStrings.English ? $"{result.Count} matching lines / {result.Characters} characters." : $"{result.Count} نصاً في نتائج البحث / {result.Characters} حرفاً."));
        }
        catch (Exception error) { if (projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void TranslateSelected(object sender, RoutedEventArgs e)
    {
        if (!Rows.IsEnabled) return;
        var rows = Rows.SelectedItems.OfType<Unit>().ToList();
        if (rows.Count == 0) { Notify(StudioStrings.L("حدّد الصفوف التي تريد ترجمتها.", "Select rows to translate."), NoticeKind.Warning); return; }
        await Translate(selection: rows);
    }

    private async void TranslateAll(object sender, RoutedEventArgs e) => await Translate(all: true);
    private async void ResumeTranslation(object sender, RoutedEventArgs e) => await Translate(resume: true);

    private async Task Translate(IReadOnlyList<Unit>? selection = null, int? maximumUnits = null,
        bool all = false, bool resume = false)
    {
        if (projectPath is not { } path) return;
        ProviderOptions options;
        try { options = ReadProvider(); }
        catch (Exception error) { ShowSetupFailure(error); return; }

        if (!SaveEdits()) return;
        TranslationJob job;
        (int Units, int Characters) estimate;
        TranslationUsage usage;
        try
        {
            string search = Search.Text, filter = ReviewStatus;
            ContentCategory selectedCats = ReadSelectedContentCategories();
            ContentCategory editorCategory = ReadEditorCategoryFilter();
            HashSet<string>? editorFilterIds = CaptureEditorUnitIdFilter(filter);
            var selectedRows = selection?.Where(row => row.Status == "pending")
                .ToDictionary(row => row.Id, row => row.Revision, StringComparer.Ordinal);
            string label = all ? StudioStrings.L("مشروع التعريب", "Translation project") : selection != null ? StudioStrings.L("الصفوف المحددة", "Selected rows")
                : string.IsNullOrWhiteSpace(search) ? StudioStrings.L("نتائج الفلتر", "Filtered results") : search;
            (job, estimate, usage) = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                string engine = new ProjectSettings(project).ScannedEngine;
                var runner = new TranslationRunner(project);
                TranslationJob captured;
                if (resume)
                {
                    captured = runner.LastJob ?? throw new InvalidOperationException(StudioStrings.L("لا توجد دفعة محفوظة لهذا المصدر.", "No saved batch for this source."));
                }
                else if (selectedRows != null)
                {
                    captured = runner.Capture(label, selectedRows, options);
                }
                else if (all)
                {
                    var sourceRows = project.Units(limit: -1);
                    if (selectedCats != ContentCategory.All)
                        sourceRows = ContentCategoryClassifier.Filter(sourceRows, selectedCats, engine);
                    captured = runner.Capture(label, sourceRows, options);
                }
                else
                {
                    var sourceRows = project.FilteredUnits(search, filter, editorFilterIds, editorCategory, engine, offset: 0, limit: -1);
                    captured = runner.Capture(label, sourceRows, options);
                }
                return (captured, runner.Estimate(captured, maximumUnits), runner.Usage(captured));
            });
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }

        if (projectPath != path || openingProject || work != null || !IsLoaded) return;
        if (estimate.Units == 0) { Notify(StudioStrings.L("لا توجد نصوص معلّقة في النطاق المختار.", "No pending lines in this scope."), NoticeKind.Warning); return; }
        var endpoint = ApiProvider.ResolveEndpoint(options);
        string budgetLine = options.MaxRequests == int.MaxValue
            ? StudioStrings.L("حدّ التشغيل — بلا سقف", "Run limit · unlimited")
            : (StudioStrings.English ? $"Run limit · {options.MaxCharacters:N0} characters / {options.MaxRequests:N0} requests" : $"حدّ التشغيل — {options.MaxCharacters:N0} حرفاً / {options.MaxRequests:N0} طلباً");
        string confirmation = (StudioStrings.English ? $"{job.Label}\n{estimate.Units:N0} lines / {estimate.Characters:N0} characters before memory reuse." : $"{job.Label}\n{estimate.Units:N0} نصاً / {estimate.Characters:N0} حرفاً قبل إعادة استخدام الذاكرة.")
            + (StudioStrings.English ? $"\nProvider and model · {options.Provider} {options.Model}\nDestination · {endpoint.Authority}" : $"\nالمزوّد والنموذج — {options.Provider} {options.Model}\nالوجهة — {endpoint.Authority}")
            + $"\n{budgetLine}"
            + (StudioStrings.English ? $"\nRecorded usage · {usage.Characters:N0} characters / {usage.Requests:N0} requests" : $"\nالاستخدام المسجّل — {usage.Characters:N0} حرفاً / {usage.Requests:N0} طلباً");
        if (MessageBox.Show(this, confirmation, maximumUnits == null ? StudioStrings.L("بدء التعريب", "Start translation") : StudioStrings.L("ترجمة عينة من النطاق", "Translate scope sample"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;

        string password = ZipPassword.Password;
        CancellationTokenSource? owner = null;
        var progress = new Progress<TranslationProgress>(update =>
        {
            if (owner == null || owner != work || owner.IsCancellationRequested || projectPath != path || noticeKind == NoticeKind.Error) return;
            string tok = update.Tokens is { TotalTokens: > 0 } t ? (StudioStrings.English ? $" · {t.TotalTokens:N0} tokens" : $" · {t.TotalTokens:N0} توكن") : "";
            Notify((StudioStrings.English ? $"Saved batches · {update.Completed}/{update.Total}{tok}" : $"الدفعات المحفوظة — {update.Completed}/{update.Total}{tok}"));
            if (update.Tokens is { TotalTokens: > 0 } live)
            {
                LiveTokensTotal.Text = live.TotalTokens.ToString("N0");
                LiveTokensBreakdown.Text = FormatTokenBreakdown(live.InputTokens, live.OutputTokens, live.TotalTokens, live.CachedInputTokens);
            }
        });
        await Run(async cancellation =>
        {
            owner = work;
            var build = await Task.Run(async () =>
            {
                using var project = new ProjectStore(path);
                await new TranslationRunner(project).Run(options with { MaxUnits = maximumUnits }, progress, cancellation, job: job);
                if (maximumUnits != null) return null;
                var service = new ProjectService(project);
                var preview = service.Preview(password: password, cancellation: cancellation);
                if (preview.ChangedFiles.Count == 0) return null;
                var result = service.Build(Path.Combine(path, "outputs", "preview-" + Guid.NewGuid().ToString("N")),
                    password: password, cancellation: cancellation, reviewed: preview, overlayOnly: true);
                project.LastOutput = result.Directory;
                return result;
            }, cancellation);
            owner = null;
            if (build != null)
            {
                packagePath = build.Directory;
                SetBuildDetails(() => (StudioStrings.English ? $"Preview ready · {build.Translations} translations\n{build.Directory}" : $"المعاينة جاهزة — {build.Translations} ترجمة\n{build.Directory}"));
                SelectStage(PackagesPage);
            }
            else SelectStage(EditorPage);
        });
    }

    private async void Retranslate(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || Rows.SelectedItems.Count != 1 || Rows.SelectedItem is not Unit row)
        { Notify(StudioStrings.L("حدّد سطراً واحداً لإعادة ترجمته.", "Select one line to retranslate."), NoticeKind.Warning); return; }
        ProviderOptions options;
        try { options = ReadProvider(); }
        catch (Exception error) { ShowSetupFailure(error); return; }
        if (!SaveEdits()) return;
        var endpoint = ApiProvider.ResolveEndpoint(options);
        if (MessageBox.Show(this, (StudioStrings.English ? $"Send one line ({row.Source.Length} characters) to {endpoint.Authority}?" : $"إرسال سطر واحد ({row.Source.Length} حرفاً) إلى {endpoint.Authority}؟"),
            StudioStrings.L("طلب مقترح جديد", "Request new suggestion"), MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;

        string path = projectPath;
        await Run(async cancellation =>
        {
            var suggestion = await Task.Run(async () =>
            {
                using var project = new ProjectStore(path);
                return await new TranslationRunner(project).Suggest(row.Id, options, cancellation);
            }, cancellation);
            ShowProposal(path, suggestion.Original, suggestion.Target, suggestion.Warning, StudioStrings.L("إعادة ترجمة السطر", "Retranslate line"));
        });
    }

    private void ShowProposal(string path, Unit original, string target, string warning, string title)
    {
        var changes = new[] { new ReviewChange(original, original.Source, original.Target, target, warning) };
        var dialog = new ReviewExchangeWindow(changes) { Owner = this, Title = title };
        if (dialog.ShowDialog() != true) return;
        using var project = new ProjectStore(path);
        new ReviewExchange(project).Apply(changes);
        _ = RefreshRows();
        UpdateOverview();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
    }

    private void SuggestMemory(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || Rows.SelectedItem is not Unit row || !SaveEdits()) return;
        try
        {
            using var project = new ProjectStore(projectPath);
            var match = project.MemoryFor(row).FirstOrDefault();
            if (match != null)
            {
                ShowProposal(projectPath, row, match.Target, Tokens.Validate(row.Source, match.Target, scannedEngine),
                    StudioStrings.L("اقتراح الذاكرة — ", "Memory suggestion · ") + (match.Context.Length > 0 ? match.Context : match.Path));
                return;
            }
            using var shared = SharedTranslationMemory.OpenDefault();
            string? sharedMatch = shared.TryLookup(row.Source);
            if (!string.IsNullOrWhiteSpace(sharedMatch))
            {
                ShowProposal(projectPath, row, sharedMatch, Tokens.Validate(row.Source, sharedMatch, scannedEngine),
                    StudioStrings.L("اقتراح الذاكرة المشتركة (تطابق 100%)", "Shared memory suggestion (exact match)"));
                return;
            }
            Notify(StudioStrings.L("لا توجد ترجمة معتمدة مطابقة للأصل في المشروع أو الذاكرة المشتركة.", "No matching approved translation in the project or shared memory."), NoticeKind.Warning);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }
}
