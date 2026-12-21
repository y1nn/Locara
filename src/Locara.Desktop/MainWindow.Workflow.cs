using System.IO;
using System.Windows;
using System.Windows.Automation;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool simpleMode = true;
    private static string ModePath => Path.Combine(UserData, "studio-mode.txt");
    private bool AllowAutomaticApproval => !simpleMode && AutoApproveReviewed?.IsChecked == true;

    private static bool ReadSimpleMode()
    {
        try { return !File.Exists(ModePath) || File.ReadAllText(ModePath).Trim() != "advanced"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private void ToggleStudioMode(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject || preparingTeam || updatingFiles || !SaveEdits()) return;
        simpleMode = !simpleMode;
        AllowAlternateWorker.IsChecked = false;
        ApplyStudioMode();
        RefreshGuide();
        if (projectPath != null) UpdateOverview();
        RefreshStartButton();
        SchedulePreRunCostEstimate();
        try
        {
            Directory.CreateDirectory(UserData);
            File.WriteAllText(ModePath, simpleMode ? "simple" : "advanced");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(L("تغيّر الوضع لهذه الجلسة فقط.", "Mode changed for this session only."), NoticeKind.Warning);
        }
    }

    private void ApplyStudioMode()
    {
        StudioModeLabel.Text = simpleMode ? L("بسيط", "Simple") : L("متقدم", "Advanced");
        var action = simpleMode ? L("عرض الأدوات المتقدمة", "Show advanced tools") : L("العودة إلى الوضع البسيط", "Return to simple mode");
        StudioModeButton.ToolTip = action;
        AutomationProperties.SetName(StudioModeButton, StudioModeLabel.Text + " · " + action);
        foreach (var control in new UIElement[] { LocalPresetsMenu, AdvancedRoutingButton, MethodHeading,
            BotAdvancedOptionsExpander, AutoApproveReviewed, AgentHeader, ActivityFeedExpander })
            control.Visibility = simpleMode ? Visibility.Collapsed : Visibility.Visible;
        EditorApproveDrafts.SetResourceReference(System.Windows.Controls.HeaderedItemsControl.HeaderProperty,
            simpleMode ? "UiSafeDrafts" : "UiApproveAllValidDrafts260");
        ApproveDraftsAction.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty,
            simpleMode ? "UiSafeDrafts" : "UiApproveAllValidDrafts");
        DraftReviewHint.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty,
            simpleMode ? "UiSafeDraftHint" : "UiReviewDraftsWithAiOrApprove");
        UpdateDeliveryGuide();
        UpdateCostDisclosure();
        SimplePlan.Visibility = simpleMode ? Visibility.Visible : Visibility.Collapsed;
        TargetHeading.Text = L("لغة الترجمة · العربية", "Target language · Arabic");
        CorrectDetection.Content = L("تغيير المحرّك", "Change engine");
        AutomationProperties.SetName(ArabicStyleChoice, L("أسلوب التعريب", "Arabic translation style"));
        RefreshArabicStyles();
        UpdateScopeDisclosure();
    }

    private void UpdateCostDisclosure()
    {
        if (PreRunCostCard != null && ApiUrl != null && Model != null)
            PreRunCostCard.Visibility = simpleMode && string.IsNullOrWhiteSpace(Model.Text)
                ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateScopeDisclosure()
    {
        if (CategoryControls == null || MethodControls == null || SpeedMode == null || CatGeneralCheck == null) return;
        // Never conceal a previously narrowed scope or a nonstandard strategy.
        CategoryControls.Visibility = simpleMode && ReadSelectedContentCategories() == ContentCategory.All
            ? Visibility.Collapsed : Visibility.Visible;
        MethodControls.Visibility = simpleMode && TranslationMode.SelectedIndex == 0 && SpeedMode.SelectedIndex == 0
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private (string Path, string Provider, string Model, string? Url, TeamSettings Settings, double Seconds)? sampleTiming;
    private WorkflowAnalysis? workflowAnalysis;
    private int existingLineCount;
    private bool syncingStyle;
    private bool hasSavedTeamPlan;

    private bool UseLocalDefaults => simpleMode && !hasSavedTeamPlan && Provider?.SelectedItem != null
        && EnablePerWorkerRouting?.IsChecked != true && TranslatorProfileInput?.SelectedValue as string is null or ""
        && ReviewerProfileInput?.SelectedValue as string is null or ""
        && LocalLlmPresets.IsLocalEndpoint(Selected(Provider), ApiUrl?.Text);

    private void CorrectEngine(object sender, RoutedEventArgs e)
    {
        SourceAdvancedExpander.IsExpanded = true;
        Engine.BringIntoView();
        Engine.Focus();
    }

    private void RefreshArabicStyles()
    {
        syncingStyle = true;
        try
        {
            var choices = LocalizedPresets().ToList();
            var active = choices.FirstOrDefault(p => p.Style == TeamStyleInput.Text &&
                p.Supervisor == SupervisorPromptInput.Text && p.Translator == TranslatorPromptInput.Text &&
                p.Reviewer == ReviewerPromptInput.Text);
            if (active == null)
            {
                bool custom = new[] { TeamStyleInput.Text, SupervisorPromptInput.Text, TranslatorPromptInput.Text, ReviewerPromptInput.Text }
                    .Any(text => !string.IsNullOrWhiteSpace(text));
                active = new("current", custom ? L("أسلوب المشروع", "Project style") : L("العربية الفصحى", "Standard Arabic"),
                    "", TeamStyleInput.Text, SupervisorPromptInput.Text, TranslatorPromptInput.Text, ReviewerPromptInput.Text);
                choices.Insert(0, active);
            }
            ArabicStyleChoice.ItemsSource = choices;
            ArabicStyleChoice.SelectedItem = active;
            ArabicStyleChoice.ToolTip = active.Name;
        }
        finally { syncingStyle = false; }
    }

    private void ChooseArabicStyle(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (syncingStyle || !IsLoaded || ArabicStyleChoice.SelectedItem is not ArabicPromptPreset preset) return;
        if (work != null || openingProject || preparingTeam || projectPath == null) { RefreshArabicStyles(); return; }
        if (new[] { TeamStyleInput.Text, SupervisorPromptInput.Text, TranslatorPromptInput.Text, ReviewerPromptInput.Text }
            .Any(s => !string.IsNullOrWhiteSpace(s)) && MessageBox.Show(this,
                L("استبدال تعليمات الأدوار الحالية بهذا الأسلوب؟", "Replace the current role instructions with this style?"),
                "Locara", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            RefreshArabicStyles();
            return;
        }
        ApplyArabicStyle(preset);
        RefreshArabicStyles();
        SchedulePreRunCostEstimate();
    }

    private void DisplayAnalysis(WorkflowAnalysis info)
    {
        workflowAnalysis = info;
        DetectionPanel.Visibility = info.Engine.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        string evidence = info.SpecificEngine ? L("محرك محتمل", "Likely engine") : L("كشف عام · تحقّق من المحرك", "Generic detection · verify engine");
        string locales = info.Locales.Length == 0 ? L("اللغة غير محددة", "Language unknown") : string.Join(", ", info.Locales.Take(6));
        DetectionSummary.Text = $"{evidence} · {info.Engine} · {string.Join(", ", info.Formats.Take(5))} · {locales}";
        if (info.Mixed + info.Diagnostics > 0)
            DetectionSummary.Text += L($" · {info.Mixed} مختلط، {info.Diagnostics} ملاحظات فحص", $" · {info.Mixed} mixed, {info.Diagnostics} scan notices");
        AnalysisDetails.Text = L($"{existingLineCount:N0} مترجم · {info.Duplicates:N0} مكرر · {info.Protected:N0} برموز محمية",
            $"{existingLineCount:N0} translated · {info.Duplicates:N0} duplicates · {info.Protected:N0} with protected tokens");
        if (info.RepeatedTerms.Length > 0)
            AnalysisDetails.Text += L(" · للمعجم ", " · Glossary candidates ") + string.Join(" / ", info.RepeatedTerms);
        if (info.Mixed + info.Diagnostics > 0)
            AnalysisDetails.Text += L(" · راجع الملفات قبل البدء.", " · Check flagged files before starting.");
    }

    private void ShowRecommendedRoute(PreRunCostEstimate estimate, TeamSettings settings)
    {
        if (estimate.UnitsToProcess == 0)
        {
            PlanRecommendation.Text = L("تغطي الذاكرة كل النصوص. راجع النتائج كمسودات.", "Memory covers this scope. Review the matches as drafts.");
            return;
        }
        if (NeedsModelSetup())
        {
            PlanRecommendation.Text = L("ابدأ يدويًا أو بالمحادثة. للترجمة الآلية أكمل إعداد الاتصال.", "Start manually or with chat. Complete setup for automatic translation.");
            return;
        }
        var routes = estimate.Roles.Where(r => r.MaxCalls > 0)
            .Select(r => $"{r.Provider} / {r.Model}").Distinct().ToArray();
        string strategy = settings.ReviewDrafts ? L("مراجعة المسودات", "Draft review")
            : settings.FastMode ? L("فحص محلي بعد الترجمة", "Local checks after translation")
            : settings.SmartReview ? L("مراجعة ذكية مع السياق والمعجم", "Smart review with context and glossary")
            : L("تدقيق كل سطر", "Review every line");
        string reason = UseLocalDefaults ? L("دفعات صغيرة لتخفيف الحمل المحلي", "Small batches to limit local load")
            : L("حسب مسارات المشروع", "Using configured routes");
        PlanRecommendation.Text = $"{strategy} · {string.Join(" · ", routes)}\n{reason} · " +
            L($"{settings.BatchSize} سطرًا للدفعة", $"{settings.BatchSize} lines per batch");
        // A sample measures request latency, not provider throughput under concurrent load.
        if (sampleTiming is { } timing && timing.Path == projectPath && timing.Settings == settings
            && TryReadConnectionForEstimate() is { } active && timing.Provider == active.Provider
            && timing.Model == active.Model && timing.Url == active.BaseUrl && settings.WorkerTargets == null
            && estimate.Roles.All(r => r.Model == active.Model && r.Provider == active.Provider)
            && settings.TranslatorProfile.Length == 0 && settings.ReviewerProfile.Length == 0 && settings.SupervisorProfile.Length == 0)
        {
            int seconds = (int)Math.Ceiling(estimate.Roles.Sum(role => (double)role.MaxCalls) * timing.Seconds);
            PlanRecommendation.Text += L($" · نحو {seconds:N0} ث بالتتابع وفق العينة", $" · ~{seconds:N0}s sequentially at sample speed");
        }
        else PlanRecommendation.Text += L(" · يتضح الوقت أثناء التشغيل", " · ETA during run");
    }

    private IReadOnlyDictionary<string, ReviewReason> attentionReasons = new Dictionary<string, ReviewReason>();

    private async void ReviewExceptionsClick(object sender, RoutedEventArgs e) => await OpenFocusedReview();

    private async Task OpenFocusedReview()
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam)
        {
            SyncEditorFilterChips(ReviewStatus);
            return;
        }
        WorkflowReview? snapshot = null;
        await Run(async token =>
        {
            Notify(L("جارٍ فحص الترجمة…", "Checking translations…"), NoticeKind.Progress);
            var results = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                return WorkflowReview.Read(project, token);
            }, token);
            token.ThrowIfCancellationRequested();
            snapshot = results;
        });
        if (!IsLoaded || projectPath != path || work != null) return;
        if (snapshot == null || noticeKind is NoticeKind.Cancelled or NoticeKind.Error)
        {
            SyncEditorFilterChips(ReviewStatus);
            return;
        }
        attentionReasons = snapshot.Reasons;
        ApplyQaReport(snapshot.Quality);
        bool showDrafts = attentionReasons.Count == 0 && snapshot.Quality.DraftUnits > 0;
        if (!await OpenEditorFilter(showDrafts ? "review" : "attention") || !EditorPage.IsSelected || path != projectPath) return;
        if (attentionReasons.Count == 0)
            Notify(showDrafts ? L("لا تنبيهات آلية. راجع المسودات قبل اعتمادها.", "No automatic flags. Review the drafts before approving.")
                : L("لم يُعثر على تنبيهات تخص الترجمة.", "No translation flags found."));
    }

    private void ShowReviewReason(Unit? row)
    {
        ReviewReasonText.Visibility = Visibility.Collapsed;
        if (row == null || ReviewStatus != "attention" || !attentionReasons.TryGetValue(row.Id, out var reasons)) return;
        var labels = new List<string>();
        void Add(ReviewReason flag, string ar, string en)
        {
            if ((reasons & flag) != 0) labels.Add(L(ar, en));
        }
        Add(ReviewReason.Format, "رموز أو تنسيق أو تعارض", "Placeholders, formatting or conflict");
        Add(ReviewReason.Untranslated, "النص فارغ أو مطابق للأصل", "Empty or unchanged text");
        Add(ReviewReason.Glossary, "مخالفة المعجم", "Glossary mismatch");
        Add(ReviewReason.Length, "تحقق من الطول", "Check length");
        Add(ReviewReason.Reviewer, "ملاحظة من المراجع", "Reviewer note");
        Add(ReviewReason.DifferentSources, "ترجمة واحدة لنصوص مختلفة", "Same translation for different sources");
        Add(ReviewReason.Context, "ترجمات مختلفة للأصل نفسه، راجع السياق", "Different translations for the same source. Check context");
        Add(ReviewReason.AddedDetails, "قد توجد تفاصيل مضافة", "Possible added details");
        Add(ReviewReason.DialogueStructure, "خلل في بنية الحوار", "Dialogue structure");
        Add(ReviewReason.DialogueMeaning, "تحقّق من الحوار في سياقه", "Check dialogue in context");
        ReviewReasonText.Text = L("آخر فحص · ", "Last check · ") + string.Join(" · ", labels);
        ReviewReasonText.Visibility = Visibility.Visible;
    }

    private InPlaceInstallHealth? deliveryHealth;

    private void UpdateDeliveryGuide()
    {
        if (DirectInstallButton == null || DeliveryHint == null) return;
        bool recovery = deliveryHealth is InPlaceInstallHealth.RecoveryRequired or InPlaceInstallHealth.DifferentDestination;
        RetryInspection.Content = L("إعادة فحص التثبيت", "Recheck installation");
        RetryInspection.Visibility = recovery ? Visibility.Visible : Visibility.Collapsed;
        PreviewDelivery.Visibility = recovery ? Visibility.Collapsed : Visibility.Visible;
        DirectInstallButton.IsEnabled = !recovery && deliveryHealth != null;
        bool guided = simpleMode && deliveryHealth != null && lastQaReport != null;
        var step = recovery ? DeliveryStep.Recovery : guided ? DeliveryGuide.Next(deliveryHealth!.Value, lastQaReport!.ApprovedInScope,
            lastQaReport.BlockingScanErrors.Count != 0) : (DeliveryStep?)null;
        ResolveDelivery.Visibility = step is DeliveryStep.Review or DeliveryStep.Files ? Visibility.Visible : Visibility.Collapsed;
        ResolveDelivery.Content = step == DeliveryStep.Files ? L("حل أخطاء الفحص", "Resolve scan errors")
            : lastQaReport is { DraftUnits: 0, TokenErrors.Count: 0 } ? L("ترجمة النصوص", "Translate text")
            : L("مراجعة الترجمة", "Review translations");
        DirectInstallButton.Visibility = step is DeliveryStep.Review or DeliveryStep.Files or DeliveryStep.Recovery
            ? Visibility.Collapsed : Visibility.Visible;
        PreviewDelivery.SetResourceReference(StyleProperty, step == DeliveryStep.Preview ? "PrimaryButtonStyle" : typeof(System.Windows.Controls.Button));
        DirectInstallButton.SetResourceReference(StyleProperty, guided ? typeof(System.Windows.Controls.Button) : "PrimaryButtonStyle");
        if (!guided && !recovery)
        {
            DeliveryHint.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "UiWritesTranslationAndFontsToThe");
            return;
        }
        DeliveryHint.Text = step switch
        {
            DeliveryStep.Recovery => L("تحقق من حالة النسخة الأصلية قبل أي تثبيت جديد.", "Check the original files and recovery options before reinstalling."),
            DeliveryStep.Installed => L("احتفظ بالمشروع ونسخه الاحتياطية لاستعادة الملفات متى احتجت إليها.", "Keep this project and its backups to restore original files at any time."),
            DeliveryStep.Files => L("أصلح مشكلات الفحص في الملفات أولًا.", "Resolve scan errors in Files first."),
            DeliveryStep.Review => L("يمكن معاينة المسودات. اعتمد النصوص المطلوبة قبل التثبيت.", "Preview drafts now. Approve the lines to install first."),
            _ => L($"عاين الحزمة ثم أكّد تثبيت {lastQaReport!.ApprovedInScope:N0} سطرًا معتمدًا. سيتحقق البرنامج من النسخة الاحتياطية.",
                $"Preview the package, then confirm installation. {lastQaReport!.ApprovedInScope:N0} approved lines are in scope. Locara verifies the backup.")
        };
    }

    private async void ResolveDeliveryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath == null) return;
        if (lastQaReport is { BlockingScanErrors.Count: > 0 })
        {
            SelectStage(FilesPage);
            ScanLogExpander.IsExpanded = true;
        }
        else if (lastQaReport?.DraftUnits == 0 && lastQaReport.TokenErrors.Count == 0)
            SelectStage(TranslationPage);
        else await OpenFocusedReview();
    }
}
