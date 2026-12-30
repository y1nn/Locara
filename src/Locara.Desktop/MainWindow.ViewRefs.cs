using System.Windows;
using System.Windows.Controls;

namespace Locara.Desktop;

public partial class MainWindow
{
    // View element forwarders (LibraryView)
    private Button LanguageToggle => LibraryView?.LanguageToggle!;
    private Button HeaderOpenButton => LibraryView?.HeaderOpenButton!;
    private Button HeaderNewButton => LibraryView?.HeaderNewButton!;
    private Button PreviousProjects => LibraryView?.PreviousProjects!;
    private Border RecentEmptyHint => LibraryView?.RecentEmptyHint!;
    private ListBox RecentProjects => LibraryView?.RecentProjects!;
    private Border DropZoneBorder => LibraryView?.DropZoneBorder!;

    // View element forwarders (FilesView)
    private TextBox SourcePath => FilesView?.SourcePath!;
    private Button ScanFilesPrimaryBtn => FilesView?.ScanFilesPrimaryBtn!;
    private MenuItem SourceMenu => FilesView?.SourceMenu!;
    private MenuItem LanguageButton => FilesView?.LanguageButton!;
    private MenuItem RenpyGenerateButton => FilesView?.RenpyGenerateButton!;
    private MenuItem RunAiScoutButton => FilesView?.RunAiScoutButton!;
    private Grid DetectionPanel => FilesView?.DetectionPanel!;
    private TextBlock DetectionSummary => FilesView?.DetectionSummary!;
    private Button CorrectDetection => FilesView?.CorrectDetection!;
    private Expander SourceAdvancedExpander => FilesView?.SourceAdvancedExpander!;
    private ComboBox Engine => FilesView?.Engine!;
    private PasswordBox ZipPassword => FilesView?.ZipPassword!;
    private PasswordBox UnrealAesKey => FilesView?.UnrealAesKey!;
    private CheckBox RememberUnrealKey => FilesView?.RememberUnrealKey!;
    private ComboBox PackageChoices => FilesView?.PackageChoices!;
    private Border UnrealAesAlertBanner => FilesView?.UnrealAesAlertBanner!;
    private TextBlock UnrealAesAlertTitle => FilesView?.UnrealAesAlertTitle!;
    private TextBlock UnrealAesAlertDetail => FilesView?.UnrealAesAlertDetail!;
    private Button FocusUnrealAesKeyBtn => FilesView?.FocusUnrealAesKeyBtn!;
    private TextBlock FilesSelectionSummary => FilesView?.FilesSelectionSummary!;
    private TextBox FilesSearchBox => FilesView?.FilesSearchBox!;
    private ComboBox FilesVerdictFilter => FilesView?.FilesVerdictFilter!;
    private DataGrid ScannedFilesGrid => FilesView?.ScannedFilesGrid!;
    private TextBlock SelectedFilePathText => FilesView?.SelectedFilePathText!;
    private TextBlock SelectedFileReasonText => FilesView?.SelectedFileReasonText!;
    private Button IncludeHumanOnlyButton => FilesView?.IncludeHumanOnlyButton!;
    private TextBox SelectedFileSamplesText => FilesView?.SelectedFileSamplesText!;
    private Expander ScanLogExpander => FilesView?.ScanLogExpander!;
    private TextBox ScanLog => FilesView?.ScanLog!;
    private Border FilesGuardBanner => FilesView?.FilesGuardBanner!;
    private TextBlock FilesGuardTitle => FilesView?.FilesGuardTitle!;
    private TextBlock FilesGuardDetail => FilesView?.FilesGuardDetail!;
    private Button ContinueToBotsBtn => FilesView?.ContinueToBotsBtn!;

    // View element forwarders (PackagesView)
    private RadioButton ReleaseInstall => PackagesView?.ReleaseInstall!;
    private RadioButton ReleaseFont => PackagesView?.ReleaseFont!;
    private RadioButton ReleaseExport => PackagesView?.ReleaseExport!;
    private ScrollViewer ReleaseScroll => PackagesView?.ReleaseScroll!;
    private Border ReleaseFontPanel => PackagesView?.ReleaseFontPanel!;
    private ComboBox DisplayFontSelector => PackagesView?.DisplayFontSelector!;
    private Button DeleteCustomFontButton => PackagesView?.DeleteCustomFontButton!;
    private TextBlock FontCompatibilityStatus => PackagesView?.FontCompatibilityStatus!;
    private TextBlock FontPreviewTitle => PackagesView?.FontPreviewTitle!;
    private TextBlock FontPreviewBody => PackagesView?.FontPreviewBody!;
    private TextBlock FontPreviewMenu => PackagesView?.FontPreviewMenu!;
    private TextBlock CompatibilitySummary => PackagesView?.CompatibilitySummary!;
    private Expander EngineFontOptions => PackagesView?.EngineFontOptions!;
    private Border UnityTmpSettingsBorder => PackagesView?.UnityTmpSettingsBorder!;
    private ComboBox UnityWrapModeSelector => PackagesView?.UnityWrapModeSelector!;
    private ComboBox UnityFontScaleSelector => PackagesView?.UnityFontScaleSelector!;
    private CheckBox UnityArabicShapingToggle => PackagesView?.UnityArabicShapingToggle!;
    private CheckBox UnityContrastBoostToggle => PackagesView?.UnityContrastBoostToggle!;
    private Border UnityClassicRtlPluginBorder => PackagesView?.UnityClassicRtlPluginBorder!;
    private TextBlock UnityRtlPluginStatusBadge => PackagesView?.UnityRtlPluginStatusBadge!;
    private TextBlock UnityRtlPluginDetailText => PackagesView?.UnityRtlPluginDetailText!;
    private CheckBox IncludeClassicRtlPluginToggle => PackagesView?.IncludeClassicRtlPluginToggle!;
    private Button InstallUnityRtlPluginBtn => PackagesView?.InstallUnityRtlPluginBtn!;
    private Button RemoveUnityRtlPluginBtn => PackagesView?.RemoveUnityRtlPluginBtn!;
    private Border GameMakerSettingsBorder => PackagesView?.GameMakerSettingsBorder!;
    private CheckBox GameMakerShapeArabicToggle => PackagesView?.GameMakerShapeArabicToggle!;
    private Border UnrealSettingsBorder => PackagesView?.UnrealSettingsBorder!;
    private ComboBox UnrealArabicModeSelector => PackagesView?.UnrealArabicModeSelector!;
    private CheckBox UnrealAnchorUiLeftToggle => PackagesView?.UnrealAnchorUiLeftToggle!;
    private CheckBox UnrealAutoDetectToggle => PackagesView?.UnrealAutoDetectToggle!;
    private Border GettextPoTargetBorder => PackagesView?.GettextPoTargetBorder!;
    private ComboBox GettextPoTargetSelector => PackagesView?.GettextPoTargetSelector!;
    private TextBlock GettextPoTargetHint => PackagesView?.GettextPoTargetHint!;
    private StackPanel ReleaseInstallPanel => PackagesView?.ReleaseInstallPanel!;
    private TextBlock DeliveryHint => PackagesView?.DeliveryHint!;
    private Border DirectInstallStatusBorder => PackagesView?.DirectInstallStatusBorder!;
    private TextBlock DirectInstallStatusTitle => PackagesView?.DirectInstallStatusTitle!;
    private TextBlock ExecutableWarning => PackagesView?.ExecutableWarning!;
    private TextBlock DirectInstallStatusDetail => PackagesView?.DirectInstallStatusDetail!;
    private Border TargetLanguageSlotBorder => PackagesView?.TargetLanguageSlotBorder!;
    private ComboBox TargetLanguageSlotSelector => PackagesView?.TargetLanguageSlotSelector!;
    private TextBlock TargetLanguageSlotHint => PackagesView?.TargetLanguageSlotHint!;
    private Border QaGateCard => PackagesView?.QaGateCard!;
    private Border QaGateBadge => PackagesView?.QaGateBadge!;
    private TextBlock QaGateBadgeText => PackagesView?.QaGateBadgeText!;
    private Button QaGateToggleBtn => PackagesView?.QaGateToggleBtn!;
    private Button QaGateRescanButton => PackagesView?.QaGateRescanButton!;
    private StackPanel QaGateDetailsPanel => PackagesView?.QaGateDetailsPanel!;
    private TextBlock QaGateSummaryText => PackagesView?.QaGateSummaryText!;
    private TextBlock QaCountIssues => PackagesView?.QaCountIssues!;
    private Button QaFixIssuesButton => PackagesView?.QaFixIssuesButton!;
    private TextBlock QaCountGlossary => PackagesView?.QaCountGlossary!;
    private Button QaFixGlossaryButton => PackagesView?.QaFixGlossaryButton!;
    private TextBlock QaCountPending => PackagesView?.QaCountPending!;
    private Button QaFixPendingButton => PackagesView?.QaFixPendingButton!;
    private TextBlock QaLabelLength => PackagesView?.QaLabelLength!;
    private TextBlock QaCountLength => PackagesView?.QaCountLength!;
    private Button QaFixLengthBotButton => PackagesView?.QaFixLengthBotButton!;
    private Button QaFixLengthButton => PackagesView?.QaFixLengthButton!;
    private Button ResolveDelivery => PackagesView?.ResolveDelivery!;
    private Button PreviewDelivery => PackagesView?.PreviewDelivery!;
    private Button RecoveryFolder => PackagesView?.RecoveryFolder!;
    private Button RetryInspection => PackagesView?.RetryInspection!;
    private Button DirectInstallButton => PackagesView?.DirectInstallButton!;
    private Button DirectRestoreButton => PackagesView?.DirectRestoreButton!;
    private Button RemoveOldPatchesButton => PackagesView?.RemoveOldPatchesButton!;
    private Button AcceptGameUpdateButton => PackagesView?.AcceptGameUpdateButton!;
    private Button PackageTrial => PackagesView?.PackageTrial!;
    private StackPanel ReleaseExportPanel => PackagesView?.ReleaseExportPanel!;
    private Button GuidedSharePlayer => PackagesView?.GuidedSharePlayer!;
    private Expander ExportRecovery => PackagesView?.ExportRecovery!;
    private Button GuidedBuildFinal => PackagesView?.GuidedBuildFinal!;
    private Button ExportEvidenceButton => PackagesView?.ExportEvidenceButton!;
    private Button GuidedRestoreCopy => PackagesView?.GuidedRestoreCopy!;
    private Button SteamRecoveryButton => PackagesView?.SteamRecoveryButton!;
    private Expander DeliveryLog => PackagesView?.DeliveryLog!;
    private TextBox BuildLog => PackagesView?.BuildLog!;

    // Cross-shell & cross-tab synchronization helpers (replacing cross-scope ElementName bindings)
    private void SetStopActionContent(string text)
    {
        if (StopTranslationButton != null) StopTranslationButton.Content = text;
        if (HeaderCancelButton != null) HeaderCancelButton.Content = text;
    }

    private void SetBusyVisible(bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (Busy != null) Busy.Visibility = visibility;
        if (HeaderCancelButton != null) HeaderCancelButton.Visibility = visibility;
    }

    private void SetStatusPillCounts(string pending, string draft, string issues, string approved)
    {
        PendingCount.Content = GuidePendingCount.Content = pending;
        DraftCount.Content = GuideDraftCount.Content = draft;
        IssueCount.Content = GuideIssueCount.Content = issues;
        ApprovedCount.Content = GuideApprovedCount.Content = approved;
    }

    private void SetPreviewAvailable(bool enabled)
    {
        if (DashboardPreview != null) DashboardPreview.IsEnabled = enabled;
        if (PreviewDelivery != null) PreviewDelivery.IsEnabled = enabled;
    }

    private void SetLanguageToggleContent(string text)
    {
        if (LanguageToggle != null) LanguageToggle.Content = text;
        if (SettingsLanguageToggle != null) SettingsLanguageToggle.Content = text;
    }
}
