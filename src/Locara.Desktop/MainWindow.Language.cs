using System.IO;
using System.Windows;

namespace Locara.Desktop;

public partial class MainWindow
{
    internal static bool English { get => StudioStrings.English; set => StudioStrings.English = value; }
    internal static string L(string arabic, string english) => StudioStrings.L(arabic, english);
    private static string LanguagePath => Path.Combine(UserData, "ui-language.txt");

    private Func<string>? scanDetails;
    private Func<string>? buildDetails;

    private void SetScanDetails(Func<string> render)
    {
        scanDetails = render;
        ScanLog.Text = render();
    }

    private void SetBuildDetails(Func<string> render, bool append = false)
    {
        var previous = buildDetails;
        buildDetails = append && previous != null ? () => previous() + render() : render;
        BuildLog.Text = buildDetails();
        DeliveryLog.IsExpanded = true;
    }

    private void ApplyLanguage()
    {
        if (!IsLoaded)
        {
            try { English = File.Exists(LanguagePath) && File.ReadAllText(LanguagePath).Trim() == "en"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { English = false; }
        }
        foreach (var label in StudioStrings.Labels)
            Application.Current.Resources[label.Key] = English ? label.English : label.Arabic;
        FlowDirection = English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        LanguageToggle.Content = English ? "العربية" : "English";
        Title = L("Locara — استوديو التعريب", "Locara — Localization Studio");
        UpdateAtlasMaximizedMargin();
        ApplyStudioMode();
    }

    private void ToggleLanguage(object sender, RoutedEventArgs e)
    {
        if (work != null || openingProject || !SaveEdits()) return;
        bool defaultProfileName = savedProfiles.Count > 0 && ProfileNameInput.Text == ActiveProfile.DisplayName;
        English = !English;
        ApplyLanguage();
        if (trialRecoveryMessage != null) DisplayRecovery(trialRecoveryMessage);
        UpdateThemeToggleVisual();
        UpdateBudgetCapBadge();
        UpdateBotAdvancedSummary();
        if (savedProfiles.Count > 0)
        {
            BindProfileSelector();
            if (defaultProfileName) ProfileNameInput.Text = ActiveProfile.DisplayName;
        }
        int preset = PromptPresetSelector.SelectedIndex;
        PromptPresetSelector.ItemsSource = LocalizedPresets();
        PromptPresetSelector.SelectedIndex = preset;
        RefreshRoutingOptions();
        RefreshProviderSummary();
        ModelListStatus.Visibility = Visibility.Collapsed;
        ModelListStatus.Text = "";
        PackageChoices.Items.Refresh();
        BotTermsList.Items.Refresh();
        ActivityLog.Items.Refresh();
        AgentsGrid.Items.Refresh();
        LoreBotDetail.Text = !string.IsNullOrWhiteSpace(WorldBriefText.Text) ? WorldBriefText.Text
            : botTermRows.Count > 0 ? L($"اكتشف البوت {botTermRows.Count:N0} مصطلحاً", $"{botTermRows.Count:N0} terms found")
            : L("يبني بطاقة عالم اللعبة ويكتشف الأسماء والمصطلحات تلقائياً", "Build the world brief and discover terms");
        InitializeUpdateCheckerUi();
        if (latestUpdateResult != null) PresentUpdateResult(latestUpdateResult, manual: false);
        if (lastQaReport != null) ApplyQaReport(lastQaReport);
        if (lastGlossaryAudit != null) ApplyGlossaryAuditReport(lastGlossaryAudit);
        RecentProjects.ItemsSource = RecentProjects.Items.OfType<RecentProject>()
            .Select(item => RecentProject.FromSummary(item.Summary)).ToList();
        if (projectPath != null)
        {
            if (scanDetails != null) ScanLog.Text = scanDetails();
            if (buildDetails != null) BuildLog.Text = buildDetails();
            LoadDisplayFontSelector((DisplayFontSelector.SelectedItem as Locara.Core.ArabicFontChoice)?.Id);
            _ = RefreshSharedMemoryBadgeAsync();
            ClearNotification();
            LoreBotBadge.Text = string.IsNullOrWhiteSpace(WorldBriefText.Text) && botTermRows.Count == 0
                ? L("في الانتظار", "Waiting") : L($"جاهز ({botTermRows.Count:N0} مصطلح)", $"Ready ({botTermRows.Count:N0} terms)");
            _ = RefreshRows();
            RefreshGuide();
            UpdateOverview();
            RefreshContentCategoriesAsync();
            RefreshScannedFiles();
            ClearCompatibility();
            RefreshDirectInstallStatus();
        }
        Notify(L("واجهة عربية", "English interface"));
        try
        {
            Directory.CreateDirectory(UserData);
            File.WriteAllText(LanguagePath, English ? "en" : "ar");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(L("تعذّر حفظ اختيار اللغة.", "Language preference could not be saved."), NoticeKind.Error);
        }
    }
}
