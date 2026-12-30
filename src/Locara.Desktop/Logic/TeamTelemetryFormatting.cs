using Locara.Core;

namespace Locara.Desktop;

internal sealed record ProfileChoice(string Key, string Label);

internal sealed record IdleSavedScopePresentation(
    string ScopeText,
    string? RetryButtonText,
    string? PreviewButtonText);

internal static class TeamTelemetryFormatting
{
    internal static IEnumerable<ArabicPromptPreset> LocalizePresets(bool english) =>
        ArabicPromptPresets.All.Select(p => !english ? p : p with
        {
            Name = p.Id switch
            {
                "balanced" => "Balanced (recommended)",
                "story-rpg" => "Story and cinematic RPG",
                "action-ui" => "Compact action UI",
                "scifi-sim" => "Science fiction and simulation",
                "fantasy-lore" => "Epic fantasy and history",
                "indie-light" => "Lighthearted and humorous",
                _ => p.Id
            }
        });

    internal static string FormatModelBadge(string? profile, string? model, bool english)
    {
        string p = SavedProviderProfile.FormatDisplayName((profile ?? "").Trim(), english);
        string m = (model ?? "").Trim();
        if (p.Length > 0 && m.Length > 0) return $"{p} · {m}";
        return m.Length > 0 ? m : p;
    }

    internal static List<ProfileChoice> BuildRoleProfileChoices(
        IReadOnlyList<SavedProviderProfile> profiles,
        string defaultLabel,
        bool english)
    {
        var choices = new List<ProfileChoice>(profiles.Count + 1) { new("", defaultLabel) };
        foreach (var profile in profiles)
        {
            string subtitle = string.IsNullOrWhiteSpace(profile.Model) ? profile.Provider : $"{profile.Provider} · {profile.Model}";
            string display = SavedProviderProfile.FormatDisplayName(profile.Name, english);
            choices.Add(new(profile.Name, $"{display} ({subtitle})"));
        }
        return choices;
    }

    internal static string FormatTokenBreakdown(long inputTokens, long outputTokens, long totalTokens,
        long cachedInputTokens, bool english)
    {
        long thinking = Math.Max(0, totalTokens - inputTokens - outputTokens);
        string inPart = cachedInputTokens > 0
            ? (english ? $"Input {inputTokens:N0} (cached {cachedInputTokens:N0})" : $"دخل: {inputTokens:N0} (كاش: {cachedInputTokens:N0})")
            : (english ? $"Input {inputTokens:N0}" : $"دخل: {inputTokens:N0}");
        return thinking > 0
            ? (english ? $"{inPart} · Output {outputTokens:N0} · Reasoning {thinking:N0}" : $"{inPart} · خرج: {outputTokens:N0} · تفكير: {thinking:N0}")
            : (english ? $"{inPart} · Output {outputTokens:N0}" : $"{inPart} · خرج: {outputTokens:N0}");
    }

    internal static double CalculateProgressPercent(int completed, int total) =>
        total == 0 ? 0 : completed * 100.0 / total;

    internal static string FormatProgressText(int completed, int total, bool english)
    {
        double percent = CalculateProgressPercent(completed, total);
        return english
            ? $"{completed:N0} / {total:N0} {(total == 1 ? "batch" : "batches")} ({percent:0.0}%)"
            : $"{completed:N0} / {total:N0} دفعة ({percent:0.0}%)";
    }

    internal static string FormatTokensTotal(TranslationUsage usage, bool english) =>
        usage.TotalTokens > 0
            ? usage.TotalTokens.ToString("N0")
            : (english ? $"{usage.Characters:N0} characters" : $"{usage.Characters:N0} حرف");

    internal static string FormatRequestsText(int requests, bool english) =>
        english
            ? (requests == 1 ? "1 request" : $"{requests:N0} requests")
            : $"{requests:N0} طلب";

    internal static string FormatSavedCount(TeamProgress status) => status.Outcome is { } lines
        ? $"{lines.Translated:N0} / {lines.Eligible:N0}"
        : status.Saved.ToString("N0");

    internal static string FormatIncompleteTitle(TeamProgress status, bool english)
    {
        if (status.Unknown > 0)
            return english ? "Interrupted request · check usage before resuming" : "طلب منقطع · راجع التكلفة قبل الاستئناف";
        if (status.Completed < status.Total)
            return english ? "Saved run ready to resume" : "تشغيل محفوظ جاهز للاستئناف";
        if (status.Outcome is { Unresolved: > 0 } lines)
            return english ? $"Batches finished · lines still pending ({lines.Unresolved:N0})" : $"انتهت الدفعات · نصوص معلّقة ({lines.Unresolved:N0})";
        return english ? "Check the saved scope and skipped lines" : "راجع النطاق والنصوص المتجاوَزة";
    }

    internal static string FormatTeamStatus(TeamProgress value, bool english, Func<string, string>? diagnosticFormatter = null)
    {
        string summary = value.Outcome is { } lines
            ? RunOutcome.Summary(lines, english)
            : (english ? $"Saved {value.Saved:N0}" : $"حُفظ {value.Saved:N0}");
        if (value.Activity?.Stage == "إعادة محاولة")
            summary = (english ? $"Retrying {value.Activity.RowCount:N0} · " : $"إعادة محاولة {value.Activity.RowCount:N0} · ") + summary;
        else if (value.RetryingMissing)
            summary = (english ? "Retrying · " : "إعادة المحاولة · ") + summary;
        if (value.Unknown > 0)
            return summary + " · " + FormatIncompleteTitle(value, english);
        if (value.PauseReason.Length == 0)
            return summary;
        string reason = diagnosticFormatter != null ? diagnosticFormatter(value.PauseReason) : StudioStrings.Diagnostic(value.PauseReason);
        return summary + " · " + reason;
    }

    internal static string FormatCapacityText(TeamCapacitySnapshot capacity, bool english)
    {
        string text = english
            ? $"Active workers {capacity.ActiveWorkers} · Effective limit {capacity.EffectiveWorkers} of {capacity.RequestedWorkers} requested"
            : $"العمّال النشطون {capacity.ActiveWorkers} · الحد الفعلي {capacity.EffectiveWorkers} من {capacity.RequestedWorkers} مطلوب";
        if (capacity.EffectiveWorkers < capacity.RequestedWorkers)
            text += " · " + ProviderErrorSanitizer.Describe(capacity.Reason, english);
        return text;
    }

    internal static string? FormatSpeedText(int sessionSaved, TimeSpan elapsed, bool english)
    {
        if (elapsed.TotalSeconds < 3 || sessionSaved <= 0) return null;
        double rowsPerMin = sessionSaved / elapsed.TotalMinutes;
        return english ? $"{rowsPerMin:0} lines/min" : $"{rowsPerMin:0} نص/د";
    }

    internal static string? FormatLiveEtaText(int completed, int total, int sessionBatches, TimeSpan elapsed, bool english)
    {
        if (elapsed.TotalSeconds >= 3 && sessionBatches > 0 && completed < total)
        {
            double remainingMin = (total - completed) * (elapsed.TotalMinutes / sessionBatches);
            if (remainingMin < 1)
                return english ? "Under a minute left" : "المتبقي: أقل من دقيقة";
            if (remainingMin < 60)
                return english ? $"~{remainingMin:0} min left" : $"المتبقي ~ {remainingMin:0} د";
            return english ? $"~{remainingMin / 60.0:0.0} h left" : $"المتبقي ~ {remainingMin / 60.0:0.0} س";
        }
        if (completed >= total && total > 0)
            return english ? "Batches finished" : "انتهت الدفعات";
        return null;
    }

    internal static string FormatIdleEtaText(int completed, int total, bool english)
    {
        if (completed < total)
        {
            int remaining = total - completed;
            return english
                ? (remaining == 1 ? "1 batch left" : $"{remaining:N0} batches left")
                : $"متبقي {remaining:N0} دفعة";
        }
        return english ? "Batches finished" : "انتهت الدفعات";
    }

    internal static string FormatIdleModeBadge(TeamPlan? plan, bool english) => plan == null ? "—"
        : plan.Settings.ShortenLength ? (english ? "Shorten UI text" : "اختصار طول الواجهة")
        : plan.Settings.ReviewDrafts ? (english ? "Draft review" : "مراجعة مسودات")
        : plan.Settings.FastMode ? (english ? "Fast mode" : "وضع سريع")
        : plan.Settings.SmartReview ? (english ? "Smart team" : "بوتات ذكية مترابطة")
        : (english ? "Full review" : "مراجعة شاملة");

    internal static string FormatNotesCountText(int notesCount, bool english) =>
        english ? $"Notes · {notesCount:N0}" : $"ملاحظات: {notesCount:N0}";

    internal static string FormatNotesMenuHeader(int notesCount, bool english) => notesCount > 0
        ? (english ? $"Review notes ({notesCount:N0})" : $"ملاحظات المدقق ({notesCount:N0})")
        : (english ? "Reviewer notes" : "ملاحظات المدقق");

    internal static bool CanResume(TeamProgress progress) =>
        progress.Completed < progress.Total || progress.Unknown > 0;

    internal static IdleSavedScopePresentation? FormatSavedScope(TeamProgress progress, bool english)
    {
        if (progress.Outcome is not { } lines) return null;

        string categories = progress.Categories is not { } c ? ""
            : english
                ? $"Dialogue {c.DialogueAndSubtitles:N0} · Menus {c.UiAndSettings:N0} · Quests and items {c.LoreQuestsAndItems:N0} · General {c.GeneralOther:N0}"
                : $"الحوار {c.DialogueAndSubtitles:N0} · القوائم {c.UiAndSettings:N0} · المهام والعناصر {c.LoreQuestsAndItems:N0} · عام {c.GeneralOther:N0}";
        string text = (english ? "Saved session · " : "الجلسة المحفوظة · ") + RunOutcome.Summary(lines, english) + "\n" + categories
            + "\n" + (english
                ? "Resume keeps the saved lines and batches. Workers and speed can change. New categories require a new session, replacing the resume point and keeping drafts."
                : "يحتفظ الاستئناف بالنصوص والدفعات المحددة. يمكن تغيير العمّال ووضع السرعة. تغيير الفئات يتطلب جلسة جديدة تستبدل موضع الاستئناف وتحفظ المسودات.");
        if (lines.Unresolved > lines.Retryable && progress.Completed == progress.Total && progress.Unknown == 0)
            text += "\n" + (english
                ? "Check changed or ineligible lines in the editor before starting another run."
                : "راجع النصوص التي تغيّرت يدويًا أو تعذّر إرسالها بأمان في المحرّر.");

        string? retryText = lines.Retryable > 0
            ? (english ? $"Retry missing lines ({lines.Retryable:N0})" : $"إعادة محاولة النصوص المعلّقة ({lines.Retryable:N0})")
            : null;
        string? previewText = lines.Translated > 0
            ? (english ? "Preview saved drafts" : "معاينة المسودات المحفوظة")
            : null;

        return new IdleSavedScopePresentation(text, retryText, previewText);
    }

    internal static bool IsAgentActive(int workerId, string? rawStage) =>
        workerId > 0 && rawStage is not (null or "" or "انتهى" or "مكتمل" or "متوقف" or "جاهز" or TranslationTeam.ScoutFallbackStage);
}
