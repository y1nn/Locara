namespace Locara.Core;

/// <summary>
/// Eligible = translated + unresolved. Approved is a subset of translated. Failed counts
/// unresolved rows in terminal batches, retryable is its safe subset. Flags can overlap
/// either set. Skipped and stale rows are outside the eligible denominator.
/// </summary>
public sealed record TeamOutcome(int Eligible = 0, int Translated = 0, int Approved = 0,
    int Failed = 0, int Retryable = 0, int Flagged = 0, int Skipped = 0, int Stale = 0)
{
    public int Unresolved => Eligible - Translated;
    public bool AllTranslated => Eligible > 0 && Unresolved == 0 && Skipped == 0 && Stale == 0;

    internal TeamOutcome Add(TeamOutcome other, int sign = 1) => new(
        Eligible + sign * other.Eligible, Translated + sign * other.Translated,
        Approved + sign * other.Approved, Failed + sign * other.Failed,
        Retryable + sign * other.Retryable, Flagged + sign * other.Flagged,
        Skipped + sign * other.Skipped, Stale + sign * other.Stale);
}

public sealed partial class TranslationTeam
{
    private sealed record BatchScope(int Id, bool Terminal, TeamRow[] Rows, string[] Skipped);

    // Re-read durable membership, never the current category filter or a caller's subset.
    // Keyset paging bounds both JSON materialization and the number of IDs per lookup.
    public TeamProgress Summary(TeamPlan plan) => Reconcile(plan, null);

    private TeamProgress Reconcile(TeamPlan plan, Dictionary<int, TeamOutcome>? batches)
    {
        store.Execute("SAVEPOINT team_summary");
        try
        {
            var progress = ReadSummary(store, plan);
            bool matches = store.Get("scanned_source") is { Length: > 0 } source && source == store.Get("source")
                && store.Query("""
                    SELECT 1 FROM team_runs WHERE id=$id AND active=1 AND scope=$scope AND package=$package AND engine=$engine
                    """, r => r.GetInt32(0), ("$id", plan.Id), ("$scope", store.Get("source_scope")),
                    ("$package", store.Get("scanned_package")), ("$engine", store.Get("scanned_engine"))).Count == 1;
            // The editor retains stale notes for inspection. Only a current source match
            // inside this plan can count as a flag in the saved session summary.
            var flags = store.Query("""
                SELECT DISTINCT n.unit_id FROM team_notes n
                JOIN units u ON u.id=n.unit_id AND u.source=n.source AND u.active=1
                WHERE n.run_id=$id AND n.unit_id<>''
                """, row => row.GetString(0), ("$id", plan.Id)).ToHashSet(StringComparer.Ordinal);
            var categories = new Dictionary<ContentCategory, int>();
            var outcome = new TeamOutcome();
            int cursor = -1, count = 0;
            while (true)
            {
                var page = ReadScopes(store, plan.Id, cursor, 64);
                if (page.Count == 0) break;
                var current = store.UnitsByExactIds(page.SelectMany(b => b.Rows).Select(r => r.Id).ToArray())
                    .ToDictionary(u => u.Id, StringComparer.Ordinal);
                foreach (var batch in page)
                {
                    var item = Measure(batch, current, flags, matches, !plan.Settings.ReviewDrafts && progress.Unknown == 0,
                        categories, plan.Engine);
                    outcome = outcome.Add(item);
                    if (batches != null) batches[batch.Id] = item;
                }
                count += page.Count;
                cursor = page[^1].Id;
            }
            return progress with
            {
                Total = count, Outcome = outcome,
                Categories = new(outcome.Eligible, categories.GetValueOrDefault(ContentCategory.DialogueAndSubtitles),
                    categories.GetValueOrDefault(ContentCategory.UiAndSettings),
                    categories.GetValueOrDefault(ContentCategory.LoreQuestsAndItems),
                    categories.GetValueOrDefault(ContentCategory.GeneralOther))
            };
        }
        finally { store.Execute("RELEASE team_summary"); }
    }

    private static List<BatchScope> ReadScopes(ProjectStore project, string id, int after, int limit) =>
        project.Query("""
            SELECT batch_id,stage,rows_json,skipped_json FROM team_batches
            WHERE run_id=$id AND batch_id>$after ORDER BY batch_id LIMIT $limit
            """, r => new BatchScope(r.GetInt32(0), r.GetString(1) == "complete",
                Deserialize<TeamRow[]>(r.GetString(2)) ?? [], Deserialize<string[]>(r.GetString(3)) ?? []),
            ("$id", id), ("$after", after), ("$limit", limit));

    private static TeamOutcome Measure(BatchScope batch, Dictionary<string, Unit> current,
        HashSet<string> flags, bool matches, bool allowRetry,
        Dictionary<ContentCategory, int>? categories = null, string engine = "")
    {
        int eligible = 0, translated = 0, approved = 0, failed = 0, retry = 0, flagged = 0, skipped = 0, stale = 0;
        foreach (var row in batch.Rows)
        {
            if (!matches || !current.TryGetValue(row.Id, out var unit) ||
                unit.Source != row.Source || unit.Context != row.Context ||
                (!string.IsNullOrEmpty(row.Path) && row.Path != unit.Path) ||
                (!string.IsNullOrEmpty(row.Locator) && row.Locator != unit.Locator))
            {
                stale++;
                continue;
            }
            bool saved = unit.Status is "approved" or "translated" or "imported"
                && (!string.IsNullOrWhiteSpace(unit.Target) || string.IsNullOrWhiteSpace(row.Source));
            if (!saved && (batch.Skipped.Contains(row.Id) || unit.Status == "skipped"))
            {
                skipped++;
                continue;
            }
            eligible++;
            if (categories != null)
            {
                var category = ContentCategoryClassifier.Classify(unit.Path, unit.Locator, unit.Context, unit.Source, engine);
                categories[category] = categories.GetValueOrDefault(category) + 1;
            }
            if (flags.Contains(row.Id)) flagged++;
            if (saved)
            {
                translated++;
                if (unit.Status == "approved") approved++;
            }
            else if (batch.Terminal)
            {
                failed++;
                if (allowRetry && CanRecover(row, unit)) retry++;
            }
        }
        return new(eligible, translated, approved, failed, retry, flagged, skipped, stale);
    }
}
