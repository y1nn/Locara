using System.Windows;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool loadingSharedMemoryPref;

    private async void OpenChatBridgeClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || !SaveEdits()) return;
        string mode = TranslationMode?.SelectedValue as string ?? "all-pending";
        ChatBridgeUnitFilter initialFilter = mode == "review-drafts"
            ? ChatBridgeUnitFilter.DraftsForReview
            : ChatBridgeUnitFilter.PendingOnly;

        PreRunEstimateScope scope = mode == "editor-scope"
            ? PreRunEstimateScope.ExplicitUnits
            : PreRunEstimateScope.AllPending;
        IReadOnlyList<Unit>? explicitUnits = null;
        if (scope == PreRunEstimateScope.ExplicitUnits)
        {
            string search = Search.Text, filter = ReviewStatus;
            ContentCategory editorCat = ReadEditorCategoryFilter();
            HashSet<string>? editorIds = CaptureEditorUnitIdFilter(filter);
            try
            {
                explicitUnits = await Task.Run(() =>
                {
                    using var project = ProjectStore.OpenReadOnly(path);
                    string engine = new ProjectSettings(project).ScannedEngine;
                    return (IReadOnlyList<Unit>)project.FilteredUnits(search, filter, editorIds, editorCat, engine, offset: 0, limit: -1);
                });
            }
            catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }
        }

        if (!IsLoaded || projectPath != path || work != null) return;
        ClearNotification();
        var dialog = new ChatBridgeWindow(path, scannedEngine, scope, explicitUnits, initialFilter) { Owner = this };
        dialog.ShowDialog();

        if (dialog.TotalSavedCount > 0)
        {
            if (dialog.AllNewlyApprovedPairs.Count > 0)
                RecordApprovedInSharedMemoryBackground(dialog.AllNewlyApprovedPairs, scannedEngine);
            InvalidateEditorCategoryCache();
            RefreshContentCategoriesAsync();
            UpdateOverview();
            _ = RefreshRows();
            SchedulePreRunCostEstimate();
            Notify(L($"حُفظت {dialog.TotalSavedCount:N0} ترجمة.", $"Saved {dialog.TotalSavedCount:N0} translations.")
                + (dialog.HadSkippedRows ? L(" راجع الأسطر المتخطاة أو الأخطاء.", " Check skipped lines or errors.") : ""),
                dialog.HadSkippedRows ? NoticeKind.Warning : NoticeKind.Success);
        }
    }

    private async Task RefreshSharedMemoryBadgeAsync()
    {
        try
        {
            var stats = await Task.Run(() =>
            {
                using var tm = SharedTranslationMemory.OpenExistingReadOnly();
                return tm?.GetStats() ?? new SharedMemoryStats(0, 0, "");
            });
            if (!IsLoaded) return;
            if (SharedMemoryBadge != null)
            {
                SharedMemoryBadge.Text = stats.TotalEntries > 0
                    ? (StudioStrings.English ? $"Shared memory · {stats.TotalEntries:N0} available lines" : $"الذاكرة المشتركة: {stats.TotalEntries:N0} نص جاهز")
                    : StudioStrings.L("الذاكرة المشتركة: فارغة بعد", "Shared memory · empty");
                SharedMemoryBadge.Visibility = Visibility.Visible;
            }
            if (SharedMemorySettingsStats != null)
            {
                SharedMemorySettingsStats.Text = (StudioStrings.English ? $"{stats.TotalEntries:N0} approved lines · used {stats.TotalReuses:N0} times" : $"المحفوظ حالياً: {stats.TotalEntries:N0} نص معتمد · إجمالي الاستخدام: {stats.TotalReuses:N0} مرة");
            }
        }
        catch { }
    }

    private void UseSharedMemoryPrefillChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || loadingSharedMemoryPref) return;
        UpdateBotAdvancedSummary();
        SchedulePreRunCostEstimate();
        if (projectPath is not { } path) return;
        bool enabled = UseSharedMemoryPrefill?.IsChecked == true;
        try
        {
            using var store = new ProjectStore(path);
            new ProjectSettings(store).UseSharedMemoryPrefill = enabled;
        }
        catch { }
    }

    private void RecordApprovedInSharedMemoryBackground(IReadOnlyList<(string Source, string Target)> pairs, string engine)
    {
        if (pairs.Count == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                using var tm = SharedTranslationMemory.OpenDefault();
                int recorded = tm.RecordApproved(pairs, engine);
                if (recorded > 0)
                    Dispatcher.BeginInvoke(() => _ = RefreshSharedMemoryBadgeAsync());
            }
            catch { }
        });
    }

    private void SyncProjectApprovedToSharedMemoryBackground(string path)
    {
        _ = Task.Run(() =>
        {
            try
            {
                using var store = new ProjectStore(path);
                using var tm = SharedTranslationMemory.OpenDefault();
                int recorded = tm.SyncApprovedFromProject(store);
                if (recorded > 0)
                    Dispatcher.BeginInvoke(() => _ = RefreshSharedMemoryBadgeAsync());
            }
            catch { }
        });
    }

    private async void SyncSharedMemoryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        try
        {
            int count = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                using var tm = SharedTranslationMemory.OpenDefault();
                return tm.SyncApprovedFromProject(store);
            });
            Notify(count == 0
                ? StudioStrings.L("لا توجد نصوص معتمدة قابلة للمزامنة في المشروع الحالي.", "No approved lines to sync in this project.")
                : (StudioStrings.English ? $"Synced {count:N0} approved translations to shared memory." : $"تمت مزامنة {count:N0} ترجمة معتمدة إلى الذاكرة المشتركة."), count == 0 ? NoticeKind.Warning : NoticeKind.Success);
            await RefreshSharedMemoryBadgeAsync();
            SchedulePreRunCostEstimate();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void ClearSharedMemoryClick(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        if (MessageBox.Show(this,
            StudioStrings.L("سيتم مسح جميع النصوص المحفوظة في الذاكرة المشتركة عابرة للمشاريع دون المساس بمشاريعك الحالية. هل تريد المتابعة؟", "Clear all shared translation memory across projects? Existing project data will remain intact."),
            StudioStrings.L("مسح الذاكرة المشتركة", "Clear shared memory"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            await Task.Run(() =>
            {
                using var tm = SharedTranslationMemory.OpenDefault();
                tm.Clear();
            });
            Notify(StudioStrings.L("مُسحت الذاكرة المشتركة بنجاح.", "Shared memory cleared."));
            await RefreshSharedMemoryBadgeAsync();
            SchedulePreRunCostEstimate();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }
}
