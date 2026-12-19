using Locara.Core;

namespace Locara.Desktop;

internal static class RunOutcome
{
    internal static bool IsComplete(TeamProgress status) =>
        status.Total > 0 && status.Completed >= status.Total && status.Unknown == 0
        && string.IsNullOrWhiteSpace(status.PauseReason);

    internal static bool HasImportWarnings(int saved, int skipped, int missing, int warnings) =>
        saved == 0 || skipped > 0 || missing > 0 || warnings > 0;
}
