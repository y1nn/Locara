using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private Window ToolWindow(string title, string id, Panel panel, double width = 660, double height = 540) =>
        DialogUiHelpers.CreateToolWindow(this, title, id, panel, width, height);

    private static TextBlock ToolText(string value) => DialogUiHelpers.CreateToolText(value);

    private static Button ToolButton(string value, string id, RoutedEventHandler action) =>
        DialogUiHelpers.CreateToolButton(value, id, action);

    private async void QualityToolsClick(object sender, RoutedEventArgs e)
    {
        var panel = new StackPanel();
        var dialog = ToolWindow((string)FindResource("UiQualityTools"), "QualityTools", panel, 490, 550);
        string? selected = null;
        if (projectPath == null) panel.Children.Add(ToolText(L("افتح مشروعًا لاستخدام أدواته.", "Open a project to use its tools.")));
        foreach (var (tag, key) in new[] { ("guide", "UiProjectGuide"), ("coverage", "UiScanCoverage"), ("roles", "UiRoleModels"),
            ("dialogue", "UiDialogueReview"), ("preview", "UiArabicInspection"), ("evidence", "UiEvidence"),
            ("memory", "UiWorldMemory"), ("benchmark", "UiLocalBenchmark"), ("output", "UiVerifyOutput") })
        {
            var button = ToolButton((string)FindResource(key), key, (_, _) => { selected = tag; dialog.Close(); });
            button.IsEnabled = projectPath != null || tag == "benchmark";
            panel.Children.Add(button);
        }
        dialog.ShowDialog();
        if (selected != null) await OpenQualityTool(selected);
    }

    private async void QualityToolClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag }) await OpenQualityTool(tag);
    }

    private async Task OpenQualityTool(string tag)
    {
        if (work != null || openingProject || preparingTeam)
        {
            Notify(L("انتظر انتهاء المهمة الحالية.", "Wait for the current task to finish."), NoticeKind.Warning);
            return;
        }
        try
        {
            if (tag == "benchmark") { ShowLocalBenchmark(); return; }
            if (projectPath == null || !SaveEdits()) return;
            switch (tag)
            {
                case "guide": await ShowGuidedWorkflow(projectPath); break;
                case "roles": ShowRoleModels(); break;
                case "preview": OpenArabicPreview(); break;
                case "evidence": ShowEvidenceReport(projectPath); break;
                case "memory": ShowWorldMemory(projectPath); break;
                case "coverage": ShowScanCoverage(); break;
                case "dialogue": ShowDialogueReview(); break;
                case "output": ShowOutputVerification(); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Notify(StudioStrings.Error(ex), NoticeKind.Error); }
    }

    private void ShowWorldMemory(string path)
    {
        WorldMemory original;
        using (var store = ProjectStore.OpenReadOnly(path))
        {
            string scope = store.Get("source_scope");
            if (scope.Length == 0) { Notify(L("اختر مصدرًا أولاً.", "Choose a source first."), NoticeKind.Warning); return; }
            original = WorldMemory.Load(store, scope);
        }

        var dialog = new WorldMemoryWindow(this, (string)FindResource("UiWorldMemory"), path, original, () => projectPath == path);
        dialog.ShowDialog();
        if (dialog.Saved)
            Notify(L("حُفظت ذاكرة المصدر.", "Source memory saved."), NoticeKind.Success);
    }

    private void ShowLocalBenchmark()
    {
        ProviderOptions? options = null;
        try
        {
            var candidate = ReadProvider();
            if (LocalBenchmark.Supports(candidate)) options = candidate;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or SetupException) { }

        var dialog = new LocalBenchmarkWindow(this, (string)FindResource("UiLocalBenchmark"), options, SelectedWorkers());
        dialog.ShowDialog();
    }
}
