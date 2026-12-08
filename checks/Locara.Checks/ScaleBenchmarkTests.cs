using System.Diagnostics;
using Locara.Core;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace Locara.Checks;

public sealed class ScaleProjectFixture : IDisposable
{
    public const int ActiveUnitCount = 20_000;
    public const int InactiveUnitCount = 50;

    private readonly TempWorkspace workspace = new();
    public string ProjectDir { get; }
    public List<SyntheticUnitRow> ActiveRows { get; } = new(ActiveUnitCount);
    public List<string> InactiveIds { get; } = new(InactiveUnitCount);
    public double SeedElapsedMs { get; }

    public ScaleProjectFixture()
    {
        ProjectDir = workspace.PathOf("scale-20k.locara");
        var sw = Stopwatch.StartNew();

        using (var store = ProjectStore.Create(ProjectDir, "Scale20k"))
        {
            store.Set("scanned_engine", "generic");
            store.Set("scan_version", "scale-v1");
        }
        SqliteConnection.ClearAllPools();

        string dbPath = Path.Combine(ProjectDir, "project.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            conn.Open();
            using var tx = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO units(id,path,locator,source,target,context,status,warning,active,revision,imported)
                VALUES($id,$path,$loc,$src,$tgt,$ctx,$status,$warn,$active,1,'')
                """;
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var pPath = cmd.Parameters.Add("$path", SqliteType.Text);
            var pLoc = cmd.Parameters.Add("$loc", SqliteType.Text);
            var pSrc = cmd.Parameters.Add("$src", SqliteType.Text);
            var pTgt = cmd.Parameters.Add("$tgt", SqliteType.Text);
            var pCtx = cmd.Parameters.Add("$ctx", SqliteType.Text);
            var pStatus = cmd.Parameters.Add("$status", SqliteType.Text);
            var pWarn = cmd.Parameters.Add("$warn", SqliteType.Text);
            var pActive = cmd.Parameters.Add("$active", SqliteType.Integer);
            cmd.Prepare();

            for (int i = 0; i < ActiveUnitCount; i++)
            {
                int bucket = i % 4;
                int fileIdx = (i / 4) % 50;
                string path;
                string locator;
                string source;
                string target;
                string context;

                bool hasNorthern = i % 10 == 0;
                bool hasOk = i % 25 == 0;
                string status = (i % 3) switch
                {
                    0 => "pending",
                    1 => "translated",
                    _ => "approved"
                };

                switch (bucket)
                {
                    case 0:
                        path = $"dialogue/ch_{fileIdx:D2}.json";
                        locator = $"/dlg_{i:D5}";
                        source = hasNorthern
                            ? $"Guard: Watch the northern gate at sector {i:D5}!"
                            : hasOk
                                ? $"Guard: OK, hold position {i:D5}!"
                                : $"Guard: Keep moving toward outpost {i:D5}.";
                        target = status == "pending"
                            ? ""
                            : hasNorthern
                                ? $"الحارس: راقب البوابة الشمالية في القطاع {i:D5}!"
                                : $"الحارس: واصل التقدم نحو النقطة {i:D5}.";
                        context = "/dialogue";
                        break;
                    case 1:
                        path = $"ui/menu_{fileIdx:D2}.json";
                        locator = $"/btn_{i:D5}";
                        source = hasNorthern
                            ? $"Northern Map {i:D5}"
                            : hasOk
                                ? $"OK {i:D5}"
                                : $"Audio Volume {i:D5}";
                        target = status == "pending"
                            ? ""
                            : hasNorthern
                                ? $"خريطة الشمال {i:D5}"
                                : $"مستوى الصوت {i:D5}";
                        context = "/ui";
                        break;
                    case 2:
                        path = $"lore/codex_{fileIdx:D2}.json";
                        locator = $"/item_{i:D5}";
                        source = hasNorthern
                            ? $"Relic forged in the northern peaks #{i:D5}."
                            : hasOk
                                ? $"Ancient OK seal #{i:D5}."
                                : $"Forgotten codex fragment #{i:D5}.";
                        target = status == "pending"
                            ? ""
                            : $"أثر قديم رقم {i:D5}.";
                        context = "/lore";
                        break;
                    default:
                        path = $"misc/data_{fileIdx:D2}.json";
                        locator = $"/entry_{i:D5}";
                        source = hasNorthern
                            ? $"Terrain northern coordinate {i:D5}."
                            : hasOk
                                ? $"Status OK marker {i:D5}."
                                : $"Standard terrain marker {i:D5}.";
                        target = status == "pending"
                            ? ""
                            : $"علامة التضاريس {i:D5}.";
                        context = "/misc";
                        break;
                }

                string id = $"u_{i:D5}";
                pId.Value = id;
                pPath.Value = path;
                pLoc.Value = locator;
                pSrc.Value = source;
                pTgt.Value = target;
                pCtx.Value = context;
                pStatus.Value = status;
                pWarn.Value = "";
                pActive.Value = 1;
                cmd.ExecuteNonQuery();

                ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source, "generic");
                ActiveRows.Add(new SyntheticUnitRow(id, path, locator, source, target, context, status, category));
            }

            for (int i = 0; i < InactiveUnitCount; i++)
            {
                string id = $"inactive_{i:D3}";
                pId.Value = id;
                pPath.Value = $"dialogue/inactive_{i % 5:D2}.json";
                pLoc.Value = $"/dead_{i:D3}";
                pSrc.Value = $"Guard: Inactive northern OK line {i:D3}!";
                pTgt.Value = "سطر غير نشط في الشمالية";
                pCtx.Value = "/dialogue";
                pStatus.Value = "pending";
                pWarn.Value = "";
                pActive.Value = 0;
                cmd.ExecuteNonQuery();
                InactiveIds.Add(id);
            }

            tx.Commit();
        }

        ActiveRows.Sort(static (a, b) =>
        {
            int c = string.CompareOrdinal(a.Path, b.Path);
            return c != 0 ? c : string.CompareOrdinal(a.Locator, b.Locator);
        });

        sw.Stop();
        SeedElapsedMs = sw.Elapsed.TotalMilliseconds;
    }

    public void Dispose() => workspace.Dispose();
}

public sealed record SyntheticUnitRow(
    string Id,
    string Path,
    string Locator,
    string Source,
    string Target,
    string Context,
    string Status,
    ContentCategory Category);

[Trait("Category", "Slow")]
public sealed class ScaleBenchmarkTests(ScaleProjectFixture fixture, ITestOutputHelper output)
    : IClassFixture<ScaleProjectFixture>
{
    [Fact]
    public void UnitsByIdsAndCountUnitsByIdsMatchOrderingAndSearchAt20kScale()
    {
        using var store = new ProjectStore(fixture.ProjectDir);

        // Select 600 deterministic active IDs spanning all 4 categories, plus 20 inactive and 10 missing IDs.
        var selectedActive = fixture.ActiveRows.Where((_, idx) => idx % 33 == 0).Take(600).ToList();
        Assert.Equal(600, selectedActive.Count);

        var idSet = new HashSet<string>(selectedActive.Select(r => r.Id), StringComparer.Ordinal);
        foreach (string inactive in fixture.InactiveIds.Take(20))
            idSet.Add(inactive);
        for (int i = 0; i < 10; i++)
            idSet.Add($"missing_{i}");

        // 1. Empty search: exact count and exact ORDER BY path, locator pagination across all pages
        var sw = Stopwatch.StartNew();
        int totalEmpty = store.CountUnitsByIds(idSet, search: "");
        var page0 = store.UnitsByIds(idSet, search: "", offset: 0, limit: 100);
        var page3 = store.UnitsByIds(idSet, search: "", offset: 300, limit: 100);
        var page5 = store.UnitsByIds(idSet, search: "", offset: 500, limit: 100);
        var pageBeyond = store.UnitsByIds(idSet, search: "", offset: 600, limit: 100);
        double emptyMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(600, totalEmpty);
        Assert.Equal(selectedActive.Take(100).Select(r => r.Id), page0.Select(u => u.Id));
        Assert.Equal(selectedActive.Skip(300).Take(100).Select(r => r.Id), page3.Select(u => u.Id));
        Assert.Equal(selectedActive.Skip(500).Take(100).Select(r => r.Id), page5.Select(u => u.Id));
        Assert.Empty(pageBeyond);

        // 2. Short search (< 3 runes -> LIKE fallback)
        var expectedLike = selectedActive
            .Where(r => r.Source.Contains("OK", StringComparison.OrdinalIgnoreCase)
                || r.Target.Contains("OK", StringComparison.OrdinalIgnoreCase)
                || r.Path.Contains("OK", StringComparison.OrdinalIgnoreCase)
                || r.Context.Contains("OK", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(expectedLike);

        sw.Restart();
        int totalLike = store.CountUnitsByIds(idSet, search: "OK");
        var likeP1 = store.UnitsByIds(idSet, search: "OK", offset: 0, limit: 10);
        var likeP2 = store.UnitsByIds(idSet, search: "OK", offset: 10, limit: 100);
        double likeMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedLike.Count, totalLike);
        Assert.Equal(expectedLike.Select(r => r.Id), likeP1.Concat(likeP2).Select(u => u.Id));

        // 3. FTS5 search (>= 3 runes -> English & Arabic substrings)
        var expectedFtsEn = selectedActive
            .Where(r => r.Source.Contains("northern", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(expectedFtsEn);

        sw.Restart();
        int totalFtsEn = store.CountUnitsByIds(idSet, search: "northern");
        var ftsEnP1 = store.UnitsByIds(idSet, search: "northern", offset: 0, limit: 20);
        var ftsEnP2 = store.UnitsByIds(idSet, search: "northern", offset: 20, limit: 100);
        double ftsEnMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedFtsEn.Count, totalFtsEn);
        Assert.Equal(expectedFtsEn.Select(r => r.Id), ftsEnP1.Concat(ftsEnP2).Select(u => u.Id));

        var expectedFtsAr = selectedActive
            .Where(r => r.Target.Contains("الشمالية", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(expectedFtsAr);

        sw.Restart();
        int totalFtsAr = store.CountUnitsByIds(idSet, search: "الشمالية");
        var ftsArRows = store.UnitsByIds(idSet, search: "الشمالية", offset: 0, limit: -1);
        double ftsArMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedFtsAr.Count, totalFtsAr);
        Assert.Equal(expectedFtsAr.Select(r => r.Id), ftsArRows.Select(u => u.Id));

        // 4. Exact unit ID search inside ID set
        string exactId = selectedActive[123].Id;
        Assert.Equal(1, store.CountUnitsByIds(idSet, search: exactId));
        Assert.Equal(exactId, store.UnitsByIds(idSet, search: exactId, offset: 0, limit: 10).Single().Id);

        // 5. UnitsByExactIds preserves requested order for 100 IDs (verifying numeric json_each.key ordering > 10)
        var reversedPageIds = selectedActive.Take(100).Select(r => r.Id).Reverse().ToList();
        var idsWithInactiveAndDup = new List<string>(reversedPageIds)
        {
            fixture.InactiveIds[0],
            "missing_999",
            reversedPageIds[0]
        };

        sw.Restart();
        var hydratedExact = store.UnitsByExactIds(idsWithInactiveAndDup);
        double exactMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(reversedPageIds, hydratedExact.Select(u => u.Id));

        output.WriteLine(
            $"[20k Seed: {fixture.SeedElapsedMs:F1}ms] UnitsByIds(600 IDs): empty={emptyMs:F2}ms, LIKE('OK')={likeMs:F2}ms, FTS('northern')={ftsEnMs:F2}ms, FTS('الشمالية')={ftsArMs:F2}ms, UnitsByExactIds(100)={exactMs:F2}ms");
    }

    [Fact]
    public void FilteredUnitsPageCategoryAndIdSetPaginationAt20kScale()
    {
        using var store = new ProjectStore(fixture.ProjectDir);

        var expectedDialogue = fixture.ActiveRows
            .Where(r => r.Category == ContentCategory.DialogueAndSubtitles)
            .ToList();
        Assert.True(expectedDialogue.Count >= 5000);

        // 1. Category-filtered paging on 20k rows (DialogueAndSubtitles)
        var sw = Stopwatch.StartNew();
        var dlgP0 = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: "generic", offset: 0, limit: 100);
        double dlgFirstPageMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        var dlgP25 = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: "generic", offset: 2500, limit: 100);
        var dlgLast = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: "generic", offset: expectedDialogue.Count - 40, limit: 100);
        var dlgBeyond = store.FilteredUnitsPage(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: "generic", offset: expectedDialogue.Count, limit: 100);
        double dlgOtherPagesMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedDialogue.Count, dlgP0.TotalCount);
        Assert.Equal(expectedDialogue.Take(100).Select(r => r.Id), dlgP0.Rows.Select(u => u.Id));
        Assert.Equal(expectedDialogue.Count, dlgP25.TotalCount);
        Assert.Equal(expectedDialogue.Skip(2500).Take(100).Select(r => r.Id), dlgP25.Rows.Select(u => u.Id));
        Assert.Equal(expectedDialogue.Count, dlgLast.TotalCount);
        Assert.Equal(expectedDialogue.Skip(expectedDialogue.Count - 40).Select(r => r.Id), dlgLast.Rows.Select(u => u.Id));
        Assert.Equal(expectedDialogue.Count, dlgBeyond.TotalCount);
        Assert.Empty(dlgBeyond.Rows);

        // 2. Lightweight ID-only cache flow (FilteredUnitIds once + UnitsByExactIds per page)
        sw.Restart();
        var cachedIds = store.FilteredUnitIds(categoryFilter: ContentCategory.DialogueAndSubtitles, engine: "generic");
        double idScanMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedDialogue.Select(r => r.Id), cachedIds);

        sw.Restart();
        var cachedPage1 = store.UnitsByExactIds(cachedIds.GetRange(100, 100));
        var cachedPage25 = store.UnitsByExactIds(cachedIds.GetRange(2500, 100));
        double cachedHydrateMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedDialogue.Skip(100).Take(100).Select(r => r.Id), cachedPage1.Select(u => u.Id));
        Assert.Equal(dlgP25.Rows.Select(u => u.Id), cachedPage25.Select(u => u.Id));

        // 3. Glossary ID-set filter with ContentCategory.All (uses CountUnitsByIds + UnitsByIds, no full scan)
        var idSetRows = fixture.ActiveRows.Where((_, idx) => idx % 20 == 0).ToList(); // 1,000 rows
        var idSet = new HashSet<string>(idSetRows.Select(r => r.Id), StringComparer.Ordinal);
        idSet.Add(fixture.InactiveIds[0]);

        sw.Restart();
        var glossP0 = store.FilteredUnitsPage(statusFilter: "glossary", filterUnitIds: idSet, categoryFilter: ContentCategory.All, engine: "generic", offset: 0, limit: 100);
        var glossP4 = store.FilteredUnitsPage(statusFilter: "glossary", filterUnitIds: idSet, categoryFilter: ContentCategory.All, engine: "generic", offset: 400, limit: 100);
        double glossaryAllMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(idSetRows.Count, glossP0.TotalCount);
        Assert.Equal(idSetRows.Take(100).Select(r => r.Id), glossP0.Rows.Select(u => u.Id));
        Assert.Equal(idSetRows.Count, glossP4.TotalCount);
        Assert.Equal(idSetRows.Skip(400).Take(100).Select(r => r.Id), glossP4.Rows.Select(u => u.Id));

        // 4. Length ID-set filter + Category + FTS search pagination
        var expectedLenUi = idSetRows
            .Where(r => r.Category == ContentCategory.UiAndSettings)
            .ToList();
        Assert.NotEmpty(expectedLenUi);

        sw.Restart();
        var lenUiP0 = store.FilteredUnitsPage(statusFilter: "length", filterUnitIds: idSet, categoryFilter: ContentCategory.UiAndSettings, engine: "generic", offset: 0, limit: 50);
        var lenUiP1 = store.FilteredUnitsPage(statusFilter: "length", filterUnitIds: idSet, categoryFilter: ContentCategory.UiAndSettings, engine: "generic", offset: 50, limit: 50);
        double lengthUiMs = sw.Elapsed.TotalMilliseconds;

        Assert.Equal(expectedLenUi.Count, lenUiP0.TotalCount);
        Assert.Equal(expectedLenUi.Take(50).Select(r => r.Id), lenUiP0.Rows.Select(u => u.Id));
        Assert.Equal(expectedLenUi.Count, lenUiP1.TotalCount);
        Assert.Equal(expectedLenUi.Skip(50).Take(50).Select(r => r.Id), lenUiP1.Rows.Select(u => u.Id));

        var expectedLenDlgSearch = idSetRows
            .Where(r => r.Category == ContentCategory.DialogueAndSubtitles
                && r.Source.Contains("northern", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(expectedLenDlgSearch);

        var lenDlgSearch = store.FilteredUnitsPage(
            search: "northern",
            statusFilter: "length",
            filterUnitIds: idSet,
            categoryFilter: ContentCategory.DialogueAndSubtitles,
            engine: "generic",
            offset: 0,
            limit: 25);
        Assert.Equal(expectedLenDlgSearch.Count, lenDlgSearch.TotalCount);
        Assert.Equal(expectedLenDlgSearch.Take(25).Select(r => r.Id), lenDlgSearch.Rows.Select(u => u.Id));

        output.WriteLine(
            $"[20k Paging] CategoryFirstPage={dlgFirstPageMs:F2}ms, Category3MorePages={dlgOtherPagesMs:F2}ms, FilteredUnitIds={idScanMs:F2}ms, Cached2x100Hydrate={cachedHydrateMs:F2}ms, GlossaryIdSet(1000)={glossaryAllMs:F2}ms, Length+UiCategory={lengthUiMs:F2}ms");
    }

    [Fact]
    public void OpeningExistingSchemaV6CreatesUnitsPathIndexWithoutChangingUserVersion()
    {
        using var ws = new TempWorkspace();
        string projectDir = ws.PathOf("legacy-v6.locara");
        using (var initial = ProjectStore.Create(projectDir, "LegacyV6"))
        {
            initial.Set("scanned_engine", "generic");
        }
        SqliteConnection.ClearAllPools();

        string dbPath = Path.Combine(projectDir, "project.db");
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DROP INDEX IF EXISTS units_path;
                INSERT INTO units(id,path,locator,source,target,context,status,warning,active,revision,imported)
                VALUES('u1','dialogue/ch_00.json','/a','Hello','','/dialogue','pending','',1,1,'');
                """;
            cmd.ExecuteNonQuery();

            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='units_path'";
            Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
            cmd.CommandText = "PRAGMA user_version";
            Assert.Equal(6L, (long)cmd.ExecuteScalar()!);
        }
        SqliteConnection.ClearAllPools();

        // Reopen existing Schema v6 DB: should create units_path idempotently while keeping user_version == 6
        using (var reopened = new ProjectStore(projectDir))
        {
            Assert.Equal("LegacyV6", reopened.Info.Name);
        }
        // Opening a second time must remain idempotent
        using (var reopenedAgain = new ProjectStore(projectDir))
        {
            Assert.Equal("LegacyV6", reopenedAgain.Info.Name);
        }
        SqliteConnection.ClearAllPools();

        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version";
            Assert.Equal(6L, (long)cmd.ExecuteScalar()!);

            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='units_path'";
            Assert.Equal(1L, (long)cmd.ExecuteScalar()!);

            cmd.CommandText = "EXPLAIN QUERY PLAN SELECT id FROM units WHERE path = 'dialogue/ch_00.json'";
            var planLines = new List<string>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                    planLines.Add(reader.GetString(3));
            }

            string plan = string.Join(" | ", planLines);
            output.WriteLine($"[EXPLAIN QUERY PLAN units_path] {plan}");
            Assert.Contains("units_path", plan, StringComparison.OrdinalIgnoreCase);

            cmd.CommandText = """
                EXPLAIN QUERY PLAN
                SELECT u.id FROM json_each('["u1"]') AS selected
                CROSS JOIN units AS u ON u.id = selected.value
                WHERE u.active=1
                """;
            var joinPlanLines = new List<string>();
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read())
                    joinPlanLines.Add(reader.GetString(3));
            }

            string joinPlan = string.Join(" | ", joinPlanLines);
            output.WriteLine($"[EXPLAIN QUERY PLAN json_each] {joinPlan}");
            Assert.Contains("SEARCH u USING INDEX", joinPlan, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SCAN u ", joinPlan, StringComparison.OrdinalIgnoreCase);
        }
    }
}
