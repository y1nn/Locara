using System.Windows.Controls;

namespace Locara.Desktop;

internal enum NoticeKind { Neutral, Progress, Success, Warning, Cancelled, Error }

public partial class MainWindow
{
    private long notificationVersion;
    private NoticeKind noticeKind;
    private void Notify(string message, NoticeKind kind = NoticeKind.Neutral)
    {
        notificationVersion++;
        noticeKind = kind;
        Status.Text = message;
        Status.SetResourceReference(TextBlock.ForegroundProperty, kind switch
        {
            NoticeKind.Success => "SuccessFg",
            NoticeKind.Warning => "WarningFg",
            NoticeKind.Error => "DangerFg",
            NoticeKind.Progress => "AccentIndicator",
            _ => "TextSecondary"
        });
    }

    private void ClearNotification()
    {
        Notify("");
        TeamStatus.Text = "";
    }

    private sealed class DialogDeclinedException : Exception;
}
