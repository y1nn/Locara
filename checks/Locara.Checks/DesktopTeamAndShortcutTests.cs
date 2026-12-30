using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class DesktopTeamAndShortcutTests
{
    [Fact]
    public void TeamTelemetryFormattingCoversPresetsBadgesTokensStatusEtaAndSavedScope()
    {
        var enPresets = TeamTelemetryFormatting.LocalizePresets(english: true).ToList();
        var arPresets = TeamTelemetryFormatting.LocalizePresets(english: false).ToList();
        Assert.Equal(arPresets.Count, enPresets.Count);
        foreach (var preset in enPresets)
            Assert.DoesNotMatch("[ء-ي]", preset.Name);

        Assert.Equal("Default · gpt-4o", TeamTelemetryFormatting.FormatModelBadge("الافتراضي", "gpt-4o", english: true));
        Assert.Equal("Ollama (local)", TeamTelemetryFormatting.FormatModelBadge("Ollama (محلي)", "", english: true));
        Assert.Equal("gemini-2.5", TeamTelemetryFormatting.FormatModelBadge("", "gemini-2.5", english: false));

        var profiles = new List<SavedProviderProfile>
        {
            new("p1", "الافتراضي", "openai", "gpt-4o", null, ""),
            new("p2", "Ollama (محلي)", "openai-compatible", "", "http://127.0.0.1:11434/v1", "")
        };
        var choices = TeamTelemetryFormatting.BuildRoleProfileChoices(profiles, "Default (active)", english: true);
        Assert.Equal(3, choices.Count);
        Assert.Equal("", choices[0].Key);
        Assert.Equal("Default (openai · gpt-4o)", choices[1].Label);
        Assert.Equal("Ollama (local) (openai-compatible)", choices[2].Label);

        string breakdownEn = TeamTelemetryFormatting.FormatTokenBreakdown(1000, 500, 1800, 250, english: true);
        Assert.Contains("cached 250", breakdownEn, StringComparison.Ordinal);
        Assert.Contains("Reasoning 300", breakdownEn, StringComparison.Ordinal);
        Assert.DoesNotMatch("[ء-ي]", breakdownEn);

        string breakdownAr = TeamTelemetryFormatting.FormatTokenBreakdown(1000, 500, 1500, 0, english: false);
        Assert.Contains("دخل:", breakdownAr, StringComparison.Ordinal);
        Assert.DoesNotContain("تفكير:", breakdownAr, StringComparison.Ordinal);

        Assert.Equal(0, TeamTelemetryFormatting.CalculateProgressPercent(0, 0));
        Assert.Equal(50.0, TeamTelemetryFormatting.CalculateProgressPercent(1, 2), 3);
        Assert.Contains("1 batch", TeamTelemetryFormatting.FormatProgressText(1, 1, english: true), StringComparison.Ordinal);
        Assert.Contains("2 batches", TeamTelemetryFormatting.FormatProgressText(1, 2, english: true), StringComparison.Ordinal);

        Assert.Equal("1 request", TeamTelemetryFormatting.FormatRequestsText(1, english: true));
        Assert.Equal("2 requests", TeamTelemetryFormatting.FormatRequestsText(2, english: true));
        Assert.Contains("characters", TeamTelemetryFormatting.FormatTokensTotal(new TranslationUsage(1, 500), english: true), StringComparison.Ordinal);
        Assert.Equal("1,200", TeamTelemetryFormatting.FormatTokensTotal(new TranslationUsage(1, 500, 600, 600, 1200), english: true));

        var partialProgress = new TeamProgress(
            Completed: 2,
            Total: 5,
            Unknown: 0,
            Saved: 20,
            Usage: new TranslationUsage(4, 1000),
            PauseReason: "Paused by user")
        {
            Outcome = new TeamOutcome(Eligible: 50, Translated: 20, Retryable: 10),
            Categories = new ContentCategoryCounts(Total: 20, DialogueAndSubtitles: 10, UiAndSettings: 5, LoreQuestsAndItems: 3, GeneralOther: 2),
            RetryingMissing = true
        };

        Assert.Equal("20 / 50", TeamTelemetryFormatting.FormatSavedCount(partialProgress));
        Assert.True(TeamTelemetryFormatting.CanResume(partialProgress));
        Assert.Equal("Saved run ready to resume", TeamTelemetryFormatting.FormatIncompleteTitle(partialProgress, english: true));
        Assert.Contains("Interrupted request", TeamTelemetryFormatting.FormatIncompleteTitle(partialProgress with { Unknown = 1 }, english: true), StringComparison.Ordinal);
        Assert.Contains("lines still pending", TeamTelemetryFormatting.FormatIncompleteTitle(partialProgress with { Completed = 5 }, english: true), StringComparison.Ordinal);

        string status = TeamTelemetryFormatting.FormatTeamStatus(partialProgress, english: true, diagnosticFormatter: s => s);
        Assert.StartsWith("Retrying · ", status, StringComparison.Ordinal);
        Assert.Contains("Paused by user", status, StringComparison.Ordinal);

        var throttled = new TeamCapacitySnapshot(RequestedWorkers: 4, EffectiveWorkers: 2, ActiveWorkers: 2, Reason: ProviderErrorKind.RateLimited);
        string capText = TeamTelemetryFormatting.FormatCapacityText(throttled, english: true);
        Assert.Contains("Effective limit 2 of 4", capText, StringComparison.Ordinal);

        Assert.Null(TeamTelemetryFormatting.FormatSpeedText(10, TimeSpan.FromSeconds(2), english: true));
        Assert.Equal("60 lines/min", TeamTelemetryFormatting.FormatSpeedText(10, TimeSpan.FromSeconds(10), english: true));

        Assert.Null(TeamTelemetryFormatting.FormatLiveEtaText(1, 4, 1, TimeSpan.FromSeconds(2), english: true));
        Assert.Equal("Under a minute left", TeamTelemetryFormatting.FormatLiveEtaText(1, 2, 1, TimeSpan.FromSeconds(10), english: true));
        Assert.Equal("~5 min left", TeamTelemetryFormatting.FormatLiveEtaText(1, 6, 1, TimeSpan.FromMinutes(1), english: true));
        Assert.Contains("h left", TeamTelemetryFormatting.FormatLiveEtaText(1, 80, 1, TimeSpan.FromMinutes(1), english: true), StringComparison.Ordinal);
        Assert.Equal("Batches finished", TeamTelemetryFormatting.FormatLiveEtaText(5, 5, 1, TimeSpan.FromSeconds(1), english: true));

        Assert.Equal("1 batch left", TeamTelemetryFormatting.FormatIdleEtaText(4, 5, english: true));
        Assert.Equal("3 batches left", TeamTelemetryFormatting.FormatIdleEtaText(2, 5, english: true));
        Assert.Equal("Batches finished", TeamTelemetryFormatting.FormatIdleEtaText(5, 5, english: true));

        var basePlan = new TeamPlan("id", "src", "pkg", "generic", "fp", new TeamSettings(), [], [], [], 1);
        Assert.Equal("—", TeamTelemetryFormatting.FormatIdleModeBadge(null, english: true));
        Assert.Equal("Shorten UI text", TeamTelemetryFormatting.FormatIdleModeBadge(basePlan with { Settings = new TeamSettings(ShortenLength: true) }, english: true));
        Assert.Equal("Draft review", TeamTelemetryFormatting.FormatIdleModeBadge(basePlan with { Settings = new TeamSettings(ReviewDrafts: true) }, english: true));
        Assert.Equal("Fast mode", TeamTelemetryFormatting.FormatIdleModeBadge(basePlan with { Settings = new TeamSettings(FastMode: true) }, english: true));
        Assert.Equal("Smart team", TeamTelemetryFormatting.FormatIdleModeBadge(basePlan with { Settings = new TeamSettings(SmartReview: true) }, english: true));
        Assert.Equal("Full review", TeamTelemetryFormatting.FormatIdleModeBadge(basePlan with { Settings = new TeamSettings(SmartReview: false) }, english: true));

        Assert.Equal("Notes · 3", TeamTelemetryFormatting.FormatNotesCountText(3, english: true));
        Assert.Equal("Review notes (3)", TeamTelemetryFormatting.FormatNotesMenuHeader(3, english: true));
        Assert.Equal("Reviewer notes", TeamTelemetryFormatting.FormatNotesMenuHeader(0, english: true));

        var scope = TeamTelemetryFormatting.FormatSavedScope(partialProgress, english: true);
        Assert.NotNull(scope);
        Assert.Contains("Retry missing lines (10)", scope!.RetryButtonText, StringComparison.Ordinal);
        Assert.Equal("Preview saved drafts", scope.PreviewButtonText);

        Assert.True(TeamTelemetryFormatting.IsAgentActive(1, "يترجم"));
        Assert.False(TeamTelemetryFormatting.IsAgentActive(0, "يترجم"));
        Assert.False(TeamTelemetryFormatting.IsAgentActive(1, "مكتمل"));
        Assert.False(TeamTelemetryFormatting.IsAgentActive(1, TranslationTeam.ScoutFallbackStage));
    }

    [Fact]
    public void KeyboardShortcutRouterRoutesGlobalSettingsAndEditorShortcutsAccurately()
    {
        static ShortcutContext Ctx(
            StudioStage stage = StudioStage.Editor,
            bool tabsEnabled = true,
            Func<StudioStage, bool>? stageEnabled = null,
            bool overlay = false,
            bool running = false,
            bool canMemory = true,
            bool rowsFocus = false,
            bool targetFocus = false) =>
            new(stage, tabsEnabled, stageEnabled ?? (_ => true), overlay, running, canMemory, rowsFocus, targetFocus);

        // Ctrl+0..4 stage jumps & swallowing when disabled.
        var jump = KeyboardShortcutRouter.Resolve(StudioKey.D3, StudioModifiers.Control, Ctx(stage: StudioStage.Library));
        Assert.True(jump.Handled);
        Assert.Equal(StudioShortcutAction.SelectStage, jump.Action);
        Assert.Equal(StudioStage.Editor, jump.TargetStage);

        var disabledJump = KeyboardShortcutRouter.Resolve(StudioKey.D2, StudioModifiers.Control, Ctx(stageEnabled: s => s == StudioStage.Library));
        Assert.True(disabledJump.Handled);
        Assert.Equal(StudioShortcutAction.None, disabledJump.Action);

        // Ctrl+, toggles settings; Escape closes settings only without open overlay.
        var toggleSettings = KeyboardShortcutRouter.Resolve(StudioKey.OemComma, StudioModifiers.Control, Ctx());
        Assert.Equal(StudioShortcutAction.ToggleSettings, toggleSettings.Action);
        Assert.True(toggleSettings.Handled);

        var escOverlay = KeyboardShortcutRouter.Resolve(StudioKey.Escape, StudioModifiers.None, Ctx(stage: StudioStage.Settings, overlay: true));
        Assert.False(escOverlay.Handled);
        var escClose = KeyboardShortcutRouter.Resolve(StudioKey.Escape, StudioModifiers.None, Ctx(stage: StudioStage.Settings, overlay: false));
        Assert.True(escClose.Handled);
        Assert.Equal(StudioShortcutAction.CloseSettings, escClose.Action);

        // Editor shortcuts are gated to Editor stage.
        Assert.False(KeyboardShortcutRouter.Resolve(StudioKey.F, StudioModifiers.Control, Ctx(stage: StudioStage.Files)).Handled);
        Assert.Equal(StudioShortcutAction.FocusSearch, KeyboardShortcutRouter.Resolve(StudioKey.F, StudioModifiers.Control, Ctx()).Action);

        Assert.Equal(StudioShortcutAction.SuggestMemory, KeyboardShortcutRouter.Resolve(StudioKey.M, StudioModifiers.Control, Ctx()).Action);
        Assert.False(KeyboardShortcutRouter.Resolve(StudioKey.M, StudioModifiers.Control, Ctx(running: true)).Handled);
        Assert.False(KeyboardShortcutRouter.Resolve(StudioKey.M, StudioModifiers.Control, Ctx(canMemory: false)).Handled);

        // Rows focus enters target box on Enter/F2.
        Assert.Equal(StudioShortcutAction.FocusInspectorTarget, KeyboardShortcutRouter.Resolve(StudioKey.Enter, StudioModifiers.None, Ctx(rowsFocus: true)).Action);
        Assert.Equal(StudioShortcutAction.FocusInspectorTarget, KeyboardShortcutRouter.Resolve(StudioKey.F2, StudioModifiers.None, Ctx(rowsFocus: true)).Action);

        // Inspector target box shortcuts.
        Assert.Equal(StudioShortcutAction.ApproveAndAdvance, KeyboardShortcutRouter.Resolve(StudioKey.Enter, StudioModifiers.Control, Ctx(targetFocus: true)).Action);
        Assert.Equal(StudioShortcutAction.StepRowUp, KeyboardShortcutRouter.Resolve(StudioKey.Up, StudioModifiers.Alt, Ctx(targetFocus: true)).Action);
        Assert.Equal(StudioShortcutAction.StepRowDown, KeyboardShortcutRouter.Resolve(StudioKey.Down, StudioModifiers.Alt, Ctx(targetFocus: true)).Action);
        var chip = KeyboardShortcutRouter.Resolve(StudioKey.D4, StudioModifiers.Alt, Ctx(targetFocus: true));
        Assert.Equal(StudioShortcutAction.InsertTokenChip, chip.Action);
        Assert.Equal(3, chip.TokenChipIndex);
        Assert.Equal(StudioShortcutAction.ExitInspectorFocus, KeyboardShortcutRouter.Resolve(StudioKey.Escape, StudioModifiers.None, Ctx(targetFocus: true)).Action);

        Assert.Equal(StudioStage.Packages, KeyboardShortcutRouter.ResolveSettingsReturnStage(StudioStage.Packages, lastStageEnabled: true));
        Assert.Equal(StudioStage.Library, KeyboardShortcutRouter.ResolveSettingsReturnStage(StudioStage.Packages, lastStageEnabled: false));
        Assert.Equal(StudioStage.Library, KeyboardShortcutRouter.ResolveSettingsReturnStage(null, lastStageEnabled: true));
    }
}
