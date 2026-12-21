using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;
public partial class MainWindow:Window
{
    private string? projectPath;
    private string? packagePath;
    private CancellationTokenSource? work;
    private CancellationTokenSource? drainTeamCts;
    private bool isDrainingTeam;
    private int offset;
    private int lastEditorTotalCount;
    private string currentScanVersion = "";
    private EditorCategoryCacheEntry? editorCategoryCache;
    private int editorCategoryCacheGeneration;
    private bool recoveringTrial;
    private bool openingProject;
    private int editorRequest;
    private readonly SemaphoreSlim editorReads = new(1);
    private readonly CancellationTokenSource recoveryLifetime = new();
    private Dictionary<string,string> savedTargets = [];
    private string scannedEngine = "";
    private static readonly string UserData = LocaraPaths.UserDataDirectory;
    private readonly string recentPath = Path.Combine(UserData, "recent.json");
    private static readonly string WorkspaceSetting = Path.Combine(UserData, "workspace.txt");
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
    private static string Selected(ComboBox box)=>((ComboBoxItem)box.SelectedItem).Content.ToString()!;
    private sealed record RecentProject(string Path, string Name, string SourceDisplay, string EngineBadge, double ProgressPercent, string StatsText, RecentProjectSummary Summary)
    {
        public static RecentProject FromSummary(RecentProjectSummary s)
        {
            string src = !string.IsNullOrWhiteSpace(s.Source) ? s.Source : s.Path;
            string badge = !string.IsNullOrWhiteSpace(s.Engine) ? s.Engine.ToUpperInvariant() : L("مشروع","Project");
            double pct = s.TotalUnits > 0 ? s.CompletedUnits * 100.0 / s.TotalUnits : 0;
            string stats = English
                ? !s.Exists ? "Folder unavailable" : s.TotalUnits == 0 ? "Awaiting scan"
                    : $"{s.CompletedUnits:N0} / {s.TotalUnits:N0} translated · {s.ApprovedUnits:N0} approved"
                : !s.Exists ? StudioStrings.L("المجلد غير متاح حالياً", "Folder unavailable")
                : s.TotalUnits == 0 ? StudioStrings.L("بانتظار فحص النصوص", "Waiting for scan")
                : (StudioStrings.English ? $"Translated {s.CompletedUnits:N0} of {s.TotalUnits:N0} · Approved {s.ApprovedUnits:N0}" : $"تُرجم {s.CompletedUnits:N0} من {s.TotalUnits:N0} · المعتمد {s.ApprovedUnits:N0}");
            return new(s.Path, s.Name, src, badge, pct, stats, s);
        }
    }
    private IEnumerable<string> RecentPaths => RecentProjects.Items.OfType<RecentProject>().Select(item => item.Path);
    private async void LoadRecent()
    {
        PreviousProjects.Visibility = PreviousProfile == null ? Visibility.Collapsed : Visibility.Visible;
        try
        {
            var recent = await Task.Run(() =>
            {
                if (!File.Exists(recentPath)) return new List<RecentProject>();
                var paths = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(recentPath)) ?? [];
                return paths.Take(15).Select(path => RecentProject.FromSummary(ProjectStore.ReadRecentSummary(path))).ToList();
            });
            if (projectPath == null && !openingProject)
            {
                RecentProjects.ItemsSource = recent;
                if (RecentEmptyHint != null)
                    RecentEmptyHint.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        { Notify(StudioStrings.L("تعذرت قراءة قائمة المشاريع الحديثة.", "Cannot read recent projects."), NoticeKind.Error); }
    }
    private async Task<bool> SetProject(string path, bool route = true)
    {
        if (openingProject || work != null || !SaveEdits()) return false;
        CancelGuidedWorkflow();
        inspectorDebounceTimer?.Stop();
        openingProject = true;
        Tabs.IsEnabled = false;
        Notify(StudioStrings.L("جارٍ فتح المشروع…", "Opening project…"), NoticeKind.Progress);
        try
        {
            var opened = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var service = new ProjectService(project);
                service.EnsureCatalogSelected();
                var info = project.Info;
                var view = ReadEditorView(project, info.Source);
                var projSettings = new ProjectSettings(project);
                var unityDisplay = projSettings.ResolveUnityDisplayOptions();
                var team = new TranslationTeam(project);
                string worldBrief = team.Latest is { } lp ? team.WorldBrief(lp) : projSettings.WorldBrief;
                PlayerAddressMode playerAddress = projSettings.PlayerAddress;
                var botEntries = project.BotGlossaryEntries();
                var summary = ProjectStore.ReadRecentSummary(project.DirectoryPath);
                bool hasUnrealAesIssues = service.GetUnrealAesScanNotice().HasIssues;
                bool hasActiveUnits = summary.TotalUnits > 0;
                return (project.DirectoryPath, Info: info, View: view, Page: ReadEditorPage(project, view),
                    Terms: project.Glossary().OrderBy(pair => pair.Key).ToList(),
                    BotEntries: botEntries,
                    WorldBrief: worldBrief,
                    PlayerAddress: playerAddress,
                    Summary: summary,
                    TeamSettings: team.Settings,
                    DisplayFont: projSettings.DisplayFont,
                    UnityWrap: unityDisplay.WrapMode,
                    UnityScale: unityDisplay.FontScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                    UnityShaping: unityDisplay.ShapeArabic ? "1" : "0",
                    UnityContrast: unityDisplay.ContrastBoost ? "1" : "0",
                    UnrealAesKey: projSettings.UnrealAesKey,
                    RememberKey: projSettings.HasSavedUnrealAesKey,
                    UseSharedMemoryPrefill: projSettings.UseSharedMemoryPrefill,
                    HasUnrealAesIssues: hasUnrealAesIssues,
                    HasActiveUnits: hasActiveUnits);
            });
            if (!IsLoaded) return false;

            if (projectPath != null && !string.Equals(projectPath, opened.DirectoryPath, StringComparison.OrdinalIgnoreCase))
                ProjectSettings.ForgetSessionKeys(projectPath);
            if (!StringComparer.OrdinalIgnoreCase.Equals(projectPath, opened.DirectoryPath))
                AutoApproveReviewed.IsChecked = false;
            projectPath = opened.DirectoryPath;
            attentionReasons = new Dictionary<string, ReviewReason>();
            workflowAnalysis = null;
            AllowAlternateWorker.IsChecked = false;
            sampleTiming = null;
            DetectionPanel.Visibility = Visibility.Collapsed;
            AnalysisDetails.Text = PlanRecommendation.Text = "";
            hasSavedTeamPlan = opened.TeamSettings.BatchSize > 0 || opened.TeamSettings.Workers > 0;
            editorRequest++;
            InvalidateEditorCategoryCache();
            lastEditorTotalCount = 0;
            currentScanVersion = "";
            packagePath = null;
            capabilityRequest++;
            capabilityFailure = null;
            capabilityKey = null;
            ResetTargetLanguageSlotUi();
            capability = null;
            ResetGlossaryAuditState();
            ResetQaGateState();
            ResetBotNotesState();
            ResetEditorCategoryFilterUi();
            loadingSharedMemoryPref = true;
            try
            {
                if (UseSharedMemoryPrefill != null)
                    UseSharedMemoryPrefill.IsChecked = opened.UseSharedMemoryPrefill;
            }
            finally { loadingSharedMemoryPref = false; }
            UpdateBotAdvancedSummary();
            _ = RefreshSharedMemoryBadgeAsync();
            SetTrialVisibility(false);
            ProjectTitle.Text = DashboardName.Text = opened.Info.Name;
            SourcePath.Text = opened.Info.Source;
            ScanSummary.Text = StudioStrings.L("جارٍ تحميل حالة المشروع…", "Loading project…");
            Primary.IsEnabled = false;
            OpenLatest.IsEnabled = DashboardPreview.IsEnabled = false;
            PendingCount.Content = DraftCount.Content = IssueCount.Content = ApprovedCount.Content = "…";
            ApprovalPercent.Text = "0%";
            editorDraftCount = 0;
            UpdateEditorAttention();
            OverviewTeam.Text = SavedTeamSummary.Text = OutputSummary.Text = DeploymentSummary.Text = EngineSummary.Text = "";
            ApprovalProgress.Value = 0;
            liveAgents.Clear();
            agentByWorker.Clear();
            liveEvents.Clear();
            liveSamples.Clear();
            LiveSamplesEmptyText.Visibility = Visibility.Visible;
            LoadTeamRoleSettings(opened.TeamSettings);
            RefreshArabicStyles();
            UpdateScopeDisclosure();
            LoadDisplayFontSelector(opened.DisplayFont, opened.UnityWrap, opened.UnityScale, opened.UnityShaping, opened.UnityContrast);
            RefreshDirectInstallStatus();
            RefreshScannedFiles();
            RefreshContentCategoriesAsync();
            SchedulePreRunCostEstimate();
            PackageChoices.ItemsSource = null;
            ZipPassword.Clear();
            UnrealAesKey.Password = opened.UnrealAesKey;
            RememberUnrealKey.IsChecked = opened.RememberKey;
            SourceAdvancedExpander.IsExpanded = opened.HasUnrealAesIssues && !opened.HasActiveUnits;
            scanDetails = null;
            ScanLog.Clear();
            buildDetails = null;
            BuildLog.Clear();
            DeliveryLog.IsExpanded = false;
            TeamStatus.Text = "";
            Engine.SelectedItem = Engine.Items.OfType<ComboBoxItem>().FirstOrDefault(item => Equals(item.Content, opened.Info.Engine))
                ?? Engine.Items[0];
            ApplyEditorView(opened.View);
            ApplyEditorPage(opened.Page, opened.View.Offset);
            TermSource.Clear();
            TermTarget.Clear();
            ApplyLoreAndGlossaryData(opened.WorldBrief, opened.BotEntries, opened.Terms, opened.PlayerAddress);
            FilesPage.IsEnabled = EditorPage.IsEnabled = TranslationPage.IsEnabled = PackagesPage.IsEnabled = true;
            NavFiles.IsEnabled = NavTranslation.IsEnabled = NavEditor.IsEnabled = NavPackages.IsEnabled = true;
            routeOnProjectOpen = route;
            SelectStage(FilesPage);
            Notify(L("فُتح المشروع.", "Project opened."));
            UpdateOverview();

            var recent = new[] { RecentProject.FromSummary(opened.Summary) }
                .Concat(RecentProjects.Items.OfType<RecentProject>())
                .DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Take(15).ToList();
            RecentProjects.ItemsSource = recent;
            if (RecentEmptyHint != null) RecentEmptyHint.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SaveRecent(recent);
            return true;
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return false; }
        finally { openingProject = false; Tabs.IsEnabled = true; }
    }

    private async void SaveRecent(List<RecentProject> recent)
    {
        Volatile.Write(ref latestRecent, recent);
        try
        {
            await Task.Run(() =>
            {
                lock (recentLock)
                {
                    if (!ReferenceEquals(recent, Volatile.Read(ref latestRecent))) return;
                    Directory.CreateDirectory(UserData);
                    File.WriteAllText(recentPath, JsonSerializer.Serialize(recent.Select(item => item.Path)));
                }
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Notify(StudioStrings.L("تعذّر حفظ قائمة المشاريع الأخيرة.", "Cannot save recent projects."), NoticeKind.Error); }
    }

    private readonly object recentLock = new();
    private List<RecentProject>? latestRecent;

    private sealed record EditorCategoryCacheKey(
        string ProjectPath,
        string ScanVersion,
        string Search,
        string Filter,
        ContentCategory CategoryFilter,
        string IdsKey);

    private sealed record EditorCategoryCacheEntry(
        EditorCategoryCacheKey Key,
        string Engine,
        List<string> MatchedIds);

    private sealed record EditorPageData(
        List<Unit> Rows,
        int TotalCount,
        string Engine,
        string ScanVersion,
        List<string>? CachedCategoryIds = null,
        EditorCategoryCacheKey? CategoryCacheKey = null);

    private void InvalidateEditorCategoryCache()
    {
        editorCategoryCacheGeneration++;
        editorCategoryCache = null;
    }

    private static bool IsUnitIdSetFilter(string filter) => ProjectStore.IsUnitIdSetFilter(filter);

    private HashSet<string>? CaptureEditorUnitIdFilter(string filter) => filter switch
    {
        "attention" => attentionReasons.Keys.ToHashSet(StringComparer.Ordinal),
        "glossary" => glossaryViolationsById.Keys.ToHashSet(StringComparer.Ordinal),
        "length" => new HashSet<string>(lengthWarningUnitIds, StringComparer.Ordinal),
        "bot-notes" => new HashSet<string>(botNoteUnitIds, StringComparer.Ordinal),
        _ => null
    };

    private static string BuildUnitIdFilterKey(IReadOnlySet<string>? ids)
    {
        if (ids == null || ids.Count == 0) return "";
        var sorted = ids.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        return Identity.Hash(Encoding.UTF8.GetBytes(string.Join('\n', sorted)));
    }

    private static List<string> SlicePageIds(List<string> matchedIds, int pageOffset, int limit)
    {
        int safeOffset = Math.Max(0, pageOffset);
        if (safeOffset >= matchedIds.Count || limit <= 0)
            return [];
        int count = Math.Min(limit, matchedIds.Count - safeOffset);
        return matchedIds.GetRange(safeOffset, count);
    }

    private static EditorPageData ReadEditorPage(ProjectStore project, EditorView view,
        IReadOnlySet<string>? filterUnitIds = null, ContentCategory categoryFilter = ContentCategory.All,
        string idsKey = "")
    {
        var projSettings = new ProjectSettings(project);
        string engine = projSettings.ScannedEngine;
        string scanVersion = projSettings.ScanVersion;
        int safeOffset = Math.Max(0, view.Offset);

        if (categoryFilter == ContentCategory.All)
        {
            var page = project.FilteredUnitsPage(view.Search, view.Filter, filterUnitIds, categoryFilter, engine, safeOffset, limit: 100);
            return new(page.Rows, page.TotalCount, engine, scanVersion);
        }

        var matchedIds = project.FilteredUnitIds(view.Search, view.Filter, filterUnitIds, categoryFilter, engine);
        var pageIds = SlicePageIds(matchedIds, safeOffset, limit: 100);
        var rows = pageIds.Count == 0 ? [] : project.UnitsByExactIds(pageIds);
        var cacheKey = new EditorCategoryCacheKey(project.DirectoryPath, scanVersion, view.Search, view.Filter, categoryFilter, idsKey);
        return new(rows, matchedIds.Count, engine, scanVersion, matchedIds, cacheKey);
    }

    private async Task RefreshRows(bool rememberView = false, bool useCategoryCache = false)
    {
        if (projectPath == null) return;
        string path = projectPath;
        var view = new EditorView(Search.Text, ReviewStatus, offset);
        ContentCategory categoryFilter = ReadEditorCategoryFilter();
        HashSet<string>? filterUnitIds = CaptureEditorUnitIdFilter(view.Filter);
        string idsKey = BuildUnitIdFilterKey(filterUnitIds);

        EditorCategoryCacheEntry? cacheHit = null;
        if (view.Filter != "attention" && useCategoryCache && categoryFilter != ContentCategory.All && editorCategoryCache is { } cached)
        {
            var expectedKey = new EditorCategoryCacheKey(path, currentScanVersion, view.Search, view.Filter, categoryFilter, idsKey);
            if (cached.Key == expectedKey)
                cacheHit = cached;
        }

        if (cacheHit == null)
            InvalidateEditorCategoryCache();
        int cacheGen = editorCategoryCacheGeneration;
        bool saveView = rememberView && work == null && !IsUnitIdSetFilter(view.Filter);
        int request = ++editorRequest;
        Rows.IsEnabled = false;
        InspectorTargetBox.IsEnabled = false;
        if (EditorPrevBtn != null) EditorPrevBtn.IsEnabled = false;
        if (EditorNextBtn != null) EditorNextBtn.IsEnabled = false;
        PageInfo.Text = StudioStrings.L("جارٍ تحميل النصوص…", "Loading lines…");
        await editorReads.WaitAsync();
        try
        {
            if (request != editorRequest) return;
            EditorPageData page;
            WorkflowReview? review = null;
            if (cacheHit != null)
            {
                var pageIds = SlicePageIds(cacheHit.MatchedIds, view.Offset, limit: 100);
                int totalCount = cacheHit.MatchedIds.Count;
                string cachedEngine = cacheHit.Engine;
                string cachedScanVersion = cacheHit.Key.ScanVersion;
                var rows = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    var hydrated = pageIds.Count == 0 ? [] : project.UnitsByExactIds(pageIds);
                    if (saveView)
                        new ProjectSettings(project).SetEditorViewRaw(JsonSerializer.Serialize(view));
                    return hydrated;
                });
                page = new EditorPageData(rows, totalCount, cachedEngine, cachedScanVersion);
            }
            else
            {
                page = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    if (view.Filter == "attention")
                    {
                        review = WorkflowReview.Read(project);
                        filterUnitIds = review.Reasons.Keys.ToHashSet(StringComparer.Ordinal);
                        idsKey = BuildUnitIdFilterKey(filterUnitIds);
                    }
                    var data = ReadEditorPage(project, view, filterUnitIds, categoryFilter, idsKey);
                    if (saveView)
                        new ProjectSettings(project).SetEditorViewRaw(JsonSerializer.Serialize(view));
                    return data;
                });
            }
            if (request == editorRequest)
            {
                if (cacheHit == null)
                {
                    if (cacheGen == editorCategoryCacheGeneration && page.CachedCategoryIds != null && page.CategoryCacheKey != null)
                        editorCategoryCache = new EditorCategoryCacheEntry(page.CategoryCacheKey, page.Engine, page.CachedCategoryIds);
                    else
                        editorCategoryCache = null;
                }
                // Never hydrate over a draft typed while a background read was outstanding.
                if (projectPath != path || Rows.Items.OfType<Unit>().Any(row => savedTargets.TryGetValue(row.Id, out var saved) && saved != row.Target))
                {
                    PageInfo.Text = L("احتُفظ بالمسودة الحالية.", "Current draft retained.");
                    return;
                }
                if (review != null) attentionReasons = review.Reasons;
                ApplyEditorPage(page, view.Offset);
            }
        }
        catch (Exception error)
        {
            if (request == editorRequest)
            {
                PageInfo.Text = StudioStrings.L("تعذّر تحميل النصوص.", "Cannot load lines.");
                Notify(StudioStrings.Error(error), NoticeKind.Error);
                if (EditorPrevBtn != null) EditorPrevBtn.IsEnabled = offset > 0;
                if (EditorNextBtn != null) EditorNextBtn.IsEnabled = false;
            }
        }
        finally
        {
            if (request == editorRequest)
            {
                Rows.IsEnabled = true;
                if (work == null && Rows.SelectedItem is Unit) InspectorTargetBox.IsEnabled = true;
            }
            editorReads.Release();
        }
    }

    private void ApplyEditorPage(EditorPageData page, int pageOffset)
    {
        var rows = page.Rows;
        int totalCount = page.TotalCount;
        lastEditorTotalCount = totalCount;
        currentScanVersion = page.ScanVersion;
        Rows.ItemsSource = rows;
        savedTargets = rows.ToDictionary(row => row.Id, row => row.Target);
        scannedEngine = page.Engine;
        EditorUnrealGroups.Visibility = scannedEngine == "unreal" ? Visibility.Visible : Visibility.Collapsed;
        Rows.IsEnabled = true;
        if (totalCount == 0)
            PageInfo.Text = L("لا توجد نصوص مطابقة", "No matching lines");
        else if (rows.Count == 0)
            PageInfo.Text = (StudioStrings.English ? $"No rows on this page ({totalCount:N0} total)" : $"لا توجد صفوف في هذه الصفحة (الإجمالي {totalCount:N0})");
        else
            PageInfo.Text = English ? $"{pageOffset + 1:N0}–{pageOffset + rows.Count:N0} of {totalCount:N0}" : (StudioStrings.English ? $"Rows {pageOffset + 1:N0}–{pageOffset + rows.Count:N0} of {totalCount:N0}" : $"الصفوف {pageOffset + 1:N0}–{pageOffset + rows.Count:N0} من {totalCount:N0}");
        if (EditorPrevBtn != null)
            EditorPrevBtn.IsEnabled = pageOffset > 0;
        if (EditorNextBtn != null)
            EditorNextBtn.IsEnabled = pageOffset + rows.Count < totalCount;
        UpdateEditorClearFiltersVisibility();
        if (rows.Count > 0 && Rows.SelectedItem == null)
            Rows.SelectedIndex = 0;
        else
            PopulateEditorInspector(Rows.SelectedItem as Unit);
    }

    private void UpdateEditorClearFiltersVisibility()
    {
        if (EditorClearFiltersBtn == null) return;
        bool hasFilter = !string.IsNullOrWhiteSpace(Search?.Text)
            || ReviewStatus.Length > 0
            || ReadEditorCategoryFilter() != ContentCategory.All;
        EditorClearFiltersBtn.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EditorSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) UpdateEditorClearFiltersVisibility();
    }

    private async void ClearEditorFiltersClick(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || projectPath == null || !SaveEdits()) return;
        settingProject = true;
        try
        {
            Search.Clear();
            ReviewFilter.SelectedValue = "";
            SyncEditorFilterChips("");
        }
        finally { settingProject = false; }
        ResetEditorCategoryFilterUi();
        UpdateEditorClearFiltersVisibility();
        offset = 0;
        await RefreshRows(rememberView: true);
    }

    private bool SaveEdits(Unit? selected = null, bool approve = false, bool approvePage = false, bool commit = true,
        IReadOnlySet<Unit>? approveUnits = null)
    {
        if (projectPath == null) return true;
        if (work != null)
            return selected == null && !approve && !approvePage && approveUnits == null;
        if (commit)
        {
            Rows.CommitEdit();
            Rows.CommitEdit();
        }
        var edits = new List<(Unit Unit, bool Approve)>();
        foreach (Unit row in Rows.Items.OfType<Unit>())
        {
            bool approveRow = (row == selected && approve) || (approveUnits?.Contains(row) == true)
                || (approvePage && row.Status != "conflict"
                    && !string.IsNullOrWhiteSpace(row.Target) && Tokens.Validate(row.Source, row.Target, scannedEngine) == "");
            if (row == selected || approveRow || savedTargets.GetValueOrDefault(row.Id) != row.Target)
                edits.Add((row, approveRow));
        }
        if (edits.Count == 0) return true;
        try
        {
            using var project = new ProjectStore(projectPath, commandTimeout: 1);
            project.SavePage(edits);
            InvalidateEditorCategoryCache();
            foreach (var edit in edits) savedTargets[edit.Unit.Id] = edit.Unit.Target;
            var newlyApproved = edits
                .Where(e => e.Approve && e.Unit.Status == "approved" && !string.IsNullOrWhiteSpace(e.Unit.Target))
                .Select(e => (e.Unit.Source, e.Unit.Target))
                .ToList();
            if (newlyApproved.Count > 0)
                RecordApprovedInSharedMemoryBackground(newlyApproved, scannedEngine);
            return true;
        }
        catch (EditConflictException error)
        {
            // Keep every draft on screen. Only this row is reconciled with the database.
            var draft = error.Draft;
            var current = error.Current;
            Rows.SelectedItem = draft;
            Rows.ScrollIntoView(draft);
            if (current == null)
            {
                if (MessageBox.Show(this, StudioStrings.Error(error) + StudioStrings.L("\nهل تريد إسقاط مسودة هذا السطر بعد نسخ ما تحتاجه؟", "\nDiscard this draft after copying what you need?"),
                    StudioStrings.L("السطر لم يعد متاحاً", "Line no longer available"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    var rows = Rows.Items.OfType<Unit>().Where(row => row != draft).ToList();
                    Rows.ItemsSource = rows;
                    savedTargets.Remove(draft.Id);
                    InvalidateEditorCategoryCache();
                }
                return false;
            }
            string message = (StudioStrings.English ? $"{current.Source}\nSaved · {current.Target}\nYour draft · {draft.Target}\nYes keeps your draft for review. No loads the saved text." : $"{current.Source}\nالمحفوظ: {current.Target}\nمسودتك: {draft.Target}\nنعم: احتفظ بمسودتك للمراجعة. لا: استخدم المحفوظ.");
            var choice = MessageBox.Show(this, message, StudioStrings.L("تعديل متزامن", "Concurrent edit"), MessageBoxButton.YesNoCancel);
            if (choice != MessageBoxResult.Cancel)
            {
                savedTargets[current.Id] = current.Target;
                if (choice == MessageBoxResult.Yes) current.Target = draft.Target;
                Rows.ItemsSource = Rows.Items.OfType<Unit>().Select(row => row == draft ? current : row).ToList();
                Rows.SelectedItem = current;
                InvalidateEditorCategoryCache();
            }
        }
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); }
        return false;
    }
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
    private async void CreateProject(object sender,RoutedEventArgs e)
    {
        if (work != null || openingProject) return;
        var dest=new SaveFileDialog{Title=StudioStrings.L("اختر اسم ومكان مجلد المشروع الجديد", "Choose the new project folder and name"),Filter="Locara project|*.locara",FileName=StudioStrings.L("مشروع جديد.locara", "New project.locara")};
        if(dest.ShowDialog(this)!=true)return;
        try
        {
            string path = dest.FileName;
            bool created = false;
            await Run(async cancellation =>
            {
                await Task.Run(() =>
                {
                    using var project = ProjectStore.Create(path, Path.GetFileNameWithoutExtension(path));
                }, cancellation);
                created = true;
            });
            if (created) await SetProject(path);
        }
        catch(Exception ex){Notify(StudioStrings.Error(ex), NoticeKind.Error);}
    }
    private async void OpenProject(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject) return;
        var dialog = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد مشروع Locara", "Select a Locara project folder") };
        if (dialog.ShowDialog(this) == true) await SetProject(dialog.FolderName);
    }

    private static string Workspace() => File.Exists(WorkspaceSetting)
        ? File.ReadAllText(WorkspaceSetting).Trim()
        : Path.Combine(UserData, "Projects");

    private void ChooseWorkspace(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        try
        {
            string current = Workspace();
            var dialog = new OpenFolderDialog { Title = StudioStrings.L("اختر مكان حفظ المشاريع الجديدة", "Choose where to save new projects") };
            if (Directory.Exists(current)) dialog.InitialDirectory = current;
            if (dialog.ShowDialog(this) != true) return;
            Directory.CreateDirectory(UserData);
            File.WriteAllText(WorkspaceSetting, dialog.FolderName);
            Notify(StudioStrings.L("مجلد المشاريع الجديدة: ", "New project folder · ") + dialog.FolderName);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void StartGame(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        var dialog = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد اللعبة", "Choose the game folder") };
        if (dialog.ShowDialog(this) == true) await StartSource(dialog.FolderName);
    }

    private async void StartFile(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        var dialog = new OpenFileDialog { Title = StudioStrings.L("اختر ملف اللغة أو الحزمة", "Select a language file or package") };
        if (dialog.ShowDialog(this) == true) await StartSource(dialog.FileName);
    }

    private async Task StartSource(string source)
    {
        if (openingProject || work != null || !SaveEdits()) return;
        var recent = RecentPaths.ToArray();
        openingProject = true;
        Tabs.IsEnabled = false;
        Notify(StudioStrings.L("جارٍ تجهيز مصدر المشروع…", "Preparing project source…"), NoticeKind.Progress);
        (string Path, bool Created) prepared;
        try
        {
            prepared = await Task.Run(() => PrepareSource(source, recent));
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }
        finally { openingProject = false; Tabs.IsEnabled = true; }
        if (!IsLoaded || !await SetProject(prepared.Path, route: !prepared.Created)) return;
        if (!prepared.Created)
        {
            Notify(L("فُتح المشروع المحفوظ. اختر إعادة الفحص إذا تغيّرت اللعبة.",
                "Saved project opened. Scan again if the game changed."), NoticeKind.Warning);
            return;
        }
        SelectStage(FilesPage);
        if (!await SelectLanguage(showWhenUnavailable: false)) return;
        await ScanCurrent(openEditor: true);
    }

    private static (string Path, bool Created) PrepareSource(string source, string[] recent)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        string name = Path.GetFileName(source);
        string key = Identity.Hash(Encoding.UTF8.GetBytes(source.ToUpperInvariant()));
        string destination = Path.Combine(Workspace(), key + ".locara");
        foreach (string candidate in recent.Prepend(destination).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(Path.Combine(candidate, "project.db"))) continue;
            using var existing = new ProjectStore(candidate);
            if (MatchesSource(existing, source)) return (candidate, false);
        }
        if (File.Exists(Path.Combine(destination, "project.db")))
            throw new InvalidOperationException(StudioStrings.L("مجلد المشروع مرتبط بمصدر مختلف. انقل المشروع أو اختر مجلد مشاريع آخر.", "This project folder belongs to a different source. Move the project or choose another projects folder."));
        using var project = ProjectStore.Create(destination, name.Length == 0 ? StudioStrings.L("مشروع تعريب", "Translation project") : name, source);
        new ProjectSettings(project).AutomaticOutput = true;
        return (destination, true);
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true && await ChangeSource(dialog.FolderName)) await LoadPackages();
    }
    private async void ChooseFile(object sender,RoutedEventArgs e){var d=new OpenFileDialog{Filter="Resources|*.json;*.csv;*.tsv;*.ini;*.cfg;*.xml;*.yaml;*.yml;*.toml;*.strings;*.dlstrings;*.ilstrings;*.lua;*.po;*.pot;*.xlsx;*.xlf;*.xliff;*.rpy;*.rpym;*.bundle;*.locres;*.uasset;*.pak;*.translation;*.zip;*.pck;*.txt|All files|*.*"};if(d.ShowDialog()==true)await ChangeSource(d.FileName);}
    private async Task<bool> ChangeSource(string source)
    {
        if (projectPath is not { } path) { Notify(StudioStrings.L("أنشئ مشروعاً أولاً.", "Create a project first.")); return false; }
        string current = SourcePath.Text;
        bool relocated = false;
        if (current.Length > 0 && !StringComparer.OrdinalIgnoreCase.Equals(current, source))
        {
            var choice = MessageBox.Show(this,
                StudioStrings.L("هل نقلت اللعبة نفسها إلى هذا المسار؟\nنعم: احتفظ بالترجمات المرتبطة بها.\nلا: افتح المصدر بهوية مستقلة.", "Did you move the same game here?\nYes keeps its translations.\nNo opens the source with a separate identity."),
                StudioStrings.L("اختيار مصدر", "Choose source"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (choice == MessageBoxResult.Cancel) return false;
            relocated = choice == MessageBoxResult.Yes;
        }
        bool changed = false;
        CancelGuidedWorkflow();
        await Run(async cancellation =>
        {
            var keyState = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                if (!StringComparer.OrdinalIgnoreCase.Equals(current, project.Info.Source))
                    throw new InvalidOperationException(StudioStrings.L("تغيّر مصدر المشروع. افتحه مجدداً قبل اختيار مصدر آخر.", "Project source changed. Reopen it before choosing another source."));
                project.ChangeSource(source, relocated);
                var settings = new ProjectSettings(project);
                return (settings.UnrealAesKey, settings.HasSavedUnrealAesKey);
            }, cancellation);
            UnrealAesKey.Password = keyState.UnrealAesKey;
            RememberUnrealKey.IsChecked = keyState.HasSavedUnrealAesKey;
            packagePath = null;
            PackageChoices.ItemsSource = null;
            SourcePath.Text = source;
            RefreshDirectInstallStatus();
            scanDetails = null;
            ScanLog.Clear();
            RefreshScannedFiles();
            Search.Clear();
            offset = 0;
            changed = true;
        });
        return changed;
    }
    private sealed record PackageChoice(string? Path, string Status)
    {
        public string Label => Path == null ? L("الملفات الموجودة مباشرة في المجلد", "Files directly in this folder")
            : Path + " — " + StudioStrings.Diagnostic(Status);
    }

    private async void FindPackages(object sender, RoutedEventArgs e) => await LoadPackages();

    private async Task LoadPackages()
    {
        if (projectPath == null || !Directory.Exists(SourcePath.Text))
        {
            Notify(StudioStrings.L("اختر مجلد اللعبة لعرض الحزم الموجودة فيه.", "Select the game folder to see available packages."), NoticeKind.Warning);
            return;
        }
        string path = projectPath, password = ZipPassword.Password;
        await Run(async cancellation =>
        {
            var result = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var service = new ProjectService(project);
                return (Packages: service.DiscoverPackages(password, cancellation), Selected: service.SelectedPackage);
            }, cancellation);
            var choices = new List<PackageChoice>();
            bool hasGameCatalog = result.Packages.Any(p => p.Path.EndsWith("/Strings/en.xml", StringComparison.OrdinalIgnoreCase));
            if (!hasGameCatalog)
                choices.Add(new(null, ""));
            choices.AddRange(result.Packages.Select(package => new PackageChoice(package.Path, package.Status)));
            PackageChoices.ItemsSource = choices;
            PackageChoices.SelectedItem = choices.FirstOrDefault(choice => StringComparer.OrdinalIgnoreCase.Equals(choice.Path, result.Selected))
                ?? choices.FirstOrDefault();
            SetScanDetails(() => result.Packages.Count == 0 ? StudioStrings.L("لا توجد حزم ZIP أو PCK في المجلد.", "No ZIP or PCK packages found.")
                : StudioStrings.L("اختر حزمة واضغط «استخدام المحدد»، ثم افحص الملفات.", "Choose a package, use the selection, then scan."));
        });
    }

    private async void UsePackage(object sender, RoutedEventArgs e)
    {
        if (projectPath is not { } path || PackageChoices.SelectedItem is not PackageChoice choice) return;
        await Run(async cancellation =>
        {
            await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                new ProjectService(project).SelectPackage(choice.Path);
            }, cancellation);
            packagePath = null;
            offset = 0;
            SetScanDetails(() => StudioStrings.L("المصدر المحدد — ", "Selected source · ") + (choice.Path ?? StudioStrings.L("ملفات المجلد", "Folder files")) + StudioStrings.L("\nاضغط «فحص الملفات».", "\nSelect Scan files."));
            RefreshScannedFiles();
        });
    }

    private async void ConfigureExtraction(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath, password = ZipPassword.Password;
        IReadOnlyList<string> resources = [];
        await Run(async cancellation => resources = await Task.Run(() =>
        {
            using var project = new ProjectStore(path);
            return new ProjectService(project).ListConfigurableResources(password, cancellation);
        }, cancellation));
        if (resources.Count == 0) { Notify(StudioStrings.L("لا توجد موارد تدعم ضبط الاستخراج في المصدر المحدد.", "This source has no resources with configurable extraction."), NoticeKind.Warning); return; }
        var dialog = new ExtractionWindow(resources, (resource, cancellation) =>
        {
            using var project = new ProjectStore(path);
            return new ProjectService(project).InspectResource(resource, password, cancellation);
        }) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            using var project = new ProjectStore(path);
            new ProjectService(project).ConfigureResource(dialog.Resource, dialog.Rule);
            SetScanDetails(() => StudioStrings.L("حُفظ إعداد الاستخراج. أعد فحص المصدر لتطبيقه.", "Extraction settings saved. Rescan to apply them."));
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private bool TrySyncSourceAdvancedSettings(string path, bool includeEngine = false)
    {
        string aesKey = UnrealAesKey.Password.Trim();
        if (aesKey.Length > 0 && !ProjectSettings.IsValidUnrealAesKey(aesKey))
        {
            Notify(StudioStrings.L("مفتاح Unreal AES غير صالح — يجب أن يكون 64 حرف Hex (مع أو بدون 0x) أو 44 حرف Base64 (256-بت).", "Invalid Unreal AES key. Enter 64 hex characters (optional 0x) or 44 Base64 characters (256 bits)."), NoticeKind.Warning);
            SourceAdvancedExpander.IsExpanded = true;
            return false;
        }
        try
        {
            using var project = new ProjectStore(path);
            var projSettings = new ProjectSettings(project);
            if (RememberUnrealKey.IsChecked == true)
            {
                if (!projSettings.HasSavedUnrealAesKey || projSettings.UnrealAesKey != aesKey)
                    projSettings.UnrealAesKey = aesKey;
            }
            else
            {
                if (projSettings.HasSavedUnrealAesKey) projSettings.UnrealAesKey = "";
                projSettings.SetUnrealAesKeyForSession(aesKey);
            }
            if (includeEngine)
            {
                string engine = Selected(Engine);
                if (projSettings.Engine != engine)
                    projSettings.Engine = engine;
            }
            return true;
        }
        catch (Exception error)
        {
            Notify(StudioStrings.Error(error), NoticeKind.Error);
            return false;
        }
    }

    private async void Scan(object sender, RoutedEventArgs e) => await ScanCurrent();

    private async Task ScanCurrent(bool openEditor = false)
    {
        if (projectPath == null) return;
        if (openEditor) routeOnProjectOpen = false;
        if (string.IsNullOrWhiteSpace(SourcePath.Text))
        {
            Notify(StudioStrings.L("اختر مصدراً للفحص أولاً.", "Select a source to scan first."), NoticeKind.Warning);
            return;
        }
        string path = projectPath, password = ZipPassword.Password;
        if (!TrySyncSourceAdvancedSettings(path, includeEngine: true)) return;
        TabItem? destination = null;
        string? scanWarning = null;
        await Run(async cancellation =>
        {
            var result = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var projSettings = new ProjectSettings(project);
                var service = new ProjectService(project);
                var scan = service.Scan(password, cancellation);
                SourceCapability? report = null;
                Exception? failure = null;
                try { report = service.Capabilities(password, cancellation); }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { failure = ex; }
                return (Scan: scan, Capability: report, Failure: failure,
                    Version: projSettings.ScanVersion, View: openEditor ? ReadEditorView(project, project.Info.Source) : null);
            }, cancellation);
            var scan = result.Scan;
            if (scan.Units == 0) scanWarning = L("لم يُعثر على نصوص قابلة للترجمة.", "No translatable text found.");
            else if (scan.Diagnostics.Count != 0) scanWarning = L("راجع تنبيهات الفحص قبل المتابعة.", "Review scan warnings before continuing.");
            if (result.Capability != null) SetCapabilities(result.Capability, result.Version);
            else
            {
                capabilityRequest++;
                capability = null;
                capabilityKey = (path, result.Version);
                capabilityFailure = result.Failure;
                scanWarning = CapabilityError(result.Failure!);
            }
            string DiagnosticHeader() => scan.Diagnostics.Count == 0
                ? ""
                : StudioStrings.L("تنبيهات الفحص:\n", "Scan warnings\n") + string.Join('\n', scan.Diagnostics.Select(item => "• " + item.Path + " — " + StudioStrings.Diagnostic(item.Message))) + "\n\n";
            SetScanDetails(() => DiagnosticHeader()
                + (scan.Package.Length == 0 ? "" : scan.Package + "\n")
                + (StudioStrings.English ? $"{scan.Files} files / {scan.Units} lines\n" : $"{scan.Files} ملفات / {scan.Units} نصوص\n")
                + (result.Capability != null ? DescribeCapability(result.Capability) : CapabilityError(result.Failure!)));
            var aesNotice = ProjectService.AnalyzeUnrealAesDiagnostics(scan.Diagnostics);
            if (aesNotice.HasIssues) SourceAdvancedExpander.IsExpanded = true;
            ScanLogExpander.IsExpanded = result.Failure != null || scan.Diagnostics.Count > 0 || scan.Units == 0;
            RefreshScannedFiles();
            RefreshContentCategoriesAsync();
            SchedulePreRunCostEstimate();
            if (openEditor)
            {
                if (scan.Units > 0) ApplyEditorView(result.View!);
                destination = scan.Units > 0 && scan.Files == 1 && scan.Diagnostics.Count == 0 && result.Failure == null
                    ? TranslationPage : FilesPage;
            }
        });
        if (destination != null && IsLoaded && projectPath == path && work == null)
        {
            SelectStage(destination);
            if (destination == TranslationPage) BotTabSetup.IsChecked = true;
        }
        if (scanWarning != null && path == projectPath && work == null && noticeKind is not (NoticeKind.Cancelled or NoticeKind.Error))
            Notify(scanWarning, NoticeKind.Warning);
    }
    private async void SearchRows(object sender, RoutedEventArgs e)
    {
        if (!SaveEdits()) return;
        offset = 0;
        await RefreshRows(rememberView: true);
    }

    private async void Previous(object sender, RoutedEventArgs e)
    {
        if (!Rows.IsEnabled || offset <= 0 || !SaveEdits()) return;
        offset = Math.Max(0, offset - 100);
        await RefreshRows(rememberView: true, useCategoryCache: true);
    }

    private async void Next(object sender, RoutedEventArgs e)
    {
        if (!Rows.IsEnabled || offset + Rows.Items.Count >= lastEditorTotalCount || !SaveEdits()) return;
        offset += 100;
        await RefreshRows(rememberView: true, useCategoryCache: true);
    }
    private void ApprovePage(object sender,RoutedEventArgs e)
    {
        if (!Rows.IsEnabled || !SaveEdits(approvePage: true)) return;
        UpdateOverview();
        RefreshQaGate();
        _ = RefreshRows();
        Notify(StudioStrings.L("حُفظت تعديلات الصفحة واعتُمدت النصوص السليمة", "Page saved and valid lines approved"), NoticeKind.Success);
    }
    private async Task Build(bool final)
    {
        packagePath = null;
        if (projectPath == null || !SaveEdits()) return;
        if (!TrySyncSourceAdvancedSettings(projectPath)) return;
        if (!await ConfirmCompatibility(projectPath)) return;
        if (!await EnsureOriginalsBeforeActionAsync(final ? StudioStrings.L("بناء حزمة نهائية", "building a final package") : StudioStrings.L("بناء حزمة تجربة", "building a preview package"))) return;
        string path = projectPath, password = ZipPassword.Password;
        await Run(async cancellation =>
        {
            var plan = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return new ProjectService(project).Preview(final, password, cancellation);
            }, cancellation);
            int eligible = plan.Resources.Sum(resource => resource.Translations);
            SetBuildDetails(() => (StudioStrings.English ? $"Eligible lines · {eligible}\nFiles to change · {plan.ChangedFiles.Count}" : $"النصوص المؤهلة — {eligible}\nالملفات التي ستتغير — {plan.ChangedFiles.Count}"));
            if (plan.ChangedFiles.Count > 0) SetBuildDetails(() => "\n" + string.Join('\n', plan.ChangedFiles), append: true);
            if (plan.SkippedUnroutableFiles.Count > 0)
                SetBuildDetails(() => (StudioStrings.English ? $"\nExcluded to protect originals (no matching language path) · {plan.SkippedUnroutableFiles.Count}" : $"\nالملفات المستثناة لحماية الأصل (بلا مسار في فتحة اللغة) — {plan.SkippedUnroutableFiles.Count}"), append: true);
            if (plan.Notice.Length > 0) SetBuildDetails(() => "\n" + StudioStrings.Diagnostic(plan.Notice), append: true);
            if (plan.Blocked > 0) SetBuildDetails(() => (StudioStrings.English ? $"\nExcluded lines · {plan.Blocked}" : $"\nالنصوص المستبعدة من البناء — {plan.Blocked}"), append: true);
            if (plan.ChangedFiles.Count == 0)
            {
                DeliveryLog.IsExpanded = true;
                Notify(eligible == 0 ? L("لا توجد ترجمات مؤهلة لهذا البناء.", "No eligible translations for this build.")
                    : L("لا توجد ملفات تحتاج إلى تغيير.", "No files need changing."), NoticeKind.Warning);
                SetBuildDetails(() => plan.SkippedUnroutableFiles.Count > 0 && eligible == 0
                    ? StudioStrings.L("\nاستُثنيت جميع الملفات المترجمة لعدم وجود مسار مقابل في فتحة اللغة المختارة (بقيت الملفات الأصلية سليمة).", "\nAll translated files were excluded because the selected language slot lacks matching paths. Originals remain intact.")
                    : eligible == 0
                        ? StudioStrings.L("\nلا توجد ترجمات مؤهلة لهذا البناء.", "\nNo eligible translations for this build.")
                        : StudioStrings.L("\nتطابق الترجمات المؤهلة محتوى الملفات الحالي.", "\nEligible translations already match the files."), append: true);
                return;
            }
            string destination;
            using (var project = new ProjectStore(path))
            {
                destination = new ProjectSettings(project).AutomaticOutput
                    ? Path.Combine(path, "outputs", (final ? "final-" : "preview-") + Guid.NewGuid().ToString("N"))
                    : "";
            }
            var review = new BuildReviewWindow(plan, destination.Length > 0) { Owner = this };
            if (review.ShowDialog() != true) { Notify(L("أُلغي البناء.", "Build cancelled."), NoticeKind.Cancelled); return; }
            if (destination.Length == 0)
            {
                var dialog = new SaveFileDialog
                {
                    Title = StudioStrings.L("اختر اسم مجلد مخرجات جديد", "Choose a new output folder name"), Filter = "Output folder|*.output", FileName = StudioStrings.L("ترجمة.output", "Translation.output")
                };
                if (dialog.ShowDialog(this) != true) throw new DialogDeclinedException();
                destination = dialog.FileName;
            }
            var result = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var build = new ProjectService(project).Build(destination, final, password, cancellation, plan);
                project.LastOutput = build.Directory;
                return build;
            }, cancellation);
            packagePath = result.Directory;
            Notify(L($"اكتمل بناء الحزمة في {result.Directory}", $"Package created in {result.Directory}"), NoticeKind.Success);
            DeliveryLog.IsExpanded = true;
            SetBuildDetails(() => (StudioStrings.English ? $"{result.Translations} translations / {result.Files} files\n{result.Directory}" : $"{result.Translations} ترجمة / {result.Files} ملفات\n{result.Directory}"));
            if (plan.Notice.Length > 0) SetBuildDetails(() => "\n" + StudioStrings.Diagnostic(plan.Notice), append: true);
        });
    }
    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        if (packagePath == null || !Directory.Exists(packagePath))
        {
            Notify(StudioStrings.L("ابنِ حزمة أولاً.", "Build a package first."));
            return;
        }
        try { Process.Start(new ProcessStartInfo(packagePath) { UseShellExecute = true }); }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }
    private async void BuildPreview(object sender,RoutedEventArgs e)=>await Build(false);
    private async void BuildFinal(object sender,RoutedEventArgs e)=>await Build(true);
    private async void ExportXUnity(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        await Run(async cancellation =>
        {
            Notify(StudioStrings.L("جارٍ تصدير حزمة XUnity.AutoTranslator…", "Exporting XUnity.AutoTranslator package…"), NoticeKind.Progress);
            string destination = Path.Combine(path, "outputs", "xunity-" + Guid.NewGuid().ToString("N")[..8]);
            var result = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                using var project = new ProjectStore(path);
                XUnityExportResult exported;
                try { exported = new ProjectService(project).ExportXUnityAutoTranslator(destination, final: false, cancellation); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    throw new InvalidOperationException(L("لم يكتمل تصدير XUnity. لم تتغيّر الحزمة السابقة.",
                        "XUnity export did not finish. The previous package is unchanged.") + " " + StudioStrings.Error(error), error);
                }
                project.LastOutput = exported.OutputDirectory;
                return exported;
            }, cancellation);
            packagePath = result.OutputDirectory;
            string ShapingText() => result.ShapedArabic ? StudioStrings.L("تشكيل مسبق (Visual RTL)", "Pre-shaped (visual RTL)") : StudioStrings.L("عربي منطقي (UTF-8)", "Logical Arabic (UTF-8)");
            SetBuildDetails(() => (StudioStrings.English ? $"Exported {result.ExportedCount} lines for XUnity.AutoTranslator (BepInEx)\n" : $"تم تصدير {result.ExportedCount} نصاً بصيغة XUnity.AutoTranslator (BepInEx)\n") +
                (StudioStrings.English ? $"Shaping · {ShapingText()} · Bundled font · {result.FontFileName}\n" : $"التشكيل: {ShapingText()} · الخط المرفق: {result.FontFileName}\n") +
                (StudioStrings.English ? $"Folder · {result.OutputDirectory}" : $"المجلد: {result.OutputDirectory}"));
            Notify(L("اكتمل تصدير معاينة XUnity.", "XUnity preview exported."), NoticeKind.Success);
        });
    }
    private string? trialRecoveryMessage;

    private void DisplayRecovery(string message)
    {
        trialRecoveryMessage = message;
        TrialRecoveryStatus.Text = StudioStrings.Diagnostic(message);
    }

    private async void RetryTrialRecovery(object sender, RoutedEventArgs e) => await RecoverTrial();

    private async Task RecoverTrial()
    {
        if (recoveringTrial)
        {
            Notify(StudioStrings.L("تجري متابعة تجربة Steam السابقة.", "Following up on the previous Steam trial."));
            return;
        }
        recoveringTrial = true;
        var token = recoveryLifetime.Token;
        var progress = new Progress<string>(DisplayRecovery);
        try
        {
            await Task.Run(async () =>
            {
                await StarTruckerTrial.RecoverPending(progress, token);
                await SteamGameTrial.RecoverPending(progress, token);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { DisplayRecovery(ProviderErrorSanitizer.SanitizeUserFacing(error)); }
        finally { recoveringTrial = false; }
    }

    private async void Install(object sender,RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        var output = new OpenFolderDialog { Title = StudioStrings.L("اختر حزمة الترجمة التي تريد تثبيتها", "Choose the translation package to install") };
        if (packagePath != null && Directory.Exists(packagePath)) output.InitialDirectory = packagePath;
        if (output.ShowDialog(this) != true) return;
        string package = output.FolderName;
        var copy = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد نسخة اللعبة التي ستُعدّل", "Select the game copy to modify") };
        if (copy.ShowDialog(this) != true) return;
        string manifest = Path.Combine(package, "manifest.json");
        string kind = StudioStrings.L("نوع الحزمة غير محدّد", "Unspecified package type");
        try
        {
            if (File.Exists(manifest))
            {
                using var stream = File.OpenRead(manifest);
                using var metadata = JsonDocument.Parse(stream);
                if (metadata.RootElement.TryGetProperty("mode", out var mode))
                    kind = mode.GetString() switch { "final" => StudioStrings.L("حزمة نهائية", "Final package"), "preview" => StudioStrings.L("حزمة تجربة", "Preview package"), "diagnostic" => StudioStrings.L("حزمة تشخيص مؤقتة للاختبار فقط", "Temporary diagnostic package for testing only"), _ => kind };
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(StudioStrings.L("تعذّرت قراءة بيانات الحزمة — ", "Cannot read package metadata. ") + StudioStrings.Error(error), NoticeKind.Error);
            return;
        }
        string message = (StudioStrings.English ? $"{kind}\n{package}\n\nInstall the translation in this game copy\n{copy.FolderName}" : $"{kind}\n{package}\n\nستُثبّت الترجمة على نسخة اللعبة في\n{copy.FolderName}");
        if (MessageBox.Show(this, message, StudioStrings.L("تأكيد تثبيت الترجمة", "Confirm installation"), MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async ct =>
        {
            var result = await Task.Run(() => { using var p = new ProjectStore(path); return PackageInstaller.Install(p, package, copy.FolderName, ct); }, ct);
            SetBuildDetails(() => (StudioStrings.English ? $"Installed translations in {result.Files} files. Recovery folder\n{result.ReceiptDirectory}" : $"ثُبّتت الترجمة في {result.Files} ملفات. مجلد الاستعادة:\n{result.ReceiptDirectory}"));
        });
    }
    private async void RestoreCopy(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) { Notify(StudioStrings.L("افتح المشروع الذي ثبّت الحزمة أولاً.", "Open the project used for installation first.")); return; }
        string path = projectPath;
        var receipt = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد إيصال تثبيت الحزمة على نسخة اللعبة", "Choose the installation receipt folder for the game copy") };
        if (receipt.ShowDialog(this) != true) return;
        var copy = new OpenFolderDialog { Title = StudioStrings.L("لتأكيد الاستعادة، اختر مجلد نسخة اللعبة التي ثُبّتت عليها الحزمة", "To confirm restoration, select the game copy used for installation") };
        if (copy.ShowDialog(this) != true) return;
        string receiptDirectory = receipt.FolderName;
        string destination = copy.FolderName;
        await Run(async ct =>
        {
            int restored = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return PackageInstaller.RestoreCopy(project, receiptDirectory, destination, ct);
            }, ct);
            SetBuildDetails(() => restored == 0 ? StudioStrings.L("الملفات مطابقة للنسخة الأصلية.", "Files already match the originals.") : (StudioStrings.English ? $"Restored {restored} original files." : $"استُعيدت النسخة الأصلية لـ {restored} ملفات."));
        });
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
