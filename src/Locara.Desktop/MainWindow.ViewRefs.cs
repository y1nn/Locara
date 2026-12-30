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
