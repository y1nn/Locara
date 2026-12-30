using System.Diagnostics;
using System.IO;
using System.Windows;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool preparingTeam;

    private async void EstimateTeamBudget(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path) return;
        try
        {
            var estimate = await Task.Run(() => ReadLatestTeam(path, (team, plan) => team.EstimateResumeBudget(plan)));
            if (path != projectPath || openingProject || work != null || !IsLoaded) return;
            CharacterBudget.Text = estimate.Characters.ToString();
            RequestBudget.Text = estimate.Requests.ToString();
            UnlimitedBudget.IsChecked = false;
            UpdateBudgetCapBadge();
            if (!PersistProfilesFile(saveBudget: true)) return;
            Notify(StudioStrings.L("حُسبت الحدود التقديرية للاستئناف. يمكنك تعديلها أو تفعيل «بلا سقف».", "Estimated resume limits. Adjust them or choose unlimited use."));
        }
        catch (Exception error) { if (path == projectPath) Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void ReviewDraftsWithAi(object sender, RoutedEventArgs e) => await ReviewDraftsWithAiCore();

    private async Task ReviewDraftsWithAiCore()
    {
        TranslationMode.SelectedValue = "review-drafts";
        Tabs.SelectedItem = TranslationPage;
        await StartUnifiedTranslationCore();
    }

    private async void ApproveAllDrafts(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || !SaveEdits()) return;
        bool focused = simpleMode;
        if (MessageBox.Show(this,
            focused ? L("اعتماد المسودات غير المنبّه عليها ضمن الفئات المحددة فقط؟ راجع المسودات قبل الاعتماد، فالفحص الآلي لا يضمن الدقة.",
                "Approve only unflagged drafts in the selected categories? Check the drafts first. Automated checks can miss errors.") :
            StudioStrings.L("سيتم اعتماد جميع المسودات السليمة (الخالية من أخطاء الرموز والتعارضات) في المشروع دفعة واحدة. هل تريد المتابعة؟", "Approve all valid drafts in this project? Lines with errors will be excluded. This affects the next final build."),
            StudioStrings.L("اعتماد جميع المسودات السليمة", "Approve all valid drafts"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        await Run(async cancellation =>
        {
            int count = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                using var project = new ProjectStore(path);
                return focused ? project.ApproveUnflaggedDrafts(cancellation) : project.ApproveAllValidDrafts();
            }, cancellation);
            if (count > 0) SyncProjectApprovedToSharedMemoryBackground(path);
            Notify(count == 0
                ? StudioStrings.L("لا توجد مسودات سليمة جاهزة للاعتماد.", "No valid drafts ready for approval.")
                : (StudioStrings.English ? $"Approved {count:N0} valid drafts." : $"تم اعتماد {count:N0} مسودة سليمة دفعة واحدة."), count == 0 ? NoticeKind.Warning : NoticeKind.Success);
        });
    }

    private async void StartUnifiedTranslation(object sender, RoutedEventArgs e)
    {
        await StartUnifiedTranslationCore();
    }

    private static string? ReadUnfinishedSession(string path)
    {
        using var store = ProjectStore.OpenReadOnly(path);
        var team = new TranslationTeam(store);
        // Persistence replaces all runs for the source, including other packages.
        if (team.Latest is not { } latest) return null;
        var summary = team.Summary(latest);
        return RunOutcome.NeedsAttention(summary) ? latest.Id : null;
    }

    private bool ConfirmReplacingSession()
    {
        return MessageBox.Show(this, L(
            "سيحل التشغيل الجديد محل الجلسة التي لم تكتمل. ستبقى النصوص المحفوظة، لكنك ستفقد موضع الاستئناف. هل تريد المتابعة؟",
            "A new run replaces the unfinished session. Saved lines remain, but the resume point will be lost. Continue?"),
            "Locara", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private async Task StartUnifiedTranslationCore()
    {
        if (projectPath is not { } path || openingProject || work != null || preparingTeam) return;
        preparingTeam = true;
        try
        {
            string mode = TranslationMode.SelectedValue as string ?? "all-pending";
            bool reviewDrafts = mode == "review-drafts";
            bool editorScope = mode == "editor-scope";
            bool persistSharedPrefill = UseSharedMemoryPrefill?.IsChecked == true;
            bool useSharedPrefill = !reviewDrafts && persistSharedPrefill;
            bool approveReviewed = AllowAutomaticApproval;
            var settings = ReadInlineTeamSettings(reviewDrafts);
            if (!TryPrepareTeam(settings, out var options, out var profiles, structuralOnly: true)) return;
            string search = Search.Text, filter = ReviewStatus;
            ContentCategory editorCategory = ReadEditorCategoryFilter();
            HashSet<string>? editorFilterIds = CaptureEditorUnitIdFilter(filter);

            List<Unit> ReadScope(ProjectStore project)
            {
                var runner = new TranslationRunner(project);
                string engine = new ProjectSettings(project).ScannedEngine;
                return reviewDrafts
                    ? TranslationRunner.FilterUnitsByProjectCategories(project, project.Units(limit: -1, status: "review"))
                    : editorScope
                        ? project.FilteredUnits(search, filter, editorFilterIds, editorCategory, engine, offset: 0, limit: -1)
                        : runner.ResolveProjectPendingUnits();
            }

            void CheckScope(ProjectStore store, List<Unit> scope, IReadOnlySet<string>? matches = null)
            {
                if (matches is { Count: > 0 })
                {
                    scope = scope.Where(row => row.Status == "pending" && !matches.Contains(row.Id)).ToList();
                    if (scope.Count == 0) return;
                }
                var preview = new TranslationTeam(store).Capture(scope, options, settings, profiles);
                ProviderReadiness.CheckRoutes(options, settings, profiles, preview.Workers, preview.UseSupervisor);
            }

            async Task<T> WhilePreparing<T>(Func<T> prepare)
            {
                Tabs.IsEnabled = false;
                SetStudioNavEnabled(false);
                try { return await Task.Run(prepare); }
                finally
                {
                    Tabs.IsEnabled = true;
                    SetStudioNavEnabled(true);
                }
            }

            string? confirmedPlanId;
            try
            {
                confirmedPlanId = await WhilePreparing(() =>
                {
                    using var project = ProjectStore.OpenReadOnly(path);
                    var rows = ReadScope(project);
                    using var memory = useSharedPrefill ? SharedTranslationMemory.OpenExistingReadOnly() : null;
                    CheckScope(project, rows, memory?.EstimatePrefill(project, rows).MatchedUnitIds);
                    return ReadUnfinishedSession(path);
                });
            }
            catch (SetupException error) { ShowSetupFailure(error); return; }
            catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }
            if (!IsLoaded || openingProject || projectPath != path || work != null) return;
            if (confirmedPlanId != null && !ConfirmReplacingSession()) { Notify(L("أُلغيت العملية.", "Cancelled."), NoticeKind.Cancelled); return; }
            if (!SaveEdits()) return;

            TeamPlan? plan;
            SharedMemoryPrefillResult? prefillResult = null;
            try
            {
                (plan, prefillResult) = await WhilePreparing(() =>
                {
                    using var project = new ProjectStore(path);
                    var projSettings = new ProjectSettings(project);
                    var rows = ReadScope(project);
                    var team = new TranslationTeam(project);

                    SharedMemoryPrefillResult? prefill = null;
                    if (useSharedPrefill && rows.Any(r => r.Status == "pending"))
                    {
                        using var tm = SharedTranslationMemory.OpenDefault();
                        prefill = tm.PrefillProject(project, rows, approveReviewed,
                            matches => CheckScope(project, rows, matches));
                        if (prefill.MatchedUnits > 0) rows = ReadScope(project);
                    }
                    else CheckScope(project, rows);
                    projSettings.UseSharedMemoryPrefill = persistSharedPrefill;

                    if (!reviewDrafts && !rows.Any(r => r.Status == "pending") && prefill is { MatchedUnits: > 0 })
                        return ((TeamPlan?)null, prefill);

                    return ((TeamPlan?)team.Capture(rows, options, settings, profiles), prefill);
                });
            }
            catch (SetupException error) { ShowSetupFailure(error); return; }
            catch (Exception error)
            {
                if (useSharedPrefill) InvalidateEditorCategoryCache();
                Notify(StudioStrings.Error(error), NoticeKind.Error);
                return;
            }

            if (useSharedPrefill) InvalidateEditorCategoryCache();
            if (path != projectPath || openingProject || work != null || !IsLoaded) return;

            if (prefillResult is { MatchedUnits: > 0 })
            {
                _ = RefreshSharedMemoryBadgeAsync();
                string ConflictNote() => prefillResult.SkippedGlossaryConflicts > 0
                    ? (StudioStrings.English ? $" (left {prefillResult.SkippedGlossaryConflicts:N0} lines unchanged to respect the manual glossary)" : $" (تُرك {prefillResult.SkippedGlossaryConflicts:N0} سطر لاحترام المعجم اليدوي)")
                    : "";
                string PrefillMessage() => (StudioStrings.English ? $"Shared memory filled {prefillResult.MatchedUnits:N0} exact matches (saved ~{prefillResult.SavedCharacters:N0} characters){ConflictNote()}." : $"الذاكرة المشتركة: عُبّئ {prefillResult.MatchedUnits:N0} نصاً متطابقاً 100% (توفير ~{prefillResult.SavedCharacters:N0} حرف){ConflictNote()}.");
                string ResultMessage() => PrefillMessage() + (prefillResult.HeldForReview == 0 ? "" :
                    StudioStrings.L($" بقي {prefillResult.HeldForReview:N0} سطرًا للمراجعة بسبب السياق أو التفاصيل أو الطول.",
                        $" Held {prefillResult.HeldForReview:N0} lines for context, detail or length review."));
                AppendLiveEvent(ResultMessage);
                Notify(ResultMessage());
            }

            if (plan == null)
            {
                await RefreshRows();
                UpdateOverview();
                return;
            }

            await RunTeamLive(path, plan, options, profiles, saveSettings: true,
                overrideWorkers: settings.Workers, overrideFastMode: settings.FastMode, overrideSettings: settings, confirmedPlanId: confirmedPlanId);
        }
        finally { preparingTeam = false; }
    }

    private async Task StartTargetedGlossaryReviewAsync(IReadOnlyList<Unit> violatingUnits)
    {
        if (preparingTeam || projectPath is not { } path || work != null || violatingUnits.Count == 0) return;

        var baseSettings = ReadInlineTeamSettings(reviewDrafts: true) with
        {
            FastMode = false,
            SmartReview = false,
            ReviewDrafts = true,
            IncludeApproved = true
        };
        if (!TryPrepareTeam(baseSettings, out var options, out var profiles, structuralOnly: true)) return;

        TeamPlan plan;
        try
        {
            plan = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var freshIds = violatingUnits.Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
                var freshRows = project.UnitsByIds(freshIds, limit: -1);
                return new TranslationTeam(project).Capture(freshRows, options, baseSettings, profiles);
            });
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }

        if (path != projectPath || openingProject || work != null || !IsLoaded) return;
        SelectStage(TranslationPage);
        await RunTeamLive(path, plan, options, profiles, saveSettings: false,
            overrideWorkers: baseSettings.Workers, overrideFastMode: false, overrideSettings: baseSettings);
        if (IsLoaded && projectPath == path && work == null)
            await RunGlossaryAuditCoreAsync(autoFilterInEditor: ReviewStatus == "glossary");
    }

    private async Task StartTargetedLengthShorteningAsync(IReadOnlyList<string> unitIds)
    {
        if (preparingTeam || projectPath is not { } path || work != null || unitIds.Count == 0) return;

        var baseSettings = ReadInlineTeamSettings(reviewDrafts: true) with
        {
            FastMode = false,
            SmartReview = false,
            ReviewDrafts = true,
            IncludeApproved = true,
            ShortenLength = true
        };
        if (!TryPrepareTeam(baseSettings, out var options, out var profiles, structuralOnly: true)) return;
        var freshIds = unitIds.ToHashSet(StringComparer.Ordinal);

        TeamPlan plan;
        try
        {
            plan = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var freshRows = project.UnitsByIds(freshIds, limit: -1);
                return new TranslationTeam(project).Capture(freshRows, options, baseSettings, profiles);
            });
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }

        if (path != projectPath || openingProject || work != null || !IsLoaded) return;
        SelectStage(TranslationPage);
        await RunTeamLive(path, plan, options, profiles, saveSettings: false,
            overrideWorkers: baseSettings.Workers, overrideFastMode: false, overrideSettings: baseSettings);
        if (IsLoaded && projectPath == path && work == null)
        {
            await RefreshQaGateAsync();
            await RefreshRows();
        }
    }

    private async void ResumeTeamQuick(object sender, RoutedEventArgs e) => await ResumeTeamQuickCore();

    private async void PreviewSavedDraftsClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam) return;
        string password = ZipPassword.Password;
        await Run(async cancellation =>
        {
            bool active = true;
            var stages = new Progress<DraftPreviewStage>(stage =>
            {
                if (!active || projectPath != path) return;
                Notify(stage switch
                {
                    DraftPreviewStage.Preparing => L("جارٍ تجهيز معاينة المسودات…", "Preparing draft preview…"),
                    DraftPreviewStage.Building => L("جارٍ بناء حزمة المعاينة…", "Building preview package…"),
                    _ => L("جارٍ التحقق من ملفات المعاينة…", "Validating preview files…")
                }, NoticeKind.Progress);
            });
            try
            {
                var preview = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    return new ProjectService(project).BuildDraftPreview(password, cancellation, stages);
                }, cancellation);
                if (preview == null)
                {
                    Notify(L("لا توجد تغييرات مؤهلة للمعاينة.", "No eligible changes to preview."), NoticeKind.Warning);
                    return;
                }
                packagePath = preview.Directory;
                SetBuildDetails(() => L("معاينة المسودات جاهزة\n", "Draft preview ready\n") + preview.Directory);
                Notify(L("اكتمل بناء المعاينة والتحقق من ملفاتها.", "Preview built and files verified."), NoticeKind.Success);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                var hint = error is IOException or UnauthorizedAccessException
                    ? L("تحقّق من مجلد الإخراج وصلاحيات الكتابة والمساحة المتاحة.",
                        "Check the output folder, write access and available space.")
                    : StudioStrings.Error(error);
                Notify(L("تعذّرت المعاينة. بقيت المسودات محفوظة. ", "Preview failed. Drafts are saved. ")
                    + hint + L(" ثم أعد المعاينة فقط.", " Then retry preview only."), NoticeKind.Error);
            }
            finally { active = false; }
        });
    }

    private async void RetryMissingClick(object sender, RoutedEventArgs e) => await ResumeTeamQuickCore(retryMissing: true);

    private async Task ResumeTeamQuickCore(bool retryMissing = false)
    {
        if (preparingTeam || projectPath is not { } path || work != null || !SaveEdits()) return;
        preparingTeam = true;
        try
        {
            var (plan, savedReviewer, progress) = await Task.Run(() => ReadLatestTeam(path,
                (team, active) => (active, team.RequiresSavedReviewer(active), team.Summary(active))));
            if (path != projectPath || openingProject || work != null || !IsLoaded) return;
            Tabs.SelectedItem = TranslationPage;
            if (retryMissing && progress.Outcome is not { Retryable: > 0 })
            {
                UpdateOverview();
                Notify(L("تغيّر النطاق. لا توجد نصوص آمنة لإعادة المحاولة.", "Scope changed. No missing lines are safe to retry."), NoticeKind.Warning);
                return;
            }
            var currentSettings = ReadInlineTeamSettings(plan.Settings.ReviewDrafts);
            if (!TryPrepareTeam(currentSettings, out var options, out var profiles, structuralOnly: true)) return;
            if (progress.Unknown > 0)
            {
                if (MessageBox.Show(this, L(
                    $"نتيجة {progress.Unknown} طلب غير معروفة. راجع سجل المزوّد أولًا. قد تُحتسب تكلفة مكرّرة. هل تسمح بإعادة الإرسال؟",
                    $"Delivery of {progress.Unknown} request(s) is unknown. Check provider usage first. Sending again may cost extra. Authorize resend?"),
                    "Locara", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                using var project = new ProjectStore(path);
                new TranslationTeam(project).Acknowledge(plan, progress);
            }
            bool fastMode = SelectedFastMode() && !plan.Settings.ReviewDrafts;
            await RunTeamLive(path, plan, options, profiles, saveSettings: true,
                overrideWorkers: SelectedWorkers(), overrideFastMode: fastMode, overrideSettings: currentSettings,
                savedReviewer: !retryMissing && savedReviewer, retryMissing: retryMissing);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
        finally { preparingTeam = false; }
    }

    private async void ResumeTeam(object sender, RoutedEventArgs e) => await ResumeTeamQuickCore();

    private async void ScoutLoreOnlyClick(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || work != null) return;
        var settings = ReadInlineTeamSettings(reviewDrafts: false);
        if (!TryPrepareTeam(settings, out var options, out var profiles, lore: true) || !SaveEdits()) return;
        BotTabLore.IsChecked = true;
        bool scouted = false;

        await Run(async cancellation =>
        {
            var outcome = await Task.Run(async () =>
            {
                using var project = new ProjectStore(path);
                var runner = new TranslationRunner(project);
                var rows = runner.ResolveProjectPendingUnits();
                if (rows.Count == 0)
                    rows = TranslationRunner.FilterUnitsByProjectCategories(project, project.Units(limit: -1));
                if (rows.Count == 0)
                    return (Empty: true, Result: (ScoutLoreResult?)null);
                var result = await new TranslationTeam(project).ScoutLoreOnlyAsync(rows, options, settings, profiles, cancellation: cancellation);
                return (Empty: false, Result: (ScoutLoreResult?)result);
            }, cancellation);

            if (outcome.Empty || outcome.Result is not { } result)
            {
                Notify(StudioStrings.L("لا توجد نصوص مفحوصة لاستكشاف عالم اللعبة.", "No scanned lines for world discovery."), NoticeKind.Warning);
                return;
            }

            scouted = true;
            Notify((StudioStrings.English ? $"World brief saved · {result.DiscoveredTerms.Count:N0} terms discovered ({result.Tokens.TotalTokens:N0} tokens)." : $"اكتمل استكشاف العالم — حُفظت البطاقة واكتُشف {result.DiscoveredTerms.Count:N0} مصطلح ({result.Tokens.TotalTokens:N0} توكن)."), NoticeKind.Success);
            AppendLiveEvent(() => (StudioStrings.English ? $"Scout completed world discovery · {result.DiscoveredTerms.Count:N0} terms ({result.Tokens.TotalTokens:N0} tokens)." : $"بوت الكشّاف ← اكتمل استكشاف العالم واكتُشف {result.DiscoveredTerms.Count:N0} مصطلح ({result.Tokens.TotalTokens:N0} توكن)."));
            await ReloadLoreAndGlossariesAsync();
        }, keepTranslationInteractive: true);

        if (scouted && IsLoaded && projectPath == path)
            await ReloadLoreAndGlossariesAsync();
    }

    private async void PreviewBotSampleClick(object sender, RoutedEventArgs e) => await PreviewBotSampleCoreAsync();

    private async Task PreviewBotSampleCoreAsync()
    {
        if (projectPath is not { } path || work != null) return;
        var settings = ReadInlineTeamSettings(reviewDrafts: false);
        if (!TryPrepareTeam(settings, out var options, out var profiles, sample: true) || !SaveEdits()) return;
        bool approveSaved = AllowAutomaticApproval;
        var sampleTimer = Stopwatch.StartNew();
        bool editorScope = (TranslationMode?.SelectedValue as string) == "editor-scope";
        string search = Search.Text;
        string filter = ReviewStatus;
        ContentCategory editorCategory = ReadEditorCategoryFilter();
        HashSet<string>? editorFilterIds = CaptureEditorUnitIdFilter(filter);
        BotTabLive.IsChecked = true;

        await Run(async cancellation =>
        {
            var result = await Task.Run(async () =>
            {
                using var project = new ProjectStore(path);
                List<Unit> candidates = editorScope
                    ? project.FilteredUnits(search, filter, editorFilterIds, editorCategory, new ProjectSettings(project).ScannedEngine, offset: 0, limit: -1)
                    : new TranslationRunner(project).ResolveProjectPendingUnits();
                return await new TranslationTeam(project).PreviewSampleAsync(candidates, options, settings,
                    sampleCount: 3, saveDrafts: true, approveSaved: approveSaved, profiles: profiles, cancellation: cancellation);
            }, cancellation);

            if (result.Items.Count == 0)
            {
                Notify(StudioStrings.L("لا توجد نصوص معلّقة لتجربة العينة في النطاق المختار.", "No pending lines in the selected sample scope."), NoticeKind.Warning);
                return;
            }

            InvalidateEditorCategoryCache();
            if (result.Requests > 0 && result.Items.All(item => item.QaPassed))
            {
                sampleTiming = (path, options.Provider, options.Model, options.BaseUrl, settings,
                    sampleTimer.Elapsed.TotalSeconds / result.Requests);
                SchedulePreRunCostEstimate();
            }
            foreach (var item in result.Items)
            {
                string displayTarget = item.Target.Length > 0 ? item.Target : $"⚠ {StudioStrings.Diagnostic(item.QaNote)}";
                AppendLiveSample(item.Section, item.Source, displayTarget);
                AppendLiveEvent(() => item.QaPassed
                    ? (StudioStrings.English ? $"Sample [{item.Section}] ✓ {displayTarget}" : $"تجربة البوتات [{item.Section}] ✓ {displayTarget}")
                    : (StudioStrings.English ? $"Sample [{item.Section}] ⚠ {StudioStrings.Diagnostic(item.QaNote)}" : $"تجربة البوتات [{item.Section}] ⚠ {StudioStrings.Diagnostic(item.QaNote)}"));
            }

            LiveTokensTotal.Text = result.Tokens.TotalTokens > 0 ? result.Tokens.TotalTokens.ToString("N0") : "0";
            LiveTokensBreakdown.Text = FormatTokenBreakdown(result.Tokens.InputTokens, result.Tokens.OutputTokens, result.Tokens.TotalTokens, result.Tokens.CachedInputTokens);
            LiveRequestsText.Text = (StudioStrings.English ? $"{result.Requests:N0} requests" : $"{result.Requests:N0} طلب");

            int savedCount = result.Items.Count(i => i.Saved);
            int passedCount = result.Items.Count(i => i.QaPassed);
            if (approveSaved && savedCount > 0)
                SyncProjectApprovedToSharedMemoryBackground(path);
            Notify((StudioStrings.English ? $"Sample · {passedCount} of {result.Items.Count} passed QA ({savedCount} lines saved · {result.Tokens.TotalTokens:N0} tokens)." : $"تجربة البوتات: اجتاز {passedCount} من {result.Items.Count} تدقيق الجودة (حُفظ {savedCount} نصاً · {result.Tokens.TotalTokens:N0} توكن)."),
                savedCount > 0 && passedCount == result.Items.Count ? NoticeKind.Success : NoticeKind.Warning);
        }, keepTranslationInteractive: true);
    }

    private async void RetryBotNotesWithAiClick(object sender, RoutedEventArgs e)
    {
        if (preparingTeam || work != null || openingProject || projectPath is not { } path || botNoteUnitIds.Count == 0) return;
        preparingTeam = true;
        try { await RetryBotNotesAsync(path); }
        catch (Exception error) { ShowSetupFailure(error); }
        finally { preparingTeam = false; }
    }

    private async Task RetryBotNotesAsync(string path)
    {
        var inlineSettings = ReadInlineTeamSettings(reviewDrafts: false);
        if (!TryPrepareTeam(inlineSettings, out var options, out var profiles, structuralOnly: true)) return;
        var targetIds = new HashSet<string>(botNoteUnitIds, StringComparer.Ordinal);

        (TeamPlan? PendingPlan, TeamSettings PendingSettings, List<Unit> DraftRows, List<TeamNote> SavedDraftNotes) prepared;
        try
        {
            prepared = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var team = new TranslationTeam(project);
                var freshRows = project.UnitsByIds(targetIds, limit: -1);
                var pendingRows = freshRows.Where(r => r.Status == "pending").ToList();
                var draftRows = freshRows.Where(r => r.Status is "translated" or "imported" or "approved"
                    && !string.IsNullOrWhiteSpace(r.Target)).ToList();
                var draftIdSet = draftRows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
                var savedDraftNotes = draftIdSet.Count > 0 && team.Latest is { } priorPlan
                    ? team.Notes(priorPlan).Where(n => draftIdSet.Contains(n.Id)).ToList()
                    : [];

                var pendingSettings = inlineSettings with { ReviewDrafts = false };
                TeamPlan? pendingPlan = pendingRows.Count > 0
                    ? team.Capture(pendingRows, options, pendingSettings, profiles)
                    : null;
                return (pendingPlan, pendingSettings, draftRows, savedDraftNotes);
            });
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }

        if (path != projectPath || openingProject || work != null || !IsLoaded) return;

        if (prepared.PendingPlan == null && prepared.DraftRows.Count == 0)
        {
            Notify(StudioStrings.L("لا توجد أسطر قابلة لإعادة المحاولة ضمن الملاحظات الحالية.", "No lines to retry in the current notes."), NoticeKind.Warning);
            return;
        }

        SelectStage(TranslationPage);
        var reviewSettings = inlineSettings with { FastMode = false, SmartReview = false, ReviewDrafts = true, IncludeApproved = true };

        if (prepared.DraftRows.Count > 0)
        {
            using var project = ProjectStore.OpenReadOnly(path);
            var preview = new TranslationTeam(project).Capture(prepared.DraftRows, options, reviewSettings, profiles);
            ProviderReadiness.CheckRoutes(options, reviewSettings, profiles,
                Math.Min(Math.Max(1, reviewSettings.Workers), preview.Batches.Length), supervisor: false);
        }

        if (prepared.PendingPlan != null)
        {
            bool pass1Completed = await RunTeamLive(path, prepared.PendingPlan, options, profiles, saveSettings: false,
                overrideWorkers: prepared.PendingSettings.Workers, overrideFastMode: prepared.PendingSettings.FastMode,
                overrideSettings: prepared.PendingSettings);

            if (prepared.DraftRows.Count > 0 && IsLoaded && projectPath == path && work == null)
            {
                if (!pass1Completed)
                {
                    if (prepared.SavedDraftNotes.Count > 0)
                    {
                        await Task.Run(() =>
                        {
                            using var project = new ProjectStore(path);
                            var team = new TranslationTeam(project);
                            if (team.Latest?.Id == prepared.PendingPlan.Id)
                                team.CarryForwardNotes(prepared.PendingPlan, prepared.SavedDraftNotes);
                        });
                    }
                }
                else
                {
                    (TeamPlan? DraftPlan, List<TeamNote> Pass1Notes) pass2;
                    try
                    {
                        pass2 = await Task.Run(() =>
                        {
                            using var project = new ProjectStore(path);
                            var team = new TranslationTeam(project);
                            var pass1Notes = team.Latest is { } latest
                                ? team.Notes(latest).Where(n => !string.IsNullOrWhiteSpace(n.Id)).ToList()
                                : [];
                            var freshDrafts = project.UnitsByIds(
                                prepared.DraftRows.Select(r => r.Id).ToHashSet(StringComparer.Ordinal), limit: -1);
                            var runnableDrafts = freshDrafts.Where(r => r.Status is "translated" or "imported" or "approved"
                                && !string.IsNullOrWhiteSpace(r.Target)).ToList();
                            TeamPlan? draftPlan = runnableDrafts.Count > 0
                                ? team.Capture(runnableDrafts, options, reviewSettings, profiles)
                                : null;
                            return (draftPlan, pass1Notes);
                        });
                    }
                    catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); pass2 = (null, []); }

                    if (pass2.DraftPlan != null && IsLoaded && projectPath == path && work == null)
                    {
                        await RunTeamLive(path, pass2.DraftPlan, options, profiles, saveSettings: false,
                            overrideWorkers: reviewSettings.Workers, overrideFastMode: false, overrideSettings: reviewSettings);
                        if (pass2.Pass1Notes.Count > 0 && IsLoaded && projectPath == path && work == null)
                        {
                            await Task.Run(() =>
                            {
                                using var project = new ProjectStore(path);
                                var team = new TranslationTeam(project);
                                if (team.Latest?.Id == pass2.DraftPlan.Id)
                                    team.CarryForwardNotes(pass2.DraftPlan, pass2.Pass1Notes);
                            });
                        }
                    }
                }
            }
        }
        else
        {
            TeamPlan draftPlan;
            try
            {
                draftPlan = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    return new TranslationTeam(project).Capture(prepared.DraftRows, options, reviewSettings, profiles);
                });
            }
            catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }

            if (path != projectPath || openingProject || work != null || !IsLoaded) return;
            await RunTeamLive(path, draftPlan, options, profiles, saveSettings: false,
                overrideWorkers: reviewSettings.Workers, overrideFastMode: false, overrideSettings: reviewSettings);
        }

        if (IsLoaded && projectPath == path && work == null)
        {
            UpdateOverview();
            await RefreshRows();
        }
    }

    private async void ShowTeamNotes(object sender, RoutedEventArgs e)
    {
        string? path = projectPath;
        var snapshot = await WithLatestTeam((team, plan) => (
            Notes: team.Notes(plan),
            Progress: team.Summary(plan),
            FlaggedIds: team.ReadFlaggedNoteUnitIds(plan)));
        if (snapshot == null || path != projectPath || openingProject) return;
        var (notes, progress, flaggedIds) = snapshot.Value;
        TeamStatus.Text = FormatTeamStatus(progress);
        int validSuggestionsCount = notes.Count(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.Suggestion));
        ApplyBotNotesState(flaggedIds, validSuggestionsCount, notes.Count);
        if (notes.Count == 0) { Notify(StudioStrings.L("لا توجد ملاحظات محفوظة من الفريق.", "No saved team notes."), NoticeKind.Warning); return; }
        var changes = notes.Select(note => new ReviewChange(null, note.Source, note.Draft, note.Suggestion,
            note.Id.Length == 0 || note.Draft.Length == 0 && note.Suggestion.Length == 0
                ? StudioStrings.Diagnostic(note.Issue) : note.Issue)).ToArray();
        var dialog = new ReviewExchangeWindow(changes, notes: true, validSuggestionsCount: validSuggestionsCount, canMutate: work == null)
        {
            Title = StudioStrings.L("ملاحظات فريق الترجمة", "Translation team notes"),
            Owner = this
        };
        if (dialog.ShowDialog() == true)
        {
            if (dialog.ApplyValidSuggestions)
            {
                await ApplyValidBotNoteSuggestionsCoreAsync();
            }
            else if (dialog.OpenAllNotesFilter)
            {
                if (botNoteUnitIds.Count == 0)
                {
                    Notify(StudioStrings.L("جميع الملاحظات تخص الأقسام فقط ولا ترتبط بأسطر محددة.", "All notes refer to entire sections."));
                    return;
                }
                await OpenEditorFilter("bot-notes");
            }
            else if (dialog.SelectedIndex >= 0)
            {
                string id = notes[dialog.SelectedIndex].Id;
                if (id.Length == 0) { Notify(StudioStrings.L("تخص الملاحظة القسم بأكمله.", "This note applies to the whole section.")); return; }
                await OpenEditorFilter("", id);
                if (Rows.Items.Count == 0) Notify(StudioStrings.L("هذا النص خارج المصدر الحالي.", "This line is outside the current source."), NoticeKind.Warning);
            }
        }
    }

    private static T ReadLatestTeam<T>(string path, Func<TranslationTeam, TeamPlan, T> read)
    {
        using var project = ProjectStore.OpenReadOnly(path);
        var team = new TranslationTeam(project);
        var plan = team.Latest ?? throw new InvalidOperationException(StudioStrings.L("لا يوجد تشغيل فريق محفوظ لهذا المصدر.", "No saved team run for this source."));
        var projSettings = new ProjectSettings(project);
        if (plan.Package != projSettings.ScannedPackage || plan.Engine != projSettings.ScannedEngine)
            throw new InvalidOperationException(StudioStrings.L("اختر الحزمة التي تخص تشغيل الفريق.", "Select the package used by the team run."));
        return read(team, plan);
    }

    private async Task<T?> WithLatestTeam<T>(Func<TranslationTeam, TeamPlan, T> read) where T : struct
    {
        if (projectPath is not { } path || !SaveEdits()) return null;
        try
        {
            return await Task.Run(() => ReadLatestTeam(path, read));
        }
        catch (Exception error) { if (projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error); return null; }
    }
}
