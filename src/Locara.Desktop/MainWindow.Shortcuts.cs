using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Locara.Desktop;

public partial class MainWindow
{
    private TabItem? lastNonSettingsStage;

    private static StudioKey MapStudioKey(Key key) => key switch
    {
        Key.D0 => StudioKey.D0,
        Key.D1 => StudioKey.D1,
        Key.D2 => StudioKey.D2,
        Key.D3 => StudioKey.D3,
        Key.D4 => StudioKey.D4,
        Key.D5 => StudioKey.D5,
        Key.D6 => StudioKey.D6,
        Key.D7 => StudioKey.D7,
        Key.D8 => StudioKey.D8,
        Key.D9 => StudioKey.D9,
        Key.OemComma => StudioKey.OemComma,
        Key.Escape => StudioKey.Escape,
        Key.M => StudioKey.M,
        Key.F => StudioKey.F,
        Key.Enter => StudioKey.Enter,
        Key.F2 => StudioKey.F2,
        Key.Up => StudioKey.Up,
        Key.Down => StudioKey.Down,
        _ => StudioKey.Other
    };

    private static StudioModifiers MapStudioModifiers(ModifierKeys modifiers)
    {
        StudioModifiers result = StudioModifiers.None;
        if ((modifiers & ModifierKeys.Control) != 0) result |= StudioModifiers.Control;
        if ((modifiers & ModifierKeys.Alt) != 0) result |= StudioModifiers.Alt;
        if ((modifiers & ModifierKeys.Shift) != 0) result |= StudioModifiers.Shift;
        if ((modifiers & ModifierKeys.Windows) != 0) result |= StudioModifiers.Windows;
        return result;
    }

    private StudioStage StageForTab(TabItem? tab) => tab == FilesPage ? StudioStage.Files
        : tab == TranslationPage ? StudioStage.Translation
        : tab == EditorPage ? StudioStage.Editor
        : tab == PackagesPage ? StudioStage.Packages
        : tab == SettingsPage ? StudioStage.Settings
        : StudioStage.Library;

    private TabItem TabForStage(StudioStage stage) => stage switch
    {
        StudioStage.Files => FilesPage,
        StudioStage.Translation => TranslationPage,
        StudioStage.Editor => EditorPage,
        StudioStage.Packages => PackagesPage,
        StudioStage.Settings => SettingsPage,
        _ => LibraryPage
    };

    private bool IsStageNavEnabled(StudioStage stage) => stage switch
    {
        StudioStage.Library => NavLibrary.IsEnabled,
        StudioStage.Files => NavFiles.IsEnabled,
        StudioStage.Translation => NavTranslation.IsEnabled,
        StudioStage.Editor => NavEditor.IsEnabled,
        StudioStage.Packages => NavPackages.IsEnabled,
        StudioStage.Settings => NavSettings.IsEnabled,
        _ => false
    };

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool hasOverlay = modifiers == ModifierKeys.None && key == Key.Escape && Tabs.SelectedItem == SettingsPage
            && (InputManager.Current.IsInMenuMode || HasOpenOverlay(AtlasHeader) || HasOpenOverlay(Tabs));
        var context = new ShortcutContext(
            ActiveStage: StageForTab(Tabs.SelectedItem as TabItem),
            TabsEnabled: Tabs.IsEnabled,
            IsStageEnabled: IsStageNavEnabled,
            HasOpenOverlayOrMenu: hasOverlay,
            IsRunning: work != null,
            CanSuggestMemory: SuggestFromMemory.IsEnabled,
            RowsHasKeyboardFocus: Rows.IsKeyboardFocusWithin,
            InspectorTargetHasKeyboardFocus: InspectorTargetBox.IsKeyboardFocused);

        var decision = KeyboardShortcutRouter.Resolve(MapStudioKey(key), MapStudioModifiers(modifiers), context);
        if (!decision.Handled) return;

        switch (decision.Action)
        {
            case StudioShortcutAction.None:
                e.Handled = true;
                break;
            case StudioShortcutAction.SelectStage:
                e.Handled = true;
                if (decision.TargetStage is { } target) SelectStage(TabForStage(target));
                break;
            case StudioShortcutAction.ToggleSettings:
                e.Handled = true;
                if (Tabs.SelectedItem == SettingsPage)
                {
                    var returnStage = KeyboardShortcutRouter.ResolveSettingsReturnStage(
                        lastNonSettingsStage == null ? null : StageForTab(lastNonSettingsStage),
                        lastNonSettingsStage?.IsEnabled == true);
                    SelectStage(TabForStage(returnStage));
                }
                else
                {
                    SelectStage(SettingsPage);
                }
                break;
            case StudioShortcutAction.CloseSettings:
                e.Handled = true;
                {
                    var returnStage = KeyboardShortcutRouter.ResolveSettingsReturnStage(
                        lastNonSettingsStage == null ? null : StageForTab(lastNonSettingsStage),
                        lastNonSettingsStage?.IsEnabled == true);
                    SelectStage(TabForStage(returnStage));
                }
                break;
            case StudioShortcutAction.SuggestMemory:
                e.Handled = true;
                SuggestMemory(SuggestFromMemory, new RoutedEventArgs());
                break;
            case StudioShortcutAction.FocusSearch:
                e.Handled = true;
                Search.Focus();
                Search.SelectAll();
                break;
            case StudioShortcutAction.FocusInspectorTarget:
                e.Handled = InspectorTargetBox.Focus();
                break;
            case StudioShortcutAction.ApproveAndAdvance:
                e.Handled = true;
                ApproveSelectedAndAdvance();
                break;
            case StudioShortcutAction.StepRowUp:
                e.Handled = true;
                StepInspectorRow(-1);
                break;
            case StudioShortcutAction.StepRowDown:
                e.Handled = true;
                StepInspectorRow(1);
                break;
            case StudioShortcutAction.InsertTokenChip:
                e.Handled = true;
                if (decision.TokenChipIndex >= 0 && decision.TokenChipIndex < InspectorTokensList.Items.Count
                    && InspectorTokensList.Items[decision.TokenChipIndex] is TokenChipItem chip)
                    InsertProtectedToken(chip.Token);
                break;
            case StudioShortcutAction.ExitInspectorFocus:
                e.Handled = true;
                if (FocusWriting.IsChecked == true)
                {
                    FocusWriting.IsChecked = false;
                    ToggleWritingFocus(sender, e);
                }
                Rows.Focus();
                break;
        }
    }

    private async void StepInspectorRow(int step)
    {
        if (!Rows.IsEnabled || Rows.SelectedIndex < 0 || !SaveEdits(commit: false)) return;
        int index = Rows.SelectedIndex + step;
        if (index < 0 || index >= Rows.Items.Count)
        {
            if (step < 0 ? !EditorPrevBtn.IsEnabled : !EditorNextBtn.IsEnabled) return;
            offset = Math.Max(0, offset + step * 100);
            int request = editorRequest + 1;
            await RefreshRows(rememberView: true, useCategoryCache: true);
            if (editorRequest != request || Rows.Items.Count == 0 || Tabs.SelectedItem != EditorPage) return;
            index = step < 0 ? Rows.Items.Count - 1 : 0;
        }
        Rows.SelectedIndex = index;
        Rows.ScrollIntoView(Rows.SelectedItem);
        InspectorTargetBox.Focus();
    }
}
