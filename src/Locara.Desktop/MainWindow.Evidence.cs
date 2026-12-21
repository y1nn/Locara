using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

public partial class MainWindow
{
    private void ShowEvidenceReport(string path)
    {
        var panel = new StackPanel();
        var dialog = ToolWindow((string)FindResource("UiEvidence"), "EvidenceReport", panel, 750, 590);
        panel.Children.Add(ToolText(L("يجمع التقرير أعدادًا ونتائج فحص محلية دون النصوص أو المسارات. تخص ملاحظتك هذا التقرير فقط.",
            "Only counts and local check results are exported. Text and paths are excluded. Your observation applies to this report only.")));
        var actions = new WrapPanel();
        panel.Children.Add(actions);
        var quick = ToolButton(L("تقرير سريع", "Quick report"), "EvidenceQuick", (_, _) => { });
        var deep = ToolButton(L("فحص معمّق", "Deep inspection"), "EvidenceDeep", (_, _) => { });
        var save = ToolButton(L("حفظ نسخة نصية", "Save text copy"), "EvidenceSave", (_, _) => { });
        actions.Children.Add(quick);
        actions.Children.Add(deep);
        actions.Children.Add(save);
        var observation = new ComboBox
        {
            ItemsSource = new[] { L("لم أختبر العرض داخل التطبيق", "In-app appearance untested"),
                L("اختبرت هذه الحزمة وظهر النص بشكل سليم", "I tested this package and the text looked correct"),
                L("اختبرت هذه الحزمة ولاحظت مشكلات", "I tested this package and observed issues") },
            SelectedIndex = 0, Margin = new Thickness(0, 6, 0, 6)
        };
        AutomationProperties.SetAutomationId(observation, "EvidenceObservation");
        AutomationProperties.SetName(observation, L("نتيجة التجربة اليدوية", "Manual appearance check"));
        panel.Children.Add(observation);
        var feedback = ToolText("");
        AutomationProperties.SetAutomationId(feedback, "EvidenceStatus");
        panel.Children.Add(feedback);
        var body = ToolText("");
        AutomationProperties.SetAutomationId(body, "EvidenceText");
        panel.Children.Add(body);
        ProjectEvidence? captured = null;
        using var stop = new CancellationTokenSource();
        var token = stop.Token;
        dialog.Closed += (_, _) => stop.Cancel();
        void Render()
        {
            body.Text = captured?.Render(!StudioStrings.English, (AppearanceObservation)observation.SelectedIndex) ?? "";
        }
        async Task Capture(ScanCoverageMode mode)
        {
            captured = null;
            quick.IsEnabled = deep.IsEnabled = observation.IsEnabled = save.IsEnabled = false;
            observation.SelectedIndex = 0;
            body.Text = "";
            feedback.Text = L("جارٍ جمع الأدلة. أغلق النافذة للإلغاء.", "Collecting evidence. Close to cancel.");
            string password = ZipPassword.Password;
            try
            {
                var report = await Task.Run(() => ProjectEvidence.Capture(path, mode, password, token), token);
                if (token.IsCancellationRequested) return;
                captured = report;
                observation.IsEnabled = report.CanObserve;
                feedback.Text = report.CanObserve ? "" : L("يتطلب تسجيل التجربة حزمة مطابقة للفحص والنصوص المحفوظة.",
                    "Recording an observation requires a matching scan and verified package content.");
                Render();
                save.IsEnabled = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception) { feedback.Text = L("تعذّر جمع الأدلة. تحقق من المشروع وأعد المحاولة.", "Could not collect evidence. Check the project and retry."); }
            finally { quick.IsEnabled = deep.IsEnabled = true; }
        }
        save.Click += (_, _) =>
        {
            if (captured == null) return;
            var picker = new SaveFileDialog
            {
                FileName = $"Locara-{captured.CapturedUtc:yyyyMMdd-HHmmss}.txt",
                DefaultExt = ".txt", Filter = L("ملف نصي", "Text file") + "|*.txt",
                OverwritePrompt = false
            };
            if (picker.ShowDialog(dialog) != true) return;
            try
            {
                ProjectEvidence.WriteReportFile(picker.FileName, body.Text);
                feedback.Text = L("حُفظ التقرير.", "Report saved.");
            }
            catch (Exception)
            {
                feedback.Text = L("تعذّر الحفظ. اختر اسمًا جديدًا في مجلد قابل للكتابة.",
                    "Could not save. Choose a new name in a writable folder.");
            }
        };
        observation.SelectionChanged += (_, _) => Render();
        quick.Click += async (_, _) => await Capture(ScanCoverageMode.Quick);
        deep.Click += async (_, _) => await Capture(ScanCoverageMode.Deep);
        dialog.Loaded += async (_, _) => await Capture(ScanCoverageMode.Quick);
        dialog.ShowDialog();
    }
}
