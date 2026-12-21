using System.Globalization;

namespace Locara.Core;

internal static class TeamBatchPlanner
{
    private static readonly StringComparer LocatorOrder =
        StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering);

    public static bool UsesCategoryModels(TeamSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.UiModel) || !string.IsNullOrWhiteSpace(settings.DialogueModel);

    public static string TranslationModel(TeamSettings settings, string fallback, string engine,
        string path, string locator, string context, string source)
    {
        if (!UsesCategoryModels(settings)) return fallback;
        var model = ContentCategoryClassifier.Classify(path, locator, context, source, engine) switch
        {
            ContentCategory.UiAndSettings => settings.UiModel,
            ContentCategory.DialogueAndSubtitles => settings.DialogueModel,
            _ => null
        };
        return string.IsNullOrWhiteSpace(model) ? fallback : model.Trim();
    }

    // Input is already filtered and de-duplicated by unit ID. Preserve section discovery order.
    public static IEnumerable<(string Section, List<Unit> Rows, int SourceChars)> Partition(
        IEnumerable<Unit> units, ProviderOptions options, TeamSettings settings)
    {
        int size = Math.Clamp(settings.BatchSize > 0 ? settings.BatchSize : options.BatchSize, 1, 80);
        foreach (var section in units.GroupBy(TranslationTeam.SectionName, StringComparer.Ordinal))
        {
            var rows = new List<Unit>();
            int chars = 0;
            foreach (var row in section.OrderBy(row => row.Locator, LocatorOrder))
            {
                if (rows.Count > 0 && (rows.Count >= size || row.Source.Length > 8000 - chars))
                {
                    yield return (section.Key, rows, chars);
                    rows = [];
                    chars = 0;
                }
                rows.Add(row);
                chars += row.Source.Length;
            }
            if (rows.Count > 0)
                yield return (section.Key, rows, chars);
        }
    }

    public static int ResolveWorkers(int requested, int maxRequests, bool multipleSections, int batches)
    {
        int auto = (multipleSections || batches >= 4) && maxRequests > batches * 2L ? 4 : 1;
        return Math.Clamp(requested > 0 ? requested : auto, 1, Math.Max(1, batches));
    }

    public static bool UseSupervisor(bool fast, bool reviewDrafts, int workers, bool multipleSections, int rows) =>
        !fast && !reviewDrafts && ((workers > 1 && multipleSections) || rows >= 12);
}
