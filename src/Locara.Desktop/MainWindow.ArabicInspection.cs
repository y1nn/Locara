using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private async void ShowArabicInspection(Action? opened = null)
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam || updatingFiles) return;
        string? selected = (Rows.SelectedItem as Unit)?.Id;
        ArabicInspectionProject? session = null;
        await Run(async token =>
        {
            session = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                return ArabicInspectionProject.Open(project);
            }, token);
        });
        if (session == null || !IsLoaded || projectPath != path || work != null) return;
        if (!session.CanInspect)
        {
            Notify(L("افحص المصدر الحالي أولًا لفتح معاينة العربية.", "Scan the current source to open Arabic preview."),
                NoticeKind.Warning);
            return;
        }

        var dialog = new ArabicInspectionWindow(path, session, selected, activePreviewFontFamily, livePreviewBoxWidth, livePreviewMode)
        {
            Owner = this
        };
        if (opened != null) dialog.ContentRendered += (_, _) => opened();
        dialog.ShowDialog();
        if (!dialog.ChangedProject || !IsLoaded || projectPath != path) return;
        InvalidateEditorCategoryCache();
        await RefreshRows(rememberView: true);
        if (!IsLoaded || projectPath != path) return;
        UpdateOverview();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
    }
}
