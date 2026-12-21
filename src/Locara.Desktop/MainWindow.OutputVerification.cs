using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

public partial class MainWindow
{
    private void ShowOutputVerification()
    {
        if (projectPath is not { } path || work != null || openingProject) return;
        string last;
        try
        {
            using var store = ProjectStore.OpenReadOnly(path);
            last = store.LastOutput;
        }
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); return; }

        var dialog = new Window
        {
            Owner = this, Title = L("فحص المخرجات", "Verify output"),
            Width = 560, Height = 650, MinWidth = 340, MinHeight = 380,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FlowDirection = FlowDirection
        };
        ThemeManager.AttachWindow(dialog);
        AutomationProperties.SetAutomationId(dialog, "OutputVerificationDialog");
        var layout = DialogLayout.Create(dialog.Title, L(
            "فحص للقراءة فقط يقارن الحزمة بالمشروع المحفوظ. لا يثبّت ملفات ولا يشغّل اللعبة.",
            "Read-only comparison with the saved project. No installation or game launch."));
        var footer = DialogLayout.AddFooter(layout);
        var body = new StackPanel();
        var output = new TextBox
        {
            IsReadOnly = true, Text = last, FlowDirection = FlowDirection.LeftToRight, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetAutomationId(output, "OutputVerificationPath");
        AutomationProperties.SetName(output, L("مجلد المخرجات", "Output folder"));
        body.Children.Add(output);
        var rows = new StackPanel();
        body.Children.Add(rows);
        var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        layout.Children.Add(scroll);
        dialog.Content = layout;
        Button ActionButton(string id, string label)
        {
            var button = new Button { Content = label, Margin = new Thickness(3) };
            AutomationProperties.SetAutomationId(button, "OutputVerification" + id);
            footer.Children.Add(button);
            return button;
        }
        var run = ActionButton("Run", L("افحص", "Verify"));
        run.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        var choose = ActionButton("Browse", L("اختر مجلدًا", "Browse"));
        var close = ActionButton("Close", L("إغلاق", "Close"));
        close.IsCancel = true;
        void Note(string id, string text, bool strong = false)
        {
            var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 9, 0, 0),
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal };
            AutomationProperties.SetAutomationId(line, "OutputVerification" + id);
            rows.Children.Add(line);
        }
        void Result(string id, string label, OutputCheck check, bool strong = false)
        {
            string status = check switch
            {
                OutputCheck.Passed => L("اجتاز", "Passed"),
                OutputCheck.Failed => L("فشل", "Failed"),
                OutputCheck.Review => L("يحتاج مراجعة", "Review"),
                _ => L("لم يُختبر", "Untested")
            };
            Note(id, label + "  ·  " + status, strong);
        }
        void Reset()
        {
            rows.Children.Clear();
            run.IsEnabled = !string.IsNullOrWhiteSpace(output.Text);
            Note("Hint", L("اختر مجلد البناء الذي يحتوي على manifest.json ثم اضغط «افحص».",
                "Select the build folder containing manifest.json and choose Verify."));
        }
        Reset();
        choose.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = L("اختر مجلد البناء", "Choose a build folder") };
            if (picker.ShowDialog(dialog) != true) return;
            output.Text = picker.FolderName;
            Reset();
        };
        using var stop = new CancellationTokenSource();
        dialog.Closed += (_, _) => stop.Cancel();
        run.Click += async (_, _) =>
        {
            run.IsEnabled = choose.IsEnabled = false;
            rows.Children.Clear();
            scroll.ScrollToTop();
            Note("Progress", L("جارٍ فحص الملفات…", "Checking files…"));
            string folder = output.Text, password = ZipPassword.Password;
            var token = stop.Token;
            try
            {
                var report = await Task.Run(() =>
                {
                    using var store = ProjectStore.OpenReadOnly(path);
                    return new ProjectService(store).VerifyOutput(folder, password, token);
                }, token);
                if (token.IsCancellationRequested) return;
                rows.Children.Clear();
                Result("Build", report.Final switch
                {
                    true => L("سجل البناء النهائي", "Final build record"),
                    false => L("سجل بناء المعاينة", "Preview build record"),
                    _ => L("سجل البناء", "Build record")
                }, report.Build, true);
                Result("ReadBack", L("إعادة قراءة الملفات", "File read-back") + $" ({report.Files:N0})", report.ReadBack, true);
                Result("Installation", L("تثبيت الحزمة في المصدر", "In-place installation"), report.Installation, true);
                Result("Runtime", L("العرض الفعلي داخل اللعبة", "In-game rendering"), report.Runtime, true);
                if (report.Build != OutputCheck.Passed || report.ReadBack != OutputCheck.Passed)
                {
                    Note("Advice", L("تحقق من مجلد البناء وكلمة مرور الأرشيف. أعد البناء في مجلد جديد إذا كانت الحزمة قديمة أو تالفة.",
                        "Check the folder and archive password. Rebuild older or damaged packages in a new folder."));
                }
                else if (report.Stale)
                    Note("Advice", L("المشروع أو الترجمات المحفوظة لا تطابق البناء. راجع المشروع وأعد البناء.",
                        "Saved project or translations differ from this build. Review the project and rebuild."));
                Result("Paths", L("مسارات الحزمة", "Package paths"), report.Paths);
                Result("Ids", L($"النصوص المطابقة بالمعرّف {report.Matched:N0} من {report.Expected:N0}، المعتمد {report.Approved:N0}",
                    $"ID matches {report.Matched:N0} of {report.Expected:N0}, approved {report.Approved:N0}"), report.ApprovedIds);
                if (report.FirstMismatchId != null) Note("Mismatch", L("أول معرّف مختلف", "First mismatched ID") + "  " + report.FirstMismatchId);
                if (report.ApprovedIds == OutputCheck.Failed)
                    Note("Rebuild", L("راجع النصوص والترميز في المحرر وأعد البناء قبل التثبيت.",
                        "Check text and encoding in the editor and rebuild before installation."));
                if (report.ApprovedIds == OutputCheck.Review && !report.Stale)
                    Note("Partial", L("قد تتطلب الموارد المدمجة أو النصوص المشكّلة أو فتحات اللغة فحصًا يدويًا.",
                        "Embedded resources, shaped text or language slots may require manual checks."));
                Result("Encoding", L("فك ترميز النصوص", "Text decoding"), report.Encoding);
                Result("Fonts", L("العربية واللاتينية في الخطوط المستقلة", "Arabic and Latin in standalone fonts"), report.Fonts);
                Result("Mixed", L("نصوص مختلطة الاتجاه", "Mixed-direction lines") + $" ({report.Mixed:N0})", report.MixedDirection);
                Result("Conflicts", L("فحص تعارض الملفات", "File conflict check"), report.Conflicts);
                Result("Rollback", L("سلامة النسخ الاحتياطية", "Backup integrity"), report.Rollback);
                Result("Restoration", L("مطابقة الأصول مع إيصال الاستعادة", "Restored originals against receipt"), report.Restoration);
                if (report.Conflicts is OutputCheck.Failed or OutputCheck.Review)
                    Note("Recovery", L("راجع سجل التثبيت قبل أي تغيير واحتفظ بالنسخ الاحتياطية.",
                        "Review installation status before making changes and keep the backups."));
                Note("Manual", L("اختبر اتجاه النصوص والحروف والأرقام داخل اللعبة يدويًا بعد التثبيت بإذن صريح.",
                    "After authorized installation, check text direction, letters and digits in the game manually."));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                rows.Children.Clear();
                Note("Error", L("تعذّر فتح المشروع للفحص. أعد فتح المشروع وحاول مجددًا.", "Reopen the project and try again."));
            }
            finally { run.IsEnabled = choose.IsEnabled = true; }
        };
        dialog.ShowDialog();
    }
}
