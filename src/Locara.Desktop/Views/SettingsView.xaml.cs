using System.Windows;
using System.Windows.Controls;

namespace Locara.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    public event RoutedEventHandler? SettingsSubTabChanged;
    public event SelectionChangedEventHandler? ProviderProfileSelected;
    public event RoutedEventHandler? AddProviderProfileRequested;
    public event RoutedEventHandler? DeleteProviderProfileRequested;
    public event RoutedEventHandler? ApplyOllamaPresetRequested;
    public event RoutedEventHandler? ApplyLmStudioPresetRequested;
    public event RoutedEventHandler? FetchModelsRequested;
    public event RoutedEventHandler? SaveProviderRequested;
    public event RoutedEventHandler? ForgetProviderKeyRequested;
    public event RoutedEventHandler? ToggleLanguageRequested;
    public event RoutedEventHandler? AutoCheckUpdatesChanged;
    public event RoutedEventHandler? CancelSelfUpdateRequested;
    public event RoutedEventHandler? CheckUpdatesNowRequested;
    public event RoutedEventHandler? OpenAvailableUpdateRequested;
    public event RoutedEventHandler? SelfUpdateInstallRequested;
    public event SelectionChangedEventHandler? RoleProfileChanged;
    public event RoutedEventHandler? RoutingFieldChanged;
    public event RoutedEventHandler? QualityToolRequested;
    public event RoutedEventHandler? PerWorkerRoutingToggled;
    public event RoutedEventHandler? ApplySelectedPromptPresetRequested;
    public event RoutedEventHandler? PreviewTeamPromptsRequested;
    public event RoutedEventHandler? ResetRoutingSettingsRequested;
    public event RoutedEventHandler? ResetTeamRoleSettingsRequested;
    public event RoutedEventHandler? UnlimitedBudgetChanged;
    public event RoutedEventHandler? EstimateTeamBudgetRequested;
    public event RoutedEventHandler? EstimateRequested;
    public event RoutedEventHandler? ResumeTranslationRequested;
    public event RoutedEventHandler? SyncSharedMemoryRequested;
    public event RoutedEventHandler? ClearSharedMemoryRequested;
    public event RoutedEventHandler? SaveTeamRoleSettingsRequested;
    public event SelectionChangedEventHandler? UsageRowSelected;
    public event RoutedEventHandler? SaveModelPriceRequested;
    public event RoutedEventHandler? ResetModelPriceRequested;

    private void OnSettingsSubTabChanged(object sender, RoutedEventArgs e) => SettingsSubTabChanged?.Invoke(sender, e);
    private void OnSelectProviderProfile(object sender, SelectionChangedEventArgs e) => ProviderProfileSelected?.Invoke(sender, e);
    private void OnAddProviderProfile(object sender, RoutedEventArgs e) => AddProviderProfileRequested?.Invoke(sender, e);
    private void OnDeleteProviderProfile(object sender, RoutedEventArgs e) => DeleteProviderProfileRequested?.Invoke(sender, e);
    private void OnApplyOllamaPreset(object sender, RoutedEventArgs e) => ApplyOllamaPresetRequested?.Invoke(sender, e);
    private void OnApplyLmStudioPreset(object sender, RoutedEventArgs e) => ApplyLmStudioPresetRequested?.Invoke(sender, e);
    private void OnFetchModels(object sender, RoutedEventArgs e) => FetchModelsRequested?.Invoke(sender, e);
    private void OnSaveProvider(object sender, RoutedEventArgs e) => SaveProviderRequested?.Invoke(sender, e);
    private void OnForgetProviderKey(object sender, RoutedEventArgs e) => ForgetProviderKeyRequested?.Invoke(sender, e);
    private void OnToggleLanguage(object sender, RoutedEventArgs e) => ToggleLanguageRequested?.Invoke(sender, e);
    private void OnAutoCheckUpdatesChanged(object sender, RoutedEventArgs e) => AutoCheckUpdatesChanged?.Invoke(sender, e);
    private void OnCancelSelfUpdate(object sender, RoutedEventArgs e) => CancelSelfUpdateRequested?.Invoke(sender, e);
    private void OnCheckUpdatesNow(object sender, RoutedEventArgs e) => CheckUpdatesNowRequested?.Invoke(sender, e);
    private void OnOpenAvailableUpdate(object sender, RoutedEventArgs e) => OpenAvailableUpdateRequested?.Invoke(sender, e);
    private void OnSelfUpdateInstall(object sender, RoutedEventArgs e) => SelfUpdateInstallRequested?.Invoke(sender, e);
    private void OnRoleProfileChanged(object sender, SelectionChangedEventArgs e) => RoleProfileChanged?.Invoke(sender, e);
    private void OnRoutingFieldLostFocus(object sender, RoutedEventArgs e) => RoutingFieldChanged?.Invoke(sender, e);
    private void OnRoutingFieldSelectionChanged(object sender, SelectionChangedEventArgs e) => RoutingFieldChanged?.Invoke(sender, e);
    private void OnQualityTool(object sender, RoutedEventArgs e) => QualityToolRequested?.Invoke(sender, e);
    private void OnTogglePerWorkerRouting(object sender, RoutedEventArgs e) => PerWorkerRoutingToggled?.Invoke(sender, e);
    private void OnApplySelectedPromptPreset(object sender, RoutedEventArgs e) => ApplySelectedPromptPresetRequested?.Invoke(sender, e);
    private void OnPreviewTeamPrompts(object sender, RoutedEventArgs e) => PreviewTeamPromptsRequested?.Invoke(sender, e);
    private void OnResetRoutingSettings(object sender, RoutedEventArgs e) => ResetRoutingSettingsRequested?.Invoke(sender, e);
    private void OnResetTeamRoleSettings(object sender, RoutedEventArgs e) => ResetTeamRoleSettingsRequested?.Invoke(sender, e);
    private void OnUnlimitedBudgetChanged(object sender, RoutedEventArgs e) => UnlimitedBudgetChanged?.Invoke(sender, e);
    private void OnEstimateTeamBudget(object sender, RoutedEventArgs e) => EstimateTeamBudgetRequested?.Invoke(sender, e);
    private void OnEstimate(object sender, RoutedEventArgs e) => EstimateRequested?.Invoke(sender, e);
    private void OnResumeTranslation(object sender, RoutedEventArgs e) => ResumeTranslationRequested?.Invoke(sender, e);
    private void OnSyncSharedMemory(object sender, RoutedEventArgs e) => SyncSharedMemoryRequested?.Invoke(sender, e);
    private void OnClearSharedMemory(object sender, RoutedEventArgs e) => ClearSharedMemoryRequested?.Invoke(sender, e);
    private void OnSaveTeamRoleSettings(object sender, RoutedEventArgs e) => SaveTeamRoleSettingsRequested?.Invoke(sender, e);
    private void OnSelectUsageRow(object sender, SelectionChangedEventArgs e) => UsageRowSelected?.Invoke(sender, e);
    private void OnSaveModelPrice(object sender, RoutedEventArgs e) => SaveModelPriceRequested?.Invoke(sender, e);
    private void OnResetModelPrice(object sender, RoutedEventArgs e) => ResetModelPriceRequested?.Invoke(sender, e);
}
