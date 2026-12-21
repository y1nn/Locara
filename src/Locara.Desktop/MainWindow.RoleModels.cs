using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
        var dialog = new Window
        {
            Owner = this, Title = L("نماذج الأدوار", "Role models"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 480, Height = Math.Min(650, SystemParameters.WorkArea.Height),
            MinWidth = 300, MinHeight = 260,
            FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft
        };
        AutomationProperties.SetAutomationId(dialog, "RoleModelsDialog");
        ThemeManager.AttachWindow(dialog);
        var layout = new DockPanel { Margin = new Thickness(18) };
        dialog.Content = layout;
        var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        var fields = new StackPanel { Margin = new Thickness(3) };
        layout.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = fields
        });

        void Note(string text)
        {
            var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2) };
            note.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            fields.Children.Add(note);
        }

        ComboBox Field(string id, string label, string profile, string model)
        {
            var input = new ComboBox
            {
                IsEditable = true, FlowDirection = FlowDirection.LeftToRight, MaxDropDownHeight = 180,
                ItemsSource = GetModelsForProfile(profile), Text = model ?? "", Margin = new Thickness(0)
            };
            AutomationProperties.SetAutomationId(input, "RoleModel" + id);
            AutomationProperties.SetName(input, label);
            fields.Children.Add(new TextBlock
            {
                Text = label, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 4)
            });
            fields.Children.Add(input);
            return input;
        }

        Note(L("اختر نموذجًا أو اكتب اسمه. اترك الحقل فارغًا لاستخدام النموذج المعتاد للدور. تبقى الاتصالات كما هي.",
            "Choose a model or type its ID. Leave a field blank to use the usual model for that role. Connections stay unchanged."));
        var scout = Field("Discovery", L("اكتشاف العالم والمصطلحات", "World and glossary discovery"), current.SupervisorProfile, current.SupervisorModel);
        var ui = Field("Ui", L("الواجهة والإعدادات", "UI and settings"), current.TranslatorProfile, current.UiModel);
        var dialogue = Field("Dialogue", L("الحوار والترجمة المرئية", "Dialogue and subtitles"), current.TranslatorProfile, current.DialogueModel);
        var review = Field("Review", L("المراجعة المستقلة", "Independent review"), current.ReviewerProfile, current.ReviewerModel);
        var recovery = Field("Recovery", L("التصحيح واستدراك الناقص", "Corrections and missing lines"), current.TranslatorProfile, current.RecoveryModel);
        Note(L("تستخدم الواجهة والحوار والاستدراك اتصال المترجم لكل عامل. تعمل المراجعة والكشف حسب وضع الترجمة، وقد تتوزع الدفعة على عدة طلبات.",
            "UI, dialogue and recovery use each worker’s translation connection. Review and discovery depend on the translation mode. A batch can use multiple requests."));
        if (current.WorkerTargets is { Count: > 0 })
            Note(L("تخصيص العامل له الأولوية عند المراجعة.", "Worker overrides take priority during review."));

        var save = new Button { Content = L("حفظ للمشروع", "Save for project"), IsDefault = true };
        var cancel = new Button { Content = L("إلغاء", "Cancel"), IsCancel = true };
        AutomationProperties.SetAutomationId(save, "RoleModelsSave");
        AutomationProperties.SetAutomationId(cancel, "RoleModelsCancel");
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        save.Click += (_, _) =>
        {
            if (path != projectPath || work != null || openingProject || preparingTeam) return;
            var updated = current with
            {
                SupervisorModel = scout.Text.Trim(), ReviewerModel = review.Text.Trim(),
                UiModel = ui.Text.Trim(), DialogueModel = dialogue.Text.Trim(), RecoveryModel = recovery.Text.Trim()
            };
            try
            {
                ValidateModelInputs(updated);
                using var project = new ProjectStore(path);
                // Saving models must not change the project's prompts, speed or batch limits.
                var team = new TranslationTeam(project);
                team.Settings = team.Settings with
                {
                    SupervisorModel = updated.SupervisorModel, ReviewerModel = updated.ReviewerModel,
                    UiModel = updated.UiModel, DialogueModel = updated.DialogueModel, RecoveryModel = updated.RecoveryModel
                };
            }
            catch (Exception error)
            {
                MessageBox.Show(dialog, StudioStrings.Error(error), dialog.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SetSpecialistModels(updated);
            SupervisorModelInput.Text = updated.SupervisorModel;
            ReviewerModelInput.Text = updated.ReviewerModel;
            dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() == true)
        {
            RefreshProviderSummary();
            Notify(L("حُفظت نماذج الأدوار للمشروع.", "Role models saved for this project."), NoticeKind.Success);
        }
    }
}
