using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private sealed record LiveSampleItem(string Section, string Source, string Target);

    private sealed class BotTermRow(string source, string target, string note, bool canMutate) : System.ComponentModel.INotifyPropertyChanged
    {
        private string target = target;
        private bool canMutate = canMutate;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public string Source { get; } = source;
        public string Target
        {
            get => target;
            set
            {
                string next = value ?? "";
                if (target == next) return;
                target = next;
                PropertyChanged?.Invoke(this, new(nameof(Target)));
            }
        }
        public string Note { get; } = note;
        public string OriginLabel => Note == "lore-bot" ? "[بوت الكشّاف]" : "[بوت المشهد]";

        public bool CanMutate
        {
            get => canMutate;
            set
            {
                if (canMutate == value) return;
                canMutate = value;
                PropertyChanged?.Invoke(this, new(nameof(CanMutate)));
            }
        }
    }

    private sealed record TokenChipItem(string Token, string Label, bool IsSatisfied);

    private sealed record NeighborRowItem(string Source, string TargetPreview, bool IsCurrent);

    private readonly ObservableCollection<LiveSampleItem> liveSamples = [];
    private readonly ObservableCollection<BotTermRow> botTermRows = [];
    private Dictionary<string, string> cachedManualGlossary = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, GlossaryUnitViolation> glossaryViolationsById = new(StringComparer.Ordinal);
    private GlossaryAuditReport? lastGlossaryAudit;
    private HashSet<string> botNoteUnitIds = new(StringComparer.Ordinal);
    private int botNoteValidSuggestionCount;
    private int botNoteTotalCount;
    private bool updatingInspector;
    private bool syncingEditorChips;
    private bool loadingLoreSettings;
    private bool loadingSharedMemoryPref;
    private bool loadingUpdatePref;
    private bool checkingUpdates;
    private ReleaseCheckResult? latestUpdateResult;
    private DispatcherTimer? inspectorDebounceTimer;

    private Brush ResBrush(string key) =>
        (Application.Current?.Resources[key] as Brush) ?? Brushes.Gray;

    private void InitializeStudioShell()
    {
        ThemeManager.AttachWindow(this);
        ThemeManager.ThemeChanged += OnStudioThemeChanged;
        Closed += (_, _) =>
        {
            inspectorDebounceTimer?.Stop();
            ThemeManager.ThemeChanged -= OnStudioThemeChanged;
        };
        LiveTranslationFeed.ItemsSource = liveSamples;
        BotTermsList.ItemsSource = botTermRows;
        UpdateThemeToggleVisual();
        UpdateAtlasMaximizedMargin();
        SyncSettingsProjectScope();
        UpdateBudgetCapBadge();
        UpdateBotAdvancedSummary();
        InitializeUpdateCheckerUi();
        _ = RefreshSharedMemoryBadgeAsync();
    }

    private void OnStudioThemeChanged(bool _)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnStudioThemeChanged(ThemeManager.IsDark));
            return;
        }
        UpdateThemeToggleVisual();
        RefreshScannedFiles();
        RefreshDirectInstallStatus();
        SchedulePreRunCostEstimate();
    }

    private void UpdateThemeToggleVisual()
    {
        if (ThemeToggleButton == null) return;
        bool isDark = ThemeManager.IsDark;
        if (ThemeToggleText != null)
            ThemeToggleText.Text = isDark ? "فاتح" : "داكن";
        if (ThemeSunIcon != null)
            ThemeSunIcon.Visibility = isDark ? Visibility.Visible : Visibility.Collapsed;
        if (ThemeMoonIcon != null)
            ThemeMoonIcon.Visibility = isDark ? Visibility.Collapsed : Visibility.Visible;
        ThemeToggleButton.ToolTip = isDark ? "التبديل إلى المظهر الفاتح" : "التبديل إلى المظهر الداكن";
    }

    private void ToggleThemeClick(object sender, RoutedEventArgs e)
    {
        ThemeManager.ToggleTheme();
    }

    private void NavLibraryClick(object sender, RoutedEventArgs e) => SelectStage(LibraryPage);
    private void NavFilesClick(object sender, RoutedEventArgs e) => SelectStage(FilesPage);
    private void NavTranslationClick(object sender, RoutedEventArgs e) => SelectStage(TranslationPage);
    private void NavEditorClick(object sender, RoutedEventArgs e) => SelectStage(EditorPage);
    private void NavPackagesClick(object sender, RoutedEventArgs e) => SelectStage(PackagesPage);
    private void NavSettingsClick(object sender, RoutedEventArgs e) => SelectStage(SettingsPage);

    private void SelectStage(TabItem page)
    {
        if (!page.IsEnabled)
        {
            SyncNavRailSelection();
            return;
        }
        Tabs.SelectedItem = page;
        SyncNavRailSelection();
    }

    private void SyncNavRailSelection()
    {
        if (!IsLoaded) return;
        if (Tabs.SelectedItem == null)
            Tabs.SelectedItem = LibraryPage;
        var current = Tabs.SelectedItem as TabItem;
        NavLibrary.IsChecked = current == LibraryPage;
        NavFiles.IsChecked = current == FilesPage;
        NavTranslation.IsChecked = current == TranslationPage;
        NavEditor.IsChecked = current == EditorPage;
        NavPackages.IsChecked = current == PackagesPage;
        NavSettings.IsChecked = current == SettingsPage;

        bool showHeader = projectPath != null;
        ProjectTitle.Visibility = showHeader ? Visibility.Collapsed : Visibility.Visible;
        ProjectCommandBar.Visibility = showHeader ? Visibility.Visible : Visibility.Collapsed;

        SyncSettingsProjectScope();
        UpdateHeaderPrimaryVisibility();
    }

    private void UpdateHeaderPrimaryVisibility()
    {
        if (Primary != null) Primary.Visibility = Visibility.Collapsed;
    }

    private void SyncSettingsProjectScope()
    {
        bool hasProject = projectPath != null;
        if (RoutingNoProjectNotice != null)
            RoutingNoProjectNotice.Visibility = hasProject ? Visibility.Collapsed : Visibility.Visible;
        if (ProjectRoutingAndStyleCard != null)
            ProjectRoutingAndStyleCard.IsEnabled = hasProject && work == null;
        if (EstimateResumeBtn != null) EstimateResumeBtn.IsEnabled = hasProject && work == null;
        if (EstimateScopeBtn != null) EstimateScopeBtn.IsEnabled = hasProject && work == null;
        if (ResumeSingleBatchBtn != null) ResumeSingleBatchBtn.IsEnabled = hasProject && work == null;
        if (SyncSharedMemoryBtn != null) SyncSharedMemoryBtn.IsEnabled = hasProject && work == null;
    }

    private void OpenConnectionSettings()
    {
        SelectStage(SettingsPage);
        SettingsTabApi.IsChecked = true;
    }

    private void OpenRoutingSettings()
    {
        SelectStage(SettingsPage);
        SettingsTabRouting.IsChecked = true;
    }

    private void OpenUsageSettings()
    {
        SelectStage(SettingsPage);
        SettingsTabUsage.IsChecked = true;
    }

    private void SettingsSubTabChanged(object sender, RoutedEventArgs e)
    {
        if (AppUpdatesSettingsCard == null) return;
        ConnectionPanel.Visibility = SettingsTabApi.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RoutingPanel.Visibility = SettingsTabRouting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UsageCostPanel.Visibility = SettingsTabUsage.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabUpdates.Visibility = ConnectionPanel.Visibility;
        SettingsScroll.ScrollToTop();
    }

    private void BotSubTabChanged(object sender, RoutedEventArgs e)
    {
        if (BotLiveSubPanel == null || BotLoreSubPanel == null || BotSectionsSubPanel == null) return;
        BotSetupRoom.Visibility = BotTabSetup.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LiveMonitorCard.Visibility = BotTabLive.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BotRoomScroll.ScrollToTop();
        BotLiveSubPanel.Visibility = BotTabLive.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        BotLoreSubPanel.Visibility = BotTabLore.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (BotTabLore.IsChecked == true)
            _ = ReloadLoreAndGlossariesAsync();
        else if (BotTabSetup.IsChecked == true)
            SchedulePreRunCostEstimate();

    }

    private void ShowBotSections(object sender, RoutedEventArgs e) => UpdateOverview(includeSections: true);

    private void ShowWorldBrief(object sender, RoutedEventArgs e)
    {
        BotTabLore.IsChecked = true;
        WorldBriefText.Focus();
    }

    private void OpenLoreSubTabClick(object sender, MouseButtonEventArgs e)
    {
        BotTabLore.IsChecked = true;
    }

    private async Task ReloadLoreAndGlossariesAsync()
    {
        if (projectPath is not { } path) return;
        try
        {
            var data = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                var projSettings = new ProjectSettings(store);
                var team = new TranslationTeam(store);
                string brief = team.Latest is { } plan ? team.WorldBrief(plan) : projSettings.WorldBrief;
                PlayerAddressMode playerAddress = projSettings.PlayerAddress;
                var botEntries = store.BotGlossaryEntries();
                var manual = store.Glossary().OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();
                return (Brief: brief, PlayerAddress: playerAddress, BotEntries: botEntries, Manual: manual);
            });
            if (!IsLoaded || projectPath != path) return;

            ApplyLoreAndGlossaryData(data.Brief, data.BotEntries, data.Manual, data.PlayerAddress);
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path) Status.Text = error.Message;
        }
    }

    private void ApplyLoreAndGlossaryData(string brief, IReadOnlyList<BotGlossaryEntry> botEntries,
        List<KeyValuePair<string, string>> manual, PlayerAddressMode? playerAddress = null)
    {
        string cleanBrief = brief ?? "";
        WorldBriefText.Text = cleanBrief;
        if (WorldBriefEmptyHint != null)
            WorldBriefEmptyHint.Visibility = string.IsNullOrWhiteSpace(cleanBrief) ? Visibility.Visible : Visibility.Collapsed;

        if (playerAddress is { } mode && PlayerAddressSelector != null)
        {
            loadingLoreSettings = true;
            try
            {
                PlayerAddressSelector.SelectedValue = mode switch
                {
                    PlayerAddressMode.Feminine => "feminine",
                    PlayerAddressMode.Neutral => "neutral",
                    _ => "masculine"
                };
            }
            finally { loadingLoreSettings = false; }
        }

        bool canMutate = work == null;
        WorldBriefText.IsEnabled = canMutate;
        if (SaveWorldBriefBtn != null) SaveWorldBriefBtn.IsEnabled = canMutate;
        if (PlayerAddressSelector != null) PlayerAddressSelector.IsEnabled = canMutate;

        botTermRows.Clear();
        foreach (var entry in botEntries)
            botTermRows.Add(new BotTermRow(entry.Source, entry.Target, entry.Note, canMutate));

        BotTermsEmptyText.Visibility = botTermRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearBotTermsBtn.IsEnabled = botTermRows.Count > 0 && canMutate;
        cachedManualGlossary = manual.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        Terms.ItemsSource = manual;
        if (Rows?.SelectedItem is Unit selectedRow)
            UpdateInspectorTokenAndLengthState(selectedRow, selectedRow.Source, selectedRow.Target, selectedRow.Warning);

        if (LoreBotBadge != null && work == null)
        {
            bool hasLore = !string.IsNullOrWhiteSpace(cleanBrief) || botTermRows.Count > 0;
            LoreBotBadge.Text = hasLore ? $"جاهز ({botTermRows.Count:N0} مصطلح)" : "في الانتظار";
            LoreBotBadge.SetResourceReference(TextBlock.ForegroundProperty, hasLore ? "SuccessFg" : "TextMuted");
            if (LoreBotDetail != null)
            {
                LoreBotDetail.Text = hasLore
                    ? (string.IsNullOrWhiteSpace(cleanBrief)
                        ? $"اكتشف البوت {botTermRows.Count:N0} مصطلحاً — انقر للمراجعة أو التثبيت"
                        : cleanBrief)
                    : "يبني بطاقة عالم اللعبة ويكتشف الأسماء والمصطلحات تلقائياً";
            }
        }
    }

    private void WorldBriefTextChanged(object sender, TextChangedEventArgs e)
    {
        if (WorldBriefEmptyHint != null && WorldBriefText != null)
            WorldBriefEmptyHint.Visibility = string.IsNullOrWhiteSpace(WorldBriefText.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlayerAddressChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || loadingLoreSettings || projectPath is not { } path || work != null) return;
        string tag = PlayerAddressSelector?.SelectedValue as string ?? "masculine";
        PlayerAddressMode mode = tag switch
        {
            "feminine" => PlayerAddressMode.Feminine,
            "neutral" => PlayerAddressMode.Neutral,
            _ => PlayerAddressMode.MasculineDefault
        };
        try
        {
            using var store = new ProjectStore(path);
            new ProjectSettings(store).PlayerAddress = mode;
            Status.Text = mode switch
            {
                PlayerAddressMode.Feminine => "حُفظ أسلوب مخاطبة اللاعب: مؤنث (أنتِ).",
                PlayerAddressMode.Neutral => "حُفظ أسلوب مخاطبة اللاعب: محايد / جمع.",
                _ => "حُفظ أسلوب مخاطبة اللاعب: مذكر افتراضي (أنتَ)."
            };
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void SaveWorldBriefClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        string brief = (WorldBriefText.Text ?? "").Trim();
        try
        {
            await Task.Run(() =>
            {
                string? latestRunId = null;
                using (var store = new ProjectStore(path))
                {
                    var projSettings = new ProjectSettings(store);
                    projSettings.WorldBrief = brief;
                    var team = new TranslationTeam(store);
                    if (team.Latest is { } latest && latest.Scope == projSettings.SourceScope)
                        latestRunId = latest.Id;
                }
                if (latestRunId != null)
                {
                    var csb = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    {
                        DataSource = Path.Combine(path, "project.db"),
                        Pooling = false,
                        DefaultTimeout = 5
                    };
                    using var conn = new Microsoft.Data.Sqlite.SqliteConnection(csb.ToString());
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA busy_timeout=5000; UPDATE team_runs SET world_brief=$brief WHERE id=$id";
                    cmd.Parameters.AddWithValue("$brief", brief);
                    cmd.Parameters.AddWithValue("$id", latestRunId);
                    cmd.ExecuteNonQuery();
                }
            });
            if (!IsLoaded || projectPath != path) return;
            await ReloadLoreAndGlossariesAsync();
            Status.Text = "حُفظت بطاقة عالم اللعبة.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void PromoteBotTermClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        var element = sender as FrameworkElement;
        var row = element?.DataContext as BotTermRow;
        string? termSource = row?.Source ?? element?.Tag as string;
        if (string.IsNullOrWhiteSpace(termSource)) return;
        string? targetOverride = row?.Target?.Trim();
        if (string.IsNullOrEmpty(targetOverride)) targetOverride = null;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.PromoteBotTerm(termSource, targetOverride);
            });
            InvalidateEditorCategoryCache();
            Status.Text = $"ثُبّت المصطلح «{termSource}» في معجمك اليدوي المعتمد.";
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void RemoveBotTermClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || sender is not Button { Tag: string termSource }) return;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.RemoveBotTerm(termSource);
            });
            Status.Text = $"حُذف المصطلح التلقائي «{termSource}».";
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void ClearBotGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || botTermRows.Count == 0) return;
        if (MessageBox.Show(this, "سيتم مسح المصطلحات المكتشفة تلقائياً فقط دون المساس بمعجمك اليدوي المعتمد. هل تريد المتابعة؟",
            "مسح المصطلحات التلقائية", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.ClearBotGlossary();
            });
            Status.Text = "مُسحت المصطلحات التلقائية.";
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void AppendLiveSample(string section, string? sampleSource, string? sampleTarget)
    {
        if (string.IsNullOrWhiteSpace(sampleSource) || string.IsNullOrWhiteSpace(sampleTarget)) return;
        string cleanSection = Path.GetFileName(section);
        if (string.IsNullOrWhiteSpace(cleanSection)) cleanSection = section;
        liveSamples.Insert(0, new LiveSampleItem(cleanSection, sampleSource.Trim(), sampleTarget.Trim()));
        while (liveSamples.Count > 24)
            liveSamples.RemoveAt(liveSamples.Count - 1);
        LiveSamplesEmptyText.Visibility = Visibility.Collapsed;
    }

    private void UnlimitedBudgetChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateBudgetCapBadge();
        PersistProfilesFile();
    }

    private void SaveBudgetSettingsClick(object sender, RoutedEventArgs e) => SaveBudgetSettings();

    private bool SaveBudgetSettings()
    {
        if (UnlimitedBudget.IsChecked != true)
        {
            if (!int.TryParse(CharacterBudget.Text, out int c) || c <= 0
                || !int.TryParse(RequestBudget.Text, out int r) || r <= 0)
            {
                Status.Text = "أدخل حدّاً موجباً للأحرف والطلبات أو فعّل خيار «بلا سقف».";
                return false;
            }
        }
        PersistProfilesFile();
        UpdateBudgetCapBadge();
        Status.Text = UnlimitedBudget.IsChecked == true
            ? "حُفظ إعداد الميزانية: بلا سقف."
            : $"حُفظ سقف الميزانية ({CharacterBudget.Text} حرف / {RequestBudget.Text} طلب).";
        return true;
    }

    private void UpdateBudgetCapBadge()
    {
        if (BudgetCapBadge == null || UnlimitedBudget == null) return;
        bool capped = UnlimitedBudget.IsChecked != true;
        BudgetCapBadge.Visibility = capped ? Visibility.Visible : Visibility.Collapsed;
        if (capped)
            BudgetCapBadge.Text = $"سقف نشط: {CharacterBudget.Text} حرف · {RequestBudget.Text} طلب";
        if (CharacterBudget != null) CharacterBudget.IsEnabled = capped;
        if (RequestBudget != null) RequestBudget.IsEnabled = capped;
    }

    // ==================== SPLIT STUDIO EDITOR INSPECTOR ====================

    private void InspectorSubTabChanged(object sender, RoutedEventArgs e)
    {
        if (InspectorPreviewSubPanel == null || InspectorContextSubPanel == null) return;
        InspectorPreviewSubPanel.Visibility = Visibility.Visible;
        if (SceneContextExpander != null)
            SceneContextExpander.IsExpanded = InspectorTabContext.IsChecked == true;
    }

    private bool editorRunLocked;
    private int editorDraftCount;

    private void UpdateEditorAttention()
    {
        if (BotNotesAuditBanner == null) return;
        Border? active = editorRunLocked ? EditorReadOnlyRunBanner : ReviewStatus switch
        {
            "glossary" when lastGlossaryAudit is { ViolatingUnitCount: > 0 } => GlossaryAuditBanner,
            "length" when lastQaReport is { LengthWarnings.Count: > 0 } => LengthAuditBanner,
            "bot-notes" when botNoteUnitIds.Count > 0 => BotNotesAuditBanner,
            _ when editorDraftCount > 0 => DraftsActionPanel,
            _ => null
        };
        foreach (var panel in new[] { EditorReadOnlyRunBanner, GlossaryAuditBanner, LengthAuditBanner, BotNotesAuditBanner, DraftsActionPanel })
            panel.Visibility = panel == active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EditorFilterChipClick(object sender, RoutedEventArgs e)
    {
        if (syncingEditorChips || sender is not RadioButton { Tag: string filterTag }) return;
        ReviewFilter.SelectedValue = filterTag;
    }

    private void SyncEditorFilterChips(string filter)
    {
        if (EditorChipAll == null) return;
        syncingEditorChips = true;
        try
        {
            EditorChipAll.IsChecked = filter == "";
            EditorChipPending.IsChecked = filter == "pending";
            EditorChipReview.IsChecked = filter is "review" or "translated";
            EditorChipIssues.IsChecked = filter is "issues" or "conflict";
            EditorChipApproved.IsChecked = filter == "approved";
            if (EditorChipGlossary != null)
                EditorChipGlossary.IsChecked = filter == "glossary";
            if (EditorChipLength != null)
                EditorChipLength.IsChecked = filter == "length";
            if (EditorChipBotNotes != null)
                EditorChipBotNotes.IsChecked = filter == "bot-notes";
            UpdateEditorAttention();
            UpdateLengthAuditBanner(filter);
            UpdateBotNotesAuditBanner(filter);
        }
        finally { syncingEditorChips = false; }
        UpdateEditorClearFiltersVisibility();
    }

    private async void RefreshEditorWhileRunningClick(object sender, RoutedEventArgs e) => await RefreshRows();

    private void SelectEditorRow(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        PopulateEditorInspector(Rows.SelectedItem as Unit);
    }

    private void PopulateEditorInspector(Unit? row)
    {
        inspectorDebounceTimer?.Stop();
        if (InspectorSourceText == null) return;
        DeskRowPosition.Text = row == null ? "" : $"{offset + Rows.SelectedIndex + 1:N0} / {lastEditorTotalCount:N0}";
        updatingInspector = true;
        try
        {
            if (row == null)
            {
                InspectorMetaText.Text = "اختر سطراً من الجدول لعرض سياقه وتحريره.";
                InspectorSourceText.Text = "";
                InspectorTargetBox.Text = "";
                InspectorTargetBox.IsEnabled = false;
                InspectorLengthText.Text = "";
                InspectorTokensContainer.Visibility = Visibility.Collapsed;
                if (InspectorGlossaryAlertBorder != null) InspectorGlossaryAlertBorder.Visibility = Visibility.Collapsed;
                if (InspectorLengthGuardPanel != null) InspectorLengthGuardPanel.Visibility = Visibility.Collapsed;
                InspectorWarningText.Visibility = Visibility.Collapsed;
                InspectorNeighborsList.ItemsSource = null;
                return;
            }

            InspectorTargetBox.IsEnabled = work == null;
            ContentCategory rowCat = ContentCategoryClassifier.ClassifyUnit(row, scannedEngine);
            string catLabel = ContentCategoryClassifier.GetShortArabicLabel(rowCat);
            ContentCategory selectedStage2 = ReadSelectedContentCategories();
            string excludedPart = selectedStage2 != ContentCategory.All
                && (rowCat & selectedStage2) == ContentCategory.None
                ? " · خارج فئات التعريب المختارة"
                : "";
            string contextPart = string.IsNullOrWhiteSpace(row.Context) ? "" : $" · {row.Context}";
            InspectorMetaText.Text = $"[{catLabel}] · {row.Path} · {row.Locator}{contextPart}{excludedPart}";
            InspectorSourceText.Text = row.Source;
            InspectorTargetBox.Text = row.Target;
            UpdateInspectorTokenAndLengthState(row, row.Source, row.Target, row.Warning, includeGlossary: true);

            var pageUnits = Rows.Items.OfType<Unit>().ToList();
            int idx = pageUnits.IndexOf(row);
            var neighbors = new List<NeighborRowItem>();
            if (idx >= 0)
            {
                int start = Math.Max(0, idx - 2);
                int end = Math.Min(pageUnits.Count - 1, idx + 2);
                for (int i = start; i <= end; i++)
                {
                    var u = pageUnits[i];
                    if (i != idx && !string.Equals(u.Path, row.Path, StringComparison.Ordinal)) continue;
                    bool isCurrent = i == idx;
                    string tgt = string.IsNullOrWhiteSpace(u.Target) ? "(بانتظار الترجمة)" : u.Target;
                    neighbors.Add(new NeighborRowItem(u.Source, tgt, isCurrent));
                }
            }
            InspectorNeighborsList.ItemsSource = neighbors;
        }
        finally
        {
            updatingInspector = false;
            RefreshEditorLivePreview();
        }
    }

    private void UpdateInspectorGlossaryAlert(string source, string target)
    {
        if (InspectorGlossaryAlertBorder == null) return;
        var glossaryViolations = GlossaryConsistencyChecker.CheckUnit(source, target, cachedManualGlossary, scannedEngine);
        if (glossaryViolations.Count == 0)
        {
            InspectorGlossaryAlertBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            InspectorGlossaryAlertText.Text = "مخالفة معجم يدوي: " + string.Join(" · ",
                glossaryViolations.Select(v => $"«{v.TermSource}» ← المطلوب «{v.ExpectedArabic}»"));
            InspectorGlossaryAlertBorder.Visibility = Visibility.Visible;
        }
    }

    private void RestartInspectorDebounce()
    {
        if (inspectorDebounceTimer == null)
        {
            inspectorDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            inspectorDebounceTimer.Tick += OnInspectorDebounceTick;
        }
        inspectorDebounceTimer.Stop();
        inspectorDebounceTimer.Start();
    }

    private void OnInspectorDebounceTick(object? sender, EventArgs e)
    {
        inspectorDebounceTimer?.Stop();
        if (!IsLoaded) return;
        if (Rows?.SelectedItem is Unit row)
            UpdateInspectorGlossaryAlert(row.Source, row.Target);
        RefreshEditorLivePreview();
    }

    private void FlushInspectorDebounce(bool runUpdates = true)
    {
        inspectorDebounceTimer?.Stop();
        if (!runUpdates || !IsLoaded) return;
        if (Rows?.SelectedItem is Unit row)
            UpdateInspectorGlossaryAlert(row.Source, row.Target);
        else if (InspectorGlossaryAlertBorder != null)
            InspectorGlossaryAlertBorder.Visibility = Visibility.Collapsed;
        RefreshEditorLivePreview();
    }

    private void UpdateInspectorTokenAndLengthState(Unit? row, string source, string target, string savedWarning, bool includeGlossary = true)
    {
        var lengthEval = UiLengthGuard.Evaluate(source, target, row?.Context, row?.Locator, scannedEngine);
        InspectorLengthText.Text = lengthEval.Severity != UiLengthSeverity.NotApplicable && lengthEval.RecommendedMaxLength > 0
            ? $"{lengthEval.VisibleTargetLength:N0} / {lengthEval.VisibleSourceLength:N0} حرف (UI ≤{lengthEval.RecommendedMaxLength:N0})"
            : $"{target.Length:N0} / {source.Length:N0} حرف";

        if (InspectorLengthGuardPanel != null)
        {
            if (lengthEval.Severity == UiLengthSeverity.NotApplicable || string.IsNullOrWhiteSpace(target))
            {
                InspectorLengthGuardPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                InspectorLengthGuardPanel.Visibility = Visibility.Visible;
                InspectorLengthBar.Value = lengthEval.FillPercent;
                InspectorLengthGuardStatusText.Text = lengthEval.Summary;
                InspectorLengthGuardBudgetText.Text = $"{lengthEval.VisibleTargetLength:N0} / ≤{lengthEval.RecommendedMaxLength:N0}";

                string fgKey = lengthEval.Severity switch
                {
                    UiLengthSeverity.Overflow => "DangerFg",
                    UiLengthSeverity.Warning => "WarningFg",
                    _ => "SuccessFg"
                };
                string bgKey = lengthEval.Severity switch
                {
                    UiLengthSeverity.Overflow => "DangerBg",
                    UiLengthSeverity.Warning => "WarningBg",
                    _ => "BgSubtle"
                };
                string borderKey = lengthEval.Severity switch
                {
                    UiLengthSeverity.Overflow => "DangerFg",
                    UiLengthSeverity.Warning => "WarningFg",
                    _ => "BorderSubtle"
                };
                InspectorLengthGuardPanel.SetResourceReference(Border.BackgroundProperty, bgKey);
                InspectorLengthGuardPanel.SetResourceReference(Border.BorderBrushProperty, borderKey);
                InspectorLengthGuardStatusText.SetResourceReference(TextBlock.ForegroundProperty, fgKey);
                InspectorLengthBar.SetResourceReference(ProgressBar.ForegroundProperty, fgKey);
            }
        }

        if (includeGlossary)
            UpdateInspectorGlossaryAlert(source, target);

        string liveValidation = Tokens.Validate(source, target, scannedEngine);
        var inspections = Tokens.Inspect(source, target, scannedEngine);
        if (inspections.Count == 0)
        {
            InspectorTokensContainer.Visibility = Visibility.Collapsed;
            InspectorTokensList.ItemsSource = null;
        }
        else
        {
            InspectorTokensContainer.Visibility = Visibility.Visible;
            var chips = inspections.Select(t =>
            {
                string countBadge = t.ExpectedCount > 1 ? $" ({t.PresentCount}/{t.ExpectedCount})" : (t.IsSatisfied ? " ✓" : "");
                return new TokenChipItem(t.Token, t.Token + countBadge, t.IsSatisfied);
            }).ToList();
            InspectorTokensList.ItemsSource = chips;

            bool allOk = liveValidation.Length == 0;
            InspectorTokenStatusText.Text = allOk ? "✓ الرموز سليمة" : liveValidation;
            InspectorTokenStatusText.SetResourceReference(TextBlock.ForegroundProperty, allOk ? "SuccessFg" : "WarningFg");
        }

        string effectiveWarning = liveValidation;
        if (effectiveWarning.Length == 0 && !string.IsNullOrWhiteSpace(savedWarning))
            effectiveWarning = savedWarning;

        InspectorWarningText.Text = effectiveWarning;
        InspectorWarningText.Visibility = effectiveWarning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InspectorTargetChanged(object sender, TextChangedEventArgs e)
    {
        if (updatingInspector || Rows.SelectedItem is not Unit row) return;
        row.Target = InspectorTargetBox.Text;
        UpdateInspectorTokenAndLengthState(row, row.Source, row.Target, row.Warning, includeGlossary: false);
        RestartInspectorDebounce();
    }

    private void InspectorTargetLostFocus(object sender, RoutedEventArgs e)
    {
        bool hadPending = inspectorDebounceTimer?.IsEnabled == true;
        inspectorDebounceTimer?.Stop();
        if (work == null && Rows.SelectedItem is Unit row && savedTargets.GetValueOrDefault(row.Id) != row.Target)
        {
            if (SaveEdits(commit: false))
            {
                Status.Text = "حُفظ التعديل تلقائياً.";
                PopulateEditorInspector(row);
                UpdateOverview();
                return;
            }
        }
        if (hadPending && IsLoaded)
        {
            if (Rows?.SelectedItem is Unit current)
                UpdateInspectorGlossaryAlert(current.Source, current.Target);
            RefreshEditorLivePreview();
        }
    }

    private void InsertTokenChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string token }) InsertProtectedToken(token);
    }

    private void InsertProtectedToken(string token)
    {
        if (work != null || Rows.SelectedItem is not Unit) return;
        int start = InspectorTargetBox.SelectionStart;
        InspectorTargetBox.SelectedText = token;
        InspectorTargetBox.Select(start + token.Length, 0);
        InspectorTargetBox.Focus();
    }

    private void ApproveAndAdvanceClick(object sender, RoutedEventArgs e) => ApproveSelectedAndAdvance();

    private void InspectorTargetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ApproveSelectedAndAdvance();
        }
    }

    private void ApproveSelectedAndAdvance()
    {
        if (work != null || !Rows.IsEnabled || projectPath == null || Rows.SelectedItem is not Unit current) return;
        var selectedSet = Rows.SelectedItems.OfType<Unit>().ToHashSet();
        if (selectedSet.Count == 0) selectedSet.Add(current);
        if (!SaveEdits(approveUnits: selectedSet)) return;

        Status.Text = $"اعتُمد النص ({selectedSet.Count}).";
        UpdateOverview();

        var items = Rows.Items.OfType<Unit>().ToList();
        int idx = items.IndexOf(current);
        for (int i = idx + 1; i < items.Count; i++)
        {
            if (items[i].Status != "approved")
            {
                Rows.SelectedItem = items[i];
                Rows.ScrollIntoView(items[i]);
                return;
            }
        }
        PopulateEditorInspector(current);
    }

    private async void QuickPinGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        string src = (QuickTermSource.Text ?? "").Trim();
        string tgt = (QuickTermTarget.Text ?? "").Trim();
        if (src.Length == 0 || tgt.Length == 0)
        {
            Status.Text = "أدخل المصطلح الأصلي وترجمته العربية أولاً.";
            return;
        }
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.Glossary(src, tgt);
            });
            QuickTermSource.Clear();
            QuickTermTarget.Clear();
            Status.Text = $"ثُبّت المصطلح «{src} ← {tgt}» في المعجم.";
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private TabItem? lastNonSettingsStage;

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Control && key is >= Key.D0 and <= Key.D4)
        {
            (TabItem Page, RadioButton Button)[] stages =
                [(LibraryPage, NavLibrary), (FilesPage, NavFiles), (TranslationPage, NavTranslation),
                 (EditorPage, NavEditor), (PackagesPage, NavPackages)];
            var stage = stages[key - Key.D0];
            e.Handled = true;
            if (Tabs.IsEnabled && stage.Button.IsEnabled) SelectStage(stage.Page);
            return;
        }
        if (modifiers == ModifierKeys.Control && key == Key.OemComma)
        {
            e.Handled = true;
            if (!Tabs.IsEnabled || !NavSettings.IsEnabled) return;
            if (Tabs.SelectedItem == SettingsPage)
                SelectStage(lastNonSettingsStage is { IsEnabled: true } prev ? prev : LibraryPage);
            else
            {
                lastNonSettingsStage = Tabs.SelectedItem as TabItem;
                SelectStage(SettingsPage);
            }
            return;
        }
        if (modifiers == ModifierKeys.None && key == Key.Escape && Tabs.SelectedItem == SettingsPage)
        {
            if (InputManager.Current.IsInMenuMode || HasOpenOverlay(AtlasHeader) || HasOpenOverlay(Tabs)) return;
            e.Handled = true;
            SelectStage(lastNonSettingsStage is { IsEnabled: true } prev ? prev : LibraryPage);
            return;
        }
        if (Tabs.SelectedItem != EditorPage) return;
        if (modifiers == ModifierKeys.Control && key == Key.F)
        {
            e.Handled = true;
            Search.Focus();
            Search.SelectAll();
        }
        else if (Rows.IsKeyboardFocusWithin && modifiers == ModifierKeys.None && key is Key.Enter or Key.F2)
        {
            e.Handled = InspectorTargetBox.Focus();
        }
        else if (InspectorTargetBox.IsKeyboardFocused)
        {
            if (modifiers == ModifierKeys.Control && key == Key.Enter)
            {
                e.Handled = true;
                ApproveSelectedAndAdvance();
            }
            else if (modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
            {
                e.Handled = true;
                StepInspectorRow(key == Key.Up ? -1 : 1);
            }
            else if (modifiers == ModifierKeys.Alt && key is >= Key.D1 and <= Key.D9)
            {
                int index = key - Key.D1;
                e.Handled = true;
                if (index < InspectorTokensList.Items.Count && InspectorTokensList.Items[index] is TokenChipItem chip)
                    InsertProtectedToken(chip.Token);
            }
            else if (modifiers == ModifierKeys.None && key == Key.Escape)
            {
                e.Handled = true;
                if (FocusWriting.IsChecked == true)
                {
                    FocusWriting.IsChecked = false;
                    ToggleWritingFocus(sender, e);
                }
                Rows.Focus();
            }
        }
    }

    private async void StepInspectorRow(int step)
    {
        if (!Rows.IsEnabled || Rows.SelectedIndex < 0 || !SaveEdits(commit: false)) return;
        int index = Rows.SelectedIndex + step;
        if (index < 0 || index >= Rows.Items.Count)
        {
            if (step < 0 ? !EditorPrevBtn.IsEnabled : !EditorNextBtn.IsEnabled) return;
            offset = Math.Max(0, offset + step * 100);
            int request = editorRequest + 1;
            await RefreshRows(rememberView: true, useCategoryCache: true);
            if (editorRequest != request || Rows.Items.Count == 0 || Tabs.SelectedItem != EditorPage) return;
            index = step < 0 ? Rows.Items.Count - 1 : 0;
        }
        Rows.SelectedIndex = index;
        Rows.ScrollIntoView(Rows.SelectedItem);
        InspectorTargetBox.Focus();
    }

    // ==================== LIBRARY RECENT CARDS ====================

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
        Status.Text = "أُزيل المشروع من القائمة الأخيرة.";
    }

    // ==================== SHARED TRANSLATION MEMORY ====================

    private async void OpenChatBridgeClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || !SaveEdits()) return;
        string mode = TranslationMode?.SelectedValue as string ?? "all-pending";
        ChatBridgeUnitFilter initialFilter = mode == "review-drafts"
            ? ChatBridgeUnitFilter.DraftsForReview
            : ChatBridgeUnitFilter.PendingOnly;

        PreRunEstimateScope scope = mode == "editor-scope"
            ? PreRunEstimateScope.ExplicitUnits
            : PreRunEstimateScope.AllPending;
        IReadOnlyList<Unit>? explicitUnits = null;
        if (scope == PreRunEstimateScope.ExplicitUnits)
        {
            string search = Search.Text, filter = ReviewStatus;
            ContentCategory editorCat = ReadEditorCategoryFilter();
            HashSet<string>? editorIds = CaptureEditorUnitIdFilter(filter);
            try
            {
                explicitUnits = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    string engine = new ProjectSettings(project).ScannedEngine;
                    return (IReadOnlyList<Unit>)project.FilteredUnits(search, filter, editorIds, editorCat, engine, offset: 0, limit: -1);
                });
            }
            catch (Exception error) { Status.Text = error.Message; return; }
        }

        if (!IsLoaded || projectPath != path || work != null) return;
        var dialog = new ChatBridgeWindow(path, scannedEngine, scope, explicitUnits, initialFilter) { Owner = this };
        dialog.ShowDialog();

        if (dialog.TotalSavedCount > 0)
        {
            if (dialog.AllNewlyApprovedPairs.Count > 0)
                RecordApprovedInSharedMemoryBackground(dialog.AllNewlyApprovedPairs, scannedEngine);
            InvalidateEditorCategoryCache();
            RefreshContentCategoriesAsync();
            UpdateOverview();
            _ = RefreshRows();
            SchedulePreRunCostEstimate();
            Status.Text = $"تم حفظ {dialog.TotalSavedCount:N0} ترجمة عبر جسر النسخ واللصق.";
        }
    }

    private async Task RefreshSharedMemoryBadgeAsync()
    {
        try
        {
            var stats = await Task.Run(() =>
            {
                using var tm = SharedTranslationMemory.OpenDefault();
                return tm.GetStats();
            });
            if (!IsLoaded) return;
            if (SharedMemoryBadge != null)
            {
                SharedMemoryBadge.Text = stats.TotalEntries > 0
                    ? $"الذاكرة المشتركة: {stats.TotalEntries:N0} نص جاهز"
                    : "الذاكرة المشتركة: فارغة بعد";
                SharedMemoryBadge.Visibility = Visibility.Visible;
            }
            if (SharedMemorySettingsStats != null)
            {
                SharedMemorySettingsStats.Text = $"المحفوظ حالياً: {stats.TotalEntries:N0} نص معتمد · إجمالي الاستخدام: {stats.TotalReuses:N0} مرة";
            }
        }
        catch { }
    }

    private void UseSharedMemoryPrefillChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || loadingSharedMemoryPref) return;
        UpdateBotAdvancedSummary();
        SchedulePreRunCostEstimate();
        if (projectPath is not { } path) return;
        bool enabled = UseSharedMemoryPrefill?.IsChecked == true;
        try
        {
            using var store = new ProjectStore(path);
            new ProjectSettings(store).UseSharedMemoryPrefill = enabled;
        }
        catch { }
    }

    private void RecordApprovedInSharedMemoryBackground(IReadOnlyList<(string Source, string Target)> pairs, string engine)
    {
        if (pairs.Count == 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                using var tm = SharedTranslationMemory.OpenDefault();
                int recorded = tm.RecordApproved(pairs, engine);
                if (recorded > 0)
                    Dispatcher.BeginInvoke(() => _ = RefreshSharedMemoryBadgeAsync());
            }
            catch { }
        });
    }

    private void SyncProjectApprovedToSharedMemoryBackground(string path)
    {
        _ = Task.Run(() =>
        {
            try
            {
                using var store = new ProjectStore(path);
                using var tm = SharedTranslationMemory.OpenDefault();
                int recorded = tm.SyncApprovedFromProject(store);
                if (recorded > 0)
                    Dispatcher.BeginInvoke(() => _ = RefreshSharedMemoryBadgeAsync());
            }
            catch { }
        });
    }

    private async void SyncSharedMemoryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        try
        {
            int count = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                using var tm = SharedTranslationMemory.OpenDefault();
                return tm.SyncApprovedFromProject(store);
            });
            Status.Text = count == 0
                ? "لا توجد نصوص معتمدة قابلة للمزامنة في المشروع الحالي."
                : $"تمت مزامنة {count:N0} ترجمة معتمدة إلى الذاكرة المشتركة.";
            await RefreshSharedMemoryBadgeAsync();
            SchedulePreRunCostEstimate();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void ClearSharedMemoryClick(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        if (MessageBox.Show(this,
            "سيتم مسح جميع النصوص المحفوظة في الذاكرة المشتركة عابرة للمشاريع دون المساس بمشاريعك الحالية. هل تريد المتابعة؟",
            "مسح الذاكرة المشتركة", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            await Task.Run(() =>
            {
                using var tm = SharedTranslationMemory.OpenDefault();
                tm.Clear();
            });
            Status.Text = "مُسحت الذاكرة المشتركة بنجاح.";
            await RefreshSharedMemoryBadgeAsync();
            SchedulePreRunCostEstimate();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    // ==================== GLOSSARY CONSISTENCY CHECK ====================

    private void ResetGlossaryAuditState()
    {
        lastGlossaryAudit = null;
        glossaryViolationsById.Clear();
        InvalidateEditorCategoryCache();
        if (BotGlossaryAuditBanner != null) BotGlossaryAuditBanner.Visibility = Visibility.Collapsed;
        UpdateEditorAttention();
        if (EditorChipGlossary != null)
        {
            EditorChipGlossary.Visibility = Visibility.Collapsed;
            EditorChipGlossary.Content = "مخالفات المعجم";
        }
        if (ReviewStatus == "glossary" && ReviewFilter != null)
            ReviewFilter.SelectedValue = "";
    }

    private async void RunGlossaryAuditClick(object sender, RoutedEventArgs e)
    {
        bool autoFilterInEditor = Tabs.SelectedItem == EditorPage;
        await RunGlossaryAuditCoreAsync(autoFilterInEditor);
    }

    private async Task RunGlossaryAuditCoreAsync(bool autoFilterInEditor = false)
    {
        if (work != null || projectPath is not { } path || !SaveEdits()) return;
        try
        {
            Status.Text = "جارٍ فحص اتّساق السطور المترجمة مع المعجم اليدوي…";
            var report = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return GlossaryConsistencyChecker.AuditProject(store);
            });
            if (!IsLoaded || projectPath != path) return;

            ApplyGlossaryAuditReport(report);
            if (report.ManualTermCount == 0)
            {
                Status.Text = "المعجم اليدوي فارغ — أضف أو ثبّت مصطلحات أولاً ثم أعد الفحص.";
                return;
            }
            if (report.ViolatingUnitCount == 0)
            {
                Status.Text = $"✓ ممتاز! جميع السطور المفحوصة ({report.ScannedUnits:N0} سطر) متّسقة مع المعجم اليدوي ({report.ManualTermCount:N0} مصطلح).";
                if (ReviewStatus == "glossary")
                {
                    ReviewFilter.SelectedValue = "";
                    offset = 0;
                    await RefreshRows();
                }
                return;
            }

            Status.Text = $"عُثر على {report.ViolatingUnitCount:N0} سطر يخالف المعجم اليدوي ({report.TotalTermViolations:N0} مخالفة).";
            if (autoFilterInEditor || ReviewStatus == "glossary")
            {
                ReviewFilter.SelectedValue = "glossary";
                offset = 0;
                await RefreshRows();
            }
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void ApplyGlossaryAuditReport(GlossaryAuditReport report)
    {
        lastGlossaryAudit = report;
        glossaryViolationsById = report.Items.ToDictionary(item => item.Unit.Id, StringComparer.Ordinal);
        InvalidateEditorCategoryCache();

        bool hasViolations = report.ViolatingUnitCount > 0;
        string title = $"عُثر على {report.ViolatingUnitCount:N0} سطر يخالف المعجم اليدوي ({report.TotalTermViolations:N0} مخالفة)";
        string exactPart = report.ExactFixableCount > 0
            ? $" · يمكن تحديث {report.ExactFixableCount:N0} سطر متطابق 100% فوراً"
            : "";
        string detail = $"فُحص {report.ScannedUnits:N0} سطر مترجم مقابل {report.ManualTermCount:N0} مصطلحاً معتمداً{exactPart}.";

        if (BotGlossaryAuditBanner != null)
        {
            BotGlossaryAuditBanner.Visibility = hasViolations ? Visibility.Visible : Visibility.Collapsed;
            BotGlossaryAuditTitle.Text = title;
            BotGlossaryAuditDetail.Text = detail;
            BotGlossaryExactFixBtn.Visibility = report.ExactFixableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            BotGlossaryExactFixBtn.Content = $"تحديث المطابقات التامة ({report.ExactFixableCount:N0})";
        }

        if (GlossaryAuditBanner != null)
        {
            GlossaryAuditBannerTitle.Text = title;
            GlossaryAuditBannerDetail.Text = detail;
            EditorGlossaryExactFixBtn.Visibility = report.ExactFixableCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            EditorGlossaryExactFixBtn.Content = $"تحديث المطابقات التامة ({report.ExactFixableCount:N0})";
            UpdateEditorAttention();
        }

        if (EditorChipGlossary != null)
        {
            EditorChipGlossary.Visibility = hasViolations ? Visibility.Visible : Visibility.Collapsed;
            EditorChipGlossary.Content = hasViolations ? $"مخالفات المعجم ({report.ViolatingUnitCount:N0})" : "مخالفات المعجم";
        }
    }

    private async void FilterGlossaryViolationsClick(object sender, RoutedEventArgs e)
    {
        if (lastGlossaryAudit is not { ViolatingUnitCount: > 0 }) return;
        SelectStage(EditorPage);
        Search.Clear();
        offset = 0;
        ReviewFilter.SelectedValue = "glossary";
        await RefreshRows();
    }

    private void DismissBotGlossaryBannerClick(object sender, RoutedEventArgs e)
    {
        if (BotGlossaryAuditBanner != null)
            BotGlossaryAuditBanner.Visibility = Visibility.Collapsed;
    }

    private async void ExitGlossaryFilterClick(object sender, RoutedEventArgs e)
    {
        offset = 0;
        ReviewFilter.SelectedValue = "";
        await RefreshRows();
    }

    private async void ApplyExactGlossaryFixesClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || lastGlossaryAudit is not { ExactFixableCount: > 0 } audit || !SaveEdits()) return;
        try
        {
            int fixedCount = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return GlossaryConsistencyChecker.ApplyExactTermFixes(store, audit.Items);
            });
            if (!IsLoaded || projectPath != path) return;
            if (fixedCount > 0)
            {
                InvalidateEditorCategoryCache();
                SyncProjectApprovedToSharedMemoryBackground(path);
            }
            Status.Text = fixedCount == 0
                ? "لم تتبقَ مطابقات تامة للتحديث."
                : $"تم تحديث {fixedCount:N0} سطر متطابق 100% وفق المعجم اليدوي.";
            await RunGlossaryAuditCoreAsync(autoFilterInEditor: ReviewStatus == "glossary");
            await RefreshRows();
            UpdateOverview();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    // ==================== QUIET GITHUB RELEASES UPDATE CHECKER ====================

    private void InitializeUpdateCheckerUi()
    {
        var current = AppUpdateChecker.GetCurrentVersion();
        if (AppCurrentVersionText != null)
            AppCurrentVersionText.Text = current.ToTagString();

        bool enabled = AppUpdateChecker.ReadAutoCheckEnabled();
        loadingUpdatePref = true;
        try
        {
            if (AutoCheckUpdatesCheckBox != null)
                AutoCheckUpdatesCheckBox.IsChecked = enabled;
        }
        finally { loadingUpdatePref = false; }

        if (UpdateCheckStatusText != null)
        {
            UpdateCheckStatusText.Text = enabled
                ? $"الإصدار الحالي {current.ToTagString()} — سيتحقّق البرنامج بهدوء عند التشغيل."
                : $"التحقق التلقائي متوقف — يمكنك التحقق يدوياً في أي وقت (الإصدار الحالي {current.ToTagString()}).";
        }
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        if (!AppUpdateChecker.ReadAutoCheckEnabled()) return;
        await CheckForUpdatesCoreAsync(manual: false, recoveryLifetime.Token);
    }

    private void AutoCheckUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || loadingUpdatePref) return;
        bool enabled = AutoCheckUpdatesCheckBox?.IsChecked == true;
        try { AppUpdateChecker.WriteAutoCheckEnabled(enabled); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        if (!enabled)
        {
            if (UpdateAvailableBadge != null) UpdateAvailableBadge.Visibility = Visibility.Collapsed;
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = "أُوقف التحقق التلقائي من التحديثات — يمكنك التحقق يدوياً في أي وقت.";
        }
        else
        {
            if (UpdateCheckStatusText != null)
                UpdateCheckStatusText.Text = "فُعّل التحقق الهادئ من التحديثات عند التشغيل.";
            if (latestUpdateResult?.IsUpdateAvailable == true && UpdateAvailableBadge != null)
                UpdateAvailableBadge.Visibility = Visibility.Visible;
        }
    }

    private async void CheckUpdatesNowClick(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesCoreAsync(manual: true, recoveryLifetime.Token);
    }

    private async Task CheckForUpdatesCoreAsync(bool manual, CancellationToken cancellation)
    {
        if (checkingUpdates) return;
        checkingUpdates = true;
        if (manual)
        {
            if (CheckUpdatesNowButton != null) CheckUpdatesNowButton.IsEnabled = false;
            if (UpdateCheckStatusText != null) UpdateCheckStatusText.Text = "جارٍ التحقق من أحدث إصدار رسمي على GitHub…";
        }

        try
        {
            var result = await AppUpdateChecker.CheckForUpdatesAsync(cancellation: cancellation);
            if (!IsLoaded || cancellation.IsCancellationRequested) return;

            latestUpdateResult = result;
            ApplySelfUpdateUi();
            if (result.IsUpdateAvailable)
            {
                string tag = result.LatestVersion!.Value.ToTagString();
                UpdateAtlasBadge(tag);
                if (UpdateAvailableBadge != null)
                {
                    UpdateAvailableBadge.ToolTip = $"يتوفر إصدار رسمي أحدث ({tag}) — اضغط لفتح إعدادات التحديث (تحديث تلقائي موثّق أو صفحة GitHub)";
                    UpdateAvailableBadge.Visibility = Visibility.Visible;
                }
                if (UpdateCheckStatusText != null)
                    UpdateCheckStatusText.Text = $"يتوفر إصدار رسمي أحدث: {tag} (الإصدار الحالي: {result.CurrentVersion.ToTagString()}).";
                if (OpenUpdateReleaseButton != null)
                    OpenUpdateReleaseButton.Visibility = Visibility.Visible;
                if (manual)
                    Status.Text = $"يتوفر إصدار رسمي أحدث من Locara ({tag}).";
            }
            else if (result.Status == ReleaseCheckStatus.UpToDate)
            {
                if (UpdateAvailableBadge != null) UpdateAvailableBadge.Visibility = Visibility.Collapsed;
                if (OpenUpdateReleaseButton != null) OpenUpdateReleaseButton.Visibility = Visibility.Collapsed;
                if (UpdateCheckStatusText != null)
                    UpdateCheckStatusText.Text = $"أنت تستخدم أحدث إصدار رسمي ({result.CurrentVersion.ToTagString()}).";
                if (manual)
                    Status.Text = $"Locara محدّث إلى أحدث إصدار ({result.CurrentVersion.ToTagString()}).";
            }
            else if (manual)
            {
                if (UpdateCheckStatusText != null)
                    UpdateCheckStatusText.Text = "تعذّر الوصول إلى GitHub Releases حالياً — تحقق من الاتصال أو حاول لاحقاً.";
                Status.Text = "تعذّر التحقق من التحديثات حالياً.";
            }
        }
        finally
        {
            checkingUpdates = false;
            if (manual && IsLoaded && CheckUpdatesNowButton != null)
                CheckUpdatesNowButton.IsEnabled = true;
        }
    }

    private void OpenAvailableUpdateClick(object sender, RoutedEventArgs e)
    {
        Uri? url = latestUpdateResult?.ReleaseUrl;
        if (!AppUpdateChecker.IsTrustedReleaseUrl(url))
            url = AppUpdateChecker.OfficialReleasesPageUri;
        try
        {
            Process.Start(new ProcessStartInfo(url!.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            Status.Text = error.Message;
        }
    }

    private async void RetranslateGlossaryViolationsClick(object sender, RoutedEventArgs e)
    {
        if (work != null || lastGlossaryAudit is not { ViolatingUnitCount: > 0 } audit) return;
        var violatingUnits = audit.Items.Select(i => i.Unit).ToList();
        await StartTargetedGlossaryReviewAsync(violatingUnits);
    }

    // ==================== ACTIONABLE BOT AUDITOR NOTES ====================

    private void ResetBotNotesState()
    {
        botNoteUnitIds = new HashSet<string>(StringComparer.Ordinal);
        botNoteValidSuggestionCount = 0;
        botNoteTotalCount = 0;
        InvalidateEditorCategoryCache();
        UpdateEditorAttention();
        if (EditorChipBotNotes != null)
        {
            EditorChipBotNotes.Visibility = Visibility.Collapsed;
            EditorChipBotNotes.Content = "ملاحظات المدقق";
        }
        if (ReviewStatus == "bot-notes" && ReviewFilter != null)
            ReviewFilter.SelectedValue = "";
    }

    private void ApplyBotNotesState(HashSet<string> flaggedUnitIds, int validSuggestionCount, int totalNotesCount)
    {
        bool idsChanged = !botNoteUnitIds.SetEquals(flaggedUnitIds);
        botNoteUnitIds = new HashSet<string>(flaggedUnitIds, StringComparer.Ordinal);
        botNoteValidSuggestionCount = Math.Max(0, validSuggestionCount);
        botNoteTotalCount = Math.Max(totalNotesCount, botNoteUnitIds.Count);
        if (idsChanged)
            InvalidateEditorCategoryCache();

        if (EditorChipBotNotes != null)
        {
            bool hasNotes = botNoteUnitIds.Count > 0;
            EditorChipBotNotes.Visibility = hasNotes ? Visibility.Visible : Visibility.Collapsed;
            EditorChipBotNotes.Content = hasNotes ? $"ملاحظات المدقق ({botNoteUnitIds.Count:N0})" : "ملاحظات المدقق";
        }
        UpdateBotNotesAuditBanner();
    }

    private void UpdateBotNotesAuditBanner(string? currentFilter = null)
    {
        if (BotNotesAuditBanner == null) return;
        string filter = currentFilter ?? ReviewStatus;
        if (filter != "bot-notes" || botNoteUnitIds.Count == 0)
        {
            UpdateEditorAttention();
            return;
        }

        BotNotesAuditBannerTitle.Text = $"ملاحظات المدقق: {botNoteUnitIds.Count:N0} سطر بحاجة إلى مراجعة";
        BotNotesAuditBannerDetail.Text = botNoteValidSuggestionCount > 0
            ? $"يوجد {botNoteValidSuggestionCount:N0} مقترح جاهز من البوت المدقق — يمكنك تطبيق السليم منها فوراً أو إعادة محاولة هذه الأسطر بالبوت."
            : "راجع هذه الأسطر يدوياً في المحرّر أو أعد محاولتها بالبوت فقط.";

        if (EditorApplyBotNotesBtn != null)
        {
            EditorApplyBotNotesBtn.Visibility = botNoteValidSuggestionCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            EditorApplyBotNotesBtn.Content = $"تطبيق مقترحات المدقق السليمة ({botNoteValidSuggestionCount:N0})";
            EditorApplyBotNotesBtn.IsEnabled = work == null;
        }
        if (EditorRetryBotNotesBtn != null)
            EditorRetryBotNotesBtn.IsEnabled = work == null;
        UpdateEditorAttention();
    }

    private async void ApplyValidBotNoteSuggestionsClick(object sender, RoutedEventArgs e) =>
        await ApplyValidBotNoteSuggestionsCoreAsync();

    private async Task ApplyValidBotNoteSuggestionsCoreAsync()
    {
        if (work != null || projectPath is not { } path || !SaveEdits()) return;
        bool approve = AutoApproveReviewed?.IsChecked == true;
        try
        {
            var outcome = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                var team = new TranslationTeam(store);
                int applied = team.ApplyValidNoteSuggestions(approve: approve);
                var latest = team.Latest;
                var remainingIds = latest == null ? new HashSet<string>(StringComparer.Ordinal) : team.ReadFlaggedNoteUnitIds(latest);
                var remainingNotes = latest == null ? Array.Empty<TeamNote>() : team.Notes(latest);
                int remainingValid = remainingNotes.Count(n => !string.IsNullOrWhiteSpace(n.Id) && !string.IsNullOrWhiteSpace(n.Suggestion));
                return (Applied: applied, RemainingIds: remainingIds, RemainingValid: remainingValid, RemainingTotal: remainingNotes.Count);
            });
            if (!IsLoaded || projectPath != path) return;

            ApplyBotNotesState(outcome.RemainingIds, outcome.RemainingValid, outcome.RemainingTotal);
            if (outcome.Applied > 0)
            {
                InvalidateEditorCategoryCache();
                if (approve) SyncProjectApprovedToSharedMemoryBackground(path);
                Status.Text = $"طُبّق {outcome.Applied:N0} مقترح سليم من ملاحظات المدقق.";
                UpdateOverview();
                if (botNoteUnitIds.Count == 0 && ReviewStatus == "bot-notes")
                {
                    offset = 0;
                    ReviewFilter.SelectedValue = "";
                }
                await RefreshRows();
            }
            else
            {
                Status.Text = "لا توجد مقترحات جاهزة تجتاز فحص الرموز والمعجم والجودة تلقائياً — راجعها أو أعد المحاولة بالبوت.";
            }
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void ExitBotNotesFilterClick(object sender, RoutedEventArgs e)
    {
        offset = 0;
        ReviewFilter.SelectedValue = "";
        await RefreshRows();
    }
}
