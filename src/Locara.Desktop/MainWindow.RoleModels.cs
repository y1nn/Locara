using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private string uiRoleModel = "";
    private string dialogueRoleModel = "";
    private string recoveryRoleModel = "";

    private void SetSpecialistModels(TeamSettings settings)
    {
        uiRoleModel = settings.UiModel?.Trim() ?? "";
        dialogueRoleModel = settings.DialogueModel?.Trim() ?? "";
        recoveryRoleModel = settings.RecoveryModel?.Trim() ?? "";
        AllowAlternateWorker.IsChecked = false;
    }

    private void ValidateModelInputs(TeamSettings settings)
    {
        var connection = ReadConnection(allowIncomplete: true);
        var secrets = BuildProviderProfiles(connection).Values.Select(profile => profile.ApiKey).Append(connection.ApiKey);
        try { TranslationTeam.ValidateRoleModels(settings, secrets); }
        catch (ArgumentException)
        {
            throw new ArgumentException(L("أدخل اسم النموذج فقط دون عنوان خادم أو بيانات اعتماد.",
                "Enter a model ID only. Remove any server URL or credentials."));
        }
    }

    private void ShowRoleModels()
    {
        if (projectPath is not { } path || work != null || openingProject || preparingTeam) return;
        var current = ReadInlineTeamSettings(false);
        var dialog = new RoleModelsWindow(
            this,
            path,
            current,
            GetModelsForProfile,
            canSave: () => path == projectPath && work == null && !openingProject && !preparingTeam,
            validateModelInputs: ValidateModelInputs);
        if (dialog.ShowDialog() == true && dialog.SavedSettings is { } updated)
        {
            SetSpecialistModels(updated);
            SupervisorModelInput.Text = updated.SupervisorModel;
            ReviewerModelInput.Text = updated.ReviewerModel;
            RefreshProviderSummary();
            Notify(L("حُفظت نماذج الأدوار للمشروع.", "Role models saved for this project."), NoticeKind.Success);
        }
    }
}
