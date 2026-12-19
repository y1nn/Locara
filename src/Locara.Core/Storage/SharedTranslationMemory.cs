using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Locara.Core;

public sealed record SharedMemoryStats(int TotalEntries, long TotalReuses, string DatabasePath);

public sealed record SharedMemoryPrefillResult(
    int MatchedUnits,
    int SavedCharacters,
    int SkippedTokenMismatches,
    int SkippedGlossaryConflicts,
    bool AutoApproved)
{
    public int HeldForReview { get; init; }
}

public sealed record SharedMemoryPrefillEstimate(
    int MatchedUnits,
    int SavedCharacters,
    int SkippedTokenMismatches,
    int SkippedGlossaryConflicts,
    HashSet<string> MatchedUnitIds);

/// <summary>
/// Cross-project SQLite WAL translation memory stored in %LOCALAPPDATA%\Locara\translation-memory.db
/// for persisting approved translations (common menus, settings, HUD labels) and auto-prefilling
/// 100% exact matches before invoking AI bots.
/// </summary>
public sealed class SharedTranslationMemory : IDisposable
{
    private const int MaxSourceLength = 500;
    private const int MaxTargetLength = 800;
    private const int MaxLineCount = 3;
    private const int LookupChunkSize = 500;
    private const int ApplyWriteChunkSize = 2000;

    private readonly SqliteConnection connection;
    public string DatabasePath { get; }

    public SharedTranslationMemory(string? databasePath = null, int commandTimeout = 10)
        : this(databasePath, commandTimeout, readOnly: false) { }

    public static SharedTranslationMemory? OpenExistingReadOnly()
    {
        string path = LocaraPaths.SharedMemoryDatabasePath;
        return File.Exists(path) ? new(path, 10, readOnly: true) : null;
    }

    private SharedTranslationMemory(string? databasePath, int commandTimeout, bool readOnly)
    {
        DatabasePath = Path.GetFullPath(string.IsNullOrWhiteSpace(databasePath)
            ? LocaraPaths.SharedMemoryDatabasePath
            : databasePath);

        string? parentDir = Path.GetDirectoryName(DatabasePath);
        if (!readOnly && !string.IsNullOrWhiteSpace(parentDir))
            Directory.CreateDirectory(parentDir);

        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = commandTimeout
        }.ToString());

        try
        {
            connection.Open();
            if (readOnly) return;
            Execute($"PRAGMA busy_timeout={Math.Min(commandTimeout, 15) * 1000}; PRAGMA journal_mode=WAL;");
            InitializeSchema();
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static SharedTranslationMemory OpenDefault() => new(LocaraPaths.SharedMemoryDatabasePath);

    private void InitializeSchema()
    {
        int version = Query("PRAGMA user_version", r => r.GetInt32(0)).Single();
        if (version == 1) return;

        Execute("BEGIN IMMEDIATE");
        try
        {
            version = Query("PRAGMA user_version", r => r.GetInt32(0)).Single();
            if (version == 0)
            {
                Execute("""
                    CREATE TABLE IF NOT EXISTS shared_tm (
                        source TEXT PRIMARY KEY,
                        target TEXT NOT NULL,
                        use_count INTEGER NOT NULL DEFAULT 1,
                        source_engine TEXT NOT NULL DEFAULT '',
                        updated TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                    );
                    CREATE INDEX IF NOT EXISTS shared_tm_updated ON shared_tm(updated DESC);
                    PRAGMA user_version = 1;
                    """);
            }
            else if (version != 1)
            {
                throw new InvalidDataException($"Unsupported shared translation memory schema version: {version}");
            }
            Execute("COMMIT");
        }
        catch
        {
            Execute("ROLLBACK");
            throw;
        }
    }

    public static bool IsEligible(string? source, string? target, string engine = "")
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
            return false;

        if (source.Length > MaxSourceLength || target.Length > MaxTargetLength)
            return false;

        int lines = 1;
        foreach (char c in source)
        {
            if (c == '\n' && ++lines > MaxLineCount)
                return false;
        }

        if (Tokens.Validate(source, target, engine).Length != 0)
            return false;

        bool sourceHasLatin = source.Any(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'));
        if (sourceHasLatin && !ArabicTextEngine.HasArabic(target))
            return false;

        return true;
    }

    public string? TryLookup(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        return Query("SELECT target FROM shared_tm WHERE source=$s", r => r.GetString(0), ("$s", source))
            .FirstOrDefault();
    }

    public SharedMemoryStats GetStats()
    {
        var row = Query("SELECT COUNT(*), COALESCE(SUM(use_count), 0) FROM shared_tm",
            r => (Count: r.GetInt32(0), Reuses: r.GetInt64(1))).Single();
        return new SharedMemoryStats(row.Count, row.Reuses, DatabasePath);
    }

    public int RecordApproved(IEnumerable<(string Source, string Target)> pairs, string engine = "")
    {
        var eligible = new List<(string Source, string Target)>();
        foreach (var (src, tgt) in pairs)
        {
            if (IsEligible(src, tgt, engine))
                eligible.Add((src, tgt));
        }
        if (eligible.Count == 0) return 0;

        Execute("BEGIN IMMEDIATE");
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO shared_tm(source, target, use_count, source_engine, updated)
                VALUES($s, $t, 1, $e, CURRENT_TIMESTAMP)
                ON CONFLICT(source) DO UPDATE SET
                    target = excluded.target,
                    use_count = shared_tm.use_count + 1,
                    source_engine = CASE WHEN excluded.source_engine <> '' THEN excluded.source_engine ELSE shared_tm.source_engine END,
                    updated = CURRENT_TIMESTAMP
                """;
            var pSource = cmd.Parameters.Add("$s", SqliteType.Text);
            var pTarget = cmd.Parameters.Add("$t", SqliteType.Text);
            cmd.Parameters.AddWithValue("$e", engine ?? "");
            foreach (var (src, tgt) in eligible)
            {
                pSource.Value = src;
                pTarget.Value = tgt;
                cmd.ExecuteNonQuery();
            }
            Execute("COMMIT");
            return eligible.Count;
        }
        catch
        {
            Execute("ROLLBACK");
            throw;
        }
    }

    public int SyncApprovedFromProject(ProjectStore store)
    {
        string engine = new ProjectSettings(store).ScannedEngine;
        var approved = store.Query("""
            SELECT source, target FROM units
            WHERE active=1 AND status='approved' AND warning='' AND target<>''
            """, r => (Source: r.GetString(0), Target: r.GetString(1)));
        return RecordApproved(approved, engine);
    }

    public SharedMemoryPrefillEstimate EstimatePrefill(
        ProjectStore store,
        IEnumerable<Unit>? scope = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        var pending = (scope ?? store.Units(limit: -1, status: "pending"))
            .Where(u => u.Status == "pending" && !string.IsNullOrWhiteSpace(u.Source))
            .DistinctBy(u => u.Id)
            .ToList();
        if (pending.Count == 0)
            return new(0, 0, 0, 0, new HashSet<string>(StringComparer.Ordinal));

        string engine = new ProjectSettings(store).ScannedEngine;
        var compiledGlossary = GlossaryConsistencyChecker.Compile(store.Glossary());
        return EstimatePrefill(pending, engine, compiledGlossary);
    }

    public SharedMemoryPrefillEstimate EstimatePrefill(
        IEnumerable<Unit> pendingUnits,
        string engine,
        CompiledGlossary compiledGlossary)
    {
        ArgumentNullException.ThrowIfNull(pendingUnits);
        ArgumentNullException.ThrowIfNull(compiledGlossary);
        var pending = pendingUnits
            .Where(u => u.Status == "pending" && !string.IsNullOrWhiteSpace(u.Source))
            .DistinctBy(u => u.Id)
            .ToList();
        var (matches, skippedTokens, skippedGlossary) = FindEligibleMatches(pending, engine ?? "", compiledGlossary);
        if (matches.Count == 0)
            return new(0, 0, skippedTokens, skippedGlossary, new HashSet<string>(StringComparer.Ordinal));

        var ids = new HashSet<string>(matches.Count, StringComparer.Ordinal);
        int savedChars = 0;
        foreach (var (unit, _) in matches)
        {
            ids.Add(unit.Id);
            savedChars += unit.Source.Length;
        }
        return new(matches.Count, savedChars, skippedTokens, skippedGlossary, ids);
    }

    public SharedMemoryPrefillResult PrefillProject(
        ProjectStore store,
        IEnumerable<Unit>? scope = null,
        bool autoApprove = false) => PrefillProject(store, scope, autoApprove, null);

    // Check routes against the exact matches being applied, before writing even the first chunk.
    public SharedMemoryPrefillResult PrefillProject(ProjectStore store, IEnumerable<Unit>? scope,
        bool autoApprove, Action<IReadOnlySet<string>>? validateMatches)
    {
        var pending = (scope ?? store.Units(limit: -1, status: "pending"))
            .Where(u => u.Status == "pending" && !string.IsNullOrWhiteSpace(u.Source))
            .DistinctBy(u => u.Id)
            .ToList();

        if (pending.Count == 0)
            return new(0, 0, 0, 0, autoApprove);

        string engine = new ProjectSettings(store).ScannedEngine;
        var compiledGlossary = GlossaryConsistencyChecker.Compile(store.Glossary());
        var (matches, skippedTokens, skippedGlossary) = FindEligibleMatches(pending, engine, compiledGlossary);

        validateMatches?.Invoke(matches.Select(match => match.Unit.Id).ToHashSet(StringComparer.Ordinal));
        if (matches.Count == 0)
            return new(0, 0, skippedTokens, skippedGlossary, autoApprove);

        // The shared database only identifies a line by source. Check the whole active project
        // once, including rows outside the selected scope, before granting direct approval.
        var ambiguous = autoApprove ? FindContextConflicts(store, matches) : null;
        List<Unit> applied;
        if (matches.Count <= ApplyWriteChunkSize)
        {
            applied = store.ApplyPendingTranslations(matches, autoApprove, ambiguous);
        }
        else
        {
            applied = new List<Unit>(matches.Count);
            for (int offset = 0; offset < matches.Count; offset += ApplyWriteChunkSize)
            {
                int count = Math.Min(ApplyWriteChunkSize, matches.Count - offset);
                applied.AddRange(store.ApplyPendingTranslations(matches.GetRange(offset, count), autoApprove, ambiguous));
            }
        }

        if (applied.Count == 0)
            return new(0, 0, skippedTokens, skippedGlossary, autoApprove);

        IncrementUseCounts(applied.Select(a => a.Source));
        int savedChars = applied.Sum(a => a.Source.Length);
        int held = autoApprove ? applied.Count(row => row.Status != "approved") : 0;
        return new(applied.Count, savedChars, skippedTokens, skippedGlossary, autoApprove && held == 0)
            { HeldForReview = held };
    }

    private static HashSet<string> FindContextConflicts(ProjectStore store, List<(Unit Unit, string Target)> matches)
    {
        var proposals = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (unit, target) in matches) proposals.TryAdd(unit.Source, target);
        var conflicts = new HashSet<string>(StringComparer.Ordinal);
        // Generic formats may repeat the locator as context. Different keys alone do not
        // signal different meanings when the strings live in the same file.
        foreach (var row in store.Query("""
            SELECT source, min(context_hint) <> max(context_hint) OR min(path) <> max(path),
                   min(nullif(trim(target), '')), max(nullif(trim(target), ''))
            FROM (SELECT source, path, target, coalesce(nullif(context, locator), '') AS context_hint
                  FROM units WHERE active=1)
            GROUP BY source HAVING count(*) > 1
            """, r => (Source: r.GetString(0), DifferentContext: r.GetBoolean(1),
                First: r.IsDBNull(2) ? null : r.GetString(2), Last: r.IsDBNull(3) ? null : r.GetString(3))))
        {
            if (proposals.TryGetValue(row.Source, out string? proposal) &&
                (row.DifferentContext || row.First != row.Last || row.First != null && row.First != proposal.Trim()))
                conflicts.Add(row.Source);
        }
        return conflicts;
    }

    private (List<(Unit Unit, string Target)> Matches, int SkippedTokens, int SkippedGlossary) FindEligibleMatches(
        List<Unit> pending,
        string engine,
        CompiledGlossary compiledGlossary)
    {
        var matches = new List<(Unit Unit, string Target)>();
        if (pending.Count == 0)
            return (matches, 0, 0);

        var memory = LookupExactMatches(pending.Select(u => u.Source));
        if (memory.Count == 0)
            return (matches, 0, 0);

        int skippedTokens = 0;
        int skippedGlossary = 0;

        foreach (var unit in pending)
        {
            if (!memory.TryGetValue(unit.Source, out string? tmTarget) || string.IsNullOrWhiteSpace(tmTarget))
                continue;

            if (Tokens.Validate(unit.Source, tmTarget, engine).Length != 0)
            {
                skippedTokens++;
                continue;
            }

            if (!compiledGlossary.IsEmpty
                && GlossaryConsistencyChecker.CheckUnit(unit.Source, tmTarget, compiledGlossary, engine).Count > 0)
            {
                skippedGlossary++;
                continue;
            }

            matches.Add((unit, tmTarget));
        }

        return (matches, skippedTokens, skippedGlossary);
    }

    public void Clear() => Execute("DELETE FROM shared_tm");

    public Dictionary<string, string> LookupExactMatches(IEnumerable<string>? sources)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (sources is null)
            return map;

        var distinct = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string? source in sources)
        {
            if (!string.IsNullOrWhiteSpace(source) && seen.Add(source))
                distinct.Add(source);
        }

        if (distinct.Count == 0)
            return map;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.source, s.target
            FROM shared_tm AS s
            INNER JOIN json_each($sources) AS q ON s.source = q.value
            """;
        var pSources = cmd.Parameters.Add("$sources", SqliteType.Text);

        for (int offset = 0; offset < distinct.Count; offset += LookupChunkSize)
        {
            int count = Math.Min(LookupChunkSize, distinct.Count - offset);
            var chunk = offset == 0 && count == distinct.Count
                ? distinct
                : distinct.GetRange(offset, count);
            pSources.Value = JsonSerializer.Serialize(chunk);

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                map[reader.GetString(0)] = reader.GetString(1);
        }

        return map;
    }

    private void IncrementUseCounts(IEnumerable<string> sources)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string s in sources)
            counts[s] = counts.GetValueOrDefault(s) + 1;
        if (counts.Count == 0) return;

        Execute("BEGIN IMMEDIATE");
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE shared_tm SET use_count = use_count + $d, updated = CURRENT_TIMESTAMP WHERE source = $s";
            var pDelta = cmd.Parameters.Add("$d", SqliteType.Integer);
            var pSource = cmd.Parameters.Add("$s", SqliteType.Text);
            foreach (var (src, delta) in counts)
            {
                pDelta.Value = delta;
                pSource.Value = src;
                cmd.ExecuteNonQuery();
            }
            Execute("COMMIT");
        }
        catch
        {
            Execute("ROLLBACK");
            throw;
        }
    }

    private void Execute(string sql, params (string Key, object? Value)[] values)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (key, value) in values)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Key, object? Value)[] values)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (key, value) in values)
            cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        using var reader = cmd.ExecuteReader();
        var result = new List<T>();
        while (reader.Read())
            result.Add(map(reader));
        return result;
    }

    public void Dispose() => connection.Dispose();
}
