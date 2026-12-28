using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private NextAction nextAction;
    private SourceCapability? capability;
    private (string Path, string Scan)? capabilityKey;
    private int capabilityRequest;
    private Exception? capabilityFailure;
    private bool routeOnProjectOpen;

    private int overviewRequest;
    private bool loadingOverview;
    private bool loadOverviewSections;

    private void NavigateWorkspace(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || openingProject || e.Source != Tabs) return;
        if (work == null && projectPath != null && e.RemovedItems.Contains(EditorPage) && !SaveEdits())
        {
            Tabs.SelectedItem = EditorPage;
            SyncNavRailSelection();
            return;
        }
        if (SettingsPage.IsSelected && e.RemovedItems.OfType<TabItem>().FirstOrDefault() is { } previous
            && previous != SettingsPage) lastNonSettingsStage = previous;
        ClearNotification();
        SyncNavRailSelection();
        if (projectPath == null) return;
        if (work != null)
        {
            if (EditorPage.IsSelected) _ = RefreshRows();
            return;
        }
        UpdateOverview();
        if (FilesPage.IsSelected) RefreshScannedFiles();
        if (TranslationPage.IsSelected) RefreshContentCategoriesAsync();
        if (PackagesPage.IsSelected) RefreshDirectInstallStatus();
    }

    private void SetCapabilities(SourceCapability result, string version)
    {
        if (projectPath == null) return;
        capabilityRequest++;
        capabilityFailure = null;
        capabilityKey = (projectPath, version);
        capability = result;
        SetTrialVisibility(result.Launch != GameLaunch.None, result.Launch == GameLaunch.Steam, result.CanGenerateTemplates);
    }

    private void SetTrialVisibility(bool available, bool isSteam = false, bool canGenerateRenpy = false)
    {
        EditorTrial.Visibility = PackageTrial.Visibility = DashboardTrial.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        SteamRecoveryButton.Visibility = isSteam ? Visibility.Visible : Visibility.Collapsed;
        RenpyGenerateButton.Visibility = canGenerateRenpy ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record OverviewData(ProjectInfo Info, string Version, string Engine, bool Scanned, bool Errors,
        IReadOnlyDictionary<string, int> Counts, string? Output, TeamPlan? Plan, TeamProgress? Progress,
        int NotesCount, HashSet<string> BotNoteUnitIds, int BotNoteValidSuggestions,
        IReadOnlyList<Diagnostic> Diagnostics, string[]? Sections, bool ResumeBatch, bool InScope, List<ModelUsageEntry> Usage);

    private static OverviewData ReadOverview(string path, bool includeSections)
    {
        using var store = new ProjectStore(path);
        var projSettings = new ProjectSettings(store);
        var svc = new ProjectService(store);
        svc.EnsureCatalogSelected();
        var info = store.Info;
        var version = projSettings.ScanVersion;
        var engine = projSettings.ScannedEngine;
        var package = projSettings.ScannedPackage;
        bool scanned = info.Source.Length > 0 && info.Source == projSettings.ScannedSource;
        bool errors = scanned && svc.HasBlockingScanErrors();
        var counts = store.ReviewCounts();
        string output = store.LastOutput;
        var team = new TranslationTeam(store);
        var plan = scanned ? team.Latest : null;
        if (plan != null && (plan.Package != package || plan.Engine != engine)) plan = null;
        var progress = plan == null ? null : team.Summary(plan);
        var notes = plan == null ? Array.Empty<TeamNote>() : team.Notes(plan);
        int notesCount = notes.Count;
        var botNoteIds = plan == null ? new HashSet<string>(StringComparer.Ordinal) : team.ReadFlaggedNoteUnitIds(plan);
        int botNoteValidSuggestions = notes.Count(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.Suggestion));
        var sections = !includeSections || plan == null ? null
            : team.Sections(plan).Select(section => $"{section.Section}    {section.Completed} / {section.Total}").ToArray();
        var runner = new TranslationRunner(store);
        bool canResume = scanned && counts["pending"] > 0 && runner.LastJob is { } job && job.Package == package
            && runner.HasPending(job);
        return new(info, version, engine, scanned, errors, counts, Directory.Exists(output) ? output : null,
            plan, progress, notesCount, botNoteIds, botNoteValidSuggestions,
            scanned ? [.. projSettings.ReadScanErrors(), .. projSettings.ReadScanAdvisories()] : [],
            sections, canResume,
            counts["pending"] > 0 && (projSettings.SelectedContentCategories == ContentCategory.All
                || runner.ResolveProjectPendingUnits(limit: 1).Count != 0), store.ProjectUsage());
    }

    private async void UpdateOverview(bool includeSections = false)
    {
        overviewRequest++;
        loadOverviewSections = includeSections || (BotTabLore?.IsChecked == true && BotTabSections?.IsExpanded == true);
        if (loadingOverview || projectPath == null) return;
        loadingOverview = true;
        try
        {
            while (projectPath is { } path && IsLoaded)
            {
                int request = overviewRequest;
                bool readSections = loadOverviewSections;
                try
                {
                    var data = await Task.Run(() => ReadOverview(path, readSections));
                    if (!IsLoaded) return;
                    if (request != overviewRequest || projectPath != path) continue;
                    ApplyOverview(path, data);
                }
                catch (Exception error)
                {
                    if (request != overviewRequest || projectPath != path) continue;
                    if (IsLoaded) Notify(StudioStrings.Error(error), NoticeKind.Error);
                }
                return;
            }
        }
        finally { loadingOverview = false; }
    }

    private void ApplyOverview(string path, OverviewData data)
    {
        var key = (path, data.Version);
        bool loadCapability = capabilityKey != key;
        if (loadCapability)
        {
            capabilityRequest++;
            capabilityKey = key;
            capability = null;
            capabilityFailure = null;
        }
        if (scanDetails == null && data.Diagnostics.Count > 0)
        {
            SetScanDetails(() => string.Join('\n', data.Diagnostics.Select(item =>
                "• " + item.Path + " — " + StudioStrings.Diagnostic(item.Message))));
            ScanLogExpander.IsExpanded = true;
        }
        var counts = data.Counts;
        int total = counts["total"], approved = counts["approved"], issues = counts["issues"],
            drafts = counts["review"], pending = counts["pending"];
        DashboardName.Text = data.Info.Name;
        PendingCount.Content = $"{L("معلّق", "Pending")} {pending:N0}";
        DraftCount.Content = $"{L("مسودات", "Drafts")} {drafts:N0}";
        IssueCount.Content = $"{(simpleMode ? L("أخطاء", "Errors") : L("تنبيهات", "Issues"))} {issues:N0}";
        ApprovedCount.Content = $"{L("معتمدة", "Approved")} {approved:N0}";

        double pct = total == 0 ? 0 : approved * 100.0 / total;
        ApprovalProgress.Value = pct;
        ApprovalPercent.Text = $"{pct:0.#}%";

        if (work == null)
        {
            NavTranslation.Tag = data.Progress?.Outcome is { Retryable: > 0 } missing
                ? L($"معلّق {missing.Retryable:N0}", $"Retry {missing.Retryable:N0}")
                : data.Progress != null && (data.Progress.Completed < data.Progress.Total || data.Progress.Unknown > 0)
                ? StudioStrings.L("استئناف", "Resume")
                : pending > 0 ? $"{pending:N0}" : "";
        }
        NavEditor.Tag = issues > 0 ? $"! {issues:N0}" : drafts > 0 ? $"{drafts:N0}" : total > 0 ? $"{total:N0}" : "";

        if (ScanFilesPrimaryBtn != null)
        {
            ScanFilesPrimaryBtn.Content = data.Scanned ? L("إعادة الفحص", "Scan again") : L("فحص الملفات", "Scan files");
            ScanFilesPrimaryBtn.SetResourceReference(StyleProperty, !data.Scanned ? "PrimaryButtonStyle" : typeof(Button));
        }

        existingLineCount = drafts + approved;
        if (workflowAnalysis != null) DisplayAnalysis(workflowAnalysis);
        editorDraftCount = drafts;
        MonitorReview.Visibility = simpleMode && work == null && (drafts + issues + data.NotesCount > 0)
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateEditorAttention();
        DraftsActionTitle.Text = (StudioStrings.English ? $"{drafts:N0} drafts ready to review or approve" : $"لديك {drafts:N0} مسودة جاهزة للتدقيق أو الاعتماد");
        ApproveTeamDraftsButton.Visibility = drafts > 0 ? Visibility.Visible : Visibility.Collapsed;

        ScanSummary.Text = !data.Scanned ? StudioStrings.L("بانتظار فحص المصدر", "Waiting for source scan") : data.Errors ? StudioStrings.L("ظهرت تنبيهات في الفحص — راجع الملفات", "Scan warnings · review files")
            : (StudioStrings.English ? $"{total:N0} translatable lines" : $"{total:N0} نص قابل للتعريب");
        packagePath = data.Output;
        OpenLatest.IsEnabled = packagePath != null;
        DashboardPreview.IsEnabled = work == null && data.Scanned && !data.Errors && (drafts > 0 || approved > 0);
        OutputSummary.Text = packagePath == null ? StudioStrings.L("لم تُبنَ حزمة لهذا المصدر بعد.", "No package built for this source yet.") : StudioStrings.L("آخر حزمة محفوظة:  ", "Last saved package · ") + Path.GetFileName(packagePath);
        SectionList.ItemsSource = data.Sections ?? Array.Empty<string>();
        RefreshProviderSummary();
        OverviewTeam.Text = SavedTeamSummary.Text = data.Progress == null ? "" : FormatTeamStatus(data.Progress);
        ApplyProjectUsage(data.Usage);
        ApplyBotNotesState(data.BotNoteUnitIds, data.BotNoteValidSuggestions, data.NotesCount);
        if (work == null) UpdateIdleMonitor(data.Progress, data.NotesCount, data.Plan);

        nextAction = new ProjectGuide(data.Info.Source.Length > 0, data.Scanned, data.Errors, issues,
            data.Progress is { } p && (p.Completed < p.Total || p.Unknown > 0 || p.Outcome is { Retryable: > 0 }), data.ResumeBatch, pending, data.InScope, drafts, approved,
            data.Diagnostics.Any(item => item.Code == DiagnosticCode.RenpyTemplatesMissing)).Next;
        var recent = RecentProjects.Items.OfType<RecentProject>().ToList();
        int index = recent.FindIndex(item => StringComparer.OrdinalIgnoreCase.Equals(item.Path, path));
        if (index >= 0)
        {
            var current = RecentProject.FromSummary(new(path, data.Info.Name, data.Info.Source, data.Engine,
                total, approved + drafts, approved, true));
            if (recent[index] != current)
            {
                recent[index] = current;
                RecentProjects.ItemsSource = recent;
            }
        }
        Primary.IsEnabled = work == null;
        PresentCapability(data.Engine);

        if (routeOnProjectOpen && work == null && !openingProject)
        {
            routeOnProjectOpen = false;
            OpenRecommendedPage();
        }

        UpdateHeaderPrimaryVisibility();
        if (data.Info.Source.Length > 0 && (loadCapability || capabilityFailure != null))
            LoadCapabilities(key, ZipPassword.Password);
    }

    private async void LoadCapabilities((string Path, string Version) key, string password)
    {
        int request = ++capabilityRequest;
        try
        {
            var token = recoveryLifetime.Token;
            var report = await Task.Run(() =>
            {
                using var store = ProjectStore.OpenReadOnly(key.Path);
                return new ProjectService(store).Capabilities(password, token);
            }, token);
            if (!IsLoaded || request != capabilityRequest || capabilityKey != key || projectPath != key.Path) return;
            capabilityFailure = null;
            capability = report;
            PresentCapability(report.Engine);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!IsLoaded || request != capabilityRequest || capabilityKey != key || projectPath != key.Path
                || error is OperationCanceledException) return;
            capabilityFailure = error;
            DeploymentSummary.Text = CapabilityError(error);
            ScanSummary.ToolTip = DeploymentSummary.Text;
            if (work == null) Notify(DeploymentSummary.Text, NoticeKind.Warning);
        }
    }

    private static string CapabilityError(Exception error) =>
        L("تعذّر فحص إمكانات المصدر. ", "Cannot check source capabilities. ") + StudioStrings.Error(error);

    private void PresentCapability(string engine)
    {
        bool playable = capability?.Launch is GameLaunch.Steam or GameLaunch.GodotPack or GameLaunch.RenpyCopy;
        SetTrialVisibility(playable, capability?.Launch == GameLaunch.Steam, capability?.CanGenerateTemplates == true);
        EngineSummary.Text = capability != null ? $"{capability.Engine} {capability.Version}".Trim()
            : engine.Length == 0 ? StudioStrings.L("قيد التعرّف", "Identifying") : engine;
        DeploymentSummary.Text = capabilityFailure != null ? CapabilityError(capabilityFailure) : capability == null ? "" : StudioStrings.Diagnostic(capability.Deployment) + (capability.Arabic.Length > 0 ? "\n" + StudioStrings.Diagnostic(capability.Arabic) : "");
        ScanSummary.ToolTip = string.IsNullOrWhiteSpace(DeploymentSummary.Text) ? null : DeploymentSummary.Text;
        RefreshGuide();
    }

    private TabItem RecommendedPage() => nextAction switch
    {
        NextAction.Issues or NextAction.Drafts => EditorPage,
        NextAction.ResumeBatch => SettingsPage,
        NextAction.ResumeTeam or NextAction.Translate or NextAction.Scope => TranslationPage,
        NextAction.Deploy => PackagesPage,
        _ => FilesPage
    };

    private void RefreshGuide()
    {
        (Primary.Content, GuideHint.Text) = nextAction switch
        {
            NextAction.Source => (L("اختيار المصدر", "Choose source"), L("حدّد ملفًا أو مجلد اللعبة.", "Choose a file or game folder.")),
            NextAction.Templates => (L("قوالب Ren’Py", "Ren’Py templates"), L("ولّد قوالب العربية ثم افحصها.", "Generate Arabic templates, then scan them.")),
            NextAction.Scan => (L("إعداد الفحص", "Prepare scan"), L("المصدر جاهز للفحص المحلي.", "Ready for a local scan.")),
            NextAction.Issues => (L("مراجعة التنبيهات", "Review issues"), L("راجع الرموز والتعارضات أولًا.", "Check tokens and conflicts first.")),
            NextAction.Drafts when simpleMode => (L("فحص المسودات", "Check drafts"), L("ابدأ بالأسطر التي تحتاج مراجعة.", "Check uncertain lines first.")),
            NextAction.Drafts => (L("مراجعة المسودات", "Review drafts"), L("تحقق من الصياغة قبل الاعتماد.", "Check wording before approving.")),
            NextAction.ResumeTeam => (L("عرض الجلسة", "View session"), L("توجد جلسة غير مكتملة.", "A saved session is incomplete.")),
            NextAction.ResumeBatch => (L("خيارات الاستئناف", "Resume options"), L("توجد دفعة محفوظة.", "A saved batch is available.")),
            NextAction.Translate => (L("خيارات الترجمة", "Translation options"), L("يمكنك الترجمة يدويًا أو بمساعدة نموذج.", "Choose manual or assisted translation.")),
            NextAction.Scope => (L("مراجعة الفئات", "Review categories"), L("النصوص المتبقية خارج الفئات المحددة.", "Pending text is outside the chosen categories.")),
            NextAction.Deploy => (L("فحص الجاهزية", "Check readiness"), L("راجع الجودة قبل التثبيت.", "Check quality before installation.")),
            _ => (L("مراجعة الملفات", "Check files"), L("تحقق من الملفات وسجل الفحص.", "Check inclusion and the scan log."))
        };
        UpdateHeaderPrimaryVisibility();
    }

    private async void PrimaryAction(object sender, RoutedEventArgs e)
    {
        if (openingProject || work != null || projectPath == null) return;
        if (nextAction is NextAction.Drafts or NextAction.Issues)
        {
            if (simpleMode) await OpenFocusedReview();
            else await OpenEditorFilter(nextAction == NextAction.Drafts ? "review" : "issues");
            return;
        }
        OpenRecommendedPage(userRequested: true);
    }

    private void OpenRecommendedPage(bool userRequested = false)
    {
        var page = RecommendedPage();
        SelectStage(page);
        if (!page.IsSelected) return;
        if (page == SettingsPage)
        {
            SettingsTabRouting.IsChecked = true;
            ResumeSingleBatchBtn.BringIntoView();
            if (userRequested) SettingsTabRouting.Focus();
        }
        else if (page == TranslationPage)
        {
            BotTabSetup.IsChecked = true;
            BotRoomScroll.ScrollToTop();
            if (!userRequested) return;
            if (nextAction == NextAction.ResumeTeam)
                (RetryMissingBtn.IsVisible ? RetryMissingBtn : ResumeTeamPrimary).BringIntoView();
            else if (nextAction == NextAction.Scope) { CategoryControls.Visibility = Visibility.Visible; CatDialogueCheck.Focus(); }
            else if (simpleMode) StartTranslationPrimary.Focus();
            else TranslationMode.Focus();
        }
        else if (page == PackagesPage)
        {
            ReleaseInstall.IsChecked = true;
            ReleaseScroll.ScrollToTop();
            RefreshDirectInstallStatus();
        }
        else if (!userRequested || page != FilesPage) return;
        else if (nextAction == NextAction.Source)
        {
            SourceAdvancedExpander.IsExpanded = true;
            SourceMenu.IsSubmenuOpen = true;
        }
        else if (nextAction == NextAction.Templates && RenpyGenerateButton.Visibility == Visibility.Visible)
            GenerateRenpy(this, new RoutedEventArgs());
        else if (nextAction == NextAction.Scan) ScanFilesPrimaryBtn.Focus();
        else ScanLogExpander.IsExpanded = true;
    }

    private async void ManualTranslationClick(object sender, RoutedEventArgs e)
    {
        if (work == null && !openingProject && projectPath != null)
            await OpenEditorFilter(nextAction is NextAction.Translate or NextAction.Scope ? "pending" : "");
    }

    private sealed record EditorView(string Search, string Filter, int Offset);

    private static EditorView ReadEditorView(ProjectStore project, string source)
    {
        var fallback = new EditorView(ProjectService.InitialSearch(source), "", 0);
        string saved = new ProjectSettings(project).GetEditorViewRaw();
        if (saved.Length == 0) return fallback;
        try
        {
            var view = JsonSerializer.Deserialize<EditorView>(saved);
            if (view == null) return fallback;
            string search = view.Search ?? fallback.Search;
            string filter = view.Filter is "pending" or "translated" or "conflict" or "approved" or "review" or "issues" ? view.Filter : "";
            int pageOffset = Math.Max(0, view.Offset);
            if (pageOffset > 0 && project.Units(search, pageOffset, 1, filter).Count == 0) pageOffset = 0;
            return new(search, filter, pageOffset);
        }
        catch (JsonException) { return fallback; }
    }

    private void ApplyEditorView(EditorView view)
    {
        settingProject = true;
        try
        {
            Search.Text = view.Search;
            ReviewFilter.SelectedValue = view.Filter;
            SyncEditorFilterChips(view.Filter);
            offset = view.Offset;
        }
        finally { settingProject = false; }
    }

    private async Task<bool> OpenEditorFilter(string filter, string search = "")
    {
        if (!SaveEdits()) return false;
        ResetEditorCategoryFilterUi();
        ApplyEditorView(new(search, filter, 0));
        SelectStage(EditorPage);
        await RefreshRows(rememberView: true);
        if (Rows.IsEnabled && Rows.Items.Count > 0 && Tabs.SelectedItem == EditorPage) Rows.SelectedIndex = 0;
        return true;
    }

    private async void OpenStatus(object sender, RoutedEventArgs e)
    {
        ProgressPill.IsChecked = false;
        if (openingProject || projectPath == null || !Tabs.IsEnabled || !NavEditor.IsEnabled) return;
        await OpenEditorFilter((string)((Button)sender).Tag);
    }
    private void GoFiles(object sender, RoutedEventArgs e) => SelectStage(FilesPage);
    private void GoTranslation(object sender, RoutedEventArgs e) => SelectStage(TranslationPage);
    private async void PreviewFromProject(object sender, RoutedEventArgs e)
    {
        SelectStage(PackagesPage);
        await Build(false);
    }
    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; SearchRows(sender, e); }
    }
    private async void RecentKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || RecentProjects.SelectedItem is not RecentProject recent) return;
        e.Handled = true;
        await SetProject(recent.Path);
    }
}
