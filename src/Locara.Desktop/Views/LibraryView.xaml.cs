using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Locara.Desktop.Views;

public partial class LibraryView : UserControl
{
    public LibraryView() => InitializeComponent();

    public event RoutedEventHandler? ToggleLanguageRequested;
    public event RoutedEventHandler? OpenProjectRequested;
    public event RoutedEventHandler? CreateProjectRequested;
    public event RoutedEventHandler? OpenPreviousProjectsRequested;
    public event RoutedEventHandler? ChooseWorkspaceRequested;
    public event KeyEventHandler? RecentKeyPressed;
    public event RoutedEventHandler? OpenRecentCardRequested;
    public event RoutedEventHandler? RemoveRecentCardRequested;
    public event DragEventHandler? SourceDragOverOccurred;
    public event DragEventHandler? SourceDragLeaveOccurred;
    public event DragEventHandler? DropSourceOccurred;
    public event RoutedEventHandler? StartGameRequested;
    public event RoutedEventHandler? StartFileRequested;
    public event RoutedEventHandler? StartSteamSourceRequested;

    private void OnToggleLanguageClick(object sender, RoutedEventArgs e) => ToggleLanguageRequested?.Invoke(sender, e);
    private void OnOpenProjectClick(object sender, RoutedEventArgs e) => OpenProjectRequested?.Invoke(sender, e);
    private void OnCreateProjectClick(object sender, RoutedEventArgs e) => CreateProjectRequested?.Invoke(sender, e);
    private void OnOpenPreviousProjectsClick(object sender, RoutedEventArgs e) => OpenPreviousProjectsRequested?.Invoke(sender, e);
    private void OnChooseWorkspaceClick(object sender, RoutedEventArgs e) => ChooseWorkspaceRequested?.Invoke(sender, e);
    private void OnRecentKeyDown(object sender, KeyEventArgs e) => RecentKeyPressed?.Invoke(sender, e);
    private void OnOpenRecentCardClick(object sender, RoutedEventArgs e) => OpenRecentCardRequested?.Invoke(sender, e);
    private void OnRemoveRecentCardClick(object sender, RoutedEventArgs e) => RemoveRecentCardRequested?.Invoke(sender, e);
    private void OnSourceDragOver(object sender, DragEventArgs e) => SourceDragOverOccurred?.Invoke(sender, e);
    private void OnSourceDragLeave(object sender, DragEventArgs e) => SourceDragLeaveOccurred?.Invoke(sender, e);
    private void OnDropSource(object sender, DragEventArgs e) => DropSourceOccurred?.Invoke(sender, e);
    private void OnStartGameClick(object sender, RoutedEventArgs e) => StartGameRequested?.Invoke(sender, e);
    private void OnStartFileClick(object sender, RoutedEventArgs e) => StartFileRequested?.Invoke(sender, e);
    private void OnStartSteamSourceClick(object sender, RoutedEventArgs e) => StartSteamSourceRequested?.Invoke(sender, e);
}
