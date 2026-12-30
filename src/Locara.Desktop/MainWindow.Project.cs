using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

public partial class MainWindow
{
    private string recentPath => Path.Combine(UserData, "recent.json");
    private static string WorkspaceSetting => Path.Combine(UserData, "workspace.txt");
    private readonly object recentLock = new();
    private List<RecentProject>? latestRecent;

    private sealed record RecentProject(string Path, string Name, string SourceDisplay, string EngineBadge, double ProgressPercent, string StatsText, RecentProjectSummary Summary)
    {
        public static RecentProject FromSummary(RecentProjectSummary s)
        {
            var fmt = StudioViewFormatting.FormatRecentProject(s, English);
            return new(s.Path, s.Name, fmt.SourceDisplay, fmt.EngineBadge, fmt.ProgressPercent, fmt.StatsText, s);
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

    private async void OpenRecentCardClick(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject || sender is not Button { Tag: string path }) return;
        await SetProject(path);
    }

    private void RemoveRecentCardClick(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject || sender is not Button { Tag: string path }) return;
        var remaining = RecentProjects.Items.OfType<RecentProject>()
            .Where(item => !StringComparer.OrdinalIgnoreCase.Equals(item.Path, path))
            .ToList();
        RecentProjects.ItemsSource = remaining;
        RecentEmptyHint.Visibility = remaining.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SaveRecent(remaining);
        Notify(StudioStrings.L("أُزيل المشروع من القائمة الأخيرة.", "Removed from recent projects."), NoticeKind.Success);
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

    private async void CreateProject(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject) return;
        var dest = new SaveFileDialog { Title = StudioStrings.L("اختر اسم ومكان مجلد المشروع الجديد", "Choose the new project folder and name"), Filter = "Locara project|*.locara", FileName = StudioStrings.L("مشروع جديد.locara", "New project.locara") };
        if (dest.ShowDialog(this) != true) return;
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
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); }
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

    private async void ChooseFile(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Resources|*.json;*.csv;*.tsv;*.ini;*.cfg;*.xml;*.yaml;*.yml;*.toml;*.strings;*.dlstrings;*.ilstrings;*.lua;*.po;*.pot;*.xlsx;*.xlf;*.xliff;*.rpy;*.rpym;*.bundle;*.locres;*.uasset;*.pak;*.translation;*.zip;*.pck;*.txt|All files|*.*" };
        if (d.ShowDialog() == true) await ChangeSource(d.FileName);
    }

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
}
