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

    private sealed record ProfileChoice(string Key, string Label);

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

    private readonly ObservableCollection<AgentRow> liveAgents = [];
    private sealed record LiveEntry(DateTime Time, Func<string> Render)
    {
        public override string ToString() => $"[{Time:HH:mm:ss}] {Render()}";
    }

    private readonly ObservableCollection<LiveEntry> liveEvents = [];
    private readonly Dictionary<int, AgentRow> agentByWorker = [];
    private readonly ObservableCollection<WorkerRoutingRow> workerRoutingRows = [];
    private readonly Dictionary<int, AgentTarget> workerTargetCache = [];
    private bool loadingRouting;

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

    private static IEnumerable<ArabicPromptPreset> LocalizedPresets() => ArabicPromptPresets.All.Select(p => !English ? p : p with
    {
        Name = p.Id switch
        {
            "balanced" => "Balanced (recommended)",
            "story-rpg" => "Story and cinematic RPG",
            "action-ui" => "Compact action UI",
            "scifi-sim" => "Science fiction and simulation",
            "fantasy-lore" => "Epic fantasy and history",
            "indie-light" => "Lighthearted and humorous",
            _ => p.Id
        }
    });

    private static string FormatModelBadge(string? profile, string? model)
    {
        string p = DisplayProfileName((profile ?? "").Trim());
        string m = (model ?? "").Trim();
        if (p.Length > 0 && m.Length > 0) return $"{p} · {m}";
        return m.Length > 0 ? m : p;
    }

    private List<ProfileChoice> BuildRoleProfileChoices(string defaultLabel)
    {
        var choices = new List<ProfileChoice> { new("", defaultLabel) };
        foreach (var profile in savedProfiles)
        {
            string subtitle = string.IsNullOrWhiteSpace(profile.Model) ? profile.Provider : $"{profile.Provider} · {profile.Model}";
            choices.Add(new(profile.Name, $"{profile.DisplayName} ({subtitle})"));
        }
        return choices;
    }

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

    private int? estimatedBatchCount;
    private bool estimatedSupervisor;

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

    private bool preparingTeam;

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

    private static string FormatTokenBreakdown(long inputTokens, long outputTokens, long totalTokens, long cachedInputTokens = 0)
    {
        long thinking = Math.Max(0, totalTokens - inputTokens - outputTokens);
        string inPart = cachedInputTokens > 0
            ? (StudioStrings.English ? $"Input {inputTokens:N0} (cached {cachedInputTokens:N0})" : $"دخل: {inputTokens:N0} (كاش: {cachedInputTokens:N0})")
            : (StudioStrings.English ? $"Input {inputTokens:N0}" : $"دخل: {inputTokens:N0}");
        return thinking > 0
            ? (StudioStrings.English ? $"{inPart} · Output {outputTokens:N0} · Reasoning {thinking:N0}" : $"{inPart} · خرج: {outputTokens:N0} · تفكير: {thinking:N0}")
            : (StudioStrings.English ? $"{inPart} · Output {outputTokens:N0}" : $"{inPart} · خرج: {outputTokens:N0}");
    }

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
        double percent = value.Total == 0 ? 0 : value.Completed * 100.0 / value.Total;
        LiveProgressBar.Value = percent;
        LiveProgressText.Text = (StudioStrings.English ? $"{value.Completed:N0} / {value.Total:N0} {(value.Total == 1 ? "batch" : "batches")} ({percent:0.0}%)" : $"{value.Completed:N0} / {value.Total:N0} دفعة ({percent:0.0}%)");

        var usage = value.Usage;
        LiveTokensTotal.Text = usage.TotalTokens > 0 ? usage.TotalTokens.ToString("N0") : (StudioStrings.English ? $"{usage.Characters:N0} characters" : $"{usage.Characters:N0} حرف");
        if (usage.TotalTokens > 0)
            LiveTokensBreakdown.Text = FormatTokenBreakdown(usage.InputTokens, usage.OutputTokens, usage.TotalTokens, sessionCachedInputTokens);
        else
            LiveTokensBreakdown.Text = StudioStrings.L("المزوّد لم يُرجع عدّاد توكنز — يُعرض عدد الأحرف", "Provider returned no token counts. Showing characters.");
        SavedTeamSummary.Text = FormatTeamStatus(value);

        LiveRequestsText.Text = (StudioStrings.English ? (usage.Requests == 1 ? "1 request" : $"{usage.Requests:N0} requests") : $"{usage.Requests:N0} طلب");
        LiveSavedText.Text = SavedCount(value);
        if (value.Capacity is { } capacity)
        {
            LiveCapacityText.Text = L(
                $"العمّال النشطون {capacity.ActiveWorkers} · الحد الفعلي {capacity.EffectiveWorkers} من {capacity.RequestedWorkers} مطلوب",
                $"Active workers {capacity.ActiveWorkers} · Effective limit {capacity.EffectiveWorkers} of {capacity.RequestedWorkers} requested");
            if (capacity.EffectiveWorkers < capacity.RequestedWorkers)
                LiveCapacityText.Text += " · " + ProviderErrorSanitizer.Describe(capacity.Reason, English);
        }

        int sessionSaved = Math.Max(0, value.Saved - initialSaved);
        int sessionBatches = Math.Max(0, value.Completed - initialCompleted);
        if (elapsed.TotalSeconds >= 3 && sessionSaved > 0)
        {
            double rowsPerMin = sessionSaved / elapsed.TotalMinutes;
            LiveSpeedText.Text = (StudioStrings.English ? $"{rowsPerMin:0} lines/min" : $"{rowsPerMin:0} نص/د");
        }
        if (elapsed.TotalSeconds >= 3 && sessionBatches > 0 && value.Completed < value.Total)
        {
            double remainingMin = (value.Total - value.Completed) * (elapsed.TotalMinutes / sessionBatches);
            LiveEtaText.Text = remainingMin < 1 ? StudioStrings.L("المتبقي: أقل من دقيقة", "Under a minute left")
                : remainingMin < 60 ? (StudioStrings.English ? $"~{remainingMin:0} min left" : $"المتبقي ~ {remainingMin:0} د")
                : (StudioStrings.English ? $"~{remainingMin / 60.0:0.0} h left" : $"المتبقي ~ {remainingMin / 60.0:0.0} س");
        }
        else if (value.Completed >= value.Total && value.Total > 0)
        {
            LiveEtaText.Text = L("انتهت الدفعات", "Batches finished");
        }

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

            int activeNow = liveAgents.Count(a => a.WorkerId > 0 && a.RawStage is not
                ("" or "انتهى" or "مكتمل" or "متوقف" or "جاهز" or TranslationTeam.ScoutFallbackStage));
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

    private (string? Id, long Cached) lastSessionTokens;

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

        double percent = progress.Total == 0 ? 0 : progress.Completed * 100.0 / progress.Total;
        LiveMonitorTitle.Text = RunOutcome.IsComplete(progress)
            ? L("اكتملت نصوص الجلسة المحفوظة", "Saved session lines translated")
            : IncompleteTitle(progress);
        LiveProgressBar.Value = percent;
        LiveProgressText.Text = (StudioStrings.English ? $"{progress.Completed:N0} / {progress.Total:N0} {(progress.Total == 1 ? "batch" : "batches")} ({percent:0.0}%)" : $"{progress.Completed:N0} / {progress.Total:N0} دفعة ({percent:0.0}%)");
        LiveEtaText.Text = progress.Completed < progress.Total ? (StudioStrings.English ? (progress.Total - progress.Completed == 1 ? "1 batch left" : $"{progress.Total - progress.Completed:N0} batches left") : $"متبقي {progress.Total - progress.Completed:N0} دفعة") : L("انتهت الدفعات", "Batches finished");
        LiveTokensTotal.Text = progress.Usage.TotalTokens > 0
            ? progress.Usage.TotalTokens.ToString("N0")
            : (StudioStrings.English ? $"{progress.Usage.Characters:N0} characters" : $"{progress.Usage.Characters:N0} حرف");
        if (progress.Usage.TotalTokens > 0)
            LiveTokensBreakdown.Text = FormatTokenBreakdown(progress.Usage.InputTokens, progress.Usage.OutputTokens, progress.Usage.TotalTokens,
                lastSessionTokens.Id == plan?.Id ? lastSessionTokens.Cached : 0);
        else
            LiveTokensBreakdown.Text = StudioStrings.L("الاستهلاك السابق مسجّل بالأحرف", "Previous usage recorded in characters");
        LiveRequestsText.Text = (StudioStrings.English ? (progress.Usage.Requests == 1 ? "1 request" : $"{progress.Usage.Requests:N0} requests") : $"{progress.Usage.Requests:N0} طلب");
        LiveSavedText.Text = SavedCount(progress);
        LiveNotesCountText.Text = (StudioStrings.English ? $"Notes · {notesCount:N0}" : $"ملاحظات: {notesCount:N0}");
        LiveActiveAgentsText.Text = "0";
        LiveModeBadge.Text = plan == null ? "—"
            : plan.Settings.ShortenLength ? StudioStrings.L("اختصار طول الواجهة", "Shorten UI text")
            : plan.Settings.ReviewDrafts ? StudioStrings.L("مراجعة مسودات", "Draft review")
            : plan.Settings.FastMode ? StudioStrings.L("وضع سريع", "Fast mode")
            : plan.Settings.SmartReview ? StudioStrings.L("بوتات ذكية مترابطة", "Smart team") : StudioStrings.L("مراجعة شاملة", "Full review");
        TeamNotesButton.Header = notesCount > 0 ? (StudioStrings.English ? $"Review notes ({notesCount:N0})" : $"ملاحظات المدقق ({notesCount:N0})") : StudioStrings.L("ملاحظات المدقق", "Reviewer notes");

        bool canResume = progress.Completed < progress.Total || progress.Unknown > 0;
        if (plan?.HasInterruptedRecovery == true)
            ResumeTeamPrimary.Content = L("استئناف إعادة المحاولة فقط", "Resume missing lines only");
        else
            ResumeTeamPrimary.SetResourceReference(ContentControl.ContentProperty, "UiResumeSavedSession");
        if (progress.Outcome is { } lines)
        {
            SavedScopeText.Visibility = Visibility.Visible;
            string categories = progress.Categories is not { } c ? "" : L(
                $"الحوار {c.DialogueAndSubtitles:N0} · القوائم {c.UiAndSettings:N0} · المهام والعناصر {c.LoreQuestsAndItems:N0} · عام {c.GeneralOther:N0}",
                $"Dialogue {c.DialogueAndSubtitles:N0} · Menus {c.UiAndSettings:N0} · Quests and items {c.LoreQuestsAndItems:N0} · General {c.GeneralOther:N0}");
            SavedScopeText.Text = L("الجلسة المحفوظة · ", "Saved session · ") + RunOutcome.Summary(lines, English) + "\n" + categories
                + "\n" + L("يحتفظ الاستئناف بالنصوص والدفعات المحددة. يمكن تغيير العمّال ووضع السرعة. تغيير الفئات يتطلب جلسة جديدة تستبدل موضع الاستئناف وتحفظ المسودات.",
                    "Resume keeps the saved lines and batches. Workers and speed can change. New categories require a new session, replacing the resume point and keeping drafts.");
            if (lines.Unresolved > lines.Retryable && progress.Completed == progress.Total && progress.Unknown == 0)
                SavedScopeText.Text += "\n" + L("راجع النصوص التي تغيّرت يدويًا أو تعذّر إرسالها بأمان في المحرّر.",
                    "Check changed or ineligible lines in the editor before starting another run.");
            if (lines.Retryable > 0)
            {
                RetryMissingBtn.Content = L($"إعادة محاولة النصوص المعلّقة ({lines.Retryable:N0})", $"Retry missing lines ({lines.Retryable:N0})");
                RetryMissingBtn.Visibility = Visibility.Visible;
            }
            if (lines.Translated > 0)
            {
                TeamPreviewBtn.Content = L("معاينة المسودات المحفوظة", "Preview saved drafts");
                TeamPreviewBtn.Visibility = Visibility.Visible;
            }
        }
        ResumeTeamPrimary.Visibility = canResume ? Visibility.Visible : Visibility.Collapsed;
        RefreshStartButton();
        StartTranslationPrimary.SetResourceReference(StyleProperty, canResume ? typeof(Button) : "PrimaryButtonStyle");
    }

    private static string SavedCount(TeamProgress status) => status.Outcome is { } lines
        ? $"{lines.Translated:N0} / {lines.Eligible:N0}" : status.Saved.ToString("N0");

    private static string IncompleteTitle(TeamProgress status)
    {
        if (status.Unknown > 0) return L("طلب منقطع · راجع التكلفة قبل الاستئناف", "Interrupted request · check usage before resuming");
        if (status.Completed < status.Total) return L("تشغيل محفوظ جاهز للاستئناف", "Saved run ready to resume");
        if (status.Outcome is { Unresolved: > 0 } lines)
            return L($"انتهت الدفعات · نصوص معلّقة ({lines.Unresolved:N0})", $"Batches finished · lines still pending ({lines.Unresolved:N0})");
        return L("راجع النطاق والنصوص المتجاوَزة", "Check the saved scope and skipped lines");
    }

    private static string FormatTeamStatus(TeamProgress value)
    {
        string summary = value.Outcome is { } lines ? RunOutcome.Summary(lines, StudioStrings.English)
            : L($"حُفظ {value.Saved:N0}", $"Saved {value.Saved:N0}");
        if (value.Activity?.Stage == "إعادة محاولة")
            summary = L($"إعادة محاولة {value.Activity.RowCount:N0} · ", $"Retrying {value.Activity.RowCount:N0} · ") + summary;
        else if (value.RetryingMissing) summary = L("إعادة المحاولة · ", "Retrying · ") + summary;
        if (value.Unknown > 0) return summary + " · " + IncompleteTitle(value);
        return value.PauseReason.Length == 0 ? summary : summary + " · " + StudioStrings.Diagnostic(value.PauseReason);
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
