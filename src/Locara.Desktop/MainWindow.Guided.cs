using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private (string Path, string Version)? previewVisit;
    private bool guidedWorkflowOpening;
    private CancellationTokenSource? guidedWorkflowCts;

    private void CancelGuidedWorkflow() => guidedWorkflowCts?.Cancel();

    private void OpenArabicPreview()
    {
        if (projectPath is not { } path) return;
        using var store = ProjectStore.OpenReadOnly(path);
        string version = new ProjectSettings(store).ScanVersion;
        ShowArabicInspection(() => previewVisit = (path, version));
    }

    private async Task ShowGuidedWorkflow(string path)
    {
        if (guidedWorkflowOpening || !IsLoaded || projectPath != path || work != null || openingProject || preparingTeam)
            return;
        guidedWorkflowOpening = true;
        CancelGuidedWorkflow();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(recoveryLifetime.Token);
        guidedWorkflowCts = cts;
        var token = cts.Token;
        int capturedRefresh = directInstallRefreshRequest;
        string password = ZipPassword?.Password ?? "";
        string version;
        IReadOnlyDictionary<string, int> counts;
        bool hasOutput;
        InPlaceInstallHealth health;
        try
        {
            var snapshot = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var store = ProjectStore.OpenReadOnly(path);
                string scanVersion = new ProjectSettings(store).ScanVersion;
                var reviewCounts = store.ReviewCounts();
                bool currentFinalOutput = new ProjectService(store).HasCurrentFinalOutput(password: password, cancellation: token);
                var installHealth = PackageInstaller.InspectInPlaceStatus(store, token).Health;
                return (Version: scanVersion, Counts: reviewCounts, HasOutput: currentFinalOutput, Health: installHealth);
            }, token);
            if (token.IsCancellationRequested || !IsLoaded || projectPath != path || work != null || openingProject || preparingTeam)
                return;
            version = snapshot.Version;
            counts = snapshot.Counts;
            hasOutput = snapshot.HasOutput;
            health = snapshot.Health;
            if (capturedRefresh == directInstallRefreshRequest)
            {
                deliveryHealth = health;
                UpdateDeliveryGuide();
            }

            var recommended = GuidedPath.Next(nextAction, NeedsModelSetup(),
                DeliveryGuide.NeedsRecovery(health),
                previewVisit == (path, version), hasOutput);
            string[] labels = [L("الفحص", "Scan"), L("النطاق", "Scope"), L("النموذج", "Models"),
                L("الترجمة", "Translate"), L("المراجعة", "Review"), L("المعاينة", "Preview"),
                L("البناء", "Build"), L("التحقق", "Verify"), L("الاستعادة", "Recovery")];
            var panel = new StackPanel();
            var dialog = ToolWindow((string)FindResource("UiProjectGuide"), "ProjectGuide", panel, 750, 548);
            var heading = ToolText(L("الخطوة المقترحة · ", "Suggested next step · ") + labels[(int)recommended]);
            heading.FontSize = 19;
            heading.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetAutomationId(heading, "GuideRecommendation");
            panel.Children.Add(heading);
            panel.Children.Add(ToolText(L($"قيد الانتظار {counts["pending"]}   ·   مسودات {counts["review"]}   ·   مشكلات {counts["issues"]}   ·   معتمد {counts["approved"]}",
                $"Pending {counts["pending"]}   ·   drafts {counts["review"]}   ·   issues {counts["issues"]}   ·   approved {counts["approved"]}")));
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(154) });
            grid.ColumnDefinitions.Add(new());
            panel.Children.Add(grid);
            var steps = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(steps, "GuideSteps");
            grid.Children.Add(steps);
            var detail = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
            Grid.SetColumn(detail, 1);
            grid.Children.Add(detail);
            string? destination = null;
            void Link(string id, string label)
            {
                var button = ToolButton(label, "Guide" + id, (_, _) => { destination = id; dialog.Close(); });
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                detail.Children.Add(button);
            }
            void Note(string ar, string en) => detail.Children.Add(ToolText(L(ar, en)));
            foreach (var step in Enum.GetValues<GuidedStep>())
            {
                var item = new ListBoxItem { Content = $"{(int)step + 1}   {labels[(int)step]}", Padding = new Thickness(8, 7, 4, 7) };
                AutomationProperties.SetAutomationId(item, "Step" + step);
                steps.Items.Add(item);
            }
            steps.SelectionChanged += (_, _) =>
            {
                detail.Children.Clear();
                switch ((GuidedStep)steps.SelectedIndex)
                {
                    case GuidedStep.Scan:
                        Note("حدّد المصدر والحزمة ثم افحص الملفات. راجع أخطاء القراءة والموارد التي لم يفحصها البرنامج.",
                            "Choose a source and package, then scan. Check read errors and resources that were not inspected.");
                        Link("Files", L("فتح ملفات المصدر", "Open source files"));
                        Link("Coverage", (string)FindResource("UiScanCoverage"));
                        break;
                    case GuidedStep.Scope:
                        Note("اختر فئات النص وحدّد السطور المعلّقة أو مرشح المحرر. الاستئناف يتبع النطاق المحفوظ للجلسة.",
                            "Choose text categories and pending lines or the editor filter. Resume uses the original saved scope.");
                        Link("Categories", L("تحديد فئات النص", "Choose categories"));
                        Link("Coverage", (string)FindResource("UiScanCoverage"));
                        Link("Memory", (string)FindResource("UiWorldMemory"));
                        break;
                    case GuidedStep.Models:
                        Note("يمكن استخدام نموذج محلي واحد لجميع الأدوار. راجع الاتصال وحدود الإنفاق قبل إرسال أي نص.",
                            "One local model can fill every role. Check the connection and spending limits before sending text.");
                        Note("سريع · طلبات أقل وفحوص محلية\nمتوازن · مراجعة انتقائية مع السياق\nاحترافي · مراجعة كل سطر مع وقت وتكلفة أكبر",
                            "Fast · fewer calls and local checks\nBalanced · selective review with context\nProfessional · every line reviewed with more time and cost");
                        Link("Connection", L("إعداد اتصال النموذج", "Set up model connection"));
                        Link("Roles", (string)FindResource("UiRoleModels"));
                        Link("Preset", L("اختيار مستوى الجودة", "Choose quality preset"));
                        Link("Benchmark", (string)FindResource("UiLocalBenchmark"));
                        break;
                    case GuidedStep.Translate:
                        Note("راجع النطاق والتقدير أولًا. جرّب عينة أو استأنف الجلسة المحفوظة، وتحقق من السطور المتبقية بعد انتهاء الدُفعات.",
                            "Check scope and estimate first. Try a sample or resume a saved session, then check unresolved lines after the batches finish.");
                        Link("Run", L("فتح أدوات الترجمة", "Open translation controls"));
                        Link("ChatBridge", (string)FindResource("UiChatOrAgentPack"));
                        Link("Manual", (string)FindResource("UiManualEditor"));
                        break;
                    case GuidedStep.Review:
                        Note("قارن المسودات بالأصل، وتأكد من المتحدثين والرموز والمعنى قبل الاعتماد.",
                            "Compare drafts with the source. Check speakers, tokens and meaning before approval.");
                        Link("Review", L("مراجعة السطور", "Review lines"));
                        Link("Dialogue", (string)FindResource("UiDialogueReview"));
                        Link("Drafts", L("فتح المسودات", "Open drafts"));
                        break;
                    case GuidedStep.Preview:
                        Note("افحص اتجاه العربية وعرض السطور ودعم الخط للأحرف. قارن التغييرات قبل حفظ الإصلاح.",
                            "Inspect Arabic direction, line width and font coverage. Compare changes before saving a repair.");
                        Link("Preview", (string)FindResource("UiArabicInspection"));
                        Link("Fonts", L("إعدادات الخطوط والعرض", "Fonts and display"));
                        break;
                    case GuidedStep.Build:
                        Note("أنشئ حزمة في مجلد منفصل. البناء النهائي يستخدم المعتمد، وقد يتضمن بناء المعاينة مسودات.",
                            "Build into a separate folder. Final output uses approved lines. Preview builds can include drafts.");
                        Link("Build", L("فتح خيارات البناء", "Open build options"));
                        Link("PlayerShare", (string)FindResource("UiCreatePlayerShare"));
                        break;
                    case GuidedStep.Verify:
                        Note("أعد قراءة الحزمة وتحقق من المعرّفات والمسارات. اختبر العرض بنفسك داخل التطبيق ثم سجّل ملاحظتك في التقرير.",
                            "Read back the package and check IDs and paths. Test rendering in the application yourself, then record your observation in the report.");
                        Link("Verify", (string)FindResource("UiVerifyOutput"));
                        Link("Report", (string)FindResource("UiEvidence"));
                        break;
                    case GuidedStep.Recovery:
                        Note("راجع حالة التثبيت والنسخة الاحتياطية. لاستعادة نسخة أخرى استخدم إيصالها. لا يبدأ أي تغيير من هذه النافذة.",
                            "Review installation and backup status. Use the matching receipt for another copy. This window does not start a restore.");
                        Link("Recovery", L("حالة التثبيت والاستعادة", "Installation and recovery"));
                        Link("Copy", L("استعادة نسخة بإيصال", "Restore a copy by receipt"));
                        break;
                }
            };
            steps.SelectedIndex = (int)recommended;
            dialog.ShowDialog();
            if (destination == null || token.IsCancellationRequested || !IsLoaded || projectPath != path || work != null || openingProject || preparingTeam)
                return;
            void FocusOn(FrameworkElement element)
            {
                element.UpdateLayout();
                element.BringIntoView();
                element.Focus();
            }
            switch (destination)
            {
                case "Files":
                    SelectStage(FilesPage);
                    if (nextAction == NextAction.Source) SourceAdvancedExpander.IsExpanded = true;
                    if (nextAction == NextAction.Files) ScanLogExpander.IsExpanded = true;
                    FocusOn(ScanFilesPrimaryBtn);
                    break;
                case "Connection": OpenConnectionSettings(); break;
                case "Roles": ShowRoleModels(); break;
                case "Coverage": ShowScanCoverage(); break;
                case "Memory": ShowWorldMemory(path); break;
                case "Benchmark": ShowLocalBenchmark(); break;
                case "ChatBridge": OpenChatBridgeClick(this, new RoutedEventArgs()); break;
                case "PlayerShare":
                    SelectStage(PackagesPage);
                    ReleaseExport.IsChecked = true;
                    ReleaseScroll.ScrollToTop();
                    FocusOn(GuidedSharePlayer);
                    break;
                case "Preset":
                case "Categories":
                case "Run":
                    if (destination == "Run" && nextAction == NextAction.ResumeBatch) { OpenRoutingSettings(); FocusOn(ResumeSingleBatchBtn); break; }
                    SelectStage(TranslationPage);
                    BotTabSetup.IsChecked = true;
                    if (destination == "Categories") CategoryControls.Visibility = Visibility.Visible;
                    FocusOn(destination switch
                    {
                        "Categories" => CatDialogueCheck,
                        "Preset" => SpeedMode.IsEnabled ? SpeedMode : TranslationMode,
                        _ => RetryMissingBtn.IsVisible ? RetryMissingBtn : ResumeTeamPrimary.IsVisible ? ResumeTeamPrimary : StartTranslationPrimary
                    });
                    break;
                case "Manual": _ = OpenEditorFilter("pending"); break;
                case "Review": _ = OpenFocusedReview(); break;
                case "Drafts": _ = OpenEditorFilter("review"); break;
                case "Dialogue": ShowDialogueReview(); break;
                case "Preview": OpenArabicPreview(); break;
                case "Verify": ShowOutputVerification(); break;
                case "Report": ShowEvidenceReport(path); break;
                case "Fonts":
                case "Recovery":
                case "Build":
                case "Copy":
                    SelectStage(PackagesPage);
                    if (destination == "Fonts") ReleaseFont.IsChecked = true;
                    else if (destination == "Recovery")
                    {
                        ReleaseInstall.IsChecked = true;
                        RefreshDirectInstallStatus();
                    }
                    else
                    {
                        ReleaseExport.IsChecked = true;
                        ExportRecovery.IsExpanded = true;
                        FocusOn(destination == "Copy" ? GuidedRestoreCopy : GuidedBuildFinal);
                        break;
                    }
                    ReleaseScroll.ScrollToTop();
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (IsLoaded && projectPath == path) Notify(StudioStrings.Error(ex), NoticeKind.Error);
        }
        finally
        {
            if (ReferenceEquals(guidedWorkflowCts, cts))
                guidedWorkflowCts = null;
            guidedWorkflowOpening = false;
        }
    }
}
