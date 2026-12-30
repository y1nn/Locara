using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private void ShowOutputVerification()
    {
        if (projectPath is not { } path || work != null || openingProject) return;
        string last;
        try
        {
            using var store = ProjectStore.OpenReadOnly(path);
            last = store.LastOutput;
        }
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); return; }

        var dialog = new OutputVerificationWindow(this, path, last, () => ZipPassword.Password);
        dialog.ShowDialog();
    }
}
