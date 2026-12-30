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
            PreRunCostCard.Visibility = StudioCardFormatting.ShouldShowPreRunCostCard(simpleMode, Model.Text)
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateScopeDisclosure()
    {
        if (CategoryControls == null || MethodControls == null || SpeedMode == null || CatGeneralCheck == null) return;
        // Never conceal a previously narrowed scope or a nonstandard strategy.
        CategoryControls.Visibility = StudioCardFormatting.ShouldShowCategoryControls(simpleMode, ReadSelectedContentCategories())
            ? Visibility.Visible : Visibility.Collapsed;
        MethodControls.Visibility = Visibility.Visible;
        SpeedMode.IsEnabled = TranslationMode.SelectedValue as string != "review-drafts";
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
        var view = StudioCardFormatting.FormatWorkflowAnalysis(info, existingLineCount, English);
        DetectionPanel.Visibility = view.ShowPanel ? Visibility.Visible : Visibility.Collapsed;
        DetectionSummary.Text = view.DetectionSummary;
        AnalysisDetails.Text = view.AnalysisDetails;
    }

    private void ShowRecommendedRoute(PreRunCostEstimate estimate, TeamSettings settings)
    {
        // A sample measures request latency, not provider throughput under concurrent load.
        int? sequentialSeconds = null;
        if (estimate.UnitsToProcess > 0 && !NeedsModelSetup()
            && sampleTiming is { } timing && timing.Path == projectPath && timing.Settings == settings
            && TryReadConnectionForEstimate() is { } active && timing.Provider == active.Provider
            && timing.Model == active.Model && timing.Url == active.BaseUrl && settings.WorkerTargets == null
            && estimate.Roles.All(r => r.Model == active.Model && r.Provider == active.Provider)
            && settings.TranslatorProfile.Length == 0 && settings.ReviewerProfile.Length == 0 && settings.SupervisorProfile.Length == 0)
        {
            sequentialSeconds = (int)Math.Ceiling(estimate.Roles.Sum(role => (double)role.MaxCalls) * timing.Seconds);
        }

        PlanRecommendation.Text = StudioCardFormatting.FormatRecommendedRoute(
            estimate, settings, NeedsModelSetup(), UseLocalDefaults, sequentialSeconds, English);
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
        ReviewReasonText.Text = EditorViewLogic.FormatReviewReasons(reasons, English);
        ReviewReasonText.Visibility = Visibility.Visible;
    }

    private InPlaceInstallHealth? deliveryHealth;

    private void UpdateDeliveryGuide()
    {
        if (DirectInstallButton == null || DeliveryHint == null) return;
        var guide = StudioCardFormatting.BuildDeliveryGuide(simpleMode, deliveryHealth, lastQaReport, English);
        RetryInspection.Content = L("إعادة فحص التثبيت", "Recheck installation");
        RetryInspection.Visibility = guide.ShowRetryInspection ? Visibility.Visible : Visibility.Collapsed;
        PreviewDelivery.Visibility = guide.ShowPreviewDelivery ? Visibility.Visible : Visibility.Collapsed;
        DirectInstallButton.IsEnabled = guide.CanDirectInstall;
        ResolveDelivery.Visibility = guide.ShowResolveDelivery ? Visibility.Visible : Visibility.Collapsed;
        ResolveDelivery.Content = guide.ResolveDeliveryLabel;
        DirectInstallButton.Visibility = guide.ShowDirectInstall ? Visibility.Visible : Visibility.Collapsed;
        PreviewDelivery.SetResourceReference(StyleProperty, guide.EmphasizePreview ? "PrimaryButtonStyle" : typeof(System.Windows.Controls.Button));
        DirectInstallButton.SetResourceReference(StyleProperty, guide.EmphasizeDirectInstall ? "PrimaryButtonStyle" : typeof(System.Windows.Controls.Button));
        if (guide.UseDefaultHintResource)
        {
            DeliveryHint.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, "UiWritesTranslationAndFontsToThe");
            return;
        }
        DeliveryHint.Text = guide.HintText;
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
