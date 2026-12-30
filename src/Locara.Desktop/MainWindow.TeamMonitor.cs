using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private sealed class AgentRow : INotifyPropertyChanged
    {
        private string role = "";
        private string modelLabel = "";
        private string stage = "";
        private string batchLabel = "—";
        private int completedCount;
        private string detail = "";

        public event PropertyChangedEventHandler? PropertyChanged;
        public int WorkerId { get; init; }
        public string AgentName => WorkerId == 0 ? L("بوت الكشّاف", "Scout") : L($"وكيل #{WorkerId}", $"Agent #{WorkerId}");
        public AgentActivity? Latest { get; set; }

        public string Role
        {
            get => Latest is { } activity ? RoleText(activity) : role;
            set { if (role != value) { role = value; PropertyChanged?.Invoke(this, new(nameof(Role))); } }
        }
        public string ModelLabel
        {
            get => modelLabel;
            set { if (modelLabel != value) { modelLabel = value; PropertyChanged?.Invoke(this, new(nameof(ModelLabel))); } }
        }
        public string RawStage => stage;
        public string Stage
        {
            get => StudioStrings.Stage(stage);
            set { if (stage != value) { stage = value; PropertyChanged?.Invoke(this, new(nameof(Stage))); } }
        }
        public string BatchLabel
        {
            get => batchLabel;
            set { if (batchLabel != value) { batchLabel = value; PropertyChanged?.Invoke(this, new(nameof(BatchLabel))); } }
        }
        public int CompletedCount
        {
            get => completedCount;
            set { if (completedCount != value) { completedCount = value; PropertyChanged?.Invoke(this, new(nameof(CompletedCount))); } }
        }
        public string Detail
        {
            get => Latest is { } activity ? ActivityText(activity) : detail;
            set { if (detail != value) { detail = value; PropertyChanged?.Invoke(this, new(nameof(Detail))); } }
        }
    }

    private sealed record LiveEntry(DateTime Time, Func<string> Render)
    {
        public override string ToString() => $"[{Time:HH:mm:ss}] {Render()}";
    }

    private readonly ObservableCollection<AgentRow> liveAgents = [];
    private readonly ObservableCollection<LiveEntry> liveEvents = [];
    private readonly Dictionary<int, AgentRow> agentByWorker = [];
    private (string? Id, long Cached) lastSessionTokens;

    private void InitializeLiveMonitor()
    {
        AgentsGrid.ItemsSource = liveAgents;
        ActivityLog.ItemsSource = liveEvents;
        WorkerRoutingList.ItemsSource = workerRoutingRows;
        if (PromptPresetSelector != null)
        {
            PromptPresetSelector.ItemsSource = LocalizedPresets();
            PromptPresetSelector.SelectedIndex = 0;
        }
        RefreshRoutingOptions();
    }

    private static string FormatTokenBreakdown(long inputTokens, long outputTokens, long totalTokens, long cachedInputTokens = 0) =>
        TeamTelemetryFormatting.FormatTokenBreakdown(inputTokens, outputTokens, totalTokens, cachedInputTokens, StudioStrings.English);

    private void PrepareLiveAgentsGrid(TeamPlan plan, ProviderOptions options, IReadOnlyDictionary<string, ProviderOptions> profiles,
        TeamSettings activeSettings, int workers, bool fastMode, bool selective)
    {
        liveAgents.Clear();
        agentByWorker.Clear();
        liveEvents.Clear();
        liveSamples.Clear();
        LiveSamplesEmptyText.Visibility = Visibility.Visible;
        if (NavTranslation != null) NavTranslation.Tag = StudioStrings.L("نشط ●", "Active ●");
        if (LoreBotBadge != null)
        {
            LoreBotBadge.Text = !selective && !fastMode && plan.UseSupervisor ? StudioStrings.L("يحلّل الآن ●", "Analyzing ●") : StudioStrings.L("مسرد محفوظ", "Saved glossary");
            LoreBotBadge.SetResourceReference(TextBlock.ForegroundProperty, "AccentIndicator");
        }

        if (!selective && !fastMode && plan.UseSupervisor)
        {
            var supTarget = TranslationTeam.ResolveAssignment(activeSettings, options, profiles, 0, "supervisor");
            var sup = new AgentRow
            {
                WorkerId = 0, Role = StudioStrings.L("بناء العالم والمسرد", "World and glossary"),
                ModelLabel = FormatModelBadge(supTarget.Profile, supTarget.Model),
                Stage = "جاهز", Detail = StudioStrings.L("ينتظر تحليل مصطلحات اللعبة…", "Waiting for term analysis…")
            };
            liveAgents.Add(sup);
            agentByWorker[0] = sup;
        }
        string defaultRole = plan.Settings.ReviewDrafts ? StudioStrings.L("مدقق مسودات", "Draft reviewer")
            : fastMode ? StudioStrings.L("بوت مترجم متسلسل", "Sequential translator")
            : activeSettings.SmartReview ? StudioStrings.L("بوت مشهدي + مدقق ذكي", "Scene translator + smart review") : StudioStrings.L("مترجم + مدقق شامل", "Translator + full review");
        string initialRoleKey = plan.Settings.ReviewDrafts ? "reviewer" : "translator";
        for (int i = 1; i <= workers; i++)
        {
            var target = TranslationTeam.ResolveAssignment(activeSettings, options, profiles, i, initialRoleKey);
            var row = new AgentRow
            {
                WorkerId = i, Role = defaultRole,
                ModelLabel = FormatModelBadge(target.Profile, target.Model),
                Stage = "جاهز", Detail = StudioStrings.L("ينتظر استلام مسار مشهدي متصل…", "Waiting for a connected scene…")
            };
            liveAgents.Add(row);
            agentByWorker[i] = row;
        }

        LiveMonitorTitle.Text = plan.Settings.ReviewDrafts
            ? StudioStrings.L("الوكلاء يراجعون المسودات الآن…", "Reviewing drafts…")
            : fastMode ? StudioStrings.L("البوتات تعمل الآن (وضع سريع متسلسل)…", "Translating in fast sequential mode…")
            : activeSettings.SmartReview ? StudioStrings.L("البوتات الذكية المترابطة تعمل الآن…", "Smart team running…") : StudioStrings.L("فريق الترجمة والمراجعة الشاملة يعمل الآن…", "Translation and full review running…");
        LiveModeBadge.Text = plan.Settings.ShortenLength ? StudioStrings.L("اختصار طول الواجهة", "Shorten UI text")
            : plan.Settings.ReviewDrafts ? StudioStrings.L("مراجعة مسودات", "Draft review")
            : fastMode ? StudioStrings.L("وضع سريع", "Fast mode")
            : activeSettings.SmartReview ? StudioStrings.L("بوتات ذكية مترابطة", "Smart team") : StudioStrings.L("مراجعة شاملة", "Full review");
        LiveActiveAgentsText.Text = $"{workers} / {workers}";
        LiveProgressBar.Value = 0;
        LiveProgressText.Text = (StudioStrings.English ? $"0 / {plan.Batches.Length:N0} batches (0.0%)" : $"0 / {plan.Batches.Length:N0} دفعة (0.0%)");
        LiveEtaText.Text = "";
        LiveSpeedText.Text = "—";
        LiveTokensTotal.Text = "0";
        LiveTokensBreakdown.Text = StudioStrings.L("دخل: 0 · خرج: 0", "Input 0 · Output 0");
        LiveRequestsText.Text = StudioStrings.L("0 طلب", "0 requests");
        LiveSavedText.Text = "0";
        SavedTeamSummary.Text = StudioStrings.L("جارٍ تشغيل الوكلاء…", "Starting agents…");
        LiveNotesCountText.Text = StudioStrings.L("ملاحظات: 0", "Notes · 0");
        TeamNotesButton.Header = StudioStrings.L("ملاحظات المدقق", "Reviewer notes");
        ActivityFeedExpander.IsExpanded = false;
    }

    private void OpenLiveLog(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string logFile = Path.Combine(projectPath, "team-live.log");
        if (!File.Exists(logFile))
        {
            Notify(StudioStrings.L("لم يُنشأ ملف السجل بعد — سيُنشأ تلقائياً عند بدء التشغيل.", "The log file will be created when the run starts."), NoticeKind.Warning);
            return;
        }
        try { Process.Start(new ProcessStartInfo(logFile) { UseShellExecute = true }); }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private static string RoleText(AgentActivity act) => !English ? act.Role : act.WorkerId == 0 ? "Scout"
        : act.Role.StartsWith("مدقق", StringComparison.Ordinal) ? "Reviewer" : "Translator";

    private static string ActivityText(AgentActivity act) => !English ? StudioStrings.Diagnostic(act.Detail) : act.WorkerId == 0 ? StudioStrings.Stage(act.Stage)
        : $"{StudioStrings.Stage(act.Stage)} · batch {act.BatchId} · {act.RowCount} lines";

    private void AppendLiveEvent(Func<string> text)
    {
        liveEvents.Insert(0, new(DateTime.Now, text));
        while (liveEvents.Count > 60) liveEvents.RemoveAt(liveEvents.Count - 1);
    }

    private async Task<bool> RunTeamLive(string path, TeamPlan plan, ProviderOptions options,
        IReadOnlyDictionary<string, ProviderOptions> profiles, bool saveSettings,
        int overrideWorkers, bool overrideFastMode, TeamSettings overrideSettings, string? confirmedPlanId = null, bool savedReviewer = false,
        bool retryMissing = false)
    {
        bool selective = retryMissing || plan.HasInterruptedRecovery;
        try
        {
            var effective = overrideSettings with { ShortenLength = plan.Settings.ShortenLength, ReviewDrafts = plan.Settings.ReviewDrafts };
            ProviderReadiness.CheckRoutes(options, effective, profiles, Math.Min(Math.Max(1, overrideWorkers), plan.Batches.Length),
                // Core keeps the captured worker count for supervision, even when concurrency changes.
                !selective && !overrideFastMode && (plan with { Settings = effective }).UseSupervisor,
                savedReviewer: savedReviewer);
        }
        catch (Exception error) { ShowSetupFailure(error); return false; }
        string? prior;
        try { prior = await Task.Run(() => ReadUnfinishedSession(path)); }
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); return false; }
        if (!IsLoaded || openingProject || projectPath != path || work != null) return false;
        if (prior != null && prior != plan.Id && prior != confirmedPlanId && !ConfirmReplacingSession())
        {
            Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled);
            return false;
        }
        if (plan.Settings.IncludeApproved && MessageBox.Show(this,
            L("يشمل هذا التشغيل سطورًا قد تكون معتمدة. قد يستبدلها أو يعيدها إلى المسودات. هل تريد المتابعة؟",
              "This run can replace approved lines or return them to drafts. Continue?"),
            "Locara", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return false;
        if (!SaveEdits()) return false;
        bool approveReviewed = !selective && AllowAutomaticApproval;
        int workers = Math.Clamp(overrideWorkers, 1, Math.Max(1, Math.Min(16, plan.Batches.Length)));
        PrepareLiveAgentsGrid(plan, options, profiles, overrideSettings, workers, overrideFastMode, selective);
        RetryMissingBtn.Visibility = TeamPreviewBtn.Visibility = Visibility.Collapsed;
        LiveCapacityText.Text = LiveCostText.Text = "";
        if (selective) LiveMonitorTitle.Text = L("إعادة محاولة المعلّق فقط…", "Retrying missing lines only…");

        var baseline = ComputeBaselineUsageSummary();
        double liveSessionCost = 0;
        bool sawLocal = false, sawRemote = false;
        long liveSessionRequests = 0;
        int liveUnknownPriceModels = 0;

        var clock = Stopwatch.StartNew();
        int initialSaved = -1;
        int initialCompleted = -1;

        bool acceptingProgress = true;
        var progress = new Progress<TeamProgress>(value =>
        {
            if (!acceptingProgress || work == null || projectPath != path || !IsLoaded) return;
            if (initialSaved < 0) { initialSaved = value.Saved; initialCompleted = value.Completed; }
            if (value.Activity?.LocalRoute is { } local)
            {
                sawLocal |= local;
                sawRemote |= !local;
                LiveCostText.Text = sawLocal && !sawRemote ? L("محلي · دون رسوم API", "Local · no API charge")
                    : sawLocal ? L("محلي وخارجي · تكلفة تقديرية", "Mixed routes · estimated cost")
                    : L("خارجي · التكلفة حسب الاستخدام", "Remote · usage-based cost");
            }
            if (value.Activity?.DeltaTokens is { } delta
                && (delta.TotalTokens > 0 || delta.InputTokens > 0 || delta.OutputTokens > 0))
            {
                liveSessionRequests++;
                var (price, _) = ResolveModelPrice(value.Activity.Model);
                if (value.Activity.LocalRoute == true)
                    price = null;
                if (price != null)
                {
                    long deltaTotal = delta.TotalTokens > 0 ? delta.TotalTokens : delta.InputTokens + delta.OutputTokens;
                    liveSessionCost += ModelPricing.CalculateCost(
                        new ModelUsageEntry("", value.Activity.Model, 1, delta.InputTokens, delta.OutputTokens, delta.ExtraThinkingTokens, deltaTotal, 0),
                        price);
                }
                else if (value.Activity.LocalRoute != true)
                {
                    liveUnknownPriceModels++;
                }
                double totalCost = baseline.Cost + liveSessionCost;
                int totalUnknown = baseline.UnknownPriceModels + liveUnknownPriceModels;
                if (sawRemote)
                    LiveCostText.Text = liveUnknownPriceModels > 0 ? L("تكلفة الجلسة غير معروفة", "Session cost unknown")
                        : L($"تقدير الجلسة {FormatUsd(liveSessionCost)}", $"Session estimate {FormatUsd(liveSessionCost)}");
                OverviewTotalCost.Text = totalUnknown > 0 && totalCost == 0
                    ? StudioStrings.L("حدد السعر", "Set price")
                    : totalUnknown > 0 ? $"{FormatUsd(totalCost)}+" : FormatUsd(totalCost);
                OverviewTotalRequests.Text = (StudioStrings.English ? $"{baseline.Requests + liveSessionRequests:N0} recorded requests (live)" : $"{baseline.Requests + liveSessionRequests:N0} طلب مسجّل (حي)");
            }
            UpdateLiveTelemetry(value, workers, clock.Elapsed, initialSaved, initialCompleted, value.SessionCachedTokens);
        });

        BotTabLive.IsChecked = true;
        MonitorReview.Visibility = Visibility.Collapsed;
        drainTeamCts?.Dispose();
        drainTeamCts = new CancellationTokenSource();
        isDrainingTeam = false;
        if (StopTranslationButton != null) StopTranslationButton.Content = StudioStrings.L("إيقاف مؤقت آمن", "Pause after batch");
        var drainToken = drainTeamCts.Token;

        bool allowFailover = !simpleMode && EnablePerWorkerRouting.IsChecked == true && AllowAlternateWorker.IsChecked == true;
        AllowAlternateWorker.IsChecked = false;
        bool finishedNormally = false;
        bool completedAllBatches = false;
        try
        {
            await Run(async cancellation =>
            {
                var result = await Task.Run(async () =>
                {
                    using var project = new ProjectStore(path);
                    var team = new TranslationTeam(project) { AllowWorkerFailover = allowFailover };
                    if (saveSettings && !plan.Settings.ReviewDrafts)
                        team.Settings = overrideSettings with { ReviewDrafts = false };
                    TeamProgress status = await team.Run(plan, options, progress, cancellation,
                        approveReviewed: approveReviewed, overrideWorkers: workers, overrideFastMode: overrideFastMode,
                        profiles: profiles, overrideSettings: overrideSettings, drainAfterCurrentBatch: drainToken, retryMissing: retryMissing);
                    var allNotes = team.Notes(plan);
                    var flaggedIds = team.ReadFlaggedNoteUnitIds(plan);
                    int validSuggestions = allNotes.Count(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.Suggestion));
                    int manualSkipped = allNotes.Count(n => n.Issue.Contains("تغيّر السطر", StringComparison.Ordinal));
                    var review = simpleMode && RunOutcome.IsComplete(status) ? WorkflowReview.Read(project, cancellation) : null;
                    return (status, notes: allNotes.Count, flaggedIds, validSuggestions, manualSkipped, review);
                }, cancellation);

                acceptingProgress = false;
                cancellation.ThrowIfCancellationRequested();
                if (result.review != null) attentionReasons = result.review.Reasons;
                lastSessionTokens = (plan.Id, result.status.SessionCachedTokens);
                UpdateLiveTelemetry(result.status, workers, clock.Elapsed, initialSaved, initialCompleted, result.status.SessionCachedTokens);
                finishedNormally = true;
                completedAllBatches = RunOutcome.IsComplete(result.status);
                ApplyBotNotesState(result.flaggedIds, result.validSuggestions, result.notes);
                LiveActiveAgentsText.Text = $"0 / {workers}";
                LiveNotesCountText.Text = (StudioStrings.English ? $"Review notes · {result.notes:N0}" : $"ملاحظات التدقيق: {result.notes:N0}");
                TeamNotesButton.Header = result.notes > 0 ? (StudioStrings.English ? $"Review notes ({result.notes:N0})" : $"ملاحظات المدقق ({result.notes:N0})") : StudioStrings.L("ملاحظات المدقق", "Reviewer notes");
                TeamStatus.Text = FormatTeamStatus(result.status) + (result.notes > 0 ? (StudioStrings.English ? $" · Notes {result.notes:N0}" : $" · ملاحظات {result.notes:N0}") : "");

                if (completedAllBatches)
                {
                    if (result.review is { Reasons.Count: > 0 } review)
                    {
                        LiveMonitorTitle.Text = L($"اكتملت الترجمة · راجع {review.Reasons.Count:N0} سطرًا",
                            $"Translation finished · check {review.Reasons.Count:N0} lines");
                        Notify(LiveMonitorTitle.Text, NoticeKind.Warning);
                    }
                    else if (result.notes > 0)
                    {
                        LiveMonitorTitle.Text = (StudioStrings.English ? $"Run finished with {result.notes:N0} review notes" : $"اكتمل التشغيل مع {result.notes:N0} ملاحظة للمراجعة");
                        Notify((StudioStrings.English ? $"Saved {result.status.Saved:N0} translations with {result.notes:N0} review notes" : $"اكتمل التشغيل — حُفظت {result.status.Saved:N0} ترجمة، وتوجد {result.notes:N0} ملاحظة في «ملاحظات المدقق»")
                            + (result.manualSkipped > 0 ? (StudioStrings.English ? $" (including {result.manualSkipped:N0} skipped due to concurrent edits)." : $" (منها {result.manualSkipped:N0} متجاوَزة لتعديل متزامن).") : "."), NoticeKind.Warning);
                    }
                    else if (result.status.Saved == 0)
                    {
                        LiveMonitorTitle.Text = L("لم تُحفظ ترجمات.", "No translations saved.");
                        Notify(LiveMonitorTitle.Text, NoticeKind.Warning);
                    }
                    else
                    {
                        LiveMonitorTitle.Text = StudioStrings.L("اكتمل التشغيل بنجاح", "Run complete");
                        Notify((StudioStrings.English ? $"Run complete · {result.status.Saved:N0} translations saved." : $"اكتمل التشغيل بنجاح — حُفظت {result.status.Saved:N0} ترجمة صافية."), NoticeKind.Success);
                    }
                }
                else if (result.status.Unknown > 0 || result.status.Completed >= result.status.Total)
                {
                    LiveMonitorTitle.Text = IncompleteTitle(result.status);
                    Notify(LiveMonitorTitle.Text + " · " + FormatTeamStatus(result.status), NoticeKind.Warning);
                }
                else
                {
                    LiveMonitorTitle.Text = StudioStrings.L("توقّف التشغيل مع حفظ جميع الدفعات المكتملة", "Run stopped. Completed batches saved.");
                    Notify(!string.IsNullOrWhiteSpace(result.status.PauseReason)
                        ? StudioStrings.Diagnostic(result.status.PauseReason)
                        : StudioStrings.L("توقّف التشغيل وحُفظت النتائج المكتملة؛ يمكنك الاستئناف في أي وقت.", "Run paused. Completed results saved. Resume anytime."), NoticeKind.Warning);
                }

                if (approveReviewed && result.status.Saved > 0)
                    SyncProjectApprovedToSharedMemoryBackground(path);
                _ = ReloadLoreAndGlossariesAsync();
            }, keepTranslationInteractive: true);
        }
        finally
        {
            acceptingProgress = false;
            drainTeamCts?.Dispose();
            drainTeamCts = null;
            isDrainingTeam = false;
            if (StopTranslationButton != null) StopTranslationButton.Content = StudioStrings.L("إيقاف مؤقت آمن", "Pause after batch");
        }

        if (!finishedNormally && IsLoaded && projectPath == path)
        {
            TeamStatus.Text = "";
            LiveMonitorTitle.Text = StudioStrings.L("توقّف التشغيل مع حفظ جميع الدفعات المكتملة", "Run stopped. Completed batches saved.");
            LiveActiveAgentsText.Text = $"0 / {workers}";
            foreach (var agent in liveAgents)
            {
                if (agent.RawStage is not ("انتهى" or "مكتمل" or TranslationTeam.ScoutFallbackStage))
                    agent.Stage = "متوقف";
            }
            _ = ReloadLoreAndGlossariesAsync();
        }
        return finishedNormally && completedAllBatches;
    }

    private void UpdateLiveTelemetry(TeamProgress value, int workers, TimeSpan elapsed, int initialSaved, int initialCompleted,
        long sessionCachedInputTokens = 0)
    {
        bool english = StudioStrings.English;
        LiveProgressBar.Value = TeamTelemetryFormatting.CalculateProgressPercent(value.Completed, value.Total);
        LiveProgressText.Text = TeamTelemetryFormatting.FormatProgressText(value.Completed, value.Total, english);

        var usage = value.Usage;
        LiveTokensTotal.Text = TeamTelemetryFormatting.FormatTokensTotal(usage, english);
        LiveTokensBreakdown.Text = usage.TotalTokens > 0
            ? FormatTokenBreakdown(usage.InputTokens, usage.OutputTokens, usage.TotalTokens, sessionCachedInputTokens)
            : StudioStrings.L("المزوّد لم يُرجع عدّاد توكنز — يُعرض عدد الأحرف", "Provider returned no token counts. Showing characters.");
        SavedTeamSummary.Text = FormatTeamStatus(value);

        LiveRequestsText.Text = TeamTelemetryFormatting.FormatRequestsText(usage.Requests, english);
        LiveSavedText.Text = SavedCount(value);
        if (value.Capacity is { } capacity)
            LiveCapacityText.Text = TeamTelemetryFormatting.FormatCapacityText(capacity, english);

        int sessionSaved = Math.Max(0, value.Saved - initialSaved);
        int sessionBatches = Math.Max(0, value.Completed - initialCompleted);
        if (TeamTelemetryFormatting.FormatSpeedText(sessionSaved, elapsed, english) is { } speedText)
            LiveSpeedText.Text = speedText;
        if (TeamTelemetryFormatting.FormatLiveEtaText(value.Completed, value.Total, sessionBatches, elapsed, english) is { } etaText)
            LiveEtaText.Text = etaText;

        if (value.Activity is { } act)
        {
            if (!agentByWorker.TryGetValue(act.WorkerId, out var row))
            {
                row = new AgentRow { WorkerId = act.WorkerId };
                liveAgents.Add(row);
                agentByWorker[act.WorkerId] = row;
            }
            row.Latest = act;
            row.Role = act.Role;
            if (!string.IsNullOrWhiteSpace(act.Model) || !string.IsNullOrWhiteSpace(act.Profile))
                row.ModelLabel = FormatModelBadge(act.Profile, act.Model);
            row.Stage = act.Stage;
            row.BatchLabel = act.BatchId > 0 ? $"#{act.BatchId}" : "—";
            if (act.Stage == "مكتمل") row.CompletedCount += act.RowCount;
            row.Detail = StudioStrings.Diagnostic(act.Detail);

            int activeNow = liveAgents.Count(a => TeamTelemetryFormatting.IsAgentActive(a.WorkerId, a.RawStage));
            LiveActiveAgentsText.Text = $"{activeNow} / {workers}";
            if (act.WorkerId == 0 && LoreBotBadge != null)
            {
                bool scoutDone = act.Stage is "انتهى" or "مكتمل";
                LoreBotBadge.Text = scoutDone ? StudioStrings.L("جاهز ✓", "Ready ✓") : StudioStrings.Stage(act.Stage);
                LoreBotBadge.SetResourceReference(TextBlock.ForegroundProperty, act.Stage == TranslationTeam.ScoutFallbackStage ? "WarningFg" : scoutDone ? "SuccessFg" : "AccentIndicator");
                if (LoreBotDetail != null) LoreBotDetail.Text = row.Detail;
                if (scoutDone) _ = ReloadLoreAndGlossariesAsync();
            }
            AppendLiveSample(act.Section, act.SampleSource, act.SampleTarget);
            string modelTag = string.IsNullOrWhiteSpace(row.ModelLabel) ? "" : $" [{row.ModelLabel}]";
            AppendLiveEvent(() => $"{RoleText(act)}{modelTag} · {ActivityText(act)}");
        }

        TeamStatus.Text = FormatTeamStatus(value);
    }

    private void UpdateIdleMonitor(TeamProgress? progress, int notesCount, TeamPlan? plan)
    {
        LiveCapacityText.Text = LiveCostText.Text = "";
        RetryMissingBtn.Visibility = TeamPreviewBtn.Visibility = SavedScopeText.Visibility = Visibility.Collapsed;
        if (progress == null)
        {
            LiveMonitorTitle.Text = StudioStrings.L("لوحة مراقبة الوكلاء والتوكنز", "Agent and token monitor");
            LiveProgressBar.Value = 0;
            LiveProgressText.Text = StudioStrings.L("لا يوجد تشغيل محفوظ حالياً — اختر الإعدادات واضغط «ابدأ الترجمة الآن»", "No saved run. Select settings to begin.");
            LiveEtaText.Text = "";
            LiveTokensTotal.Text = "0";
            LiveTokensBreakdown.Text = StudioStrings.L("دخل: 0 · خرج: 0", "Input 0 · Output 0");
            LiveSpeedText.Text = "—";
            LiveRequestsText.Text = StudioStrings.L("0 طلب", "0 requests");
            LiveSavedText.Text = "0";
            LiveNotesCountText.Text = StudioStrings.L("ملاحظات: 0", "Notes · 0");
            LiveActiveAgentsText.Text = "0";
            LiveModeBadge.Text = L("في وضع الانتظار", "Idle");
            ResumeTeamPrimary.Visibility = Visibility.Collapsed;
            RefreshStartButton();
            StartTranslationPrimary.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
            TeamNotesButton.Header = StudioStrings.L("ملاحظات المدقق", "Reviewer notes");
            return;
        }

        bool english = StudioStrings.English;
        LiveMonitorTitle.Text = RunOutcome.IsComplete(progress)
            ? L("اكتملت نصوص الجلسة المحفوظة", "Saved session lines translated")
            : IncompleteTitle(progress);
        LiveProgressBar.Value = TeamTelemetryFormatting.CalculateProgressPercent(progress.Completed, progress.Total);
        LiveProgressText.Text = TeamTelemetryFormatting.FormatProgressText(progress.Completed, progress.Total, english);
        LiveEtaText.Text = TeamTelemetryFormatting.FormatIdleEtaText(progress.Completed, progress.Total, english);
        LiveTokensTotal.Text = TeamTelemetryFormatting.FormatTokensTotal(progress.Usage, english);
        LiveTokensBreakdown.Text = progress.Usage.TotalTokens > 0
            ? FormatTokenBreakdown(progress.Usage.InputTokens, progress.Usage.OutputTokens, progress.Usage.TotalTokens,
                lastSessionTokens.Id == plan?.Id ? lastSessionTokens.Cached : 0)
            : StudioStrings.L("الاستهلاك السابق مسجّل بالأحرف", "Previous usage recorded in characters");
        LiveRequestsText.Text = TeamTelemetryFormatting.FormatRequestsText(progress.Usage.Requests, english);
        LiveSavedText.Text = SavedCount(progress);
        LiveNotesCountText.Text = TeamTelemetryFormatting.FormatNotesCountText(notesCount, english);
        LiveActiveAgentsText.Text = "0";
        LiveModeBadge.Text = TeamTelemetryFormatting.FormatIdleModeBadge(plan, english);
        TeamNotesButton.Header = TeamTelemetryFormatting.FormatNotesMenuHeader(notesCount, english);

        bool canResume = TeamTelemetryFormatting.CanResume(progress);
        if (plan?.HasInterruptedRecovery == true)
            ResumeTeamPrimary.Content = L("استئناف إعادة المحاولة فقط", "Resume missing lines only");
        else
            ResumeTeamPrimary.SetResourceReference(ContentControl.ContentProperty, "UiResumeSavedSession");
        if (TeamTelemetryFormatting.FormatSavedScope(progress, english) is { } scope)
        {
            SavedScopeText.Visibility = Visibility.Visible;
            SavedScopeText.Text = scope.ScopeText;
            if (scope.RetryButtonText != null)
            {
                RetryMissingBtn.Content = scope.RetryButtonText;
                RetryMissingBtn.Visibility = Visibility.Visible;
            }
            if (scope.PreviewButtonText != null)
            {
                TeamPreviewBtn.Content = scope.PreviewButtonText;
                TeamPreviewBtn.Visibility = Visibility.Visible;
            }
        }
        ResumeTeamPrimary.Visibility = canResume ? Visibility.Visible : Visibility.Collapsed;
        RefreshStartButton();
        StartTranslationPrimary.SetResourceReference(StyleProperty, canResume ? typeof(Button) : "PrimaryButtonStyle");
    }

    private static string SavedCount(TeamProgress status) =>
        TeamTelemetryFormatting.FormatSavedCount(status);

    private static string IncompleteTitle(TeamProgress status) =>
        TeamTelemetryFormatting.FormatIncompleteTitle(status, StudioStrings.English);

    private static string FormatTeamStatus(TeamProgress value) =>
        TeamTelemetryFormatting.FormatTeamStatus(value, StudioStrings.English);
}
