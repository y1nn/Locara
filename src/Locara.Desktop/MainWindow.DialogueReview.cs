using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private async void ShowDialogueReview()
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam || updatingFiles) return;
        DialogueReviewSession? session = null;
        await Run(async cancellation =>
        {
            Notify(L("جارٍ فحص الحوار والترجمة السفلية…", "Checking dialogue and subtitles…"), NoticeKind.Progress);
            session = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                return DialogueReviewSession.Read(project, cancellation);
            }, cancellation);
            cancellation.ThrowIfCancellationRequested();
        });
        if (session == null || !IsLoaded || projectPath != path || work != null
            || noticeKind is NoticeKind.Cancelled or NoticeKind.Error)
            return;
        var dialog = new DialogueReviewWindow(path, session) { Owner = this };
        dialog.ShowDialog();
        if (!dialog.ChangedProject || !IsLoaded || path != projectPath) return;
        InvalidateEditorCategoryCache();
        await RefreshRows(rememberView: true);
        if (!IsLoaded || path != projectPath) return;
        UpdateOverview();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
    }
}
