using System.Text;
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
            EditorChipLength.Content = "تحذيرات الطول";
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
        QaGateSummaryText.Text = "افتح مشروعاً وافحص الملفات لتفعيل بوابة الجاهزية.";
        foreach (var (count, button) in QaRows())
        {
            count.Text = "—";
            count.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            button.IsEnabled = false;
        }
        if (QaLabelLength != null) QaLabelLength.Text = "تحذيرات طول الواجهة";
        if (QaFixLengthBotButton != null) QaFixLengthBotButton.IsEnabled = false;
        SetQaDetailsExpanded(false);
    }

    private void SetQaDetailsExpanded(bool expanded)
    {
        if (QaGateDetailsPanel != null)
            QaGateDetailsPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (QaGateToggleBtn != null)
            QaGateToggleBtn.Content = expanded ? "إخفاء ▴" : "التفاصيل ▾";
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
        SetQaBadge("جارٍ الفحص…", "TextMuted", "BgSubtle", "BorderSubtle");
        try
        {
            var report = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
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
                SetQaBadge("تعذّر الفحص", "WarningFg", "WarningBg", "WarningFg");
                QaGateSummaryText.Text = error.Message;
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
        lengthWarningUnitIds = new HashSet<string>(report.LengthWarnings.UnitIds, StringComparer.Ordinal);

        if (QaGateCard != null)
        {
            switch (report.Level)
            {
                case QaReadinessLevel.Blocked:
                    SetQaBadge(
                        report.BlockingScanErrors.Count > 0 ? "محظور — أخطاء فحص" : "أخطاء حرجة — ستُستبعد أسطر",
                        "DangerFg", "DangerBg", "DangerFg");
                    break;
                case QaReadinessLevel.WarningsOnly:
                    SetQaBadge("جاهز مع تنبيهات", "WarningFg", "WarningBg", "WarningFg");
                    break;
                default:
                    SetQaBadge("جاهز ✓", "SuccessFg", "SuccessBg", "SuccessFg");
                    break;
            }
            QaGateSummaryText.Text = report.Summary;

            var categories = new[] { report.TokenErrors, report.GlossaryViolations, report.UntranslatedUnits, report.LengthWarnings };
            var rows = QaRows().ToList();
            for (int i = 0; i < rows.Count; i++)
            {
                var category = categories[i];
                rows[i].Count.Text = category.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                string fgKey = category.Count == 0 ? "SuccessFg" : category.IsBlocking ? "DangerFg" : "WarningFg";
                rows[i].Count.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                rows[i].Fix.IsEnabled = category.Count > 0 && work == null;
            }
            int lengthTotal = report.LengthWarnings.Count;
            int overflow = report.OverflowUnitIds.Count;
            int mild = Math.Max(0, lengthTotal - overflow);
            QaLabelLength.Text = lengthTotal == 0 ? "تحذيرات طول الواجهة"
                : overflow > 0 && mild > 0 ? $"تحذيرات طول الواجهة ({overflow:N0} فيض حرج · {mild:N0} تنبيه خفيف)"
                : overflow > 0 ? $"تحذيرات طول الواجهة ({overflow:N0} فيض حرج)"
                : $"تحذيرات طول الواجهة ({mild:N0} تنبيه خفيف)";
            QaFixLengthBotButton.IsEnabled = lengthTotal > 0 && work == null;
            SetQaDetailsExpanded(report.Level is QaReadinessLevel.WarningsOnly or QaReadinessLevel.Blocked);
        }

        if (EditorChipLength != null)
        {
            bool hasLength = report.LengthWarnings.Count > 0;
            EditorChipLength.Visibility = hasLength ? Visibility.Visible : Visibility.Collapsed;
            EditorChipLength.Content = hasLength ? $"تحذيرات الطول ({report.LengthWarnings.Count:N0})" : "تحذيرات الطول";
        }
        UpdateLengthAuditBanner();
    }

    private void UpdateLengthAuditBanner(string? currentFilter = null)
    {
        if (LengthAuditBanner == null) return;
        string filter = currentFilter ?? ReviewStatus;
        if (filter != "length" || lastQaReport is not { LengthWarnings.Count: > 0 } report)
        {
            LengthAuditBanner.Visibility = Visibility.Collapsed;
            return;
        }

        int total = report.LengthWarnings.Count;
        int overflow = report.OverflowUnitIds.Count;
        int mild = Math.Max(0, total - overflow);
        LengthAuditBannerTitle.Text = $"تحذيرات طول الواجهة: {total:N0} سطر";
        LengthAuditBannerDetail.Text = overflow > 0 && mild > 0
            ? $"{overflow:N0} فيض حرج (تتجاوز الحد بوضوح) · {mild:N0} تنبيه خفيف. اختصار الفيض الحرج فقط أوفر للتوكنز."
            : overflow > 0 ? $"{overflow:N0} سطر بفيض حرج يتجاوز حد الأحرف المقترح."
            : $"{mild:N0} تنبيه خفيف قريب من حد الأحرف المقترح.";
        EditorShortenOverflowBtn.Content = $"اختصار الفيض الحرج فقط بالبوت ({overflow:N0})";
        EditorShortenOverflowBtn.Visibility = overflow > 0 && overflow < total ? Visibility.Visible : Visibility.Collapsed;
        EditorShortenAllLengthBtn.IsEnabled = work == null;
        EditorShortenOverflowBtn.IsEnabled = work == null;
        LengthAuditBanner.Visibility = Visibility.Visible;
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
                "اختر نطاق الاختصار بالبوت:\n\n" +
                $"• نعم: اختصار حالات الفيض الحرج فقط ({overflowIds.Count:N0} سطر — موصى به وأوفر للتوكنز)\n" +
                $"• لا: اختصار جميع تحذيرات الطول ({report.LengthWarnings.Count:N0} سطر)\n" +
                "• إلغاء: إلغاء",
                "اختصار بالبوت", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (choice == MessageBoxResult.Cancel) return;
            targetIds = choice == MessageBoxResult.Yes ? overflowIds : report.LengthWarnings.UnitIds;
        }
        else
        {
            var confirm = MessageBox.Show(this,
                $"سيختصر البوت {report.LengthWarnings.Count:N0} سطراً طويلاً وفق حد الأحرف المقترح، ولن يمسّ الأسطر السليمة. متابعة؟",
                "اختصار بالبوت", MessageBoxButton.YesNo, MessageBoxImage.Question);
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
            Status.Text = report.Summary;
    }

    private async void QaGateFixClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || work != null || lastQaReport is not { } report || !SaveEdits())
            return;

        if (key == "glossary")
            ApplyGlossaryAuditReport(report.GlossaryAudit);

        SelectStage(EditorPage);
        Search.Clear();
        offset = 0;
        ReviewFilter.SelectedValue = key;
        await RefreshRows();
    }

    private static string BuildQaConfirmSection(PreBuildQaReport? report)
    {
        if (report == null) return "";
        if (!report.HasBlockers && report.GlossaryViolations.Count == 0 && report.LengthWarnings.Count == 0
            && report.UntranslatedUnits.Count == 0)
            return "";

        var sb = new StringBuilder();
        sb.Append("\n\n");
        if (report.BlockingScanErrors.Count > 0)
        {
            sb.Append("⛔ أخطاء فحص تمنع البناء: ").Append(report.Summary).Append('\n');
            sb.Append("يجب معالجة أخطاء الفحص وإعادة الفحص قبل التثبيت.");
        }
        else if (report.HasBlockers)
        {
            sb.Append("⚠ أخطاء حرجة من بوابة الجاهزية: ").Append(report.Summary).Append('\n');
            sb.Append("ستُستبعد أسطر الرموز المفقودة أو المتعارضة من البناء تلقائياً وتبقى بنصّها الأصلي — يُنصح بإصلاحها في المحرّر أولاً.");
        }
        else
        {
            sb.Append("⚠ تنبيهات بوابة الجاهزية (لا تمنع التثبيت):");
        }
        foreach (var category in new[] { report.GlossaryViolations, report.UntranslatedUnits, report.LengthWarnings })
        {
            if (category.Count > 0)
                sb.Append("\n• ").Append(category.Title).Append(": ").Append(category.Count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}
