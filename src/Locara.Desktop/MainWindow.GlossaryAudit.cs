using System.Windows;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private Dictionary<string, GlossaryUnitViolation> glossaryViolationsById = new(StringComparer.Ordinal);
    private GlossaryAuditReport? lastGlossaryAudit;
    private HashSet<string> botNoteUnitIds = new(StringComparer.Ordinal);
    private int botNoteValidSuggestionCount;
    private int botNoteTotalCount;

    // ==================== GLOSSARY CONSISTENCY CHECK ====================

    private void ResetGlossaryAuditState()
    {
        lastGlossaryAudit = null;
        glossaryViolationsById.Clear();
        InvalidateEditorCategoryCache();
        if (BotGlossaryAuditBanner != null) BotGlossaryAuditBanner.Visibility = Visibility.Collapsed;
        UpdateEditorAttention();
        if (EditorChipGlossary != null)
        {
            EditorChipGlossary.Visibility = Visibility.Collapsed;
            EditorChipGlossary.Content = StudioStrings.L("مخالفات المعجم", "Glossary issues");
        }
        if (ReviewStatus == "glossary" && ReviewFilter != null)
            ReviewFilter.SelectedValue = "";
    }

    private async void RunGlossaryAuditClick(object sender, RoutedEventArgs e)
    {
        bool autoFilterInEditor = Tabs.SelectedItem == EditorPage;
        await RunGlossaryAuditCoreAsync(autoFilterInEditor);
    }

    private async Task RunGlossaryAuditCoreAsync(bool autoFilterInEditor = false)
    {
        if (work != null || projectPath is not { } path || !SaveEdits()) return;
        try
        {
            Notify(StudioStrings.L("جارٍ فحص اتّساق السطور المترجمة مع المعجم اليدوي…", "Checking translations against the manual glossary…"), NoticeKind.Progress);
            var report = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return GlossaryConsistencyChecker.AuditProject(store);
            });
            if (!IsLoaded || projectPath != path) return;

            ApplyGlossaryAuditReport(report);
            if (report.ManualTermCount == 0)
            {
                Notify(StudioStrings.L("المعجم اليدوي فارغ — أضف أو ثبّت مصطلحات أولاً ثم أعد الفحص.", "Add or pin manual glossary terms before checking again."));
                return;
            }
            if (report.ViolatingUnitCount == 0)
            {
                Notify((StudioStrings.English ? $"All {report.ScannedUnits:N0} checked lines match the {report.ManualTermCount:N0} manual terms." : $"✓ ممتاز! جميع السطور المفحوصة ({report.ScannedUnits:N0} سطر) متّسقة مع المعجم اليدوي ({report.ManualTermCount:N0} مصطلح)."));
                if (ReviewStatus == "glossary")
                {
                    ReviewFilter.SelectedValue = "";
                    offset = 0;
                    await RefreshRows();
                }
                return;
            }

            Notify((StudioStrings.English ? $"{report.ViolatingUnitCount:N0} lines conflict with the manual glossary ({report.TotalTermViolations:N0} violations)." : $"عُثر على {report.ViolatingUnitCount:N0} سطر يخالف المعجم اليدوي ({report.TotalTermViolations:N0} مخالفة)."));
            if (autoFilterInEditor || ReviewStatus == "glossary")
            {
                ReviewFilter.SelectedValue = "glossary";
                offset = 0;
                await RefreshRows();
            }
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void ApplyGlossaryAuditReport(GlossaryAuditReport report)
    {
        lastGlossaryAudit = report;
        glossaryViolationsById = report.Items.ToDictionary(item => item.Unit.Id, StringComparer.Ordinal);
        InvalidateEditorCategoryCache();

        bool hasViolations = report.ViolatingUnitCount > 0;
        string title = (StudioStrings.English ? $"{report.ViolatingUnitCount:N0} lines conflict with the manual glossary ({report.TotalTermViolations:N0} violations)" : $"عُثر على {report.ViolatingUnitCount:N0} سطر يخالف المعجم اليدوي ({report.TotalTermViolations:N0} مخالفة)");
        string exactPart = report.ExactFixableCount > 0
            ? (StudioStrings.English ? $" · {report.ExactFixableCount:N0} exact matches can be updated now" : $" · يمكن تحديث {report.ExactFixableCount:N0} سطر متطابق 100% فوراً")
            : "";
        string detail = (StudioStrings.English ? $"Checked {report.ScannedUnits:N0} translated lines against {report.ManualTermCount:N0} approved terms{exactPart}." : $"فُحص {report.ScannedUnits:N0} سطر مترجم مقابل {report.ManualTermCount:N0} مصطلحاً معتمداً{exactPart}.");

        if (BotGlossaryAuditBanner != null)
        {
            BotGlossaryAuditBanner.Visibility = hasViolations ? Visibility.Visible : Visibility.Collapsed;
            BotGlossaryAuditTitle.Text = title;
            BotGlossaryAuditDetail.Text = detail;
            BotGlossaryExactFixBtn.Visibility = report.ExactFixableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            BotGlossaryExactFixBtn.Content = (StudioStrings.English ? $"Update exact matches ({report.ExactFixableCount:N0})" : $"تحديث المطابقات التامة ({report.ExactFixableCount:N0})");
        }

        if (GlossaryAuditBanner != null)
        {
            GlossaryAuditBannerTitle.Text = title;
            GlossaryAuditBannerDetail.Text = detail;
            EditorGlossaryExactFixBtn.Visibility = report.ExactFixableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            EditorGlossaryExactFixBtn.Content = (StudioStrings.English ? $"Update exact matches ({report.ExactFixableCount:N0})" : $"تحديث المطابقات التامة ({report.ExactFixableCount:N0})");
            UpdateEditorAttention();
        }

        if (EditorChipGlossary != null)
        {
            EditorChipGlossary.Visibility = hasViolations ? Visibility.Visible : Visibility.Collapsed;
            EditorChipGlossary.Content = hasViolations ? (StudioStrings.English ? $"Glossary violations ({report.ViolatingUnitCount:N0})" : $"مخالفات المعجم ({report.ViolatingUnitCount:N0})") : StudioStrings.L("مخالفات المعجم", "Glossary issues");
        }
    }

    private async void FilterGlossaryViolationsClick(object sender, RoutedEventArgs e)
    {
        if (lastGlossaryAudit is not { ViolatingUnitCount: > 0 }) return;
        SelectStage(EditorPage);
        Search.Clear();
        offset = 0;
        ReviewFilter.SelectedValue = "glossary";
        await RefreshRows();
    }

    private void DismissBotGlossaryBannerClick(object sender, RoutedEventArgs e)
    {
        if (BotGlossaryAuditBanner != null)
            BotGlossaryAuditBanner.Visibility = Visibility.Collapsed;
    }

    private async void ExitGlossaryFilterClick(object sender, RoutedEventArgs e)
    {
        offset = 0;
        ReviewFilter.SelectedValue = "";
        await RefreshRows();
    }

    private async void ApplyExactGlossaryFixesClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || lastGlossaryAudit is not { ExactFixableCount: > 0 } audit || !SaveEdits()) return;
        try
        {
            int fixedCount = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return GlossaryConsistencyChecker.ApplyExactTermFixes(store, audit.Items);
            });
            if (!IsLoaded || projectPath != path) return;
            if (fixedCount > 0)
            {
                InvalidateEditorCategoryCache();
                SyncProjectApprovedToSharedMemoryBackground(path);
            }
            Notify(fixedCount == 0
                ? StudioStrings.L("لم تتبقَ مطابقات تامة للتحديث.", "No exact matches left to update.")
                : (StudioStrings.English ? $"Updated {fixedCount:N0} exact matches from the manual glossary." : $"تم تحديث {fixedCount:N0} سطر متطابق 100% وفق المعجم اليدوي."), fixedCount == 0 ? NoticeKind.Warning : NoticeKind.Success);
            await RunGlossaryAuditCoreAsync(autoFilterInEditor: ReviewStatus == "glossary");
            await RefreshRows();
            UpdateOverview();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void RetranslateGlossaryViolationsClick(object sender, RoutedEventArgs e)
    {
        if (work != null || lastGlossaryAudit is not { ViolatingUnitCount: > 0 } audit) return;
        var violatingUnits = audit.Items.Select(i => i.Unit).ToList();
        await StartTargetedGlossaryReviewAsync(violatingUnits);
    }

    // ==================== ACTIONABLE BOT AUDITOR NOTES ====================

    private void ResetBotNotesState()
    {
        botNoteUnitIds = new HashSet<string>(StringComparer.Ordinal);
        botNoteValidSuggestionCount = 0;
        botNoteTotalCount = 0;
        InvalidateEditorCategoryCache();
        UpdateEditorAttention();
        if (EditorChipBotNotes != null)
        {
            EditorChipBotNotes.Visibility = Visibility.Collapsed;
            EditorChipBotNotes.Content = StudioStrings.L("ملاحظات المدقق", "Reviewer notes");
        }
        if (ReviewStatus == "bot-notes" && ReviewFilter != null)
            ReviewFilter.SelectedValue = "";
    }

    private void ApplyBotNotesState(HashSet<string> flaggedUnitIds, int validSuggestionCount, int totalNotesCount)
    {
        bool idsChanged = !botNoteUnitIds.SetEquals(flaggedUnitIds);
        botNoteUnitIds = new HashSet<string>(flaggedUnitIds, StringComparer.Ordinal);
        botNoteValidSuggestionCount = Math.Max(0, validSuggestionCount);
        botNoteTotalCount = Math.Max(totalNotesCount, botNoteUnitIds.Count);
        if (idsChanged)
            InvalidateEditorCategoryCache();

        if (EditorChipBotNotes != null)
        {
            bool hasNotes = botNoteUnitIds.Count > 0;
            EditorChipBotNotes.Visibility = hasNotes ? Visibility.Visible : Visibility.Collapsed;
            EditorChipBotNotes.Content = hasNotes ? (StudioStrings.English ? $"Review notes ({botNoteUnitIds.Count:N0})" : $"ملاحظات المدقق ({botNoteUnitIds.Count:N0})") : StudioStrings.L("ملاحظات المدقق", "Reviewer notes");
        }
        UpdateBotNotesAuditBanner();
    }

    private void UpdateBotNotesAuditBanner(string? currentFilter = null)
    {
        if (BotNotesAuditBanner == null) return;
        string filter = currentFilter ?? ReviewStatus;
        if (filter != "bot-notes" || botNoteUnitIds.Count == 0)
        {
            UpdateEditorAttention();
            return;
        }

        BotNotesAuditBannerTitle.Text = (StudioStrings.English ? $"Reviewer notes · {botNoteUnitIds.Count:N0} lines need review" : $"ملاحظات المدقق: {botNoteUnitIds.Count:N0} سطر بحاجة إلى مراجعة");
        BotNotesAuditBannerDetail.Text = botNoteValidSuggestionCount > 0
            ? (StudioStrings.English ? $"{botNoteValidSuggestionCount:N0} suggestions available. Apply valid suggestions after quality checks." : $"يوجد {botNoteValidSuggestionCount:N0} مقترح جاهز من البوت المدقق — يمكنك تطبيق السليم منها فوراً أو إعادة محاولة هذه الأسطر بالبوت.")
            : StudioStrings.L("راجع هذه الأسطر يدوياً في المحرّر أو أعد محاولتها بالبوت فقط.", "Review these lines manually in the editor or retry only these lines with the model.");

        if (EditorApplyBotNotesBtn != null)
        {
            EditorApplyBotNotesBtn.Visibility = botNoteValidSuggestionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            EditorApplyBotNotesBtn.Content = (StudioStrings.English ? $"Apply valid suggestions ({botNoteValidSuggestionCount:N0})" : $"تطبيق مقترحات المدقق السليمة ({botNoteValidSuggestionCount:N0})");
            EditorApplyBotNotesBtn.IsEnabled = work == null;
        }
        if (EditorRetryBotNotesBtn != null)
            EditorRetryBotNotesBtn.IsEnabled = work == null;
        UpdateEditorAttention();
    }

    private async void ApplyValidBotNoteSuggestionsClick(object sender, RoutedEventArgs e) =>
        await ApplyValidBotNoteSuggestionsCoreAsync();

    private async Task ApplyValidBotNoteSuggestionsCoreAsync()
    {
        if (work != null || projectPath is not { } path || !SaveEdits()) return;
        bool approve = AllowAutomaticApproval;
        try
        {
            var outcome = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                var team = new TranslationTeam(store);
                int applied = team.ApplyValidNoteSuggestions(approve: approve);
                var latest = team.Latest;
                var remainingIds = latest == null ? new HashSet<string>(StringComparer.Ordinal) : team.ReadFlaggedNoteUnitIds(latest);
                var remainingNotes = latest == null ? Array.Empty<TeamNote>() : team.Notes(latest);
                int remainingValid = remainingNotes.Count(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.Suggestion));
                return (Applied: applied, RemainingIds: remainingIds, RemainingValid: remainingValid, RemainingTotal: remainingNotes.Count);
            });
            if (!IsLoaded || projectPath != path) return;

            ApplyBotNotesState(outcome.RemainingIds, outcome.RemainingValid, outcome.RemainingTotal);
            if (outcome.Applied > 0)
            {
                InvalidateEditorCategoryCache();
                if (approve) SyncProjectApprovedToSharedMemoryBackground(path);
                Notify((StudioStrings.English ? $"Applied {outcome.Applied:N0} valid suggestions." : $"طُبّق {outcome.Applied:N0} مقترح سليم من ملاحظات المدقق."));
                UpdateOverview();
                if (botNoteUnitIds.Count == 0 && ReviewStatus == "bot-notes")
                {
                    offset = 0;
                    ReviewFilter.SelectedValue = "";
                }
                await RefreshRows();
            }
            else
            {
                Notify(StudioStrings.L("لا توجد مقترحات جاهزة تجتاز فحص الرموز والمعجم والجودة تلقائياً — راجعها أو أعد المحاولة بالبوت.", "No suggestions passed placeholder, glossary and quality checks. Review or retry with the model."), NoticeKind.Warning);
            }
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void ExitBotNotesFilterClick(object sender, RoutedEventArgs e)
    {
        offset = 0;
        ReviewFilter.SelectedValue = "";
        await RefreshRows();
    }
}
