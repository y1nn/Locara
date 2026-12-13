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
        CertificateSha256.TextChanged += (_, _) => { if (!loadingProfile) ResetModelCatalog(); };
        ApiKey.PasswordChanged += (_, _) => { if (!loadingProfile) ResetModelCatalog(); };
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
                    Status.Text = "تعذّر تأكيد بدء التحديث. احتفظ بنسخة الاستعادة السابقة.";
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
    private sealed record RecentProject(string Path, string Name, string SourceDisplay, string EngineBadge, double ProgressPercent, string StatsText)
    {
        public static RecentProject FromSummary(RecentProjectSummary s)
        {
            string src = !string.IsNullOrWhiteSpace(s.Source) ? s.Source : s.Path;
            string badge = !string.IsNullOrWhiteSpace(s.Engine) ? s.Engine.ToUpperInvariant() : "مشروع";
            double pct = s.TotalUnits > 0 ? s.CompletedUnits * 100.0 / s.TotalUnits : 0;
            string stats = !s.Exists ? "المجلد غير متاح حالياً"
                : s.TotalUnits == 0 ? "بانتظار فحص النصوص"
                : $"{s.CompletedUnits:N0} / {s.TotalUnits:N0} معرّب ({s.ApprovedUnits:N0} معتمد)";
            return new(s.Path, s.Name, src, badge, pct, stats);
        }
    }
    private IEnumerable<string> RecentPaths => RecentProjects.Items.OfType<RecentProject>().Select(item => item.Path);
    private async void LoadRecent()
    {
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
        { Status.Text = "تعذرت قراءة قائمة المشاريع الحديثة."; }
    }
    private async Task<bool> SetProject(string path)
    {
        if (openingProject || work != null || !SaveEdits()) return false;
        inspectorDebounceTimer?.Stop();
        openingProject = true;
        Tabs.IsEnabled = false;
        Status.Text = "جارٍ فتح المشروع…";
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
            projectPath = opened.DirectoryPath;
            editorRequest++;
            InvalidateEditorCategoryCache();
            lastEditorTotalCount = 0;
            currentScanVersion = "";
            packagePath = null;
            capabilityKey = null;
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
            ScanSummary.Text = "جارٍ تحميل حالة المشروع…";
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
            ScanLog.Clear();
            BuildLog.Clear();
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
            routeOnProjectOpen = true;
            SelectStage(FilesPage);
            Status.Text = "فُتح المشروع.";
            UpdateOverview();

            var recent = new[] { RecentProject.FromSummary(opened.Summary) }
                .Concat(RecentProjects.Items.OfType<RecentProject>())
                .DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase).Take(15).ToList();
            RecentProjects.ItemsSource = recent;
            if (RecentEmptyHint != null) RecentEmptyHint.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SaveRecent(recent);
            return true;
        }
        catch (Exception error) { Status.Text = error.Message; return false; }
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
        { Status.Text = "تعذّر حفظ قائمة المشاريع الأخيرة."; }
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
        if (useCategoryCache && categoryFilter != ContentCategory.All && editorCategoryCache is { } cached)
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
        if (EditorPrevBtn != null) EditorPrevBtn.IsEnabled = false;
        if (EditorNextBtn != null) EditorNextBtn.IsEnabled = false;
        PageInfo.Text = "جارٍ تحميل النصوص…";
        await editorReads.WaitAsync();
        try
        {
            if (request != editorRequest) return;
            EditorPageData page;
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
                ApplyEditorPage(page, view.Offset);
            }
        }
        catch (Exception error)
        {
            if (request == editorRequest)
            {
                PageInfo.Text = "تعذّر تحميل النصوص.";
                Status.Text = error.Message;
                if (EditorPrevBtn != null) EditorPrevBtn.IsEnabled = offset > 0;
                if (EditorNextBtn != null) EditorNextBtn.IsEnabled = false;
            }
        }
        finally
        {
            if (request == editorRequest) Rows.IsEnabled = true;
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
        Rows.IsEnabled = true;
        if (totalCount == 0)
            PageInfo.Text = "لا توجد نصوص مطابقة";
        else if (rows.Count == 0)
            PageInfo.Text = $"لا توجد صفوف في هذه الصفحة (الإجمالي {totalCount:N0})";
        else
            PageInfo.Text = $"الصفوف {pageOffset + 1:N0}–{pageOffset + rows.Count:N0} من {totalCount:N0}";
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
                if (MessageBox.Show(this, error.Message + "\nهل تريد إسقاط مسودة هذا السطر بعد نسخ ما تحتاجه؟",
                    "السطر لم يعد متاحاً", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    var rows = Rows.Items.OfType<Unit>().Where(row => row != draft).ToList();
                    Rows.ItemsSource = rows;
                    savedTargets.Remove(draft.Id);
                    InvalidateEditorCategoryCache();
                }
                return false;
            }
            string message = $"{current.Source}\nالمحفوظ: {current.Target}\nمسودتك: {draft.Target}\nنعم: احتفظ بمسودتك للمراجعة. لا: استخدم المحفوظ.";
            var choice = MessageBox.Show(this, message, "تعديل متزامن", MessageBoxButton.YesNoCancel);
            if (choice != MessageBoxResult.Cancel)
            {
                savedTargets[current.Id] = current.Target;
                if (choice == MessageBoxResult.Yes) current.Target = draft.Target;
                Rows.ItemsSource = Rows.Items.OfType<Unit>().Select(row => row == draft ? current : row).ToList();
                Rows.SelectedItem = current;
                InvalidateEditorCategoryCache();
            }
        }
        catch (Exception ex) { Status.Text = ex.Message; }
        return false;
    }
    private async Task Run(Func<CancellationToken, Task> action, bool keepTranslationInteractive = false)
    {
        if (work != null) { Status.Text = "انتظر اكتمال العملية أو أوقفها."; return; }
        if (!SaveEdits()) return;
        work = new();
        StopTranslationButton.Content = drainTeamCts != null ? "إيقاف مؤقت آمن" : "إيقاف العملية";
        Busy.Visibility = Visibility.Visible;
        if (keepTranslationInteractive)
        {
            SetTranslationRunLock(running: true);
        }
        else
        {
            Tabs.IsEnabled = false;
            SetStudioNavEnabled(enabled: false);
        }
        string previousStatus = Status.Text;
        try
        {
            await action(work.Token);
            if (Status.Text == previousStatus || string.IsNullOrWhiteSpace(Status.Text))
                Status.Text = "اكتملت العملية";
        }
        catch (OperationCanceledException)
        {
            Status.Text = "توقّفت العملية مع حفظ كل ما أُنجز.";
        }
        catch (Exception ex)
        {
            Status.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "Locara", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            work.Dispose();
            work = null;
            Busy.Visibility = Visibility.Collapsed;
            if (keepTranslationInteractive) SetTranslationRunLock(running: false);
            else { Tabs.IsEnabled = true; SetStudioNavEnabled(enabled: true); }
            SyncSettingsProjectScope();
            InvalidateEditorCategoryCache();
            await RefreshRows();
            UpdateOverview();
        }
    }

    private void SetStudioNavEnabled(bool enabled)
    {
        bool hasProj = projectPath != null;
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
            ToggleBotSetupCardBtn.Content = "إظهار الإعدادات ▾";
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
        ToggleBotSetupCardBtn.Content = show ? "إخفاء الإعدادات ▴" : "إظهار الإعدادات ▾";
    }

    private string BuildTranslationRunningSummary()
    {
        string modeLabel = (TranslationMode?.SelectedValue as string) switch
        {
            "review-drafts" => "مراجعة المسودات",
            "editor-scope" => "نطاق المحرّر",
            _ => "كل النصوص المتبقية"
        };
        string speedLabel = (SpeedMode?.SelectedValue as string) switch
        {
            "fast" => "وضع سريع",
            "team" => "مراجعة شاملة",
            _ => "بوتات ذكية مترابطة"
        };
        string workersLabel = FormatWorkersLabel(SelectedWorkers());
        string scopeDetail = CategoryScopeSummaryText?.Text?.Trim() ?? "";
        return string.IsNullOrEmpty(scopeDetail)
            ? $"التشغيل جارٍ · {speedLabel} · {modeLabel} · {workersLabel}"
            : $"التشغيل جارٍ · {speedLabel} · {modeLabel} · {workersLabel} · {scopeDetail}";
    }
    private async void CreateProject(object sender,RoutedEventArgs e)
    {
        if (work != null || openingProject) return;
        var dest=new SaveFileDialog{Title="اختر اسم ومكان مجلد المشروع الجديد",Filter="Locara project|*.locara",FileName="مشروع جديد.locara"};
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
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private async void OpenProject(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject) return;
        var dialog = new OpenFolderDialog { Title = "اختر مجلد مشروع Locara" };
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
            var dialog = new OpenFolderDialog { Title = "اختر مكان حفظ المشاريع الجديدة" };
            if (Directory.Exists(current)) dialog.InitialDirectory = current;
            if (dialog.ShowDialog(this) != true) return;
            Directory.CreateDirectory(UserData);
            File.WriteAllText(WorkspaceSetting, dialog.FolderName);
            Status.Text = "مجلد المشاريع الجديدة: " + dialog.FolderName;
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void StartGame(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        var dialog = new OpenFolderDialog { Title = "اختر مجلد اللعبة" };
        if (dialog.ShowDialog(this) == true) await StartSource(dialog.FolderName);
    }

    private async void StartFile(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        var dialog = new OpenFileDialog { Title = "اختر ملف اللغة أو الحزمة" };
        if (dialog.ShowDialog(this) == true) await StartSource(dialog.FileName);
    }

    private async Task StartSource(string source)
    {
        if (openingProject || work != null || !SaveEdits()) return;
        var recent = RecentPaths.ToArray();
        openingProject = true;
        Tabs.IsEnabled = false;
        Status.Text = "جارٍ تجهيز مصدر المشروع…";
        (string Path, bool Created) prepared;
        try
        {
            prepared = await Task.Run(() => PrepareSource(source, recent));
        }
        catch (Exception error) { Status.Text = error.Message; return; }
        finally { openingProject = false; Tabs.IsEnabled = true; }
        if (!IsLoaded || !await SetProject(prepared.Path)) return;
        if (prepared.Created) await SelectLanguage(showWhenUnavailable: false);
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
            throw new InvalidOperationException("مجلد المشروع مرتبط بمصدر مختلف. انقل المشروع أو اختر مجلد مشاريع آخر.");
        using var project = ProjectStore.Create(destination, name.Length == 0 ? "مشروع تعريب" : name, source);
        new ProjectSettings(project).AutomaticOutput = true;
        return (destination, true);
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog();
        if (dialog.ShowDialog(this) == true && await ChangeSource(dialog.FolderName)) await LoadPackages();
    }
    private async void ChooseFile(object sender,RoutedEventArgs e){var d=new OpenFileDialog{Filter="Resources|*.json;*.csv;*.tsv;*.ini;*.cfg;*.xml;*.yaml;*.yml;*.toml;*.strings;*.lua;*.po;*.pot;*.xlsx;*.xlf;*.xliff;*.rpy;*.rpym;*.bundle;*.locres;*.uasset;*.pak;*.translation;*.zip;*.pck;*.txt|All files|*.*"};if(d.ShowDialog()==true)await ChangeSource(d.FileName);}
    private async Task<bool> ChangeSource(string source)
    {
        if (projectPath is not { } path) { Status.Text = "أنشئ مشروعاً أولاً."; return false; }
        string current = SourcePath.Text;
        bool relocated = false;
        if (current.Length > 0 && !StringComparer.OrdinalIgnoreCase.Equals(current, source))
        {
            var choice = MessageBox.Show(this,
                "هل نقلت اللعبة نفسها إلى هذا المسار؟\nنعم: احتفظ بالترجمات المرتبطة بها.\nلا: افتح المصدر بهوية مستقلة.",
                "اختيار مصدر", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
            if (choice == MessageBoxResult.Cancel) return false;
            relocated = choice == MessageBoxResult.Yes;
        }
        bool changed = false;
        await Run(async cancellation =>
        {
            var keyState = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                if (!StringComparer.OrdinalIgnoreCase.Equals(current, project.Info.Source))
                    throw new InvalidOperationException("تغيّر مصدر المشروع. افتحه مجدداً قبل اختيار مصدر آخر.");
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
            ScanLog.Clear();
            RefreshScannedFiles();
            Search.Clear();
            offset = 0;
            changed = true;
        });
        return changed;
    }
    private sealed record PackageChoice(string? Path, string Label);

    private async void FindPackages(object sender, RoutedEventArgs e) => await LoadPackages();

    private async Task LoadPackages()
    {
        if (projectPath == null || !Directory.Exists(SourcePath.Text))
        {
            Status.Text = "اختر مجلد اللعبة لعرض الحزم الموجودة فيه.";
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
                choices.Add(new(null, "الملفات الموجودة مباشرة في المجلد"));
            choices.AddRange(result.Packages.Select(package => new PackageChoice(package.Path, package.Path + " — " + package.Status)));
            PackageChoices.ItemsSource = choices;
            PackageChoices.SelectedItem = choices.FirstOrDefault(choice => StringComparer.OrdinalIgnoreCase.Equals(choice.Path, result.Selected))
                ?? choices.FirstOrDefault();
            ScanLog.Text = result.Packages.Count == 0 ? "لا توجد حزم ZIP أو PCK في المجلد."
                : "اختر حزمة واضغط «استخدام المحدد»، ثم افحص الملفات.";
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
            ScanLog.Text = "المصدر المحدد — " + (choice.Path ?? "ملفات المجلد") + "\nاضغط «فحص الملفات».";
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
        if (resources.Count == 0) { Status.Text = "لا توجد موارد تدعم ضبط الاستخراج في المصدر المحدد."; return; }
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
            ScanLog.Text = "حُفظ إعداد الاستخراج. أعد فحص المصدر لتطبيقه.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private bool TrySyncSourceAdvancedSettings(string path, bool includeEngine = false)
    {
        string aesKey = UnrealAesKey.Password.Trim();
        if (aesKey.Length > 0 && !ProjectSettings.IsValidUnrealAesKey(aesKey))
        {
            Status.Text = "مفتاح Unreal AES غير صالح — يجب أن يكون 64 حرف Hex (مع أو بدون 0x) أو 44 حرف Base64 (256-بت).";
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
            Status.Text = error.Message;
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
            Status.Text = "اختر مصدراً للفحص أولاً.";
            return;
        }
        string path = projectPath, password = ZipPassword.Password;
        if (!TrySyncSourceAdvancedSettings(path, includeEngine: true)) return;
        await Run(async cancellation =>
        {
            var result = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var projSettings = new ProjectSettings(project);
                var service = new ProjectService(project);
                var scan = service.Scan(password, cancellation);
                return (Scan: scan, Capability: service.Capabilities(password, cancellation),
                    Version: projSettings.ScanVersion, View: openEditor ? ReadEditorView(project, project.Info.Source) : null);
            }, cancellation);
            var scan = result.Scan;
            SetCapabilities(result.Capability, result.Version);
            string diagHeader = scan.Diagnostics.Count == 0
                ? ""
                : "تنبيهات الفحص:\n" + string.Join('\n', scan.Diagnostics.Select(item => "• " + item.Path + " — " + item.Message)) + "\n\n";
            ScanLog.Text = diagHeader
                + (scan.Package.Length == 0 ? "" : scan.Package + "\n")
                + $"{scan.Files} ملفات / {scan.Units} نصوص\n"
                + DescribeCapability(result.Capability);
            var aesNotice = ProjectService.AnalyzeUnrealAesDiagnostics(scan.Diagnostics);
            if (aesNotice.HasIssues) SourceAdvancedExpander.IsExpanded = true;
            ScanLogExpander.IsExpanded = scan.Diagnostics.Count > 0 || scan.Units == 0;
            RefreshScannedFiles();
            RefreshContentCategoriesAsync();
            SchedulePreRunCostEstimate();
            if (openEditor && scan.Units > 0)
            {
                ApplyEditorView(result.View!);
                if (scan.Files == 1 && scan.Diagnostics.Count == 0)
                    SelectStage(TranslationPage);
                else
                    SelectStage(FilesPage);
            }
            else if (openEditor && scan.Files > 0 && scan.Units == 0)
            {
                SelectStage(FilesPage);
            }
        });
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
        if (Rows.IsEnabled && SaveEdits(approvePage: true)) Status.Text = "حُفظت تعديلات الصفحة واعتُمدت النصوص السليمة";
    }
    private async Task Build(bool final)
    {
        packagePath = null;
        if (projectPath == null || !SaveEdits()) return;
        if (!TrySyncSourceAdvancedSettings(projectPath)) return;
        if (!await EnsureOriginalsBeforeActionAsync(final ? "بناء حزمة نهائية" : "بناء حزمة تجربة")) return;
        string path = projectPath, password = ZipPassword.Password;
        await Run(async cancellation =>
        {
            var plan = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return new ProjectService(project).Preview(final, password, cancellation);
            }, cancellation);
            int eligible = plan.Resources.Sum(resource => resource.Translations);
            BuildLog.Text = $"النصوص المؤهلة — {eligible}\nالملفات التي ستتغير — {plan.ChangedFiles.Count}";
            if (plan.ChangedFiles.Count > 0) BuildLog.Text += "\n" + string.Join('\n', plan.ChangedFiles);
            if (plan.SkippedUnroutableFiles.Count > 0)
                BuildLog.Text += $"\nالملفات المستثناة لحماية الأصل (بلا مسار في فتحة اللغة) — {plan.SkippedUnroutableFiles.Count}";
            if (plan.Notice.Length > 0) BuildLog.Text += "\n" + plan.Notice;
            if (plan.Blocked > 0) BuildLog.Text += $"\nالنصوص المستبعدة من البناء — {plan.Blocked}";
            if (plan.ChangedFiles.Count == 0)
            {
                BuildLog.Text += plan.SkippedUnroutableFiles.Count > 0 && eligible == 0
                    ? "\nاستُثنيت جميع الملفات المترجمة لعدم وجود مسار مقابل في فتحة اللغة المختارة (بقيت الملفات الأصلية سليمة)."
                    : eligible == 0
                        ? "\nلا توجد ترجمات مؤهلة لهذا البناء."
                        : "\nتطابق الترجمات المؤهلة محتوى الملفات الحالي.";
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
            if (review.ShowDialog() != true) throw new OperationCanceledException();
            if (destination.Length == 0)
            {
                var dialog = new SaveFileDialog
                {
                    Title = "اختر اسم مجلد مخرجات جديد", Filter = "Output folder|*.output", FileName = "ترجمة.output"
                };
                if (dialog.ShowDialog(this) != true) throw new OperationCanceledException();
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
            BuildLog.Text = $"{result.Translations} ترجمة / {result.Files} ملفات\n{result.Directory}";
            if (plan.Notice.Length > 0) BuildLog.Text += "\n" + plan.Notice;
        });
    }
    private void OpenOutput(object sender, RoutedEventArgs e)
    {
        if (packagePath == null || !Directory.Exists(packagePath))
        {
            Status.Text = "ابنِ حزمة أولاً.";
            return;
        }
        try { Process.Start(new ProcessStartInfo(packagePath) { UseShellExecute = true }); }
        catch (Exception error) { Status.Text = error.Message; }
    }
    private async void BuildPreview(object sender,RoutedEventArgs e)=>await Build(false);
    private async void BuildFinal(object sender,RoutedEventArgs e)=>await Build(true);
    private async void ExportXUnity(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        await Run(async cancellation =>
        {
            Status.Text = "جارٍ تصدير حزمة XUnity.AutoTranslator…";
            string destination = Path.Combine(path, "outputs", "xunity-" + Guid.NewGuid().ToString("N")[..8]);
            var result = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                using var project = new ProjectStore(path);
                var exported = new ProjectService(project).ExportXUnityAutoTranslator(destination, final: false);
                project.LastOutput = exported.OutputDirectory;
                return exported;
            }, cancellation);
            packagePath = result.OutputDirectory;
            string shapingText = result.ShapedArabic ? "تشكيل مسبق (Visual RTL)" : "عربي منطقي (UTF-8)";
            BuildLog.Text = $"تم تصدير {result.ExportedCount} نصاً بصيغة XUnity.AutoTranslator (BepInEx)\n" +
                $"التشكيل: {shapingText} · الخط المرفق: {result.FontFileName}\n" +
                $"المجلد: {result.OutputDirectory}";
        });
    }
    private async void RetryTrialRecovery(object sender, RoutedEventArgs e) => await RecoverTrial();

    private async Task RecoverTrial()
    {
        if (recoveringTrial)
        {
            Status.Text = "تجري متابعة تجربة Steam السابقة.";
            return;
        }
        recoveringTrial = true;
        var token = recoveryLifetime.Token;
        var progress = new Progress<string>(message => TrialRecoveryStatus.Text = message);
        try
        {
            await Task.Run(async () =>
            {
                await StarTruckerTrial.RecoverPending(progress, token);
                await SteamGameTrial.RecoverPending(progress, token);
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { TrialRecoveryStatus.Text = error.Message; }
        finally { recoveringTrial = false; }
    }

    private async void Install(object sender,RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath;
        var output = new OpenFolderDialog { Title = "اختر حزمة الترجمة التي تريد تثبيتها" };
        if (packagePath != null && Directory.Exists(packagePath)) output.InitialDirectory = packagePath;
        if (output.ShowDialog(this) != true) return;
        string package = output.FolderName;
        var copy = new OpenFolderDialog { Title = "اختر مجلد نسخة اللعبة التي ستُعدّل" };
        if (copy.ShowDialog(this) != true) return;
        string manifest = Path.Combine(package, "manifest.json");
        string kind = "نوع الحزمة غير محدّد";
        try
        {
            if (File.Exists(manifest))
            {
                using var stream = File.OpenRead(manifest);
                using var metadata = JsonDocument.Parse(stream);
                if (metadata.RootElement.TryGetProperty("mode", out var mode))
                    kind = mode.GetString() switch { "final" => "حزمة نهائية", "preview" => "حزمة تجربة", _ => kind };
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status.Text = "تعذّرت قراءة بيانات الحزمة — " + error.Message;
            return;
        }
        string message = $"{kind}\n{package}\n\nستُثبّت الترجمة على نسخة اللعبة في\n{copy.FolderName}";
        if (MessageBox.Show(this, message, "تأكيد تثبيت الترجمة", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await Run(async ct =>
        {
            var result = await Task.Run(() => { using var p = new ProjectStore(path); return PackageInstaller.Install(p, package, copy.FolderName, ct); }, ct);
            BuildLog.Text = $"ثُبّتت الترجمة في {result.Files} ملفات. مجلد الاستعادة:\n{result.ReceiptDirectory}";
        });
    }
    private async void Restore(object sender,RoutedEventArgs e)
    {
        var receipt = new OpenFolderDialog { Title = "اختر مجلد الاستعادة الناتج عن التثبيت" };
        if (receipt.ShowDialog(this) != true) return;
        await Run(async ct =>
        {
            int restored = await Task.Run(() => PackageInstaller.Restore(receipt.FolderName, ct), ct);
            BuildLog.Text = restored == 0 ? "الملفات مطابقة للنسخة الأصلية." : $"استُعيدت النسخة الأصلية لـ {restored} ملفات.";
        });
    }
    private void CancelWork(object sender, RoutedEventArgs e)
    {
        if (drainTeamCts != null && !isDrainingTeam)
        {
            isDrainingTeam = true;
            drainTeamCts.Cancel();
            if (StopTranslationButton != null)
                StopTranslationButton.Content = "فرض الإيقاف الفوري";
            if (LiveMonitorTitle != null)
                LiveMonitorTitle.Text = "جارٍ إنهاء الدفعات الجارية وحفظها بأمان…";
            Status.Text = "فُعّل الإيقاف اللطيف — ستكتمل الدفعات الجارية وتُحفظ دون هدر التوكنز (اضغط مرة أخرى للإيقاف الفوري).";
            AppendLiveEvent("طلب إيقاف لطيف — بانتظار اكتمال الدفعات الجارية فقط…");
            return;
        }
        drainTeamCts?.Cancel();
        work?.Cancel();
    }
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        inspectorDebounceTimer?.Stop();
        if (work != null)
        {
            drainTeamCts?.Cancel();
            work.Cancel();
            e.Cancel = true;
            Status.Text = "جارٍ إلغاء العملية؛ أعد إغلاق التطبيق بعد اكتمالها.";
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
