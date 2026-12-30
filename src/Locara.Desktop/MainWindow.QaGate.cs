using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

/// <summary>Pre-build QA readiness gate card on the packages page and its editor jump-links.</summary>
public partial class MainWindow
{
    private PreBuildQaReport? lastQaReport;
    private HashSet<string> lengthWarningUnitIds = new(StringComparer.Ordinal);
    private int qaGateRequest;

    private void RefreshQaGate() => _ = RefreshQaGateAsync();

    private void ResetQaGateState()
    {
        qaGateRequest++;
        lastQaReport = null;
        lengthWarningUnitIds = new HashSet<string>(StringComparer.Ordinal);
        if (EditorChipLength != null)
        {
            EditorChipLength.Visibility = Visibility.Collapsed;
            EditorChipLength.Content = StudioStrings.L("تحذيرات الطول", "Length warnings");
        }
        if (ReviewStatus == "length" && ReviewFilter != null)
            ReviewFilter.SelectedValue = "";
        ResetQaGateUi();
        UpdateLengthAuditBanner();
    }

    private void ResetQaGateUi()
    {
        if (QaGateCard == null) return;
        SetQaBadge("…", "TextMuted", "BgSubtle", "BorderSubtle");
        QaGateSummaryText.Text = StudioStrings.L("افتح مشروعاً وافحص الملفات لتفعيل بوابة الجاهزية.", "Open a project and scan files to check readiness.");
        foreach (var (count, button) in QaRows())
        {
            count.Text = "—";
            count.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            button.IsEnabled = false;
        }
        if (QaLabelLength != null) QaLabelLength.Text = StudioStrings.L("تحذيرات طول الواجهة", "UI length warnings");
        if (QaFixLengthBotButton != null) QaFixLengthBotButton.IsEnabled = false;
        SetQaDetailsExpanded(false);
    }

    private void SetQaDetailsExpanded(bool expanded)
    {
        if (QaGateDetailsPanel != null)
            QaGateDetailsPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (QaGateToggleBtn != null)
            QaGateToggleBtn.Content = expanded ? L("إخفاء ▴", "Hide ▴") : L("التفاصيل ▾", "Details ▾");
    }

    private IEnumerable<(TextBlock Count, Button Fix)> QaRows()
    {
        yield return (QaCountIssues, QaFixIssuesButton);
        yield return (QaCountGlossary, QaFixGlossaryButton);
        yield return (QaCountPending, QaFixPendingButton);
        yield return (QaCountLength, QaFixLengthButton);
    }

    private void SetQaBadge(string text, string fgKey, string bgKey, string borderKey)
    {
        QaGateBadgeText.Text = text;
        QaGateBadgeText.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
        QaGateBadge.SetResourceReference(Border.BackgroundProperty, bgKey);
        QaGateBadge.SetResourceReference(Border.BorderBrushProperty, borderKey);
    }

    private async Task<PreBuildQaReport?> RefreshQaGateAsync()
    {
        if (QaGateCard == null) return null;
        if (projectPath is not { } path)
        {
            ResetQaGateUi();
            return null;
        }
        if (work != null) return null;

        int request = ++qaGateRequest;
        QaGateRescanButton.IsEnabled = false;
        SetQaBadge(L("جارٍ الفحص…", "Checking…"), "TextMuted", "BgSubtle", "BorderSubtle");
        try
        {
            var report = await Task.Run(() =>
            {
                using var store = ProjectStore.OpenReadOnly(path);
                return PreBuildQaGate.Evaluate(store);
            });
            if (!IsLoaded || request != qaGateRequest || projectPath != path) return null;
            ApplyQaReport(report);
            return report;
        }
        catch (Exception error)
        {
            if (IsLoaded && request == qaGateRequest && projectPath == path)
            {
                SetQaBadge(L("تعذّر الفحص", "Check failed"), "WarningFg", "WarningBg", "WarningFg");
                QaGateSummaryText.Text = StudioStrings.Error(error);
            }
            return null;
        }
        finally
        {
            if (request == qaGateRequest && QaGateRescanButton != null)
                QaGateRescanButton.IsEnabled = true;
        }
    }

    private void ApplyQaReport(PreBuildQaReport report)
    {
        lastQaReport = report;
        UpdateDeliveryGuide();
        lengthWarningUnitIds = new HashSet<string>(report.LengthWarnings.UnitIds, StringComparer.Ordinal);
        var view = CostAndQaFormatting.BuildQaGatePresentation(report, isBusy: work != null, English);

        if (QaGateCard != null)
        {
            SetQaBadge(view.Badge.Text, view.Badge.ForegroundKey, view.Badge.BackgroundKey, view.Badge.BorderKey);
            QaGateSummaryText.Text = view.SummaryText;

            var rows = QaRows().ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                var row = view.Rows[i];
                rows[i].Count.Text = row.CountText;
                rows[i].Count.SetResourceReference(TextBlock.ForegroundProperty, row.ForegroundKey);
                rows[i].Fix.IsEnabled = row.CanFix;
            }
            QaLabelLength.Text = view.LengthLabelText;
            QaFixLengthBotButton.IsEnabled = view.CanFixLengthBot;
            SetQaDetailsExpanded(view.ExpandDetails);
        }

        if (EditorChipLength != null)
        {
            EditorChipLength.Visibility = view.ShowLengthChip ? Visibility.Visible : Visibility.Collapsed;
            EditorChipLength.Content = view.LengthChipText;
        }
        UpdateLengthAuditBanner();
    }

    private void UpdateLengthAuditBanner(string? currentFilter = null)
    {
        if (LengthAuditBanner == null) return;
        string filter = currentFilter ?? ReviewStatus;
        if (filter != "length" || lastQaReport is not { LengthWarnings.Count: > 0 } report)
        {
            UpdateEditorAttention();
            return;
        }

        var banner = CostAndQaFormatting.BuildLengthAuditBanner(report, StudioStrings.English);
        LengthAuditBannerTitle.Text = banner.Title;
        LengthAuditBannerDetail.Text = banner.Detail;
        EditorShortenOverflowBtn.Content = banner.ShortenOverflowLabel;
        EditorShortenOverflowBtn.Visibility = banner.ShowShortenOverflow ? Visibility.Visible : Visibility.Collapsed;
        EditorShortenAllLengthBtn.IsEnabled = work == null;
        EditorShortenOverflowBtn.IsEnabled = work == null;
        UpdateEditorAttention();
    }

    private async void ExitLengthFilterClick(object sender, RoutedEventArgs e)
    {
        offset = 0;
        ReviewFilter.SelectedValue = "";
        await RefreshRows();
    }

    private async void ShortenLengthWarningsWithBotClick(object sender, RoutedEventArgs e)
    {
        if (work != null || lastQaReport is not { LengthWarnings.Count: > 0 } report || !SaveEdits()) return;
        var overflowIds = report.LengthOverflowUnitIds ?? [];
        IReadOnlyList<string> targetIds;
        if (overflowIds.Count > 0 && overflowIds.Count < report.LengthWarnings.Count)
        {
            var choice = MessageBox.Show(this,
                StudioStrings.L("اختر نطاق الاختصار بالبوت:\n\n", "Choose which lines to shorten\n\n") +
                (StudioStrings.English ? $"• Yes — critical overflows only ({overflowIds.Count:N0} lines)\n" : $"• نعم: اختصار حالات الفيض الحرج فقط ({overflowIds.Count:N0} سطر — موصى به وأوفر للتوكنز)\n") +
                (StudioStrings.English ? $"• No — all length warnings ({report.LengthWarnings.Count:N0} lines)\n" : $"• لا: اختصار جميع تحذيرات الطول ({report.LengthWarnings.Count:N0} سطر)\n") +
                StudioStrings.L("• إلغاء: إلغاء", "• Cancel — leave unchanged"),
                StudioStrings.L("اختصار بالبوت", "AI shorten"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Cancel) return;
            targetIds = choice == MessageBoxResult.Yes ? overflowIds : report.LengthWarnings.UnitIds;
        }
        else
        {
            var confirm = MessageBox.Show(this,
                (StudioStrings.English ? $"The model will shorten {report.LengthWarnings.Count:N0} long lines to the suggested limits and leave other lines unchanged. Continue?" : $"سيختصر البوت {report.LengthWarnings.Count:N0} سطراً طويلاً وفق حد الأحرف المقترح، ولن يمسّ الأسطر السليمة. متابعة؟"),
                StudioStrings.L("اختصار بالبوت", "AI shorten"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
            targetIds = report.LengthWarnings.UnitIds;
        }
        await StartTargetedLengthShorteningAsync(targetIds);
    }

    private async void ShortenLengthOverflowOnlyClick(object sender, RoutedEventArgs e)
    {
        if (work != null || lastQaReport is not { LengthWarnings.Count: > 0 } report || !SaveEdits()) return;
        var overflowIds = report.LengthOverflowUnitIds ?? [];
        if (overflowIds.Count == 0) return;
        await StartTargetedLengthShorteningAsync(overflowIds);
    }

    private async void ShortenAllLengthWarningsClick(object sender, RoutedEventArgs e)
    {
        if (work != null || lastQaReport is not { LengthWarnings.Count: > 0 } report || !SaveEdits()) return;
        await StartTargetedLengthShorteningAsync(report.LengthWarnings.UnitIds);
    }

    private void QaGateToggleClick(object sender, RoutedEventArgs e)
    {
        if (QaGateDetailsPanel == null) return;
        SetQaDetailsExpanded(QaGateDetailsPanel.Visibility != Visibility.Visible);
    }

    private async void QaGateRescanClick(object sender, RoutedEventArgs e)
    {
        if (!SaveEdits()) return;
        var report = await RefreshQaGateAsync();
        if (report != null && IsLoaded)
            Notify(QaSummary(report), report.HasBlockers ? NoticeKind.Warning : NoticeKind.Neutral);
    }

    private async void QaGateFixClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || work != null || lastQaReport is not { } report || !SaveEdits())
            return;

        if (key == "glossary")
            ApplyGlossaryAuditReport(report.GlossaryAudit);

        await OpenEditorFilter(key);
    }

    private static string QaSummary(PreBuildQaReport report) =>
        CostAndQaFormatting.FormatQaSummary(report, English);

    private static string BuildQaConfirmSection(PreBuildQaReport? report) =>
        CostAndQaFormatting.BuildQaConfirmSection(report, English);
}
