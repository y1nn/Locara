using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Locara.Desktop.Views;

public partial class EditorView : UserControl
{
    public EditorView()
    {
        InitializeComponent();
    }

    public event RoutedEventHandler? RefreshEditorWhileRunningRequested;
    public event RoutedEventHandler? GoTranslationRequested;
    public event RoutedEventHandler? ReviewDraftsWithAiRequested;
    public event RoutedEventHandler? ApproveAllDraftsRequested;
    public event RoutedEventHandler? ApplyExactGlossaryFixesRequested;
    public event RoutedEventHandler? RetranslateGlossaryViolationsRequested;
    public event RoutedEventHandler? ExitGlossaryFilterRequested;
    public event RoutedEventHandler? ShortenLengthOverflowOnlyRequested;
    public event RoutedEventHandler? ShortenAllLengthWarningsRequested;
    public event RoutedEventHandler? ExitLengthFilterRequested;
    public event RoutedEventHandler? ApplyValidBotNoteSuggestionsRequested;
    public event RoutedEventHandler? RetryBotNotesWithAiRequested;
    public event RoutedEventHandler? ExitBotNotesFilterRequested;
    public event KeyEventHandler? SearchKeyPressed;
    public event TextChangedEventHandler? EditorSearchTextChanged;
    public event SelectionChangedEventHandler? ReviewFilterChanged;
    public event RoutedEventHandler? ReviewExceptionsRequested;
    public event RoutedEventHandler? EditorFilterChipRequested;
    public event SelectionChangedEventHandler? EditorCategoryFilterChanged;
    public event RoutedEventHandler? ToggleWritingFocusRequested;
    public event RoutedEventHandler? ClearEditorFiltersRequested;
    public event RoutedEventHandler? OpenUnrealTextGroupsRequested;
    public event RoutedEventHandler? RunGlossaryAuditRequested;
    public event RoutedEventHandler? QualityToolRequested;
    public event RoutedEventHandler? TryGameRequested;
    public event RoutedEventHandler? TranslateSelectedRequested;
    public event RoutedEventHandler? ApprovePageRequested;
    public event RoutedEventHandler? ExportReviewRequested;
    public event RoutedEventHandler? ImportReviewRequested;
    public event RoutedEventHandler? BackupProjectRequested;
    public event RoutedEventHandler? ExportPatchRequested;
    public event RoutedEventHandler? ImportPatchRequested;
    public event SelectionChangedEventHandler? EditorRowSelected;
    public event RoutedEventHandler? PreviousPageRequested;
    public event RoutedEventHandler? NextPageRequested;
    public event RoutedEventHandler? InsertTokenChipRequested;
    public event TextChangedEventHandler? InspectorTargetChanged;
    public event KeyEventHandler? InspectorTargetKeyDown;
    public event RoutedEventHandler? InspectorTargetLostFocus;
    public event RoutedEventHandler? ApproveAndAdvanceRequested;
    public event RoutedEventHandler? RetranslateRequested;
    public event RoutedEventHandler? SuggestMemoryRequested;
    public event RoutedEventHandler? InspectorSubTabChanged;
    public event RoutedEventHandler? PreviewBoxWidthRequested;
    public event RoutedEventHandler? PreviewModeRequested;
    public event RoutedEventHandler? QuickPinGlossaryRequested;

    private void OnRefreshEditorWhileRunning(object sender, RoutedEventArgs e) => RefreshEditorWhileRunningRequested?.Invoke(sender, e);
    private void OnGoTranslation(object sender, RoutedEventArgs e) => GoTranslationRequested?.Invoke(sender, e);
    private void OnReviewDraftsWithAi(object sender, RoutedEventArgs e) => ReviewDraftsWithAiRequested?.Invoke(sender, e);
    private void OnApproveAllDrafts(object sender, RoutedEventArgs e) => ApproveAllDraftsRequested?.Invoke(sender, e);
    private void OnApplyExactGlossaryFixes(object sender, RoutedEventArgs e) => ApplyExactGlossaryFixesRequested?.Invoke(sender, e);
    private void OnRetranslateGlossaryViolations(object sender, RoutedEventArgs e) => RetranslateGlossaryViolationsRequested?.Invoke(sender, e);
    private void OnExitGlossaryFilter(object sender, RoutedEventArgs e) => ExitGlossaryFilterRequested?.Invoke(sender, e);
    private void OnShortenLengthOverflowOnly(object sender, RoutedEventArgs e) => ShortenLengthOverflowOnlyRequested?.Invoke(sender, e);
    private void OnShortenAllLengthWarnings(object sender, RoutedEventArgs e) => ShortenAllLengthWarningsRequested?.Invoke(sender, e);
    private void OnExitLengthFilter(object sender, RoutedEventArgs e) => ExitLengthFilterRequested?.Invoke(sender, e);
    private void OnApplyValidBotNoteSuggestions(object sender, RoutedEventArgs e) => ApplyValidBotNoteSuggestionsRequested?.Invoke(sender, e);
    private void OnRetryBotNotesWithAi(object sender, RoutedEventArgs e) => RetryBotNotesWithAiRequested?.Invoke(sender, e);
    private void OnExitBotNotesFilter(object sender, RoutedEventArgs e) => ExitBotNotesFilterRequested?.Invoke(sender, e);
    private void OnSearchKey(object sender, KeyEventArgs e) => SearchKeyPressed?.Invoke(sender, e);
    private void OnEditorSearchTextChanged(object sender, TextChangedEventArgs e) => EditorSearchTextChanged?.Invoke(sender, e);
    private void OnChangeReviewFilter(object sender, SelectionChangedEventArgs e) => ReviewFilterChanged?.Invoke(sender, e);
    private void OnReviewExceptions(object sender, RoutedEventArgs e) => ReviewExceptionsRequested?.Invoke(sender, e);
    private void OnEditorFilterChip(object sender, RoutedEventArgs e) => EditorFilterChipRequested?.Invoke(sender, e);
    private void OnChangeEditorCategoryFilter(object sender, SelectionChangedEventArgs e) => EditorCategoryFilterChanged?.Invoke(sender, e);
    private void OnToggleWritingFocus(object sender, RoutedEventArgs e) => ToggleWritingFocusRequested?.Invoke(sender, e);
    private void OnClearEditorFilters(object sender, RoutedEventArgs e) => ClearEditorFiltersRequested?.Invoke(sender, e);
    private void OnOpenUnrealTextGroups(object sender, RoutedEventArgs e) => OpenUnrealTextGroupsRequested?.Invoke(sender, e);
    private void OnRunGlossaryAudit(object sender, RoutedEventArgs e) => RunGlossaryAuditRequested?.Invoke(sender, e);
    private void OnQualityTool(object sender, RoutedEventArgs e) => QualityToolRequested?.Invoke(sender, e);
    private void OnTryGame(object sender, RoutedEventArgs e) => TryGameRequested?.Invoke(sender, e);
    private void OnTranslateSelected(object sender, RoutedEventArgs e) => TranslateSelectedRequested?.Invoke(sender, e);
    private void OnApprovePage(object sender, RoutedEventArgs e) => ApprovePageRequested?.Invoke(sender, e);
    private void OnExportReview(object sender, RoutedEventArgs e) => ExportReviewRequested?.Invoke(sender, e);
    private void OnImportReview(object sender, RoutedEventArgs e) => ImportReviewRequested?.Invoke(sender, e);
    private void OnBackupProject(object sender, RoutedEventArgs e) => BackupProjectRequested?.Invoke(sender, e);
    private void OnExportPatch(object sender, RoutedEventArgs e) => ExportPatchRequested?.Invoke(sender, e);
    private void OnImportPatch(object sender, RoutedEventArgs e) => ImportPatchRequested?.Invoke(sender, e);
    private void OnSelectEditorRow(object sender, SelectionChangedEventArgs e) => EditorRowSelected?.Invoke(sender, e);
    private void OnPrevious(object sender, RoutedEventArgs e) => PreviousPageRequested?.Invoke(sender, e);
    private void OnNext(object sender, RoutedEventArgs e) => NextPageRequested?.Invoke(sender, e);
    private void OnInsertTokenChip(object sender, RoutedEventArgs e) => InsertTokenChipRequested?.Invoke(sender, e);
    private void OnInspectorTargetChanged(object sender, TextChangedEventArgs e) => InspectorTargetChanged?.Invoke(sender, e);
    private void OnInspectorTargetKeyDown(object sender, KeyEventArgs e) => InspectorTargetKeyDown?.Invoke(sender, e);
    private void OnInspectorTargetLostFocus(object sender, RoutedEventArgs e) => InspectorTargetLostFocus?.Invoke(sender, e);
    private void OnApproveAndAdvance(object sender, RoutedEventArgs e) => ApproveAndAdvanceRequested?.Invoke(sender, e);
    private void OnRetranslate(object sender, RoutedEventArgs e) => RetranslateRequested?.Invoke(sender, e);
    private void OnSuggestMemory(object sender, RoutedEventArgs e) => SuggestMemoryRequested?.Invoke(sender, e);
    private void OnInspectorSubTabChanged(object sender, RoutedEventArgs e) => InspectorSubTabChanged?.Invoke(sender, e);
    private void OnPreviewBoxWidth(object sender, RoutedEventArgs e) => PreviewBoxWidthRequested?.Invoke(sender, e);
    private void OnPreviewMode(object sender, RoutedEventArgs e) => PreviewModeRequested?.Invoke(sender, e);
    private void OnQuickPinGlossary(object sender, RoutedEventArgs e) => QuickPinGlossaryRequested?.Invoke(sender, e);
}
