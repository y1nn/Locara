using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private static Brush LookupThemeBrush(string key, Color fallback) =>
        Application.Current?.Resources[key] as Brush ?? new SolidColorBrush(fallback);

    private sealed class ScannedFileRow(FileQualitySummary summary) : INotifyPropertyChanged
    {
        private bool included = summary.Included;
        private int includedUnits = summary.IncludedUnits;
        private bool humanOnlyFilter = summary.HumanOnlyFilter;
        public event PropertyChangedEventHandler? PropertyChanged;

        public string Path => summary.Path;
        public string Format => summary.Format;
        public int TotalUnits => summary.TotalUnits;
        public int PendingUnits => summary.PendingUnits;
        public int ApprovedUnits => summary.ApprovedUnits;
        public int HumanCount => summary.HumanCount;
        public int TechnicalCount => summary.TechnicalCount;
        public FileQualityVerdict Verdict => summary.Verdict;
        public string Reason => FilesViewLogic.FormatReason(summary.Verdict, summary.HumanCount, summary.TechnicalCount, summary.Reason, English);
        public IReadOnlyList<string> Samples => summary.Samples;

        public ScannedFileSnapshot ToSnapshot() => new(
            summary.Path, summary.Format, summary.TotalUnits, summary.PendingUnits, summary.ApprovedUnits,
            summary.HumanCount, summary.TechnicalCount, summary.Verdict, summary.Reason, summary.Samples,
            included, includedUnits, humanOnlyFilter);

        public bool Included
        {
            get => included;
            set
            {
                if (included == value) return;
                included = value;
                PropertyChanged?.Invoke(this, new(nameof(Included)));
                PropertyChanged?.Invoke(this, new(nameof(UnitsSummary)));
            }
        }

        public int IncludedUnits
        {
            get => includedUnits;
            set
            {
                if (includedUnits == value) return;
                includedUnits = value;
                PropertyChanged?.Invoke(this, new(nameof(IncludedUnits)));
                PropertyChanged?.Invoke(this, new(nameof(UnitsSummary)));
            }
        }

        public bool HumanOnlyFilter
        {
            get => humanOnlyFilter;
            set
            {
                if (humanOnlyFilter == value) return;
                humanOnlyFilter = value;
                PropertyChanged?.Invoke(this, new(nameof(HumanOnlyFilter)));
                PropertyChanged?.Invoke(this, new(nameof(UnitsSummary)));
            }
        }

        public string UnitsSummary => FilesViewLogic.FormatUnitsSummary(
            included, humanOnlyFilter, includedUnits, summary.TotalUnits, summary.ApprovedUnits, summary.Verdict, English);

        public string VerdictLabel => FilesViewLogic.FormatVerdictLabel(summary.Verdict, English);

        public void RefreshBrush() => PropertyChanged?.Invoke(this, new(nameof(VerdictBrush)));

        public Brush VerdictBrush => LookupThemeBrush(
            FilesViewLogic.VerdictBrushKey(summary.Verdict),
            summary.Verdict switch
            {
                FileQualityVerdict.Translatable => Color.FromRgb(0x28, 0xCE, 0x9B),
                FileQualityVerdict.Mixed => Color.FromRgb(0xEA, 0xA8, 0x3B),
                FileQualityVerdict.AuxiliaryData => Color.FromRgb(0x66, 0x7B, 0x81),
                FileQualityVerdict.SecondaryLanguage => Color.FromRgb(0x47, 0xBD, 0xF8),
                _ => Color.FromRgb(0xF0, 0x6A, 0x6A)
            });

        public string SamplesPreview => FilesViewLogic.FormatSamplesPreview(summary.Samples);
    }

    private int filesRefreshRequest;
    private bool updatingFileSelection;
    private bool updatingFiles;
    private List<ScannedFileRow> currentScannedFiles = [];
    private UnrealAesScanNotice currentUnrealAesNotice = new(0, 0, []);

    private void FocusUnrealAesKeyClick(object sender, RoutedEventArgs e)
    {
        if (SourceAdvancedExpander != null) SourceAdvancedExpander.IsExpanded = true;
        if (UnrealAesKey != null)
        {
            UnrealAesKey.Focus();
            UnrealAesKey.SelectAll();
        }
    }

    private void FilterScannedFilesChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        ApplyScannedFilesFilter();
    }

    private void ApplyScannedFilesFilter(string? preferredPath = null)
    {
        string query = (FilesSearchBox?.Text ?? "").Trim();
        string tag = ((FilesVerdictFilter?.SelectedItem as ComboBoxItem)?.Tag as string) ?? "all";
        string? selectedPath = preferredPath ?? (ScannedFilesGrid.SelectedItem as ScannedFileRow)?.Path;

        var filtered = currentScannedFiles
            .Where(row => FilesViewLogic.MatchesFilter(row.Included, row.Verdict, row.Path, row.Format, row.SamplesPreview, tag, query))
            .ToList();

        updatingFileSelection = true;
        try
        {
            ScannedFilesGrid.ItemsSource = filtered;
            var toSelect = selectedPath != null
                ? filtered.FirstOrDefault(r => r.Path == selectedPath)
                : filtered.FirstOrDefault();
            ScannedFilesGrid.SelectedItem = toSelect;
            UpdateSelectedFilePreview(toSelect);
        }
        finally { updatingFileSelection = false; }
    }

    private void RefreshFileDependents()
    {
        UpdateOverview();
        RefreshContentCategoriesAsync();
        SchedulePreRunCostEstimate();
        RefreshDirectInstallStatus();
    }

    private async void RefreshScannedFiles()
    {
        if (projectPath == null)
        {
            currentScannedFiles = [];
            currentUnrealAesNotice = new(0, 0, []);
            ScannedFilesGrid.ItemsSource = null;
            UpdateFilesSummaryAndGuards();
            UpdateSelectedFilePreview(null);
            return;
        }

        string path = projectPath;
        int request = ++filesRefreshRequest;
        try
        {
            var data = await Task.Run(() =>
            {
                using var store = ProjectStore.OpenReadOnly(path);
                var service = new ProjectService(store);
                var files = service.ScannedFiles();
                return (Summaries: files, AesNotice: service.GetUnrealAesScanNotice(),
                    Analysis: WorkflowAnalysis.Read(store, files));
            });
            if (!IsLoaded || request != filesRefreshRequest || projectPath != path) return;

            string? previousSelected = (ScannedFilesGrid.SelectedItem as ScannedFileRow)?.Path;
            currentUnrealAesNotice = data.AesNotice;
            DisplayAnalysis(data.Analysis);
            currentScannedFiles = data.Summaries.Select(s => new ScannedFileRow(s)).ToList();
            ApplyScannedFilesFilter(previousSelected);
            UpdateFilesSummaryAndGuards();
        }
        catch (Exception error)
        {
            if (IsLoaded && request == filesRefreshRequest && projectPath == path)
                Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void UpdateUnrealAesBanner()
    {
        if (UnrealAesAlertBanner == null) return;
        var banner = FilesViewLogic.BuildUnrealAesBanner(currentUnrealAesNotice, StudioStrings.English);
        UnrealAesAlertBanner.Visibility = banner.Visible ? Visibility.Visible : Visibility.Collapsed;
        if (!banner.Visible) return;

        UnrealAesAlertTitle.Text = banner.Title;
        UnrealAesAlertDetail.Text = banner.Detail;
        if (FocusUnrealAesKeyBtn != null)
            FocusUnrealAesKeyBtn.Content = banner.ButtonText;
    }

    private void UpdateFilesSummaryAndGuards()
    {
        UpdateUnrealAesBanner();
        var snapshots = currentScannedFiles.Select(f => f.ToSnapshot()).ToList();
        var view = FilesViewLogic.BuildFilesSummary(snapshots, currentUnrealAesNotice, English);

        FilesSelectionSummary.Text = view.SelectionSummary;
        FilesGuardBanner.Visibility = view.ShowGuardBanner ? Visibility.Visible : Visibility.Collapsed;
        if (view.ShowGuardBanner)
        {
            FilesGuardTitle.Text = view.GuardTitle;
            FilesGuardTitle.SetResourceReference(TextBlock.ForegroundProperty, view.GuardTitleBrushKey);
            FilesGuardDetail.Text = view.GuardDetail;
        }
        TranslationFilesGuardText.Text = view.TranslationGuardText;
        if (NavFiles != null) NavFiles.Tag = view.NavTag;
        if (ContinueToBotsBtn != null)
            ContinueToBotsBtn.Visibility = view.ShowContinueButton ? Visibility.Visible : Visibility.Collapsed;
        if (view.RefreshHeaderPrimary)
            UpdateHeaderPrimaryVisibility();
    }

    private void SelectScannedFileRow(object sender, SelectionChangedEventArgs e)
    {
        if (updatingFileSelection) return;
        UpdateSelectedFilePreview(ScannedFilesGrid.SelectedItem as ScannedFileRow);
    }

    private void UpdateSelectedFilePreview(ScannedFileRow? row)
    {
        var preview = FilesViewLogic.BuildSelectedFilePreview(row?.ToSnapshot(), English);
        SelectedFilePathText.Text = preview.PathText;
        SelectedFileReasonText.Text = preview.ReasonText;
        if (row != null) SelectedFileReasonText.Foreground = row.VerdictBrush;
        SelectedFileSamplesText.Text = preview.SamplesText;
        if (IncludeHumanOnlyButton != null)
            IncludeHumanOnlyButton.Visibility = preview.ShowHumanOnlyButton ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void IncludeHumanOnlySelectedFile(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || work != null || updatingFiles || ScannedFilesGrid.SelectedItem is not ScannedFileRow row) return;
        string path = projectPath;
        string pwd = ZipPassword.Password;
        long version = notificationVersion;
        updatingFiles = true;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                new ProjectService(store).SetFileIncluded(row.Path, included: true, humanOnly: true, pwd);
            });
            if (!IsLoaded || projectPath != path) return;
            if (version == notificationVersion) Notify((StudioStrings.English ? $"Enabled human text only in {row.Path}. Technical values are protected." : $"تم تفعيل النصوص البشرية فقط في «{row.Path}» وحماية القيم التقنية من التعديل."));
            RefreshScannedFiles();
            await RefreshRows();
            RefreshFileDependents();
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path && version == notificationVersion) Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
        finally { updatingFiles = false; }
    }

    private async void ToggleScannedFile(object sender, RoutedEventArgs e)
    {
        if (updatingFileSelection || updatingFiles || projectPath == null || work != null) return;
        if (sender is not CheckBox cb || cb.DataContext is not ScannedFileRow row) return;
        bool included = cb.IsChecked == true;
        row.Included = included;
        row.HumanOnlyFilter = false;
        row.IncludedUnits = included ? row.TotalUnits : 0;

        bool wasLazyZero = included && row.TotalUnits == 0;
        string path = projectPath;
        string pwd = ZipPassword.Password;
        long version = notificationVersion;
        updatingFiles = true;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                new ProjectService(store).SetFileIncluded(row.Path, included, humanOnly: false, pwd);
            });
            if (!IsLoaded || projectPath != path) return;
            if (wasLazyZero || simpleMode) RefreshScannedFiles();
            else
            {
                UpdateFilesSummaryAndGuards();
                UpdateSelectedFilePreview(row);
            }
            if (version == notificationVersion) Notify(included
                ? (StudioStrings.English ? $"Enabled {row.Path} for translation." : $"تم تفعيل الملف «{row.Path}» للترجمة.")
                : (StudioStrings.English ? $"Excluded {row.Path} from translation and build changes." : $"تم استبعاد الملف «{row.Path}» (لن يُترجم ولن يُعدّل عند البناء)."));
            await RefreshRows();
            RefreshFileDependents();
        }
        catch (Exception error)
        {
            row.Included = !included;
            if (IsLoaded && projectPath == path)
            {
                if (version == notificationVersion) Notify(StudioStrings.Error(error), NoticeKind.Error);
                RefreshScannedFiles();
            }
        }
        finally { updatingFiles = false; }
    }

    private async void SelectAllScannedFiles(object sender, RoutedEventArgs e) =>
        await ApplyBulkFileSelection(_ => true, StudioStrings.L("تم تفعيل جميع الملفات للترجمة.", "Enabled all files for translation."));

    private async void SelectRecommendedScannedFiles(object sender, RoutedEventArgs e) =>
        await ApplyBulkFileSelection(f => f.Verdict == FileQualityVerdict.Translatable,
            StudioStrings.L("تم تحديد الملفات القابلة للترجمة الصافية فقط واستبعاد الملفات المختلطة والجانبية والتقنية واللغات الإضافية.", "Selected translatable files only. Mixed and technical files are excluded."));

    private async void DeselectAllScannedFiles(object sender, RoutedEventArgs e) =>
        await ApplyBulkFileSelection(_ => false, StudioStrings.L("تم إلغاء تحديد جميع الملفات.", "Deselected all files."));

    private async Task ApplyBulkFileSelection(Func<ScannedFileRow, bool> predicate, string message)
    {
        if (projectPath == null || work != null || updatingFiles || currentScannedFiles.Count == 0) return;
        string path = projectPath;
        var map = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var row in currentScannedFiles)
        {
            bool next = predicate(row);
            row.Included = next;
            row.HumanOnlyFilter = false;
            row.IncludedUnits = next ? row.TotalUnits : 0;
            map[row.Path] = next;
        }

        bool anyLazyIncluded = currentScannedFiles.Any(r => r.Included && r.TotalUnits == 0);
        string pwd = ZipPassword.Password;
        long version = notificationVersion;
        updatingFiles = true;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                new ProjectService(store).SetFilesIncluded(map, pwd);
            });
            if (!IsLoaded || projectPath != path) return;
            if (anyLazyIncluded || simpleMode) RefreshScannedFiles();
            else
            {
                UpdateFilesSummaryAndGuards();
                UpdateSelectedFilePreview(ScannedFilesGrid.SelectedItem as ScannedFileRow);
            }
            if (version == notificationVersion) Notify(message);
            await RefreshRows();
            RefreshFileDependents();
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path)
            {
                if (version == notificationVersion) Notify(StudioStrings.Error(error), NoticeKind.Error);
                RefreshScannedFiles();
            }
        }
        finally { updatingFiles = false; }
    }

    private async void RunAiScout(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || openingProject || updatingFiles) return;
        if (currentScannedFiles.Count == 0)
        {
            Notify(StudioStrings.L("افحص ملفات اللعبة أولاً قبل تشغيل كشّاف الذكاء الاصطناعي.", "Scan game files before running AI Scout."));
            return;
        }
        ProviderOptions options;
        try { options = ReadProvider(); }
        catch (Exception error)
        {
            ShowSetupFailure(error);
            return;
        }

        string password = ZipPassword.Password;
        await Run(async token =>
        {
            bool IsCurrentScout()
            {
                token.ThrowIfCancellationRequested();
                return IsLoaded && !openingProject && projectPath == path;
            }

            static (string Source, string Package, string Version) IdentityOf(ProjectStore store)
            {
                var settings = new ProjectSettings(store);
                return (store.Info.Source, settings.ScannedPackage, settings.ScanVersion);
            }

            Notify(L("جارٍ تحليل الملفات…", "Analyzing files…"), NoticeKind.Progress);
            var (identity, plan) = await Task.Run(async () =>
            {
                using var store = new ProjectStore(path);
                var scope = IdentityOf(store);
                var analysis = await LocalizationScout.AnalyzeAsync(store, options, token);
                token.ThrowIfCancellationRequested();
                if (IdentityOf(store) != scope) throw new InvalidOperationException(L("تغيّر الفحص.", "Scan changed. Run Scout again."));
                return (scope, analysis);
            }, token);
            if (!IsCurrentScout()) return;

            if (plan.Recommendations.Count == 0)
            {
                Notify(StudioStrings.L("لا توجد ملفات مختلطة أو غير محسومة تحتاج تحليل كشّاف الذكاء الاصطناعي — ملفاتك صافية بالفعل.", "No mixed or unresolved files need AI Scout."), NoticeKind.Warning);
                return;
            }

            var dialog = new ScoutPlanWindow(plan) { Owner = this };
            if (dialog.ShowDialog() != true)
            {
                Notify(StudioStrings.L("تم إلغاء تطبيق خطة كشّاف الذكاء الاصطناعي.", "Scout plan cancelled."), NoticeKind.Cancelled);
                return;
            }

            if (!IsCurrentScout()) return;
            var selected = dialog.SelectedClusterIds;
            if (selected.Count == 0)
            {
                Notify(StudioStrings.L("لم يُحدَّد أي صف من توصيات كشّاف الذكاء الاصطناعي.", "No Scout recommendations selected."), NoticeKind.Warning);
                return;
            }

            Notify(StudioStrings.L("جارٍ تطبيق قواعد الاستخراج وتحديث الفحص…", "Applying extraction rules and refreshing the scan…"), NoticeKind.Progress);
            ScoutApplyResult applied;
            try
            {
                applied = await Task.Run(() =>
                {
                    using var store = new ProjectStore(path);
                    token.ThrowIfCancellationRequested();
                    if (IdentityOf(store) != identity) throw new InvalidOperationException(L("تغيّر الفحص.", "Scan changed. Run Scout again."));
                    return new ProjectService(store).ApplyScoutPlan(plan, selected, password, token, identity);
                }, token);
            }
            finally
            {
                if (IsLoaded && !openingProject && projectPath == path) RefreshScannedFiles();
            }
            if (!IsCurrentScout()) return;
            RefreshFileDependents();

            Notify((StudioStrings.English ? $"Applied {applied.AppliedClusters:N0} groups · {applied.IncludedFiles:N0} files included · {applied.ConfiguredRuleFiles:N0} field rules · {applied.ExcludedFiles:N0} excluded · {applied.ActiveUnitsAfterScan:N0} active lines." : $"طُبّقت توصيات {applied.AppliedClusters:N0} مجموعة ({applied.IncludedFiles:N0} ملف مفعّل · {applied.ConfiguredRuleFiles:N0} قاعدة حقول · {applied.ExcludedFiles:N0} مستبعد) — النصوص النشطة الآن: {applied.ActiveUnitsAfterScan:N0}."), NoticeKind.Success);
        });
    }
}
