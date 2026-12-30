using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool updatingCategoryChecks;
    private bool updatingEditorCategoryFilter;
    private int categoryCountsRefreshRequest;
    private ContentCategoryCounts lastCategoryCounts = new(0, 0, 0, 0, 0);

    private ContentCategory ReadSelectedContentCategories()
    {
        if (CatDialogueCheck == null || CatUiCheck == null || CatLoreCheck == null || CatGeneralCheck == null)
            return ContentCategory.All;

        ContentCategory mask = ContentCategory.None;
        if (CatDialogueCheck.IsChecked == true) mask |= ContentCategory.DialogueAndSubtitles;
        if (CatUiCheck.IsChecked == true) mask |= ContentCategory.UiAndSettings;
        if (CatLoreCheck.IsChecked == true) mask |= ContentCategory.LoreQuestsAndItems;
        if (CatGeneralCheck.IsChecked == true) mask |= ContentCategory.GeneralOther;
        return mask == ContentCategory.None ? ContentCategory.All : mask;
    }

    private ContentCategory ReadEditorCategoryFilter() =>
        EditorViewLogic.ParseCategoryFilterTag(EditorCategoryFilter?.SelectedValue as string);

    private void ResetEditorCategoryFilterUi()
    {
        if (EditorCategoryFilter == null) return;
        updatingEditorCategoryFilter = true;
        try { EditorCategoryFilter.SelectedIndex = 0; }
        finally { updatingEditorCategoryFilter = false; }
        UpdateEditorClearFiltersVisibility();
    }

    private void ApplySelectedCategoriesToUi(ContentCategory mask)
    {
        if (CatDialogueCheck == null || CatUiCheck == null || CatLoreCheck == null || CatGeneralCheck == null)
            return;

        ContentCategory effective = EditorViewLogic.NormalizeSelectedCategories(mask);

        updatingCategoryChecks = true;
        try
        {
            CatDialogueCheck.IsChecked = (effective & ContentCategory.DialogueAndSubtitles) != ContentCategory.None;
            CatUiCheck.IsChecked = (effective & ContentCategory.UiAndSettings) != ContentCategory.None;
            CatLoreCheck.IsChecked = (effective & ContentCategory.LoreQuestsAndItems) != ContentCategory.None;
            CatGeneralCheck.IsChecked = (effective & ContentCategory.GeneralOther) != ContentCategory.None;
        }
        finally { updatingCategoryChecks = false; }
    }

    private void ApplyCategoryCountsToUi(ContentCategoryCounts counts)
    {
        lastCategoryCounts = counts;
        if (CatDialogueCheck != null)
            CatDialogueCheck.Content = $"{L("القصة والحوارات", "Dialogue")} ({counts.DialogueAndSubtitles:N0})";
        if (CatUiCheck != null)
            CatUiCheck.Content = $"{L("القوائم والإعدادات", "Menus")} ({counts.UiAndSettings:N0})";
        if (CatLoreCheck != null)
            CatLoreCheck.Content = $"{L("المهام والعناصر", "Quests and items")} ({counts.LoreQuestsAndItems:N0})";
        if (CatGeneralCheck != null)
            CatGeneralCheck.Content = $"{L("نصوص عامة", "General")} ({counts.GeneralOther:N0})";
        UpdateCategoryScopeSummary();
        SchedulePreRunCostEstimate();
    }

    private void UpdateCategoryScopeSummary()
    {
        string summary = StudioCardFormatting.FormatCategoryScopeSummary(
            lastCategoryCounts,
            ReadSelectedContentCategories(),
            TranslationMode?.SelectedValue as string,
            English);

        if (CategoryScopeSummaryText != null)
            CategoryScopeSummaryText.Text = summary;
        UpdateScopeDisclosure();
        if (ScopeSummary != null)
            ScopeSummary.Text = L("نطاق جلسة جديدة · ", "New session scope · ") + summary;
    }

    private void TranslationModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateCategoryScopeSummary();
            SchedulePreRunCostEstimate();
        }
    }

    private async void RefreshContentCategoriesAsync()
    {
        int request = ++categoryCountsRefreshRequest;
        if (projectPath is not { } path)
        {
            ApplySelectedCategoriesToUi(ContentCategory.All);
            ApplyCategoryCountsToUi(new ContentCategoryCounts(0, 0, 0, 0, 0));
            return;
        }

        try
        {
            var data = await Task.Run(() =>
            {
                using var project = ProjectStore.OpenReadOnly(path);
                var projSettings = new ProjectSettings(project);
                ContentCategory saved = projSettings.SelectedContentCategories;
                string engine = projSettings.ScannedEngine;
                var units = project.Units(limit: -1);
                var counts = ContentCategoryClassifier.Count(units, engine);
                return (Saved: saved, Counts: counts);
            });

            if (!IsLoaded || request != categoryCountsRefreshRequest || projectPath != path)
                return;

            ApplySelectedCategoriesToUi(data.Saved);
            ApplyCategoryCountsToUi(data.Counts);
            if (Rows?.SelectedItem is Unit selectedRow && InspectorTargetBox?.IsKeyboardFocusWithin != true)
                PopulateEditorInspector(selectedRow);
        }
        catch (Exception)
        {
            // Keep last displayed category state if the store is temporarily busy.
        }
    }

    private void PersistSelectedContentCategories(ContentCategory mask)
    {
        if (projectPath is not { } path) return;
        try
        {
            using var project = new ProjectStore(path);
            new ProjectSettings(project).SelectedContentCategories = mask;
            UpdateOverview();
        }
        catch (Exception error)
        {
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void ContentCategoryCheckChanged(object sender, RoutedEventArgs e)
    {
        if (updatingCategoryChecks || !IsLoaded) return;

        ContentCategory mask = ContentCategory.None;
        if (CatDialogueCheck?.IsChecked == true) mask |= ContentCategory.DialogueAndSubtitles;
        if (CatUiCheck?.IsChecked == true) mask |= ContentCategory.UiAndSettings;
        if (CatLoreCheck?.IsChecked == true) mask |= ContentCategory.LoreQuestsAndItems;
        if (CatGeneralCheck?.IsChecked == true) mask |= ContentCategory.GeneralOther;

        if (mask == ContentCategory.None)
        {
            if (sender is CheckBox box)
            {
                updatingCategoryChecks = true;
                try { box.IsChecked = true; }
                finally { updatingCategoryChecks = false; }
            }
            Notify(StudioStrings.L("يجب اختيار فئة واحدة على الأقل للتعريب.", "Select at least one translation category."), NoticeKind.Warning);
            UpdateCategoryScopeSummary();
            return;
        }

        PersistSelectedContentCategories(mask);
        UpdateCategoryScopeSummary();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
        if (Rows?.SelectedItem is Unit selectedRow && InspectorTargetBox?.IsKeyboardFocusWithin != true)
            PopulateEditorInspector(selectedRow);
    }

    private void SelectAllCategoriesClick(object sender, RoutedEventArgs e)
    {
        ApplySelectedCategoriesToUi(ContentCategory.All);
        PersistSelectedContentCategories(ContentCategory.All);
        UpdateCategoryScopeSummary();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
        if (Rows?.SelectedItem is Unit selectedRow && InspectorTargetBox?.IsKeyboardFocusWithin != true)
            PopulateEditorInspector(selectedRow);
        Notify(StudioStrings.L("تم تحديد جميع فئات النصوص للتعريب.", "All text categories selected."));
    }

    private void SelectDialogueOnlyCategoriesClick(object sender, RoutedEventArgs e)
    {
        ApplySelectedCategoriesToUi(ContentCategory.DialogueAndSubtitles);
        PersistSelectedContentCategories(ContentCategory.DialogueAndSubtitles);
        UpdateCategoryScopeSummary();
        RefreshQaGate();
        SchedulePreRunCostEstimate();
        if (Rows?.SelectedItem is Unit selectedRow && InspectorTargetBox?.IsKeyboardFocusWithin != true)
            PopulateEditorInspector(selectedRow);
        Notify(StudioStrings.L("تم تحديد فئة «القصة والحوارات» فقط — ستبقى القوائم والإعدادات بالإنجليزية.", "Only story and dialogue selected. Menus and settings will remain in English."));
    }

    private async void ChangeEditorCategoryFilter(object sender, SelectionChangedEventArgs e)
    {
        if (updatingEditorCategoryFilter || !IsLoaded || openingProject || projectPath == null) return;
        UpdateEditorClearFiltersVisibility();
        if (!SaveEdits()) return;
        offset = 0;
        await RefreshRows(rememberView: false);
    }
}
