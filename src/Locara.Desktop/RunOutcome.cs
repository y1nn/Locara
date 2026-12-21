using Locara.Core;

namespace Locara.Desktop;

internal static class RunOutcome
{
    internal static bool IsComplete(TeamProgress status) =>
        status.Total > 0 && status.Completed >= status.Total && status.Unknown == 0
        && string.IsNullOrWhiteSpace(status.PauseReason) && status.Outcome is { AllTranslated: true };

    internal static bool NeedsAttention(TeamProgress status) =>
        status.Total > 0 && !IsComplete(status);

    internal static string Summary(TeamOutcome lines, bool english) => english
        ? $"Saved {lines.Translated:N0}/{lines.Eligible:N0} · Pending {lines.Unresolved:N0} · Failed {lines.Failed:N0} · Review {lines.Flagged:N0} · Approved {lines.Approved:N0} · Skipped {lines.Skipped:N0} · Unavailable {lines.Stale:N0}"
        : $"محفوظ {lines.Translated:N0}/{lines.Eligible:N0} · معلّق {lines.Unresolved:N0} · تعذّر {lines.Failed:N0} · للمراجعة {lines.Flagged:N0} · معتمد {lines.Approved:N0} · متجاوز {lines.Skipped:N0} · غير متاح {lines.Stale:N0}";

    internal static bool HasImportWarnings(int saved, int skipped, int missing, int warnings) =>
        saved == 0 || skipped > 0 || missing > 0 || warnings > 0;
}
