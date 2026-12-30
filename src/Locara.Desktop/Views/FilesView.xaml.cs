using System.Windows;
using System.Windows.Controls;

namespace Locara.Desktop.Views;

public partial class FilesView : UserControl
{
    public FilesView() => InitializeComponent();

    public event RoutedEventHandler? ScanRequested;
    public event RoutedEventHandler? QualityToolRequested;
    public event RoutedEventHandler? ChooseFolderRequested;
    public event RoutedEventHandler? ChooseFileRequested;
    public event RoutedEventHandler? ChooseLanguageRequested;
    public event RoutedEventHandler? GenerateRenpyRequested;
    public event RoutedEventHandler? RunAiScoutRequested;
    public event RoutedEventHandler? CorrectEngineRequested;
    public event RoutedEventHandler? ConfigureExtractionRequested;
    public event RoutedEventHandler? ShowCapabilitiesRequested;
    public event RoutedEventHandler? FindPackagesRequested;
    public event RoutedEventHandler? UsePackageRequested;
    public event RoutedEventHandler? FocusUnrealAesKeyRequested;
    public event RoutedEventHandler? FilterScannedFilesChanged;
    public event RoutedEventHandler? SelectRecommendedScannedFilesRequested;
    public event RoutedEventHandler? SelectAllScannedFilesRequested;
    public event RoutedEventHandler? DeselectAllScannedFilesRequested;
    public event SelectionChangedEventHandler? SelectScannedFileRowOccurred;
    public event RoutedEventHandler? ToggleScannedFileRequested;
    public event RoutedEventHandler? IncludeHumanOnlySelectedFileRequested;
    public event RoutedEventHandler? GoTranslationRequested;

    private void OnScanClick(object sender, RoutedEventArgs e) => ScanRequested?.Invoke(sender, e);
    private void OnQualityToolClick(object sender, RoutedEventArgs e) => QualityToolRequested?.Invoke(sender, e);
    private void OnChooseFolderClick(object sender, RoutedEventArgs e) => ChooseFolderRequested?.Invoke(sender, e);
    private void OnChooseFileClick(object sender, RoutedEventArgs e) => ChooseFileRequested?.Invoke(sender, e);
    private void OnChooseLanguageClick(object sender, RoutedEventArgs e) => ChooseLanguageRequested?.Invoke(sender, e);
    private void OnGenerateRenpyClick(object sender, RoutedEventArgs e) => GenerateRenpyRequested?.Invoke(sender, e);
    private void OnRunAiScoutClick(object sender, RoutedEventArgs e) => RunAiScoutRequested?.Invoke(sender, e);
    private void OnCorrectEngineClick(object sender, RoutedEventArgs e) => CorrectEngineRequested?.Invoke(sender, e);
    private void OnConfigureExtractionClick(object sender, RoutedEventArgs e) => ConfigureExtractionRequested?.Invoke(sender, e);
    private void OnShowCapabilitiesClick(object sender, RoutedEventArgs e) => ShowCapabilitiesRequested?.Invoke(sender, e);
    private void OnFindPackagesClick(object sender, RoutedEventArgs e) => FindPackagesRequested?.Invoke(sender, e);
    private void OnUsePackageClick(object sender, RoutedEventArgs e) => UsePackageRequested?.Invoke(sender, e);
    private void OnFocusUnrealAesKeyClick(object sender, RoutedEventArgs e) => FocusUnrealAesKeyRequested?.Invoke(sender, e);
    private void OnFilterScannedFilesChanged(object sender, RoutedEventArgs e) => FilterScannedFilesChanged?.Invoke(sender, e);
    private void OnSelectRecommendedScannedFilesClick(object sender, RoutedEventArgs e) => SelectRecommendedScannedFilesRequested?.Invoke(sender, e);
    private void OnSelectAllScannedFilesClick(object sender, RoutedEventArgs e) => SelectAllScannedFilesRequested?.Invoke(sender, e);
    private void OnDeselectAllScannedFilesClick(object sender, RoutedEventArgs e) => DeselectAllScannedFilesRequested?.Invoke(sender, e);
    private void OnSelectScannedFileRow(object sender, SelectionChangedEventArgs e) => SelectScannedFileRowOccurred?.Invoke(sender, e);
    private void OnToggleScannedFileClick(object sender, RoutedEventArgs e) => ToggleScannedFileRequested?.Invoke(sender, e);
    private void OnIncludeHumanOnlySelectedFileClick(object sender, RoutedEventArgs e) => IncludeHumanOnlySelectedFileRequested?.Invoke(sender, e);
    private void OnGoTranslationClick(object sender, RoutedEventArgs e) => GoTranslationRequested?.Invoke(sender, e);
}
