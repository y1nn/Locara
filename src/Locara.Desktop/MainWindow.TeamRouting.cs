using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private sealed class WorkerRoutingRow : INotifyPropertyChanged
    {
        private readonly Func<string?, IReadOnlyList<string>> modelsForProfile;
        private readonly Action onChanged;
        private IReadOnlyList<ProfileChoice> profileOptions = [];
        private string selectedProfile = "";
        private IReadOnlyList<string> availableModels = [];
        private string selectedModel = "";

        public WorkerRoutingRow(int workerId, Func<string?, IReadOnlyList<string>> modelsForProfile, Action onChanged)
        {
            WorkerId = workerId;
            AgentName = (StudioStrings.English ? $"Agent #{workerId}" : $"وكيل #{workerId}");
            this.modelsForProfile = modelsForProfile;
            this.onChanged = onChanged;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public int WorkerId { get; }
        public string AgentName { get; }

        public IReadOnlyList<ProfileChoice> ProfileOptions
        {
            get => profileOptions;
            set { profileOptions = value; PropertyChanged?.Invoke(this, new(nameof(ProfileOptions))); }
        }

        public string SelectedProfile
        {
            get => selectedProfile;
            set
            {
                string next = value ?? "";
                if (selectedProfile == next) return;
                selectedProfile = next;
                PropertyChanged?.Invoke(this, new(nameof(SelectedProfile)));
                RefreshModels(preserveModel: false);
                onChanged();
            }
        }

        public IReadOnlyList<string> AvailableModels
        {
            get => availableModels;
            private set { availableModels = value; PropertyChanged?.Invoke(this, new(nameof(AvailableModels))); }
        }

        public string SelectedModel
        {
            get => selectedModel;
            set
            {
                string next = value ?? "";
                if (selectedModel == next) return;
                selectedModel = next;
                PropertyChanged?.Invoke(this, new(nameof(SelectedModel)));
                onChanged();
            }
        }

        public void SetInitial(string profile, string model, IReadOnlyList<ProfileChoice> options)
        {
            profileOptions = options;
            selectedProfile = profile ?? "";
            availableModels = modelsForProfile(selectedProfile);
            selectedModel = model ?? "";
            PropertyChanged?.Invoke(this, new(nameof(ProfileOptions)));
            PropertyChanged?.Invoke(this, new(nameof(SelectedProfile)));
            PropertyChanged?.Invoke(this, new(nameof(AvailableModels)));
            PropertyChanged?.Invoke(this, new(nameof(SelectedModel)));
        }

        public void RefreshModels(bool preserveModel)
        {
            string current = selectedModel;
            AvailableModels = modelsForProfile(selectedProfile);
            if (!preserveModel)
            {
                selectedModel = "";
                PropertyChanged?.Invoke(this, new(nameof(SelectedModel)));
            }
            else if (selectedModel != current)
            {
                selectedModel = current;
                PropertyChanged?.Invoke(this, new(nameof(SelectedModel)));
            }
        }
    }

    private readonly ObservableCollection<WorkerRoutingRow> workerRoutingRows = [];
    private readonly Dictionary<int, AgentTarget> workerTargetCache = [];
    private bool loadingRouting;
    private int? estimatedBatchCount;
    private bool estimatedSupervisor;

    private static IEnumerable<ArabicPromptPreset> LocalizedPresets() =>
        TeamTelemetryFormatting.LocalizePresets(English);

    private static string FormatModelBadge(string? profile, string? model) =>
        TeamTelemetryFormatting.FormatModelBadge(profile, model, StudioStrings.English);

    private List<ProfileChoice> BuildRoleProfileChoices(string defaultLabel) =>
        TeamTelemetryFormatting.BuildRoleProfileChoices(savedProfiles, defaultLabel, StudioStrings.English);

    private void RefreshRoutingOptions()
    {
        if (TranslatorProfileInput == null) return;
        loadingRouting = true;
        try
        {
            var roleChoices = BuildRoleProfileChoices(StudioStrings.L("الافتراضي (الاتصال النشط)", "Default (active connection)"));
            var workerChoices = BuildRoleProfileChoices(StudioStrings.L("حسب الدور (افتراضي)", "Use role (default)"));

            SyncRoleCombo(TranslatorProfileInput, TranslatorModelInput, roleChoices);
            SyncRoleCombo(ReviewerProfileInput, ReviewerModelInput, roleChoices);
            SyncRoleCombo(SupervisorProfileInput, SupervisorModelInput, roleChoices);
            SyncWorkerRoutingRows(workerChoices);
        }
        finally { loadingRouting = false; }
        RefreshProviderSummary();
    }

    private void SyncRoleCombo(ComboBox profileBox, ComboBox modelBox, List<ProfileChoice> choices)
    {
        SetRoleRoutingUi(profileBox, modelBox, profileBox.SelectedValue as string, modelBox.Text, choices);
    }

    private static List<ProfileChoice> IncludeMissing(List<ProfileChoice> choices, string profile)
    {
        if (choices.Any(c => c.Key.Equals(profile, StringComparison.OrdinalIgnoreCase))) return choices;
        return [.. choices, new(profile, profile + L(" (غير متاح)", " (unavailable)"))];
    }

    private void SyncWorkerRoutingRows(List<ProfileChoice>? workerChoices = null)
    {
        workerChoices ??= BuildRoleProfileChoices(StudioStrings.L("حسب الدور (افتراضي)", "Use role (default)"));
        foreach (var existing in workerRoutingRows)
            workerTargetCache[existing.WorkerId] = new AgentTarget(existing.SelectedProfile.Trim(), existing.SelectedModel.Trim());

        int count = SelectedWorkers();
        workerRoutingRows.Clear();
        for (int i = 1; i <= count; i++)
        {
            var cached = workerTargetCache.GetValueOrDefault(i) ?? new AgentTarget();
            var available = IncludeMissing(workerChoices, cached.Profile);
            string matchedProfile = available.First(c => c.Key.Equals(cached.Profile, StringComparison.OrdinalIgnoreCase)).Key;
            var row = new WorkerRoutingRow(i, GetModelsForProfile, OnWorkerRowChanged);
            row.SetInitial(matchedProfile, cached.Model, available);
            workerRoutingRows.Add(row);
        }
    }

    private void OnWorkerRowChanged()
    {
        if (loadingRouting) return;
        AllowAlternateWorker.IsChecked = false;
        foreach (var row in workerRoutingRows)
            workerTargetCache[row.WorkerId] = new AgentTarget(row.SelectedProfile.Trim(), row.SelectedModel.Trim());
        RefreshProviderSummary();
    }

    private void RoleProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingRouting) return;
        if (AllowAlternateWorker != null) AllowAlternateWorker.IsChecked = false;
        if (sender == TranslatorProfileInput) UpdateRoleModelDropdown(TranslatorProfileInput, TranslatorModelInput);
        else if (sender == ReviewerProfileInput) UpdateRoleModelDropdown(ReviewerProfileInput, ReviewerModelInput);
        else if (sender == SupervisorProfileInput) UpdateRoleModelDropdown(SupervisorProfileInput, SupervisorModelInput);
        RefreshProviderSummary();
    }

    private void UpdateRoleModelDropdown(ComboBox profileBox, ComboBox modelBox)
    {
        string selectedProfile = profileBox.SelectedValue as string ?? "";
        var models = GetModelsForProfile(selectedProfile);
        loadingRouting = true;
        try
        {
            modelBox.ItemsSource = models;
            if (!string.IsNullOrEmpty(selectedProfile) && !models.Contains(modelBox.Text, StringComparer.OrdinalIgnoreCase))
                modelBox.Text = "";
        }
        finally { loadingRouting = false; }
    }

    private void RoutingFieldChanged(object sender, RoutedEventArgs e)
    {
        if (!loadingRouting) RefreshProviderSummary();
    }

    private void TogglePerWorkerRouting(object sender, RoutedEventArgs e)
    {
        if (PerWorkerRoutingContainer == null) return;
        AllowAlternateWorker.IsChecked = false;
        bool enabled = EnablePerWorkerRouting.IsChecked == true;
        PerWorkerRoutingContainer.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (enabled && workerRoutingRows.Count != SelectedWorkers())
        {
            loadingRouting = true;
            try { SyncWorkerRoutingRows(); }
            finally { loadingRouting = false; }
        }
        if (!loadingRouting) RefreshProviderSummary();
    }

    private void WorkersCountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || loadingRouting) return;
        AllowAlternateWorker.IsChecked = false;
        hasSavedTeamPlan = true;
        loadingRouting = true;
        try { SyncWorkerRoutingRows(); }
        finally { loadingRouting = false; }
        RefreshProviderSummary();
        UpdateBotAdvancedSummary();
        SchedulePreRunCostEstimate();
    }

    private void SpeedModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !loadingRouting) RefreshProviderSummary();
        if (!IsLoaded || loadingRouting) return;
        UpdateScopeDisclosure();
        SchedulePreRunCostEstimate();
    }

    private void BatchSizeChoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || loadingRouting) return;
        hasSavedTeamPlan = true;
        UpdateBotAdvancedSummary();
        SchedulePreRunCostEstimate();
    }

    private void AutoApproveReviewedChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateBotAdvancedSummary();
    }

    private static string FormatWorkersLabel(int workers) => workers switch
    {
        1 => StudioStrings.L("1 بوت", "1 worker"),
        2 => StudioStrings.L("2 بوتان", "2 workers"),
        <= 10 => (StudioStrings.English ? $"{workers} workers" : $"{workers} بوتات"),
        _ => (StudioStrings.English ? $"{workers} workers" : $"{workers} بوتاً")
    };

    private void UpdateBotAdvancedSummary()
    {
        if (BotAdvancedSummaryText == null) return;
        string workersLabel = FormatWorkersLabel(SelectedWorkers());
        int batchSize = SelectedBatchSize();
        BotAdvancedSummaryText.Text = L($"خيارات متقدمة · {workersLabel} · {batchSize} نصًا للدفعة",
            $"Advanced · {workersLabel} · {batchSize} lines per batch");
    }

    private void RefreshProviderSummary()
    {
        if (ProviderSummary == null || Provider == null || Provider.SelectedItem == null) return;
        string activeName = savedProfiles.Count > 0 ? ActiveProfile.DisplayName : StudioStrings.L("الافتراضي", "Default");
        string baseSummary = string.IsNullOrWhiteSpace(Model.Text)
            ? L("ضبط الاتصال", "Connection settings")
            : $"{activeName} · {Model.Text.Trim()}";

        var overrides = new List<string>();
        string trP = TranslatorProfileInput?.SelectedValue as string ?? "";
        string trM = TranslatorModelInput?.Text?.Trim() ?? "";
        if (trP.Length > 0 || trM.Length > 0) overrides.Add((StudioStrings.English ? $"Translator · {FormatModelBadge(trP, trM)}" : $"مترجم: {FormatModelBadge(trP, trM)}"));

        if (uiRoleModel.Length > 0) overrides.Add(L("الواجهة", "UI") + " · " + uiRoleModel);
        if (dialogueRoleModel.Length > 0) overrides.Add(L("الحوار", "Dialogue") + " · " + dialogueRoleModel);
        if (recoveryRoleModel.Length > 0) overrides.Add(L("الاستدراك", "Recovery") + " · " + recoveryRoleModel);

        string rvP = ReviewerProfileInput?.SelectedValue as string ?? "";
        string rvM = ReviewerModelInput?.Text?.Trim() ?? "";
        if (rvP.Length > 0 || rvM.Length > 0) overrides.Add((StudioStrings.English ? $"Reviewer · {FormatModelBadge(rvP, rvM)}" : $"مراجع: {FormatModelBadge(rvP, rvM)}"));

        string supP = SupervisorProfileInput?.SelectedValue as string ?? "";
        string supM = SupervisorModelInput?.Text?.Trim() ?? "";
        if (supP.Length > 0 || supM.Length > 0) overrides.Add((StudioStrings.English ? $"Supervisor · {FormatModelBadge(supP, supM)}" : $"مشرف: {FormatModelBadge(supP, supM)}"));

        if (EnablePerWorkerRouting?.IsChecked == true)
        {
            int customWorkers = workerRoutingRows.Count(r => !string.IsNullOrWhiteSpace(r.SelectedProfile) || !string.IsNullOrWhiteSpace(r.SelectedModel));
            if (customWorkers > 0) overrides.Add((StudioStrings.English ? $"Individual routing ({customWorkers} agents)" : $"تخصيص فردي ({customWorkers} وكيل)"));
        }

        RefreshStartButton();
        ProviderSummary.Text = overrides.Count == 0
            ? baseSummary
            : $"{baseSummary}  |  {string.Join(" · ", overrides)}";
        SchedulePreRunCostEstimate();
    }

    private void LoadTeamRoleSettings(TeamSettings settings)
    {
        loadingRouting = true;
        try
        {
            SetSpecialistModels(settings);
            TeamStyleInput.Text = settings.Style;
            SupervisorPromptInput.Text = settings.Supervisor;
            TranslatorPromptInput.Text = settings.Translator;
            ReviewerPromptInput.Text = settings.Reviewer;

            string targetWorkers = (settings.Workers > 0 ? settings.Workers : 4).ToString();
            WorkersCount.SelectedValue = WorkersCount.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Tag, targetWorkers))
                ? targetWorkers : "4";
            string targetBatch = (settings.BatchSize > 0 ? settings.BatchSize : 30).ToString();
            BatchSizeChoice.SelectedValue = BatchSizeChoice.Items.OfType<ComboBoxItem>().Any(i => Equals(i.Tag, targetBatch))
                ? targetBatch : "30";
            SpeedMode.SelectedValue = settings.FastMode ? "fast" : settings.SmartReview ? "smart" : "team";

            var roleChoices = BuildRoleProfileChoices(StudioStrings.L("الافتراضي (الاتصال النشط)", "Default (active connection)"));
            SetRoleRoutingUi(TranslatorProfileInput, TranslatorModelInput, settings.TranslatorProfile, settings.TranslatorModel, roleChoices);
            SetRoleRoutingUi(ReviewerProfileInput, ReviewerModelInput, settings.ReviewerProfile, settings.ReviewerModel, roleChoices);
            SetRoleRoutingUi(SupervisorProfileInput, SupervisorModelInput, settings.SupervisorProfile, settings.SupervisorModel, roleChoices);

            workerRoutingRows.Clear();
            workerTargetCache.Clear();
            bool hasWorkerTargets = false;
            if (settings.WorkerTargets != null)
            {
                foreach (var kv in settings.WorkerTargets)
                {
                    if (kv.Key is < 1 or > 16 || kv.Value == null) continue;
                    string p = (kv.Value.Profile ?? "").Trim();
                    string m = (kv.Value.Model ?? "").Trim();
                    if (p.Length == 0 && m.Length == 0) continue;
                    workerTargetCache[kv.Key] = new AgentTarget(p, m);
                    hasWorkerTargets = true;
                }
            }
            EnablePerWorkerRouting.IsChecked = hasWorkerTargets;
            PerWorkerRoutingContainer.Visibility = hasWorkerTargets ? Visibility.Visible : Visibility.Collapsed;
            SyncWorkerRoutingRows();
        }
        finally { loadingRouting = false; }
        RefreshProviderSummary();
        UpdateBotAdvancedSummary();
    }

    private void SetRoleRoutingUi(ComboBox profileBox, ComboBox modelBox, string? profile, string? model, List<ProfileChoice> choices)
    {
        string p = (profile ?? "").Trim();
        choices = IncludeMissing(choices, p);
        profileBox.ItemsSource = choices;
        var match = choices.FirstOrDefault(c => c.Key.Equals(p, StringComparison.OrdinalIgnoreCase));
        profileBox.SelectedValue = match?.Key ?? "";
        modelBox.ItemsSource = GetModelsForProfile(profileBox.SelectedValue as string);
        modelBox.Text = (model ?? "").Trim();
    }

    private int SelectedWorkers() => UseLocalDefaults ? LocalLlmPresets.Ollama.DefaultWorkers : int.TryParse(WorkersCount?.SelectedValue as string, out int n) ? Math.Clamp(n, 1, 16) : 4;
    private int SelectedBatchSize()
    {
        if (UseLocalDefaults) return LocalLlmPresets.Ollama.DefaultBatchSize;
        return int.TryParse(BatchSizeChoice?.SelectedValue as string, out int n) ? Math.Clamp(n, 1, 80) : 30;
    }
    private bool SelectedFastMode() => (SpeedMode.SelectedValue as string) == "fast";
    private bool SelectedSmartMode() => (SpeedMode.SelectedValue as string) is null or "smart";

    private Dictionary<int, AgentTarget>? ReadWorkerTargets()
    {
        if (EnablePerWorkerRouting.IsChecked != true) return null;
        var map = new Dictionary<int, AgentTarget>();
        foreach (var row in workerRoutingRows)
        {
            string p = (row.SelectedProfile ?? "").Trim();
            string m = (row.SelectedModel ?? "").Trim();
            if (p.Length > 0 || m.Length > 0) map[row.WorkerId] = new AgentTarget(p, m);
        }
        return map.Count > 0 ? map : null;
    }

    private TeamSettings ReadInlineTeamSettings(bool reviewDrafts) => new(
        Style: TeamStyleInput.Text.Trim(),
        Supervisor: SupervisorPromptInput.Text.Trim(),
        Translator: TranslatorPromptInput.Text.Trim(),
        Reviewer: ReviewerPromptInput.Text.Trim(),
        SupervisorModel: (SupervisorModelInput.Text ?? "").Trim(),
        TranslatorModel: (TranslatorModelInput.Text ?? "").Trim(),
        ReviewerModel: (ReviewerModelInput.Text ?? "").Trim(),
        Workers: SelectedWorkers(),
        BatchSize: SelectedBatchSize(),
        FastMode: SelectedFastMode() && !reviewDrafts,
        ReviewDrafts: reviewDrafts,
        SupervisorProfile: (SupervisorProfileInput.SelectedValue as string ?? "").Trim(),
        TranslatorProfile: (TranslatorProfileInput.SelectedValue as string ?? "").Trim(),
        ReviewerProfile: (ReviewerProfileInput.SelectedValue as string ?? "").Trim(),
        WorkerTargets: ReadWorkerTargets(),
        SmartReview: SelectedSmartMode() && !SelectedFastMode() && !reviewDrafts)
    {
        UiModel = uiRoleModel, DialogueModel = dialogueRoleModel, RecoveryModel = recoveryRoleModel
    };

    private void ToggleConnectionPanel(object sender, RoutedEventArgs e) => OpenConnectionSettings();

    private void ToggleRoutingPanel(object sender, RoutedEventArgs e) => OpenRoutingSettings();

    private void SaveTeamRoleSettings(object sender, RoutedEventArgs e)
    {
        if (projectPath == null || work != null) return;
        var settings = ReadInlineTeamSettings(false);
        var names = savedProfiles.Select(profile => profile.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roles = new[] { settings.TranslatorProfile, settings.ReviewerProfile, settings.SupervisorProfile };
        if (roles.Concat(settings.WorkerTargets?.Values.Select(target => target.Profile) ?? [])
            .Any(name => !string.IsNullOrWhiteSpace(name) && !names.Contains(name)))
        {
            ShowSetupFailure(new SetupException(SetupPage.Routing,
                L("اختر ملف اتصال موجودًا لكل دور.", "Select an existing profile for each role.")));
            return;
        }
        try
        {
            ValidateModelInputs(settings);
            if (!SaveBudgetSettings()) return;
            using var project = new ProjectStore(projectPath);
            new TranslationTeam(project).Settings = settings;
            RefreshProviderSummary();
            SchedulePreRunCostEstimate();
            Notify(StudioStrings.L("حُفظ توزيع النماذج وإعدادات الأدوار لهذا المشروع.", "Saved model routing and roles for this project."), NoticeKind.Success);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void ResetRoutingSettings(object sender, RoutedEventArgs e)
    {
        loadingRouting = true;
        try
        {
            var roleChoices = BuildRoleProfileChoices(StudioStrings.L("الافتراضي (الاتصال النشط)", "Default (active connection)"));
            SetSpecialistModels(new TeamSettings());
            SetRoleRoutingUi(TranslatorProfileInput, TranslatorModelInput, "", "", roleChoices);
            SetRoleRoutingUi(ReviewerProfileInput, ReviewerModelInput, "", "", roleChoices);
            SetRoleRoutingUi(SupervisorProfileInput, SupervisorModelInput, "", "", roleChoices);
            workerRoutingRows.Clear();
            workerTargetCache.Clear();
            EnablePerWorkerRouting.IsChecked = false;
            PerWorkerRoutingContainer.Visibility = Visibility.Collapsed;
            SyncWorkerRoutingRows();
        }
        finally { loadingRouting = false; }
        RefreshProviderSummary();
        SchedulePreRunCostEstimate();
        Notify(StudioStrings.L("أُعيد توزيع النماذج إلى الاتصال الافتراضي للجميع.", "Reset all roles to the default connection."));
    }

    private void ResetTeamRoleSettings(object sender, RoutedEventArgs e)
    {
        SupervisorPromptInput.Clear();
        TranslatorPromptInput.Clear();
        ReviewerPromptInput.Clear();
        Notify(StudioStrings.L("أُعيدت قوالب الأدوار الافتراضية. اضغط «حفظ إعدادات الأدوار» لتثبيتها.", "Default instructions restored. Save role settings to keep them."));
    }

    private void ApplySelectedPromptPreset(object sender, RoutedEventArgs e)
    {
        if (PromptPresetSelector?.SelectedItem is not ArabicPromptPreset preset) return;
        ApplyArabicStyle(preset);
        RefreshArabicStyles();
        SaveArabicStyle(preset);
    }

    private void ApplyArabicStyle(ArabicPromptPreset preset)
    {
        TeamStyleInput.Text = preset.Style;
        SupervisorPromptInput.Text = preset.Supervisor;
        TranslatorPromptInput.Text = preset.Translator;
        ReviewerPromptInput.Text = preset.Reviewer;
    }

    private void SaveArabicStyle(ArabicPromptPreset preset)
    {
        if (projectPath != null)
        {
            try
            {
                using var project = new ProjectStore(projectPath);
                var team = new TranslationTeam(project);
                team.Settings = team.Settings with { Style = preset.Style, Supervisor = preset.Supervisor,
                    Translator = preset.Translator, Reviewer = preset.Reviewer };
                Notify((StudioStrings.English ? $"Applied and saved the {preset.Name} preset for this project." : $"طُبّق وحُفظ قالب التوجيهات «{preset.Name}» لهذا المشروع."));
                return;
            }
            catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); return; }
        }
        Notify((StudioStrings.English ? $"Applied {preset.Name} to the instruction fields." : $"طُبّق قالب «{preset.Name}» في حقول التوجيهات."));
    }

    private void PreviewTeamPrompts(object sender, RoutedEventArgs e)
    {
        var settings = ReadInlineTeamSettings(reviewDrafts: false);
        string prompts = string.Join("\n\n", new[] { (StudioStrings.L("المشرف", "Supervisor"), "supervisor"), (StudioStrings.L("المترجم", "Translator"), "translator"), (StudioStrings.L("المراجع", "Reviewer"), "reviewer") }
            .Select(role => role.Item1 + "\n" + TranslationTeam.PromptPreview(role.Item2, settings)));
        var win = new Window
        {
            Owner = this, Title = StudioStrings.L("تعليمات النظام الكاملة", "Full system instructions"), Width = 740, Height = 540,
            FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border
            {
                Margin = new Thickness(18),
                Child = new TextBox { Text = prompts, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
            }
        };
        ThemeManager.AttachWindow(win);
        win.ShowDialog();
    }

    private void ShowSetupFailure(Exception error)
    {
        if (error is SetupException { Page: SetupPage.Routing or SetupPage.Budget } setup)
        {
            OpenRoutingSettings();
            if (setup.Page == SetupPage.Budget) Dispatcher.BeginInvoke(() => BudgetPanel.BringIntoView());
        }
        else OpenConnectionSettings();
        Notify(StudioStrings.Error(error), NoticeKind.Error);
    }

    private bool TryPrepareTeam(TeamSettings settings, out ProviderOptions options,
        out Dictionary<string, ProviderOptions> profiles, bool report = true, bool sample = false, bool lore = false, bool structuralOnly = false)
    {
        options = null!;
        profiles = null!;
        try
        {
            options = ReadProvider(team: true);
            profiles = BuildProviderProfiles(options);
            options = ProviderReadiness.TeamConnection(options, settings, profiles);
            int workers = sample ? 1 : Math.Clamp(estimatedBatchCount ?? settings.Workers, 1, Math.Max(1, settings.Workers));
            ProviderReadiness.CheckRoutes(options, settings, profiles, workers,
                supervisor: lore || (!sample && estimatedSupervisor && !settings.FastMode && !settings.ReviewDrafts),
                loreOnly: lore, structuralOnly: structuralOnly);
            return true;
        }
        catch (Exception error)
        {
            if (report) ShowSetupFailure(error);
            return false;
        }
    }

    private bool NeedsModelSetup() => !TryPrepareTeam(
        ReadInlineTeamSettings(TranslationMode.SelectedValue as string == "review-drafts"), out _, out _, report: false);

    private void RefreshStartButton()
    {
        if (StartTranslationPrimary == null || Provider.SelectedItem == null || SpeedMode == null || ReviewerModelInput == null || RequestTimeoutInput == null) return;
        bool setup = NeedsModelSetup();
        NavSettings.Tag = setup ? "!" : "";
        var preview = ReadInlineTeamSettings(false);
        SampleAction.Visibility = TryPrepareTeam(preview, out _, out _, report: false, sample: true)
            ? Visibility.Visible : Visibility.Collapsed;
        ScoutLoreButton.Visibility = TryPrepareTeam(preview, out _, out _, report: false, lore: true)
            ? Visibility.Visible : Visibility.Collapsed;
        StartTranslationPrimary.Content = setup
            ? L("إعداد اتصال النموذج", "Set up model")
            : ResumeTeamPrimary.Visibility == Visibility.Visible || RetryMissingBtn?.Visibility == Visibility.Visible
                ? L("بدء جلسة جديدة", "New session")
                : L("بدء الترجمة", "Start translation");
    }
}
