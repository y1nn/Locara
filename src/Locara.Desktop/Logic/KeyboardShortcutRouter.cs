namespace Locara.Desktop;

internal enum StudioStage
{
    Library = 0,
    Files = 1,
    Translation = 2,
    Editor = 3,
    Packages = 4,
    Settings = 5
}

[Flags]
internal enum StudioModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4,
    Windows = 8
}

internal enum StudioKey
{
    Other,
    D0,
    D1,
    D2,
    D3,
    D4,
    D5,
    D6,
    D7,
    D8,
    D9,
    OemComma,
    Escape,
    M,
    F,
    Enter,
    F2,
    Up,
    Down
}

internal enum StudioShortcutAction
{
    None,
    SelectStage,
    ToggleSettings,
    CloseSettings,
    SuggestMemory,
    FocusSearch,
    FocusInspectorTarget,
    ApproveAndAdvance,
    StepRowUp,
    StepRowDown,
    InsertTokenChip,
    ExitInspectorFocus
}

internal sealed record ShortcutContext(
    StudioStage ActiveStage,
    bool TabsEnabled,
    Func<StudioStage, bool> IsStageEnabled,
    bool HasOpenOverlayOrMenu,
    bool IsRunning,
    bool CanSuggestMemory,
    bool RowsHasKeyboardFocus,
    bool InspectorTargetHasKeyboardFocus);

internal sealed record ShortcutDecision(
    StudioShortcutAction Action,
    bool Handled,
    StudioStage? TargetStage = null,
    int TokenChipIndex = -1)
{
    internal static ShortcutDecision Unhandled { get; } = new(StudioShortcutAction.None, Handled: false);
    internal static ShortcutDecision Swallowed { get; } = new(StudioShortcutAction.None, Handled: true);
}

internal static class KeyboardShortcutRouter
{
    internal static ShortcutDecision Resolve(StudioKey key, StudioModifiers modifiers, ShortcutContext context)
    {
        if (modifiers == StudioModifiers.Control && key is >= StudioKey.D0 and <= StudioKey.D4)
        {
            StudioStage target = (StudioStage)(key - StudioKey.D0);
            return context.TabsEnabled && context.IsStageEnabled(target)
                ? new ShortcutDecision(StudioShortcutAction.SelectStage, Handled: true, TargetStage: target)
                : ShortcutDecision.Swallowed;
        }

        if (modifiers == StudioModifiers.Control && key == StudioKey.OemComma)
        {
            return context.TabsEnabled && context.IsStageEnabled(StudioStage.Settings)
                ? new ShortcutDecision(StudioShortcutAction.ToggleSettings, Handled: true)
                : ShortcutDecision.Swallowed;
        }

        if (modifiers == StudioModifiers.None && key == StudioKey.Escape && context.ActiveStage == StudioStage.Settings)
        {
            return context.HasOpenOverlayOrMenu
                ? ShortcutDecision.Unhandled
                : new ShortcutDecision(StudioShortcutAction.CloseSettings, Handled: true);
        }

        if (context.ActiveStage != StudioStage.Editor)
            return ShortcutDecision.Unhandled;

        if (modifiers == StudioModifiers.Control && key == StudioKey.M && !context.IsRunning && context.CanSuggestMemory)
            return new ShortcutDecision(StudioShortcutAction.SuggestMemory, Handled: true);

        if (modifiers == StudioModifiers.Control && key == StudioKey.F)
            return new ShortcutDecision(StudioShortcutAction.FocusSearch, Handled: true);

        if (context.RowsHasKeyboardFocus && modifiers == StudioModifiers.None && key is StudioKey.Enter or StudioKey.F2)
            return new ShortcutDecision(StudioShortcutAction.FocusInspectorTarget, Handled: true);

        if (context.InspectorTargetHasKeyboardFocus)
        {
            if (modifiers == StudioModifiers.Control && key == StudioKey.Enter)
                return new ShortcutDecision(StudioShortcutAction.ApproveAndAdvance, Handled: true);
            if (modifiers == StudioModifiers.Alt && key == StudioKey.Up)
                return new ShortcutDecision(StudioShortcutAction.StepRowUp, Handled: true);
            if (modifiers == StudioModifiers.Alt && key == StudioKey.Down)
                return new ShortcutDecision(StudioShortcutAction.StepRowDown, Handled: true);
            if (modifiers == StudioModifiers.Alt && key is >= StudioKey.D1 and <= StudioKey.D9)
                return new ShortcutDecision(StudioShortcutAction.InsertTokenChip, Handled: true, TokenChipIndex: key - StudioKey.D1);
            if (modifiers == StudioModifiers.None && key == StudioKey.Escape)
                return new ShortcutDecision(StudioShortcutAction.ExitInspectorFocus, Handled: true);
        }

        return ShortcutDecision.Unhandled;
    }

    internal static StudioStage ResolveSettingsReturnStage(StudioStage? lastNonSettingsStage, bool lastStageEnabled) =>
        lastNonSettingsStage is { } prev && lastStageEnabled ? prev : StudioStage.Library;
}
