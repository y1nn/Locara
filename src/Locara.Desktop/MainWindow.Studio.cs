using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Locara.Desktop;

public partial class MainWindow
{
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
        foreach (var row in currentScannedFiles) row.RefreshBrush();
        if (ScannedFilesGrid?.SelectedItem is ScannedFileRow selected)
            SelectedFileReasonText.Foreground = selected.VerdictBrush;
    }

    private void UpdateThemeToggleVisual()
    {
        if (ThemeToggleButton == null) return;
        bool isDark = ThemeManager.IsDark;
        if (ThemeToggleText != null)
            ThemeToggleText.Text = isDark ? L("فاتح", "Light") : L("داكن", "Dark");
        if (ThemeSunIcon != null)
            ThemeSunIcon.Visibility = isDark ? Visibility.Visible : Visibility.Collapsed;
        if (ThemeMoonIcon != null)
            ThemeMoonIcon.Visibility = isDark ? Visibility.Collapsed : Visibility.Visible;
        ThemeToggleButton.ToolTip = isDark ? L("التبديل إلى المظهر الفاتح", "Switch to light mode") : L("التبديل إلى المظهر الداكن", "Switch to dark mode");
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
        if (GuideBar != null)
            GuideBar.Visibility = projectPath != null && work == null && !openingProject
                ? Visibility.Visible : Visibility.Collapsed;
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
        AppPreferences.Visibility = SettingsTabApp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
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

    private void UnlimitedBudgetChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateBudgetCapBadge();
        RefreshProviderSummary();
        PersistProfilesFile(saveBudget: true);
    }

    private bool SaveBudgetSettings()
    {
        if (UnlimitedBudget.IsChecked != true)
        {
            if (!int.TryParse(CharacterBudget.Text, out int c) || c <= 0
                || !int.TryParse(RequestBudget.Text, out int r) || r <= 0)
            {
                Notify(StudioStrings.L("أدخل حدّاً موجباً للأحرف والطلبات أو فعّل خيار «بلا سقف».", "Enter positive character and request limits or enable unlimited use."), NoticeKind.Warning);
                return false;
            }
        }
        if (!PersistProfilesFile(saveBudget: true)) return false;
        UpdateBudgetCapBadge();
        Notify(UnlimitedBudget.IsChecked == true
            ? StudioStrings.L("حُفظ إعداد الميزانية: بلا سقف.", "Saved unlimited budget.")
            : (StudioStrings.English ? $"Saved limits ({CharacterBudget.Text} characters / {RequestBudget.Text} requests)." : $"حُفظ سقف الميزانية ({CharacterBudget.Text} حرف / {RequestBudget.Text} طلب)."));
        return true;
    }

    private void UpdateBudgetCapBadge()
    {
        if (BudgetCapBadge == null || UnlimitedBudget == null) return;
        bool capped = UnlimitedBudget.IsChecked != true;
        RefreshStartButton();
        BudgetCapBadge.Visibility = Visibility.Visible;
        BudgetCapBadge.Text = capped
            ? L($"الحدّ {CharacterBudget.Text} حرف · {RequestBudget.Text} طلب", $"Limit {CharacterBudget.Text} chars · {RequestBudget.Text} requests")
            : L("بلا سقف للطلبات", "No request limit");
        if (CharacterBudget != null) CharacterBudget.IsEnabled = capped;
        if (RequestBudget != null) RequestBudget.IsEnabled = capped;
    }
}
