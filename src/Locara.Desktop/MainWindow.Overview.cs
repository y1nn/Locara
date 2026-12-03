using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private enum NextAction { Source, Scan, Files, Templates, Issues, Drafts, Translate, ResumeTeam, ResumeBatch, Trial, Deploy }
    private NextAction nextAction;
    private SourceCapability? capability;
    private (string Path, string Scan)? capabilityKey;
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
        SyncNavRailSelection();
        if (projectPath == null) return;
        if (work != null)
        {
            if (EditorPage.IsSelected) _ = RefreshRows();
            return;
        }
        if (FilesPage.IsSelected || TranslationPage.IsSelected || SettingsPage.IsSelected) UpdateOverview();
        if (FilesPage.IsSelected) RefreshScannedFiles();
        if (TranslationPage.IsSelected) RefreshContentCategoriesAsync();
        if (PackagesPage.IsSelected) RefreshDirectInstallStatus();
    }

    private void SetCapabilities(SourceCapability result, string version)
    {
        if (projectPath == null) return;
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
        string[]? Sections, bool ResumeBatch, List<ModelUsageEntry> Usage);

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
            plan, progress, notesCount, botNoteIds, botNoteValidSuggestions, sections, canResume, store.ProjectUsage());
    }

    private async void UpdateOverview(bool includeSections = false)
    {
        overviewRequest++;
        loadOverviewSections = includeSections || (BotTabSections?.IsChecked == true);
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
                    if (IsLoaded) Status.Text = error.Message;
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
        if (loadCapability) { capabilityKey = key; capability = null; }
        var counts = data.Counts;
        int total = counts["total"], approved = counts["approved"], issues = counts["issues"],
            drafts = counts["review"], pending = counts["pending"];
        DashboardName.Text = data.Info.Name;
        PendingCount.Content = $"معلّق {pending:N0}";
        DraftCount.Content = $"مسودات {drafts:N0}";
        IssueCount.Content = $"تنبيهات {issues:N0}";
        ApprovedCount.Content = $"معتمدة {approved:N0}";

        double pct = total == 0 ? 0 : approved * 100.0 / total;
        ApprovalProgress.Value = pct;
        ApprovalPercent.Text = total == 0 ? "" : $"{approved:N0} / {total:N0} ({pct:0.0}%)";

        if (work == null)
        {
            NavTranslation.Tag = data.Progress != null && data.Progress.Completed < data.Progress.Total
                ? "استئناف"
                : pending > 0 ? $"{pending:N0}" : "";
        }
        NavEditor.Tag = issues > 0 ? $"! {issues:N0}" : drafts > 0 ? $"{drafts:N0}" : total > 0 ? $"{total:N0}" : "";

        if (ScanFilesPrimaryBtn != null)
        {
            ScanFilesPrimaryBtn.Content = !data.Scanned ? "افحص ملفات اللعبة" : "إعادة فحص الملفات";
            ScanFilesPrimaryBtn.Style = (Style)FindResource(!data.Scanned ? "PrimaryButtonStyle" : typeof(Button));
        }

        DraftsActionPanel.Visibility = drafts > 0 ? Visibility.Visible : Visibility.Collapsed;
        DraftsActionTitle.Text = $"لديك {drafts:N0} مسودة جاهزة للتدقيق أو الاعتماد";
        ApproveTeamDraftsButton.Visibility = drafts > 0 ? Visibility.Visible : Visibility.Collapsed;

        ScanSummary.Text = !data.Scanned ? "بانتظار فحص المصدر" : data.Errors ? "ظهرت تنبيهات في الفحص — راجع الملفات"
            : $"{total:N0} نص قابل للتعريب";
        packagePath = data.Output;
        OpenLatest.IsEnabled = packagePath != null;
        DashboardPreview.IsEnabled = work == null && data.Scanned && !data.Errors && (drafts > 0 || approved > 0);
        OutputSummary.Text = packagePath == null ? "لم تُبنَ حزمة لهذا المصدر بعد." : "آخر حزمة محفوظة:  " + Path.GetFileName(packagePath);
        SectionList.ItemsSource = data.Sections ?? Array.Empty<string>();
        RefreshProviderSummary();
        OverviewTeam.Text = SavedTeamSummary.Text = data.Progress == null ? "" : FormatTeamStatus(data.Progress);
        ApplyProjectUsage(data.Usage);
        ApplyBotNotesState(data.BotNoteUnitIds, data.BotNoteValidSuggestions, data.NotesCount);
        if (work == null) UpdateIdleMonitor(data.Progress, data.NotesCount, data.Plan);

        nextAction = data.Info.Source.Length == 0 ? NextAction.Source : !data.Scanned ? NextAction.Scan : data.Errors ? NextAction.Files
            : issues > 0 ? NextAction.Issues : data.Progress is { } progress && progress.Completed < progress.Total ? NextAction.ResumeTeam
            : pending > 0 ? NextAction.Translate : drafts > 0 ? NextAction.Drafts : data.ResumeBatch ? NextAction.ResumeBatch
            : approved > 0 ? NextAction.Deploy : NextAction.Files;
        Primary.IsEnabled = work == null;
        PresentCapability(data.Engine);

        if (routeOnProjectOpen)
        {
            routeOnProjectOpen = false;
            TabItem targetStage = !data.Scanned || data.Errors ? FilesPage
                : (data.Progress != null && data.Progress.Completed < data.Progress.Total) || pending > 0 ? TranslationPage
                : issues > 0 || drafts > 0 ? EditorPage
                : approved > 0 ? PackagesPage
                : FilesPage;
            SelectStage(targetStage);
        }

        UpdateHeaderPrimaryVisibility();
        if (loadCapability && data.Scanned) LoadCapabilities(key, ZipPassword.Password);
    }

    private async void LoadCapabilities((string Path, string Version) key, string password)
    {
        try
        {
            var token = recoveryLifetime.Token;
            var report = await Task.Run(() =>
            {
                using var store = new ProjectStore(key.Path);
                return new ProjectService(store).Capabilities(password, token);
            }, token);
            if (!IsLoaded || capabilityKey != key || projectPath != key.Path) return;
            capability = report;
            PresentCapability(report.Engine);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (IsLoaded && capabilityKey == key && projectPath == key.Path) DeploymentSummary.Text = error.Message;
        }
    }

    private void PresentCapability(string engine)
    {
        bool playable = capability?.Launch is GameLaunch.Steam or GameLaunch.GodotPack or GameLaunch.RenpyCopy;
        SetTrialVisibility(playable, capability?.Launch == GameLaunch.Steam, capability?.CanGenerateTemplates == true);
        EngineSummary.Text = capability != null ? $"{capability.Engine} {capability.Version}".Trim()
            : engine.Length == 0 ? "قيد التعرّف" : engine;
        DeploymentSummary.Text = capability == null ? "" : capability.Deployment + (capability.Arabic.Length > 0 ? "\n" + capability.Arabic : "");
        ScanSummary.ToolTip = string.IsNullOrWhiteSpace(DeploymentSummary.Text) ? null : DeploymentSummary.Text;
        if (nextAction == NextAction.Files && capability?.CanGenerateTemplates == true) nextAction = NextAction.Templates;
        Primary.Content = nextAction switch
        {
            NextAction.Source => "اختيار المصدر ←",
            NextAction.Scan => "فحص المصدر ←",
            NextAction.Files => "مراجعة الملفات ←",
            NextAction.Templates => "توليد قوالب العربية ←",
            NextAction.Issues => "مراجعة التنبيهات ←",
            NextAction.Drafts => "تدقيق المسودات بالبوت ←",
            NextAction.Translate => "تشغيل البوتات ←",
            NextAction.ResumeTeam => "استئناف البوتات ←",
            NextAction.ResumeBatch => "استئناف الدفعة ←",
            NextAction.Trial => "جرّب داخل اللعبة ←",
            _ => "الخط والتثبيت داخل اللعبة ←"
        };
        UpdateHeaderPrimaryVisibility();
    }

    private async void PrimaryAction(object sender, RoutedEventArgs e)
    {
        switch (nextAction)
        {
            case NextAction.Scan:
                SelectStage(FilesPage);
                await ScanCurrent();
                break;
            case NextAction.Templates:
                SelectStage(FilesPage);
                await GenerateRenpyCore();
                break;
            case NextAction.Issues:
                await OpenEditorFilter("issues");
                break;
            case NextAction.Drafts:
                await ReviewDraftsWithAiCore();
                break;
            case NextAction.Translate:
                SelectStage(TranslationPage);
                if (!File.Exists(ProviderProfilesPath) && !File.Exists(ProviderSettingsPath) && Model.Text.Length == 0 && ApiKey.Password.Length == 0)
                    OpenConnectionSettings();
                else
                {
                    TranslationMode.SelectedValue = "all-pending";
                    await StartUnifiedTranslationCore();
                }
                break;
            case NextAction.ResumeTeam:
                await ResumeTeamQuickCore();
                break;
            case NextAction.ResumeBatch:
                await Translate(resume: true);
                break;
            case NextAction.Trial:
                await TryGameCore();
                break;
            case NextAction.Deploy:
                SelectStage(PackagesPage);
                break;
            default:
                SelectStage(FilesPage);
                break;
        }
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
        ApplyEditorView(new(search, filter, 0));
        SelectStage(EditorPage);
        await RefreshRows(rememberView: true);
        if (Rows.IsEnabled && Rows.Items.Count > 0 && Tabs.SelectedItem == EditorPage) Rows.SelectedIndex = 0;
        return true;
    }

    private void ShowSections(object sender, RoutedEventArgs e) => UpdateOverview(includeSections: true);

    private async void OpenStatus(object sender, RoutedEventArgs e) => await OpenEditorFilter((string)((Button)sender).Tag);
    private void GoEditor(object sender, RoutedEventArgs e) => SelectStage(EditorPage);
    private void GoFiles(object sender, RoutedEventArgs e) => SelectStage(FilesPage);
    private void GoTranslation(object sender, RoutedEventArgs e) => SelectStage(TranslationPage);
    private async void PreviewFromProject(object sender, RoutedEventArgs e)
    {
        SelectStage(PackagesPage);
        await Build(false);
    }
    private void GoPackages(object sender, RoutedEventArgs e) => SelectStage(PackagesPage);
    private async void ClearScope(object sender, RoutedEventArgs e)
    {
        if (await OpenEditorFilter("") && Tabs.SelectedItem == EditorPage) SelectStage(TranslationPage);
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
