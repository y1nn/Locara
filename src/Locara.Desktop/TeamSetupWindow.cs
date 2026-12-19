using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class TeamSetupWindow : Window
{
    internal TeamPlan? Plan { get; private set; }

    internal TeamSetupWindow(TeamPlan initial, ProviderOptions options, Func<TeamSettings, Task<TeamPlan>> capture)
    {
        Title = StudioStrings.L("تشغيل فريق الترجمة", "Run translation team");
        Width = 760;
        Height = 645;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, StudioStrings.L("يراجع الفريق النتائج ويصحّح الملاحظات ضمن سقف التشغيل.", "The team reviews results and corrects issues within the run budget."));
        var actions = DialogLayout.AddFooter(layout);
        var start = new Button { Content = StudioStrings.L("ابدأ التعريب", "Start translation"), IsDefault = true };
        start.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        actions.Children.Add(start);
        actions.Children.Add(DialogLayout.CancelButton());
        var content = new StackPanel();
        string endpoint = ApiProvider.ResolveEndpoint(options).Authority;
        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium };
        content.Children.Add(summary);
        var route = new TextBlock
        {
            Text = $"{options.Provider} · {options.Model} · {endpoint}",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4)
        };
        route.SetResourceReference(StyleProperty, "TabularMonoTextStyle");
        route.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        content.Children.Add(route);
        var limits = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DialogLayout.SetMetrics(limits, (StudioStrings.L("سقف الطلبات", "Request limit"), options.MaxRequests.ToString("N0")),
            (StudioStrings.L("سقف أحرف المدخلات", "Input character limit"), options.MaxCharacters.ToString("N0")));
        content.Children.Add(limits);
        void UpdateSummary(TeamPlan plan) => DialogLayout.SetMetrics(summary,
            (StudioStrings.L("نصوص", "Strings"), plan.Batches.Sum(batch => batch.Rows.Length).ToString("N0")),
            (StudioStrings.L("أقسام", "Sections"), plan.Batches.Select(batch => batch.Section).Distinct().Count().ToString("N0")),
            (StudioStrings.L("مترجمون", "Translators"), plan.Workers.ToString("N0")));
        UpdateSummary(initial);

        var style = Field(content, StudioStrings.L("أسلوب المشروع", "Project style"), initial.Settings.Style, multiline: true);
        var advanced = new StackPanel { Margin = new Thickness(8) };
        var workers = new ComboBox { Margin = new Thickness(0, 4, 0, 4) };
        foreach (string name in new[] { StudioStrings.L("تلقائي", "Automatic"), StudioStrings.L("مترجم واحد", "One translator"), StudioStrings.L("مترجمان", "Two translators"), StudioStrings.L("3 مترجمين", "3 translators"), StudioStrings.L("4 مترجمين", "4 translators") }) workers.Items.Add(name);
        workers.SelectedIndex = initial.Settings.Workers;
        advanced.Children.Add(new TextBlock { Text = StudioStrings.L("عدد المترجمين", "Translators") });
        advanced.Children.Add(workers);
        var supervisor = Field(advanced, StudioStrings.L("تعليمات المشرف", "Supervisor instructions"), initial.Settings.Supervisor, multiline: true);
        var translator = Field(advanced, StudioStrings.L("تعليمات المترجم", "Translator instructions"), initial.Settings.Translator, multiline: true);
        var reviewer = Field(advanced, StudioStrings.L("تعليمات المراجع", "Reviewer instructions"), initial.Settings.Reviewer, multiline: true);
        var supervisorModel = Field(advanced, StudioStrings.L("نموذج المشرف عند التخصيص", "Custom supervisor model"), initial.Settings.SupervisorModel);
        var translatorModel = Field(advanced, StudioStrings.L("نموذج المترجم عند التخصيص", "Custom translator model"), initial.Settings.TranslatorModel);
        var reviewerModel = Field(advanced, StudioStrings.L("نموذج المراجع عند التخصيص", "Custom reviewer model"), initial.Settings.ReviewerModel);
        var reset = new Button { Content = StudioStrings.L("استعادة قوالب الأدوار", "Restore role templates"), HorizontalAlignment = HorizontalAlignment.Right };
        reset.Click += (_, _) => { supervisor.Clear(); translator.Clear(); reviewer.Clear(); };
        advanced.Children.Add(reset);
        content.Children.Add(new Expander { Header = StudioStrings.L("الأدوار والنماذج", "Roles and models"), Content = advanced, Margin = new Thickness(0, 10, 0, 0) });
        var issue = new TextBlock { TextWrapping = TextWrapping.Wrap };
        issue.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        content.Children.Add(issue);
        var preview = new Button { Content = StudioStrings.L("عرض تعليمات الأدوار", "View role instructions"), HorizontalAlignment = HorizontalAlignment.Right };
        content.Children.Add(preview);

        TeamSettings Settings() => new(style.Text.Trim(), supervisor.Text.Trim(), translator.Text.Trim(), reviewer.Text.Trim(),
            supervisorModel.Text.Trim(), translatorModel.Text.Trim(), reviewerModel.Text.Trim(), workers.SelectedIndex);
        int summaryRequest = 0;
        workers.SelectionChanged += async (_, _) =>
        {
            int request = ++summaryRequest;
            try
            {
                var plan = await capture(Settings());
                if (IsLoaded && request == summaryRequest) { UpdateSummary(plan); issue.Text = ""; }
            }
            catch (Exception error) { if (IsLoaded && request == summaryRequest) issue.Text = StudioStrings.Error(error); }
        };
        preview.Click += (_, _) =>
        {
            string prompts = string.Join("\n\n", new[] { (StudioStrings.L("المشرف", "Supervisor"), "supervisor"), (StudioStrings.L("المترجم", "Translator"), "translator"), (StudioStrings.L("المراجع", "Reviewer"), "reviewer") }
                .Select(role => role.Item1 + "\n" + TranslationTeam.PromptPreview(role.Item2, Settings())));
            var promptWindow = new Window
            {
                Owner = this, Title = StudioStrings.L("تعليمات النظام", "System instructions"), Width = 715, Height = 525,
                FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft, UseLayoutRounding = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            ThemeManager.AttachWindow(promptWindow);
            var promptLayout = DialogLayout.Create(promptWindow.Title, StudioStrings.L("تعليمات المشرف والمترجم والمراجع لهذا التشغيل.", "Instructions for the supervisor, translator and reviewer in this run."));
            var close = new Button { Content = StudioStrings.L("إغلاق", "Close") };
            close.SetResourceReference(StyleProperty, "GhostButtonStyle");
            close.Click += (_, _) => promptWindow.Close();
            DialogLayout.AddFooter(promptLayout).Children.Add(close);
            var promptText = new TextBox
            {
                Text = prompts, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            promptLayout.Children.Add(promptText);
            promptWindow.Content = promptLayout;
            System.Windows.Input.FocusManager.SetFocusedElement(promptWindow, promptText);
            promptWindow.ShowDialog();
        };
        start.Click += async (_, _) =>
        {
            summaryRequest++;
            start.IsEnabled = false;
            try
            {
                var plan = await capture(Settings());
                if (!IsLoaded) return;
                Plan = plan;
                DialogResult = true;
            }
            catch (Exception error) { if (IsLoaded) issue.Text = StudioStrings.Error(error); }
            finally { if (IsLoaded) start.IsEnabled = true; }
        };
        layout.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
    }

    private static TextBox Field(Panel panel, string label, string text, bool multiline = false)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 5, 0, 0) });
        var field = new TextBox { Text = text, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap,
            MinHeight = multiline ? 65 : 27, VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
        if (!multiline)
        {
            field.FlowDirection = FlowDirection.LeftToRight;
            field.SetResourceReference(FontFamilyProperty, "MonoFont");
        }
        panel.Children.Add(field);
        return field;
    }
}
