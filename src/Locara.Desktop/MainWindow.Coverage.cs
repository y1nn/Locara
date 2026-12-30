namespace Locara.Desktop;

public partial class MainWindow
{
    private void ShowScanCoverage()
    {
        if (projectPath is not { } path || openingProject || work != null) return;
        var dialog = new ScanCoverageWindow(path) { Owner = this };
        dialog.ShowDialog();
    }
}
