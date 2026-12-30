using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow : Window
{
    private string? projectPath;
    private string? packagePath;
    private CancellationTokenSource? work;
    private CancellationTokenSource? drainTeamCts;
    private bool isDrainingTeam;
    private bool openingProject;
    private readonly CancellationTokenSource recoveryLifetime = new();
    private static readonly string UserData = LocaraPaths.UserDataDirectory;

    public MainWindow()
    {
        InitializeComponent();
        simpleMode = ReadSimpleMode();
        ApplyLanguage();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Provider.SelectionChanged += (_, _) =>
        {
            bool isAzure = Selected(Provider) == "azure";
            bool isOpenAi = Selected(Provider) == "openai-compatible";
            ModelPicker.Visibility = isAzure ? Visibility.Collapsed : Visibility.Visible;
            if (AzureRegionPanel != null) AzureRegionPanel.Visibility = isAzure ? Visibility.Visible : Visibility.Collapsed;
            CertificateOptions.Visibility = isOpenAi ? Visibility.Visible : Visibility.Collapsed;
            JsonMode.Visibility = isOpenAi ? Visibility.Visible : Visibility.Collapsed;
            if (loadingProfile) return;
            ApiKey.Clear();
            ApiUrl.Clear();
            Model.Text = "";
            Region.Clear();
            ResetModelCatalog();
            CertificateSha256.Clear();
            JsonMode.IsChecked = false;
            RefreshSavedKeyIndicator();
            UpdateLocalEndpointUiHints();
            RefreshProviderSummary();
            SchedulePreRunCostEstimate();
        };
        ApiUrl.TextChanged += (_, _) =>
        {
            if (loadingProfile) return;
            ApiKey.Clear();
            CertificateSha256.Text = ReadSavedCertificate();
            ResetModelCatalog();
            RefreshSavedKeyIndicator();
            UpdateLocalEndpointUiHints();
            RefreshProviderSummary();
            SchedulePreRunCostEstimate();
        };
        Model.SelectionChanged += (_, _) =>
        {
            if (loadingProfile) return;
            Dispatcher.BeginInvoke(() =>
            {
                RefreshProviderSummary();
                SchedulePreRunCostEstimate();
            });
        };
        Model.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) =>
            {
                if (loadingProfile) return;
                RefreshProviderSummary();
                SchedulePreRunCostEstimate();
            }));
        CertificateSha256.TextChanged += (_, _) => { if (!loadingProfile) { ResetModelCatalog(); RefreshProviderSummary(); } };
        ApiKey.PasswordChanged += (_, _) => { if (!loadingProfile) { ResetModelCatalog(); RefreshProviderSummary(); } };
        foreach (var field in new[] { Region, RequestTimeoutInput, CharacterBudget, RequestBudget })
            field.TextChanged += (_, _) => { if (!loadingProfile && IsLoaded) RefreshProviderSummary(); };
        TranslationMode.SelectionChanged += (_, _) => { if (IsLoaded) RefreshProviderSummary(); };
        LoadCustomPricing();
        LoadRecent();
        LoadProviderSettings();
        InitializeLiveMonitor();
        InitializeStudioShell();
        string? ticket = Environment.GetEnvironmentVariable(AppSelfUpdater.StartupTicketVariable);
        if (!string.IsNullOrEmpty(ticket))
        {
            Environment.SetEnvironmentVariable(AppSelfUpdater.StartupTicketVariable, null);
            ContentRendered += ConfirmUpdate;
            void ConfirmUpdate(object? sender, EventArgs args)
            {
                ContentRendered -= ConfirmUpdate;
                if (!AppSelfUpdater.ConfirmStartup(AppContext.BaseDirectory, ticket))
                    Notify(StudioStrings.L("تعذّر تأكيد بدء التحديث. احتفظ بنسخة الاستعادة السابقة.", "Cannot confirm update startup. Keep the previous recovery copy."), NoticeKind.Error);
            }
        }
        Loaded += (_, _) => SyncNavRailSelection();
        Loaded += async (_, _) => await RecoverTrial();
        Loaded += async (_, _) => await CheckForUpdatesOnStartupAsync();
        Closed += (_, _) =>
        {
            inspectorDebounceTimer?.Stop();
            costEstimateTimer?.Stop();
            InvalidateEditorCategoryCache();
            if (projectPath != null) ProjectSettings.ForgetSessionKeys(projectPath);
            recoveryLifetime.Cancel();
        };
    }

    private static string Selected(ComboBox box) => ((ComboBoxItem)box.SelectedItem).Content.ToString()!;

    private async Task Run(Func<CancellationToken, Task> action, bool keepTranslationInteractive = false)
    {
        if (work != null) { Notify(StudioStrings.L("انتظر اكتمال العملية أو أوقفها.", "Wait for the operation to finish or stop it."), NoticeKind.Warning); return; }
        if (openingProject || !SaveEdits()) return;
        string? operationProject = projectPath;
        work = new();
        StudioModeButton.IsEnabled = false;
        StopTranslationButton.Content = drainTeamCts != null ? StudioStrings.L("إيقاف مؤقت آمن", "Pause after batch") : StudioStrings.L("إيقاف العملية", "Stop operation");
        Busy.Visibility = Visibility.Visible;
        UpdateHeaderPrimaryVisibility();
        if (keepTranslationInteractive)
        {
            SetTranslationRunLock(running: true);
        }
        else
        {
            Tabs.IsEnabled = false;
            SetStudioNavEnabled(enabled: false);
        }
        ClearNotification();
        try
        {
            await action(work.Token);
            if (work.IsCancellationRequested && noticeKind != NoticeKind.Error)
                Notify(L("أُوقفت العملية.", "Operation stopped."), NoticeKind.Cancelled);
            else if (noticeKind == NoticeKind.Progress)
                Notify("");
        }
        catch (DialogDeclinedException)
        {
            Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled);
        }
        catch (OperationCanceledException) when (work.Token.IsCancellationRequested)
        {
            Notify(L("أُوقفت العملية.", "Operation stopped."), NoticeKind.Cancelled);
        }
        catch (Exception ex)
        {
            string safeMessage = keepTranslationInteractive && ex is System.Net.Http.HttpRequestException or TimeoutException or System.Text.Json.JsonException
                ? ProviderErrorSanitizer.SanitizeDiagnostic(ex, english: English)
                : StudioStrings.Error(ex);
            Notify(safeMessage, NoticeKind.Error);
            if (!keepTranslationInteractive)
                MessageBox.Show(this, safeMessage, "Locara", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            try
            {
                if (IsLoaded && !openingProject && operationProject == projectPath)
                {
                    InvalidateEditorCategoryCache();
                    await RefreshRows();
                    if (IsLoaded && !openingProject && operationProject == projectPath) UpdateOverview();
                }
            }
            finally
            {
                work.Dispose();
                work = null;
                StudioModeButton.IsEnabled = true;
                Busy.Visibility = Visibility.Collapsed;
                UpdateHeaderPrimaryVisibility();
                if (keepTranslationInteractive) SetTranslationRunLock(running: false);
                else { Tabs.IsEnabled = true; SetStudioNavEnabled(enabled: true); }
                InspectorTargetBox.IsEnabled = Rows.SelectedItem is Unit;
                SyncSettingsProjectScope();
            }
        }
    }

    private void SetStudioNavEnabled(bool enabled)
    {
        bool hasProj = projectPath != null;
        StudioModeButton.IsEnabled = enabled;
        NavLibrary.IsEnabled = enabled;
        NavFiles.IsEnabled = enabled && hasProj;
        NavTranslation.IsEnabled = enabled && hasProj;
        NavEditor.IsEnabled = enabled && hasProj;
        NavPackages.IsEnabled = enabled && hasProj;
        NavSettings.IsEnabled = enabled;
        HeaderNewButton.IsEnabled = enabled;
        HeaderOpenButton.IsEnabled = enabled;
    }

    private void SetTranslationRunLock(bool running)
    {
        if (TranslationControlsPanel != null)
        {
            TranslationControlsPanel.IsEnabled = !running;
            TranslationControlsPanel.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        }
        if (TranslationRunningCompactBar != null)
            TranslationRunningCompactBar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (ToggleBotSetupCardBtn != null)
            ToggleBotSetupCardBtn.Content = StudioStrings.L("إظهار الإعدادات ▾", "Show settings ▾");
        if (running && TranslationRunningSummaryText != null)
            TranslationRunningSummaryText.Text = BuildTranslationRunningSummary();
        ConnectionPanel.IsEnabled = !running;
        RoutingPanel.IsEnabled = !running;
        if (GlossaryEditControls != null) GlossaryEditControls.IsEnabled = !running;
        if (ClearBotTermsBtn != null) ClearBotTermsBtn.IsEnabled = !running && botTermRows.Count > 0;
        if (WorldBriefText != null) WorldBriefText.IsEnabled = !running;
        if (SaveWorldBriefBtn != null) SaveWorldBriefBtn.IsEnabled = !running;
        if (PlayerAddressSelector != null) PlayerAddressSelector.IsEnabled = !running;
        if (BotGlossaryAuditBtn != null) BotGlossaryAuditBtn.IsEnabled = !running;
        if (BotGlossaryAuditBanner != null) BotGlossaryAuditBanner.IsEnabled = !running;
        foreach (var termRow in botTermRows) termRow.CanMutate = !running;

        // Read-only Editor browsing during active bot runs
        if (InspectorTargetBox != null) InspectorTargetBox.IsEnabled = !running && Rows?.SelectedItem is Unit;
        if (DraftsActionPanel != null) DraftsActionPanel.IsEnabled = !running;
        if (GlossaryAuditBanner != null) GlossaryAuditBanner.IsEnabled = !running;
        if (LengthAuditBanner != null) LengthAuditBanner.IsEnabled = !running;
        if (EditorGlossaryAuditBtn != null) EditorGlossaryAuditBtn.IsEnabled = !running;
        if (EditorToolsMenu != null) EditorToolsMenu.IsEnabled = !running;
        if (InspectorEditActionsPanel != null) InspectorEditActionsPanel.IsEnabled = !running;
        if (InspectorQuickGlossaryCard != null) InspectorQuickGlossaryCard.IsEnabled = !running;
        if (EditorApplyBotNotesBtn != null) EditorApplyBotNotesBtn.IsEnabled = !running;
        if (EditorRetryBotNotesBtn != null) EditorRetryBotNotesBtn.IsEnabled = !running;
        if (EditorTrial != null) EditorTrial.IsEnabled = !running;
        if (DashboardTrial != null) DashboardTrial.IsEnabled = !running;
        if (PackageTrial != null) PackageTrial.IsEnabled = !running;
        if (running && DashboardPreview != null) DashboardPreview.IsEnabled = false;
        editorRunLocked = running;
        UpdateEditorAttention();
        if (Primary != null) Primary.IsEnabled = !running && projectPath != null;

        HeaderNewButton.IsEnabled = !running;
        HeaderOpenButton.IsEnabled = !running;
        NavLibrary.IsEnabled = !running;
        NavFiles.IsEnabled = !running && projectPath != null;
        NavEditor.IsEnabled = projectPath != null;
        NavPackages.IsEnabled = !running && projectPath != null;
        NavSettings.IsEnabled = !running;
        StopTranslationButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        foreach (TabItem tab in Tabs.Items)
        {
            if (tab == TranslationPage) continue;
            if (tab == EditorPage) tab.IsEnabled = projectPath != null;
            else tab.IsEnabled = !running && (tab == LibraryPage || tab == SettingsPage || projectPath != null);
        }
    }

    private void ToggleBotSetupCardClick(object sender, RoutedEventArgs e)
    {
        if (TranslationControlsPanel == null || ToggleBotSetupCardBtn == null) return;
        bool show = TranslationControlsPanel.Visibility != Visibility.Visible;
        TranslationControlsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ToggleBotSetupCardBtn.Content = show ? StudioStrings.L("إخفاء الإعدادات ▴", "Hide settings ▴") : StudioStrings.L("إظهار الإعدادات ▾", "Show settings ▾");
    }

    private string BuildTranslationRunningSummary()
    {
        string modeLabel = (TranslationMode?.SelectedValue as string) switch
        {
            "review-drafts" => StudioStrings.L("مراجعة المسودات", "Review drafts"),
            "editor-scope" => StudioStrings.L("نطاق المحرّر", "Editor scope"),
            _ => StudioStrings.L("كل النصوص المتبقية", "All remaining lines")
        };
        string speedLabel = (SpeedMode?.SelectedValue as string) switch
        {
            "fast" => StudioStrings.L("وضع سريع", "Fast mode"),
            "team" => StudioStrings.L("مراجعة شاملة", "Full review"),
            _ => StudioStrings.L("بوتات ذكية مترابطة", "Smart team")
        };
        string workersLabel = FormatWorkersLabel(SelectedWorkers());
        string scopeDetail = CategoryScopeSummaryText?.Text?.Trim() ?? "";
        return string.IsNullOrEmpty(scopeDetail)
            ? (StudioStrings.English ? $"Running · {speedLabel} · {modeLabel} · {workersLabel}" : $"التشغيل جارٍ · {speedLabel} · {modeLabel} · {workersLabel}")
            : (StudioStrings.English ? $"Running · {speedLabel} · {modeLabel} · {workersLabel} · {scopeDetail}" : $"التشغيل جارٍ · {speedLabel} · {modeLabel} · {workersLabel} · {scopeDetail}");
    }

    private void CancelWork(object sender, RoutedEventArgs e)
    {
        if (drainTeamCts != null && !isDrainingTeam)
        {
            isDrainingTeam = true;
            drainTeamCts.Cancel();
            if (StopTranslationButton != null)
                StopTranslationButton.Content = StudioStrings.L("فرض الإيقاف الفوري", "Force immediate stop");
            if (LiveMonitorTitle != null)
                LiveMonitorTitle.Text = StudioStrings.L("جارٍ إنهاء الدفعات الجارية وحفظها بأمان…", "Finishing and saving current batches…");
            Notify(StudioStrings.L("فُعّل الإيقاف اللطيف — ستكتمل الدفعات الجارية وتُحفظ دون هدر التوكنز (اضغط مرة أخرى للإيقاف الفوري).", "Graceful stop requested. Current batches will finish and save. Press again to stop immediately."));
            AppendLiveEvent(() => StudioStrings.L("طلب إيقاف لطيف — بانتظار اكتمال الدفعات الجارية فقط…", "Graceful stop requested. Waiting for current batches only…"));
            return;
        }
        drainTeamCts?.Cancel();
        work?.Cancel();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        inspectorDebounceTimer?.Stop();
        if (selfUpdateCts != null)
        {
            selfUpdateCts.Cancel();
            e.Cancel = true;
            Notify(L("جارٍ إلغاء التحديث. أعد الإغلاق بعد اكتماله.", "Cancelling the update. Close again when finished."), NoticeKind.Progress);
        }
        else if (work != null)
        {
            drainTeamCts?.Cancel();
            work.Cancel();
            e.Cancel = true;
            Notify(StudioStrings.L("جارٍ إلغاء العملية؛ أعد إغلاق التطبيق بعد اكتمالها.", "Cancelling. Close the app again when finished."), NoticeKind.Progress);
        }
        else if (!SaveEdits())
        {
            e.Cancel = true;
        }
        else
        {
            InvalidateEditorCategoryCache();
        }
        base.OnClosing(e);
    }
}
