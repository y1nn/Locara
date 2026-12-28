using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Locara.Core;

public sealed class ProjectStore : IDisposable
{
    private readonly SqliteConnection connection;
    public string DirectoryPath { get; }
    public static string ReadName(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string db = Path.Combine(path, "project.db");
        if (File.Exists(db))
        {
            try
            {
                var settings = new SqliteConnectionStringBuilder
                { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1 };
                using var connection = new SqliteConnection(settings.ToString());
                connection.Open();
                using var query = connection.CreateCommand();
                query.CommandText = "SELECT value FROM settings WHERE key='name'";
                name = query.ExecuteScalar() as string ?? name;
            }
            catch (SqliteException) { }
        }
        return name;
    }

    public static RecentProjectSummary ReadRecentSummary(string directoryPath)
    {
        string cleanPath = string.IsNullOrWhiteSpace(directoryPath) ? "" : Path.TrimEndingDirectorySeparator(directoryPath.Trim());
        string fallbackName = Path.GetFileNameWithoutExtension(cleanPath);
        if (string.IsNullOrWhiteSpace(fallbackName)) fallbackName = "مشروع تعريب";
        string db = Path.Combine(cleanPath, "project.db");
        if (cleanPath.Length == 0 || !File.Exists(db))
            return new(cleanPath, fallbackName, "", "", 0, 0, 0, Exists: false);

        try
        {
            var connSettings = new SqliteConnectionStringBuilder
            {
                DataSource = db,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = 1
            };
            using var conn = new SqliteConnection(connSettings.ToString());
            conn.Open();

            var settingsMap = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT key, value FROM settings WHERE key IN ('name','source','engine','scanned_engine')";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    settingsMap[reader.GetString(0)] = reader.GetString(1);
            }

            string name = settingsMap.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n) ? n : fallbackName;
            string source = settingsMap.GetValueOrDefault("source") ?? "";
            string scannedEngine = settingsMap.GetValueOrDefault("scanned_engine") ?? "";
            string rawEngine = settingsMap.GetValueOrDefault("engine") ?? "";
            string engine = !string.IsNullOrWhiteSpace(scannedEngine)
                ? scannedEngine
                : (string.IsNullOrWhiteSpace(rawEngine) || rawEngine.Equals("auto", StringComparison.OrdinalIgnoreCase) ? "" : rawEngine);

            int total = 0, review = 0, approved = 0;
            using (var countCmd = conn.CreateCommand())
            {
                countCmd.CommandText = """
                    SELECT COUNT(*),
                           COUNT(*) FILTER (WHERE status IN ('translated','imported') AND warning=''),
                           COUNT(*) FILTER (WHERE status='approved')
                    FROM units WHERE active=1
                    """;
                using var reader = countCmd.ExecuteReader();
                if (reader.Read())
                {
                    total = reader.GetInt32(0);
                    review = reader.GetInt32(1);
                    approved = reader.GetInt32(2);
                }
            }

            return new(cleanPath, name, source, engine, total, approved + review, approved, Exists: true);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            return new(cleanPath, fallbackName, "", "", 0, 0, 0, Exists: false);
        }
    }

    private const string V3Schema = """
        CREATE INDEX IF NOT EXISTS units_order ON units(active,status,path,locator);
        CREATE INDEX IF NOT EXISTS units_memory ON units(active,status,source,context);
        CREATE INDEX IF NOT EXISTS units_path ON units(path);
        CREATE VIRTUAL TABLE IF NOT EXISTS units_fts USING fts5(
            source, target, path, context,
            content='units', content_rowid='rowid',
            tokenize='trigram'
        );
        CREATE TRIGGER IF NOT EXISTS units_ai AFTER INSERT ON units BEGIN
            INSERT INTO units_fts(rowid, source, target, path, context)
            VALUES (new.rowid, new.source, new.target, new.path, new.context);
        END;
        CREATE TRIGGER IF NOT EXISTS units_ad AFTER DELETE ON units BEGIN
            INSERT INTO units_fts(units_fts, rowid, source, target, path, context)
            VALUES ('delete', old.rowid, old.source, old.target, old.path, old.context);
        END;
        CREATE TRIGGER IF NOT EXISTS units_au AFTER UPDATE OF source, target, path, context ON units BEGIN
            INSERT INTO units_fts(units_fts, rowid, source, target, path, context)
            VALUES ('delete', old.rowid, old.source, old.target, old.path, old.context);
            INSERT INTO units_fts(rowid, source, target, path, context)
            VALUES (new.rowid, new.source, new.target, new.path, new.context);
        END;
        CREATE TABLE IF NOT EXISTS team_runs(
            id TEXT PRIMARY KEY,
            scope TEXT NOT NULL,
            package TEXT NOT NULL,
            engine TEXT NOT NULL,
            connection TEXT NOT NULL,
            settings_json TEXT NOT NULL,
            prompts_json TEXT NOT NULL,
            glossary_json TEXT NOT NULL,
            workers INTEGER NOT NULL,
            supervisor_inflight INTEGER NOT NULL DEFAULT 0,
            supervisor_sections_json TEXT NOT NULL DEFAULT '',
            supervisor_error TEXT NOT NULL DEFAULT '',
            used_characters INTEGER NOT NULL DEFAULT 0,
            used_requests INTEGER NOT NULL DEFAULT 0,
            pause_reason TEXT NOT NULL DEFAULT '',
            active INTEGER NOT NULL DEFAULT 1,
            created TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
        );
        CREATE INDEX IF NOT EXISTS team_runs_scope ON team_runs(scope, active);
        CREATE TABLE IF NOT EXISTS team_batches(
            run_id TEXT NOT NULL REFERENCES team_runs(id) ON DELETE CASCADE,
            batch_id INTEGER NOT NULL,
            section TEXT NOT NULL,
            rows_json TEXT NOT NULL,
            stage TEXT NOT NULL DEFAULT 'translate',
            in_flight INTEGER NOT NULL DEFAULT 0,
            error TEXT NOT NULL DEFAULT '',
            drafts_json TEXT NOT NULL DEFAULT '',
            reviews_json TEXT NOT NULL DEFAULT '',
            saved_json TEXT NOT NULL DEFAULT '',
            skipped_json TEXT NOT NULL DEFAULT '',
            corrections INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(run_id, batch_id)
        );
        CREATE TABLE IF NOT EXISTS team_notes(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            run_id TEXT NOT NULL REFERENCES team_runs(id) ON DELETE CASCADE,
            batch_id INTEGER NOT NULL,
            unit_id TEXT NOT NULL,
            source TEXT NOT NULL,
            draft TEXT NOT NULL DEFAULT '',
            suggestion TEXT NOT NULL DEFAULT '',
            issue TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS team_notes_run ON team_notes(run_id, batch_id);
        """;

    private const string V5Schema = """
        CREATE TABLE IF NOT EXISTS usage_ledger(
            provider TEXT NOT NULL,
            model TEXT NOT NULL,
            requests INTEGER NOT NULL DEFAULT 0,
            input_tokens INTEGER NOT NULL DEFAULT 0,
            output_tokens INTEGER NOT NULL DEFAULT 0,
            thinking_tokens INTEGER NOT NULL DEFAULT 0,
            total_tokens INTEGER NOT NULL DEFAULT 0,
            characters INTEGER NOT NULL DEFAULT 0,
            updated TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY(provider, model)
        );
        """;

    private const string V6Schema = """
        CREATE TABLE IF NOT EXISTS bot_glossary(
            source TEXT PRIMARY KEY COLLATE NOCASE,
            target TEXT NOT NULL,
            note TEXT NOT NULL DEFAULT '',
            updated TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
        );
        """;

    public ProjectStore(string directory) : this(directory, 30) { }

    public ProjectStore(string directory, int commandTimeout) : this(directory, commandTimeout, readOnly: false) { }

    public static ProjectStore OpenReadOnly(string directory) => new(directory, 30, readOnly: true);

    internal bool IsReadOnly { get; }

    private ProjectStore(string directory, int commandTimeout, bool readOnly)
    {
        IsReadOnly = readOnly;
        DirectoryPath = Path.GetFullPath(directory);
        if (!File.Exists(Path.Combine(DirectoryPath, "project.db"))) throw new FileNotFoundException("Choose a Locara project folder.");
        connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(DirectoryPath, "project.db"), DefaultTimeout = commandTimeout,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            Execute($"PRAGMA busy_timeout={Math.Min(commandTimeout, 15) * 1000};");
            if (readOnly) return;
            Execute("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
            if (SchemaVersion() != 6) Upgrade();
            EnsureRuntimeIndexes();
        }
        catch { connection.Dispose(); throw; }
    }

    private void EnsureRuntimeIndexes()
    {
        if (Query("SELECT 1 FROM sqlite_master WHERE type='index' AND name='units_path'", r => r.GetInt32(0)).Count == 0)
            Execute("CREATE INDEX IF NOT EXISTS units_path ON units(path);");
    }

    private int SchemaVersion() => Query("PRAGMA user_version", r => r.GetInt32(0)).Single();

    private void Upgrade()
    {
        Execute("BEGIN IMMEDIATE");
        try
        {
            int version = SchemaVersion();
            if (version == 1)
            {
                Execute("""
                    ALTER TABLE units ADD COLUMN revision INTEGER NOT NULL DEFAULT 0;
                    ALTER TABLE units ADD COLUMN imported TEXT NOT NULL DEFAULT '';
                    CREATE TABLE sources(path TEXT PRIMARY KEY COLLATE NOCASE, scope TEXT NOT NULL UNIQUE);
                    INSERT INTO sources SELECT value,'' FROM settings WHERE key='source' AND value<>'';
                    DELETE FROM settings WHERE key='scanned_source';
                    PRAGMA user_version=2;
                    """);
                version = 2;
            }
            if (version == 2)
            {
                Execute(V3Schema);
                Execute("INSERT INTO units_fts(units_fts) VALUES('rebuild');");
                TranslationTeam.MigrateLegacySettings(this);
                Execute("PRAGMA user_version=3;");
                version = 3;
            }
            if (version == 3)
            {
                var columns = Query("PRAGMA table_info(team_runs)", row => row.GetString(1)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!columns.Contains("used_input_tokens"))
                    Execute("ALTER TABLE team_runs ADD COLUMN used_input_tokens INTEGER NOT NULL DEFAULT 0;");
                if (!columns.Contains("used_output_tokens"))
                    Execute("ALTER TABLE team_runs ADD COLUMN used_output_tokens INTEGER NOT NULL DEFAULT 0;");
                if (!columns.Contains("used_total_tokens"))
                    Execute("ALTER TABLE team_runs ADD COLUMN used_total_tokens INTEGER NOT NULL DEFAULT 0;");
                Execute("PRAGMA user_version=4;");
                version = 4;
            }
            if (version == 4)
            {
                Execute(V5Schema);
                SeedUsageLedgerFromHistory();
                Execute("PRAGMA user_version=5;");
                version = 5;
            }
            if (version == 5)
            {
                Execute(V6Schema);
                var runCols = Query("PRAGMA table_info(team_runs)", row => row.GetString(1)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!runCols.Contains("world_brief"))
                    Execute("ALTER TABLE team_runs ADD COLUMN world_brief TEXT NOT NULL DEFAULT '';");
                if (!runCols.Contains("auto_glossary_json"))
                    Execute("ALTER TABLE team_runs ADD COLUMN auto_glossary_json TEXT NOT NULL DEFAULT '';");
                var batchCols = Query("PRAGMA table_info(team_batches)", row => row.GetString(1)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!batchCols.Contains("context_tail_json"))
                    Execute("ALTER TABLE team_batches ADD COLUMN context_tail_json TEXT NOT NULL DEFAULT '';");
                Execute("PRAGMA user_version=6;");
                version = 6;
            }
            if (version != 6) throw new InvalidDataException("Unsupported project database version.");
            Execute("COMMIT");
        }
        catch { Execute("ROLLBACK"); throw; }
    }

    private void SeedUsageLedgerFromHistory()
    {
        try
        {
            var fromLog = ModelPricing.ParseLegacyLog(Path.Combine(DirectoryPath, "team-live.log"));
            if (fromLog.Count > 0)
            {
                foreach (var entry in fromLog)
                {
                    var v = entry.Value;
                    Execute("""
                        INSERT INTO usage_ledger(provider,model,requests,input_tokens,output_tokens,thinking_tokens,total_tokens,characters,updated)
                        VALUES($p,$m,$r,$in,$out,$th,$tot,0,CURRENT_TIMESTAMP)
                        ON CONFLICT(provider,model) DO UPDATE SET
                            requests = usage_ledger.requests + excluded.requests,
                            input_tokens = usage_ledger.input_tokens + excluded.input_tokens,
                            output_tokens = usage_ledger.output_tokens + excluded.output_tokens,
                            thinking_tokens = usage_ledger.thinking_tokens + excluded.thinking_tokens,
                            total_tokens = usage_ledger.total_tokens + excluded.total_tokens,
                            updated = CURRENT_TIMESTAMP
                        """, ("$p", "api"), ("$m", entry.Key), ("$r", v.Reqs), ("$in", v.In), ("$out", v.Out), ("$th", v.Think), ("$tot", v.Total));
                }
                return;
            }

            var runs = Query("""
                SELECT connection, used_requests, used_input_tokens, used_output_tokens, used_total_tokens, used_characters
                FROM team_runs WHERE used_total_tokens > 0
                """, row => (
                    Conn: row.GetString(0), Reqs: row.GetInt64(1),
                    In: row.GetInt64(2), Out: row.GetInt64(3), Tot: row.GetInt64(4), Chars: row.GetInt64(5)));
            foreach (var r in runs)
            {
                string[] parts = r.Conn.Split('\n');
                string provider = parts.Length > 0 && parts[0].Length > 0 ? parts[0] : "api";
                string model = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : "unknown";
                long think = Math.Max(0, r.Tot - r.In - r.Out);
                Execute("""
                    INSERT INTO usage_ledger(provider,model,requests,input_tokens,output_tokens,thinking_tokens,total_tokens,characters,updated)
                    VALUES($p,$m,$r,$in,$out,$th,$tot,$ch,CURRENT_TIMESTAMP)
                    ON CONFLICT(provider,model) DO UPDATE SET
                        requests = usage_ledger.requests + excluded.requests,
                        input_tokens = usage_ledger.input_tokens + excluded.input_tokens,
                        output_tokens = usage_ledger.output_tokens + excluded.output_tokens,
                        thinking_tokens = usage_ledger.thinking_tokens + excluded.thinking_tokens,
                        total_tokens = usage_ledger.total_tokens + excluded.total_tokens,
                        characters = usage_ledger.characters + excluded.characters,
                        updated = CURRENT_TIMESTAMP
                    """, ("$p", provider), ("$m", model), ("$r", r.Reqs), ("$in", r.In), ("$out", r.Out), ("$th", think), ("$tot", r.Tot), ("$ch", r.Chars));
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    public static ProjectStore Create(string directory, string name, string? source = null, string engine = "auto")
    {
        directory = Path.GetFullPath(directory);
        if (source != null)
        {
            source = Path.GetFullPath(source);
            if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("Source does not exist.", source);
            EnsureSource(directory, source);
        }
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()) throw new IOException("Choose an empty project folder.");
        Directory.CreateDirectory(directory);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "project.db"), Pooling = false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE settings(key TEXT PRIMARY KEY,value TEXT NOT NULL);
                CREATE TABLE files(path TEXT PRIMARY KEY,hash TEXT NOT NULL,format TEXT NOT NULL,snapshot BLOB NOT NULL,active INTEGER NOT NULL DEFAULT 1);
                CREATE TABLE units(id TEXT PRIMARY KEY,path TEXT NOT NULL,locator TEXT NOT NULL,source TEXT NOT NULL,target TEXT NOT NULL DEFAULT '',context TEXT NOT NULL DEFAULT '',status TEXT NOT NULL DEFAULT 'pending',warning TEXT NOT NULL DEFAULT '',active INTEGER NOT NULL DEFAULT 1,revision INTEGER NOT NULL DEFAULT 0,imported TEXT NOT NULL DEFAULT '');
                CREATE INDEX review ON units(active,status,path,id);
                CREATE TABLE glossary(source TEXT PRIMARY KEY,target TEXT NOT NULL);
                CREATE TABLE attempts(id INTEGER PRIMARY KEY,unit_id TEXT NOT NULL,provider TEXT NOT NULL,state TEXT NOT NULL,created TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
                CREATE TABLE sources(path TEXT PRIMARY KEY COLLATE NOCASE, scope TEXT NOT NULL UNIQUE);
                """ + "\n" + V3Schema + "\n" + V5Schema + "\n" + V6Schema + "\n"
                + """
                ALTER TABLE team_runs ADD COLUMN used_input_tokens INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE team_runs ADD COLUMN used_output_tokens INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE team_runs ADD COLUMN used_total_tokens INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE team_runs ADD COLUMN world_brief TEXT NOT NULL DEFAULT '';
                ALTER TABLE team_runs ADD COLUMN auto_glossary_json TEXT NOT NULL DEFAULT '';
                ALTER TABLE team_batches ADD COLUMN context_tail_json TEXT NOT NULL DEFAULT '';
                PRAGMA user_version=6;
                """;
            cmd.ExecuteNonQuery();
        }
        var store = new ProjectStore(directory);
        store.Set("name", name);
        if (source != null) store.ChangeSource(source);
        store.Set("engine", engine);
        return store;
    }
    private static void EnsureSource(string directory, string source)
    {
        Identity.RequireNoLinks(directory);
        Identity.RequireNoLinks(source);
        if (Identity.Within(directory, source) || Identity.Within(source, directory))
            throw new ArgumentException("Choose a project workspace outside the source tree.");
    }
    public void ChangeSource(string source, bool relocated = false, string? workflowOrigin = null)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (workflowOrigin != null) workflowOrigin = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workflowOrigin));
        if (!File.Exists(source) && !Directory.Exists(source)) throw new FileNotFoundException("Source does not exist.", source);
        EnsureSource(DirectoryPath, source);
        Execute("BEGIN IMMEDIATE");
        try
        {
            string old = Get("source");
            if (workflowOrigin != null && !StringComparer.OrdinalIgnoreCase.Equals(old, workflowOrigin))
                throw new InvalidOperationException("تغيّر مصدر المشروع أثناء إعداد نسخة Ren’Py.");
            if (!StringComparer.OrdinalIgnoreCase.Equals(old, source))
            {
                if (relocated)
                {
                    if (old.Length == 0) throw new InvalidOperationException("Select a source before relocating it.");
                    if (Query("SELECT 1 FROM sources WHERE path=$p", r => r.GetInt32(0), ("$p", source)).Count > 0)
                        throw new InvalidOperationException("هذا المسار مرتبط بمصدر آخر في المشروع. افتحه كمصدر مستقل.");
                    Execute("UPDATE sources SET path=$p WHERE path=$old", ("$p", source), ("$old", old));
                }
                else
                {
                    Execute("INSERT OR IGNORE INTO sources(path,scope) VALUES($p,$scope)", ("$p", source), ("$scope", Guid.NewGuid().ToString("N")));
                    Set(ProjectSettings.TargetLanguageSlotKey, "");
                    // Keep a legacy project-wide key with its original source on the first switch.
                    if (old.Length > 0 && Get(ProjectSettings.UnrealAesKeySetting) is { Length: > 0 } legacyKey)
                        new ProjectSettings(this).UnrealAesKey = legacyKey;
                }
                Set("source_scope", Query("SELECT scope FROM sources WHERE path=$p", r => r.GetString(0), ("$p", source)).Single());
                Set("source", source);
                if (workflowOrigin != null) Set("renpy-origin-for:" + source, workflowOrigin);
                Set("scanned_source", "");
                Set("scan_errors", "[]");
                Set("scan_advisories", "[]");
                Set("scan_version", Guid.NewGuid().ToString("N"));
                Execute("UPDATE files SET active=0 WHERE active=1; UPDATE units SET active=0,revision=revision+1 WHERE active IN (1,2)");
            }
            Execute("COMMIT");
        }
        catch { Execute("ROLLBACK"); throw; }
    }
    internal void Execute(string sql, params (string Key, object? Value)[] values) => ExecuteChanges(sql, values);

    private int ExecuteChanges(string sql, params (string Key, object? Value)[] values)
    {
        using var cmd = connection.CreateCommand(); cmd.CommandText = sql;
        foreach (var (key, value) in values) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }
    internal List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Key, object? Value)[] values)
    {
        using var cmd = connection.CreateCommand(); cmd.CommandText = sql;
        foreach (var (key, value) in values) cmd.Parameters.AddWithValue(key, value ?? DBNull.Value);
        using var reader = cmd.ExecuteReader(); var result = new List<T>();
        while (reader.Read()) result.Add(map(reader));
        return result;
    }
    public string Get(string key) => Query("SELECT value FROM settings WHERE key=$k", r => r.GetString(0), ("$k", key)).FirstOrDefault() ?? "";
    public void Set(string key, string value) => Execute("INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", ("$k", key), ("$v", value));
    public ProjectInfo Info => new(Get("name"), Get("source"), Get("engine"));
    public string LastOutput
    {
        get => Get("last_output:" + Get("source_scope"));
        set => Set("last_output:" + Get("source_scope"), value);
    }
    public IReadOnlyDictionary<string, int> ReviewCounts() => Query("""
        SELECT COUNT(*), COUNT(*) FILTER (WHERE status='pending'),
               COUNT(*) FILTER (WHERE status IN ('translated','imported') AND warning=''),
               COUNT(*) FILTER (WHERE status='conflict' OR warning<>''), COUNT(*) FILTER (WHERE status='approved')
        FROM units WHERE active=1
        """, row => new Dictionary<string, int>
        {
            ["total"] = row.GetInt32(0), ["pending"] = row.GetInt32(1), ["review"] = row.GetInt32(2),
            ["issues"] = row.GetInt32(3), ["approved"] = row.GetInt32(4)
        }).Single();

    public List<Unit> Units(string search = "", int offset = 0, int limit = 100, string status = "")
    {
        if (string.IsNullOrEmpty(search))
            return Query("""
                SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
                WHERE active=1
                AND ($status='' OR status=$status OR ($status='issues' AND (status='conflict' OR warning<>''))
                     OR ($status='review' AND status IN ('translated','imported') AND warning=''))
                ORDER BY path,locator LIMIT $n OFFSET $o
                """, ReadUnit, ("$n", limit), ("$o", offset), ("$status", status));

        if (search.EnumerateRunes().Skip(2).Any())
        {
            string fts = "\"" + search.Replace("\"", "\"\"") + "\"";
            return Query("""
                SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
                WHERE active=1 AND (id=$id OR rowid IN (SELECT rowid FROM units_fts WHERE units_fts MATCH $fts))
                AND ($status='' OR status=$status OR ($status='issues' AND (status='conflict' OR warning<>''))
                     OR ($status='review' AND status IN ('translated','imported') AND warning=''))
                ORDER BY path,locator LIMIT $n OFFSET $o
                """, ReadUnit, ("$id", search), ("$fts", fts), ("$n", limit), ("$o", offset), ("$status", status));
        }

        return Query("""
            SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
            WHERE active=1 AND (source LIKE $s OR target LIKE $s OR path LIKE $s OR context LIKE $s OR id=$id)
            AND ($status='' OR status=$status OR ($status='issues' AND (status='conflict' OR warning<>''))
                 OR ($status='review' AND status IN ('translated','imported') AND warning=''))
            ORDER BY path,locator LIMIT $n OFFSET $o
            """, ReadUnit, ("$id", search), ("$s", "%" + search + "%"), ("$n", limit), ("$o", offset), ("$status", status));
    }
    public List<Unit> UnitsByIds(IEnumerable<string> ids, string search = "", int offset = 0, int limit = 100)
    {
        if (ids == null || limit == 0) return [];
        var idSet = ids as IReadOnlySet<string> ?? ids.ToHashSet(StringComparer.Ordinal);
        if (idSet.Count == 0) return [];
        string effectiveSearch = search ?? "";
        int safeOffset = Math.Max(0, offset);
        string idsJson = JsonSerializer.Serialize(idSet);

        if (string.IsNullOrEmpty(effectiveSearch))
            return Query("""
                SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
                FROM json_each($ids) AS selected
                CROSS JOIN units AS u ON u.id = selected.value
                WHERE u.active=1
                ORDER BY u.path,u.locator LIMIT $n OFFSET $o
                """, ReadUnit, ("$ids", idsJson), ("$n", limit), ("$o", safeOffset));

        if (effectiveSearch.EnumerateRunes().Skip(2).Any())
        {
            string fts = "\"" + effectiveSearch.Replace("\"", "\"\"") + "\"";
            return Query("""
                SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
                FROM json_each($ids) AS selected
                CROSS JOIN units AS u ON u.id = selected.value
                WHERE u.active=1 AND (u.id=$id OR u.rowid IN (SELECT rowid FROM units_fts WHERE units_fts MATCH $fts))
                ORDER BY u.path,u.locator LIMIT $n OFFSET $o
                """, ReadUnit, ("$ids", idsJson), ("$id", effectiveSearch), ("$fts", fts), ("$n", limit), ("$o", safeOffset));
        }

        return Query("""
            SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
            FROM json_each($ids) AS selected
            CROSS JOIN units AS u ON u.id = selected.value
            WHERE u.active=1 AND (u.source LIKE $s OR u.target LIKE $s OR u.path LIKE $s OR u.context LIKE $s OR u.id=$id)
            ORDER BY u.path,u.locator LIMIT $n OFFSET $o
            """, ReadUnit, ("$ids", idsJson), ("$id", effectiveSearch), ("$s", "%" + effectiveSearch + "%"), ("$n", limit), ("$o", safeOffset));
    }

    public int CountUnitsByIds(IReadOnlySet<string> idSet, string search = "")
    {
        if (idSet == null || idSet.Count == 0) return 0;
        string effectiveSearch = search ?? "";
        string idsJson = JsonSerializer.Serialize(idSet);

        if (string.IsNullOrEmpty(effectiveSearch))
            return Query("""
                SELECT COUNT(*)
                FROM json_each($ids) AS selected
                CROSS JOIN units AS u ON u.id = selected.value
                WHERE u.active=1
                """, r => r.GetInt32(0), ("$ids", idsJson)).Single();

        if (effectiveSearch.EnumerateRunes().Skip(2).Any())
        {
            string fts = "\"" + effectiveSearch.Replace("\"", "\"\"") + "\"";
            return Query("""
                SELECT COUNT(*)
                FROM json_each($ids) AS selected
                CROSS JOIN units AS u ON u.id = selected.value
                WHERE u.active=1 AND (u.id=$id OR u.rowid IN (SELECT rowid FROM units_fts WHERE units_fts MATCH $fts))
                """, r => r.GetInt32(0), ("$ids", idsJson), ("$id", effectiveSearch), ("$fts", fts)).Single();
        }

        return Query("""
            SELECT COUNT(*)
            FROM json_each($ids) AS selected
            CROSS JOIN units AS u ON u.id = selected.value
            WHERE u.active=1 AND (u.source LIKE $s OR u.target LIKE $s OR u.path LIKE $s OR u.context LIKE $s OR u.id=$id)
            """, r => r.GetInt32(0), ("$ids", idsJson), ("$id", effectiveSearch), ("$s", "%" + effectiveSearch + "%")).Single();
    }

    internal IEnumerable<Unit> DiagnosticCandidates(CancellationToken cancellation)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id,path,locator,source,context FROM units
            WHERE active=1 AND warning='' AND status<>'conflict' AND length(source) BETWEEN 2 AND 1024
            ORDER BY path,locator
            """;
        using var rows = command.ExecuteReader();
        while (rows.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            yield return new Unit { Id = rows.GetString(0), Path = rows.GetString(1), Locator = rows.GetString(2),
                Source = rows.GetString(3), Context = rows.GetString(4) };
        }
    }

    public List<Unit> UnitsByExactIds(IReadOnlyList<string> ids)
    {
        if (ids == null || ids.Count == 0) return [];
        List<string> orderedUnique;
        if (ids.Count == 1)
        {
            orderedUnique = [ids[0]];
        }
        else
        {
            orderedUnique = new List<string>(ids.Count);
            var seen = new HashSet<string>(ids.Count, StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                if (seen.Add(ids[i]))
                    orderedUnique.Add(ids[i]);
            }
        }
        string idsJson = JsonSerializer.Serialize(orderedUnique);
        return Query("""
            SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
            FROM json_each($ids) AS selected
            CROSS JOIN units AS u ON u.id = selected.value
            WHERE u.active=1
            ORDER BY selected.key
            """, ReadUnit, ("$ids", idsJson));
    }

    // Only keep candidate IDs in the runner. The reader stops at the requested window,
    // including when most rows are outside the chosen categories.
    internal List<Unit> ReadPendingCategory(ContentCategory mask, string engine, int limit)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id,path,locator,source,target,context,status,warning,revision,imported
            FROM units WHERE active=1 AND status='pending' ORDER BY path,locator
            """;
        using var reader = cmd.ExecuteReader();
        var result = new List<Unit>();
        while (reader.Read())
        {
            var unit = ReadUnit(reader);
            if ((ContentCategoryClassifier.ClassifyUnit(unit, engine) & mask) == 0) continue;
            result.Add(unit);
            if (result.Count == limit) break;
        }
        return result;
    }

    // data_version observes other connections, total_changes also covers this connection.
    internal (long External, long Local) ChangeStamp() =>
        Query("SELECT data_version,total_changes() FROM pragma_data_version",
            row => (row.GetInt64(0), row.GetInt64(1))).Single();

    public List<string> FilteredUnitIds(
        string search = "",
        string statusFilter = "",
        IReadOnlySet<string>? filterUnitIds = null,
        ContentCategory categoryFilter = ContentCategory.All,
        string engine = "")
    {
        string effectiveSearch = search ?? "";
        string effectiveFilter = statusFilter ?? "";
        ContentCategory effectiveCategory = categoryFilter & ContentCategory.All;
        if (effectiveCategory == ContentCategory.None)
            return [];

        bool useIdSet = IsUnitIdSetFilter(effectiveFilter);
        if (useIdSet && (filterUnitIds == null || filterUnitIds.Count == 0))
            return [];

        bool filterByCategory = effectiveCategory != ContentCategory.All;
        string selectCols = filterByCategory
            ? "SELECT u.id,u.path,u.locator,u.context,u.source"
            : "SELECT u.id";
        string fromAndBaseWhere = useIdSet
            ? """
              FROM json_each($ids) AS selected
              CROSS JOIN units AS u ON u.id = selected.value
              WHERE u.active=1
              """
            : """
              FROM units AS u
              WHERE u.active=1
              AND ($status='' OR u.status=$status OR ($status='issues' AND (u.status='conflict' OR u.warning<>''))
                   OR ($status='review' AND u.status IN ('translated','imported') AND u.warning=''))
              """;

        using var cmd = connection.CreateCommand();
        if (useIdSet)
            cmd.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(filterUnitIds!));
        else
            cmd.Parameters.AddWithValue("$status", effectiveFilter);

        string searchClause;
        if (string.IsNullOrEmpty(effectiveSearch))
        {
            searchClause = "";
        }
        else if (effectiveSearch.EnumerateRunes().Skip(2).Any())
        {
            searchClause = " AND (u.id=$id OR u.rowid IN (SELECT rowid FROM units_fts WHERE units_fts MATCH $fts))";
            cmd.Parameters.AddWithValue("$id", effectiveSearch);
            cmd.Parameters.AddWithValue("$fts", "\"" + effectiveSearch.Replace("\"", "\"\"") + "\"");
        }
        else
        {
            searchClause = " AND (u.source LIKE $s OR u.target LIKE $s OR u.path LIKE $s OR u.context LIKE $s OR u.id=$id)";
            cmd.Parameters.AddWithValue("$id", effectiveSearch);
            cmd.Parameters.AddWithValue("$s", "%" + effectiveSearch + "%");
        }

        cmd.CommandText = $"{selectCols}\n{fromAndBaseWhere}{searchClause}\nORDER BY u.path,u.locator";

        using var reader = cmd.ExecuteReader();
        var result = new List<string>();
        if (filterByCategory)
        {
            while (reader.Read())
            {
                ContentCategory category = ContentCategoryClassifier.Classify(
                    path: reader.GetString(1),
                    locator: reader.GetString(2),
                    context: reader.GetString(3),
                    source: reader.GetString(4),
                    engine: engine);
                if ((category & effectiveCategory) != ContentCategory.None)
                    result.Add(reader.GetString(0));
            }
        }
        else
        {
            while (reader.Read())
                result.Add(reader.GetString(0));
        }

        return result;
    }

    public static bool IsUnitIdSetFilter(string? statusFilter) => statusFilter is "glossary" or "length" or "bot-notes" or "attention";

    private int CountUnits(string search = "", string status = "")
    {
        if (string.IsNullOrEmpty(search))
            return Query("""
                SELECT COUNT(*) FROM units
                WHERE active=1
                AND ($status='' OR status=$status OR ($status='issues' AND (status='conflict' OR warning<>''))
                     OR ($status='review' AND status IN ('translated','imported') AND warning=''))
                """, r => r.GetInt32(0), ("$status", status)).Single();

        if (search.EnumerateRunes().Skip(2).Any())
        {
            string fts = "\"" + search.Replace("\"", "\"\"") + "\"";
            return Query("""
                SELECT COUNT(*) FROM units
                WHERE active=1 AND (id=$id OR rowid IN (SELECT rowid FROM units_fts WHERE units_fts MATCH $fts))
                AND ($status='' OR status=$status OR ($status='issues' AND (status='conflict' OR warning<>''))
                     OR ($status='review' AND status IN ('translated','imported') AND warning=''))
                """, r => r.GetInt32(0), ("$id", search), ("$fts", fts), ("$status", status)).Single();
        }

        return Query("""
            SELECT COUNT(*) FROM units
            WHERE active=1 AND (source LIKE $s OR target LIKE $s OR path LIKE $s OR context LIKE $s OR id=$id)
            AND ($status='' OR status=$status OR ($status='issues' AND (status='conflict' OR warning<>''))
                 OR ($status='review' AND status IN ('translated','imported') AND warning=''))
            """, r => r.GetInt32(0), ("$id", search), ("$s", "%" + search + "%"), ("$status", status)).Single();
    }

    public List<Unit> FilteredUnits(
        string search = "",
        string statusFilter = "",
        IReadOnlySet<string>? filterUnitIds = null,
        ContentCategory categoryFilter = ContentCategory.All,
        string engine = "",
        int offset = 0,
        int limit = -1)
    {
        string effectiveFilter = statusFilter ?? "";
        ContentCategory effectiveCategory = categoryFilter & ContentCategory.All;
        if (effectiveCategory == ContentCategory.None || limit == 0)
            return [];

        if (effectiveCategory == ContentCategory.All)
        {
            return IsUnitIdSetFilter(effectiveFilter)
                ? UnitsByIds(filterUnitIds ?? (IReadOnlySet<string>)new HashSet<string>(), search, offset, limit)
                : Units(search, offset, limit, status: effectiveFilter);
        }

        var matchedIds = FilteredUnitIds(search, effectiveFilter, filterUnitIds, effectiveCategory, engine);
        int safeOffset = Math.Max(0, offset);
        if (matchedIds.Count == 0 || safeOffset >= matchedIds.Count)
            return [];
        int count = limit < 0 ? matchedIds.Count - safeOffset : Math.Min(limit, matchedIds.Count - safeOffset);
        var pageIds = safeOffset == 0 && count == matchedIds.Count
            ? matchedIds
            : matchedIds.GetRange(safeOffset, count);
        return UnitsByExactIds(pageIds);
    }

    public Locara.Core.FilteredUnitsPage FilteredUnitsPage(
        string search = "",
        string statusFilter = "",
        IReadOnlySet<string>? filterUnitIds = null,
        ContentCategory categoryFilter = ContentCategory.All,
        string engine = "",
        int offset = 0,
        int limit = 100)
    {
        string effectiveSearch = search ?? "";
        string effectiveFilter = statusFilter ?? "";
        int safeOffset = Math.Max(0, offset);
        ContentCategory effectiveCategory = categoryFilter & ContentCategory.All;

        if (effectiveCategory == ContentCategory.None)
            return new([], 0);

        if (effectiveCategory == ContentCategory.All)
        {
            if (IsUnitIdSetFilter(effectiveFilter))
            {
                if (filterUnitIds == null || filterUnitIds.Count == 0)
                    return new([], 0);
                int totalCount = CountUnitsByIds(filterUnitIds, effectiveSearch);
                var rows = totalCount == 0 || safeOffset >= totalCount || limit == 0
                    ? []
                    : UnitsByIds(filterUnitIds, effectiveSearch, safeOffset, limit);
                return new(rows, totalCount);
            }

            int totalAll = CountUnits(effectiveSearch, effectiveFilter);
            var allRows = totalAll == 0 || safeOffset >= totalAll || limit == 0
                ? []
                : Units(effectiveSearch, safeOffset, limit, status: effectiveFilter);
            return new(allRows, totalAll);
        }

        var matchedIds = FilteredUnitIds(effectiveSearch, effectiveFilter, filterUnitIds, effectiveCategory, engine);
        int total = matchedIds.Count;
        if (total == 0 || safeOffset >= total || limit == 0)
            return new([], total);

        int count = limit < 0 ? total - safeOffset : Math.Min(limit, total - safeOffset);
        var pageIds = safeOffset == 0 && count == total
            ? matchedIds
            : matchedIds.GetRange(safeOffset, count);
        return new(UnitsByExactIds(pageIds), total);
    }

    internal List<Unit> ApplyPendingTranslations(IReadOnlyList<(Unit Unit, string Target)> matches, bool approve, IReadOnlySet<string>? ambiguous)
    {
        if (matches.Count == 0) return [];
        var applied = new List<Unit>(matches.Count);
        var commitCallbacks = new List<Action>(matches.Count);
        Execute("BEGIN IMMEDIATE");
        try
        {
            string engine = Get("scanned_engine");
            foreach (var batch in matches.Chunk(1024))
            {
                var currentRows = UnitsByExactIds(batch.Select(item => item.Unit.Id).ToArray())
                    .ToDictionary(row => row.Id, StringComparer.Ordinal);
                foreach (var (unit, target) in batch)
                {
                    if (!currentRows.TryGetValue(unit.Id, out var current) ||
                        current.Status != "pending" || current.Source != unit.Source)
                        continue;
                    current.Target = target;
                    try
                    {
                        bool safeToApprove = approve && ambiguous?.Contains(current.Source) != true
                            && !WorkflowReview.DetailsChanged(current.Source, target)
                            && target.Length <= Math.Max(100, current.Source.Length * 4L)
                            && UiLengthGuard.Evaluate(current.Source, target, current.Context, current.Locator, engine)
                                .Severity != UiLengthSeverity.Overflow;
                        commitCallbacks.Add(WriteEdit(current, safeToApprove, pendingOnly: true, engine));
                        currentRows.Remove(unit.Id);
                        applied.Add(current);
                    }
                    catch (EditConflictException) { }
                }
            }
            Execute("COMMIT");
            foreach (var cb in commitCallbacks) cb();
            return applied;
        }
        catch { Execute("ROLLBACK"); throw; }
    }

    public Unit FindUnit(string id) => UnitsById(id) ?? throw new InvalidOperationException("Text unit not found.");
    internal static Unit ReadUnit(SqliteDataReader r) => new() { Id = r.GetString(0), Path = r.GetString(1), Locator = r.GetString(2), Source = r.GetString(3), Target = r.GetString(4), Context = r.GetString(5), Status = r.GetString(6), Warning = r.GetString(7), Revision = r.GetInt64(8), ImportedTarget = r.GetString(9) };
    public void Save(Unit unit, bool approve) => Save(unit, approve, false);

    public void SavePage(IReadOnlyList<(Unit Unit, bool Approve)> edits)
    {
        if (edits.Count == 0) return;
        Execute("BEGIN IMMEDIATE");
        try
        {
            string engine = Get("scanned_engine");
            var updates = edits.Select(edit => WriteEdit(edit.Unit, edit.Approve, false, engine)).ToList();
            Execute("COMMIT");
            foreach (var update in updates) update();
        }
        catch { Execute("ROLLBACK"); throw; }
    }

    public int ApproveAllValidDrafts() => ApproveDrafts(false, default);

    public int ApproveUnflaggedDrafts(CancellationToken cancellation) => ApproveDrafts(true, cancellation);

    private int ApproveDrafts(bool unflaggedOnly, CancellationToken cancellation)
    {
        Execute("BEGIN IMMEDIATE");
        try
        {
            string engine = Get("scanned_engine");
            var exclusions = unflaggedOnly ? WorkflowReview.Read(this, cancellation).Reasons : null;
            var categories = unflaggedOnly ? new ProjectSettings(this).SelectedContentCategories : ContentCategory.All;
            var candidates = Query("""
                SELECT id,path,locator,source,target,context,status,warning,revision,imported
                FROM units WHERE active=1 AND status IN ('translated','imported') AND target<>'' AND warning=''
                """, ReadUnit);
            int approved = 0;
            foreach (var unit in candidates)
            {
                cancellation.ThrowIfCancellationRequested();
                if (exclusions?.ContainsKey(unit.Id) == true ||
                    (categories != ContentCategory.All && (ContentCategoryClassifier.ClassifyUnit(unit, engine) & categories) == 0))
                    continue;
                if (Tokens.Validate(unit.Source, unit.Target, engine).Length != 0) continue;
                Execute("""
                    UPDATE units SET status='approved', revision=revision+1
                    WHERE id=$i AND revision=$rev AND active=1 AND status IN ('translated','imported')
                    """, ("$i", unit.Id), ("$rev", unit.Revision));
                approved += Query("SELECT changes()", r => r.GetInt32(0))[0];
            }
            cancellation.ThrowIfCancellationRequested();
            Execute("COMMIT");
            return approved;
        }
        catch { Execute("ROLLBACK"); throw; }
    }

    internal void Save(Unit unit, bool approve, bool pendingOnly, string? engine = null) =>
        WriteEdit(unit, approve, pendingOnly, engine ?? Get("scanned_engine"))();

    private Action WriteEdit(Unit unit, bool approve, bool pendingOnly, string engine)
    {
        string warning = Tokens.Validate(unit.Source, unit.Target, engine);
        bool blankAllowed = string.IsNullOrWhiteSpace(unit.Source) && unit.Target == unit.Source;
        if (approve && (warning.Length > 0 || (string.IsNullOrWhiteSpace(unit.Target) && !blankAllowed))) throw new InvalidDataException("تعذّر الاعتماد. " + warning);
        string status = approve ? "approved" : (string.IsNullOrWhiteSpace(unit.Target) && !blankAllowed) ? "pending" : "translated";
        int changed = ExecuteChanges("""
            UPDATE units SET target=$t,status=$s,warning=$w,revision=revision+1
            WHERE id=$i AND revision=$rev AND source=$o AND active=1 AND ($pending=0 OR status='pending')
            """, ("$t", unit.Target), ("$s", status), ("$w", warning), ("$i", unit.Id), ("$rev", unit.Revision), ("$o", unit.Source), ("$pending", pendingOnly));
        if (changed != 1)
            throw new EditConflictException(unit, UnitsById(unit.Id));
        return () => { unit.Revision++; unit.Status = status; unit.Warning = warning; };
    }

    internal Unit? UnitsById(string id) => Query("""
        SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units WHERE id=$i AND active=1
        """, ReadUnit, ("$i", id)).SingleOrDefault();
    public void Glossary(string source, string target) => Execute("INSERT INTO glossary VALUES($s,$t) ON CONFLICT(source) DO UPDATE SET target=excluded.target", ("$s", source), ("$t", target));
    public Dictionary<string,string> Glossary() => Query("SELECT source,target FROM glossary", r => (r.GetString(0), r.GetString(1))).ToDictionary(x => x.Item1, x => x.Item2);
    public void RemoveTerm(string source) => Execute("DELETE FROM glossary WHERE source=$s", ("$s", source));

    public Dictionary<string, string> BotGlossary()
    {
        var rows = Query("SELECT source, target FROM bot_glossary ORDER BY (note='lore-bot') DESC, rowid ASC",
            r => (Source: r.GetString(0), Target: r.GetString(1)));
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (src, tgt) in rows)
        {
            if (!map.ContainsKey(src))
                map[src] = tgt;
        }
        return map;
    }

    public List<BotGlossaryEntry> BotGlossaryEntries()
    {
        var rows = Query("SELECT source, target, note, updated FROM bot_glossary ORDER BY (note='lore-bot') DESC, rowid ASC",
            r => new BotGlossaryEntry(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<BotGlossaryEntry>(rows.Count);
        foreach (var entry in rows)
        {
            if (seen.Add(entry.Source))
                result.Add(entry);
        }
        return result;
    }

    public void RemoveBotTerm(string source)
    {
        string s = (source ?? "").Trim();
        if (s.Length == 0) return;
        Execute("DELETE FROM bot_glossary WHERE source=$s", ("$s", s));
    }

    public void PromoteBotTerm(string source, string? targetOverride = null)
    {
        string s = (source ?? "").Trim();
        if (s.Length == 0) return;
        Execute("BEGIN IMMEDIATE");
        try
        {
            string target = (targetOverride ?? "").Trim();
            if (target.Length == 0)
            {
                target = Query("SELECT target FROM bot_glossary WHERE source=$s ORDER BY (note='lore-bot') DESC, rowid ASC LIMIT 1",
                    r => r.GetString(0), ("$s", s)).FirstOrDefault() ?? "";
            }
            if (target.Length == 0)
            {
                Execute("COMMIT");
                return;
            }
            foreach (string existingKey in Query("SELECT source FROM glossary", r => r.GetString(0)))
            {
                if (!string.Equals(existingKey, s, StringComparison.Ordinal)
                    && string.Equals(existingKey, s, StringComparison.OrdinalIgnoreCase))
                {
                    Execute("DELETE FROM glossary WHERE source=$k", ("$k", existingKey));
                }
            }
            Execute("INSERT INTO glossary VALUES($s,$t) ON CONFLICT(source) DO UPDATE SET target=excluded.target",
                ("$s", s), ("$t", target));
            Execute("DELETE FROM bot_glossary WHERE source=$s", ("$s", s));
            Execute("COMMIT");
        }
        catch { Execute("ROLLBACK"); throw; }
    }

    public void SaveBotTerms(IReadOnlyDictionary<string, string> terms, string note = "", bool overwrite = true)
    {
        if (terms.Count == 0) return;
        Execute("BEGIN IMMEDIATE");
        try
        {
            var existing = overwrite ? null : BotGlossary();
            foreach (var (src, tgt) in terms)
            {
                string s = (src ?? "").Trim();
                string t = (tgt ?? "").Trim();
                if (s.Length == 0 || t.Length == 0) continue;
                if (!overwrite && existing != null && existing.ContainsKey(s)) continue;
                if (overwrite)
                {
                    Execute("""
                        INSERT INTO bot_glossary(source, target, note, updated)
                        VALUES($s, $t, $n, CURRENT_TIMESTAMP)
                        ON CONFLICT(source) DO UPDATE SET
                            target = excluded.target,
                            note = excluded.note,
                            updated = CURRENT_TIMESTAMP
                        """, ("$s", s), ("$t", t), ("$n", note ?? ""));
                }
                else
                {
                    Execute("""
                        INSERT INTO bot_glossary(source, target, note, updated)
                        VALUES($s, $t, $n, CURRENT_TIMESTAMP)
                        ON CONFLICT(source) DO NOTHING
                        """, ("$s", s), ("$t", t), ("$n", note ?? ""));
                    existing?[s] = t;
                }
            }
            Execute("COMMIT");
        }
        catch { Execute("ROLLBACK"); throw; }
    }

    public void ClearBotGlossary() => Execute("DELETE FROM bot_glossary");

    public List<Unit> MemoryFor(Unit unit) => Query("""
        SELECT id,path,locator,source,target,context,status,warning,revision,imported FROM units
        WHERE active=1 AND status='approved' AND warning='' AND source=$source AND id<>$id
        ORDER BY context=$context DESC, path, locator LIMIT 12
        """, ReadUnit, ("$source", unit.Source), ("$id", unit.Id), ("$context", unit.Context));

    public void RecordUsage(string provider, string model, TokenUsage tokens, int characters = 0, int requests = 1)
    {
        if (requests <= 0 && characters <= 0 && tokens.InputTokens == 0 && tokens.OutputTokens == 0 && tokens.TotalTokens == 0)
            return;
        string p = string.IsNullOrWhiteSpace(provider) ? "api" : provider.Trim();
        string m = string.IsNullOrWhiteSpace(model) ? "unknown" : model.Trim();
        long total = tokens.TotalTokens > 0 ? tokens.TotalTokens : tokens.InputTokens + tokens.OutputTokens;
        long thinking = Math.Max(0, total - tokens.InputTokens - tokens.OutputTokens);
        Execute("""
            INSERT INTO usage_ledger(provider,model,requests,input_tokens,output_tokens,thinking_tokens,total_tokens,characters,updated)
            VALUES($p,$m,$r,$in,$out,$th,$tot,$ch,CURRENT_TIMESTAMP)
            ON CONFLICT(provider,model) DO UPDATE SET
                requests = usage_ledger.requests + excluded.requests,
                input_tokens = usage_ledger.input_tokens + excluded.input_tokens,
                output_tokens = usage_ledger.output_tokens + excluded.output_tokens,
                thinking_tokens = usage_ledger.thinking_tokens + excluded.thinking_tokens,
                total_tokens = usage_ledger.total_tokens + excluded.total_tokens,
                characters = usage_ledger.characters + excluded.characters,
                updated = CURRENT_TIMESTAMP
            """, ("$p", p), ("$m", m), ("$r", Math.Max(0, requests)), ("$in", Math.Max(0, tokens.InputTokens)),
            ("$out", Math.Max(0, tokens.OutputTokens)), ("$th", thinking), ("$tot", Math.Max(0, total)),
            ("$ch", Math.Max(0, characters)));
    }

    public List<ModelUsageEntry> ProjectUsage() => Query("""
        SELECT provider, model, requests, input_tokens, output_tokens, thinking_tokens, total_tokens, characters
        FROM usage_ledger
        ORDER BY total_tokens DESC, requests DESC, model ASC
        """, r => new ModelUsageEntry(
            r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3),
            r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7)));

    public void ClearUsageLedger() => Execute("DELETE FROM usage_ledger");

    public void Backup(string destination) => Backup(destination, includeSecrets: false);

    public void Backup(string destination, bool includeSecrets)
    {
        destination = Path.GetFullPath(destination);
        EnsureSource(destination, Info.Source.Length > 0 ? Info.Source : DirectoryPath);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("اختر اسماً جديداً لمجلد النسخة الاحتياطية.");
        string staging = destination + ".backup-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            var options = new SqliteConnectionStringBuilder { DataSource = Path.Combine(staging, "project.db"), Pooling = false };
            using (var copy = new SqliteConnection(options.ToString()))
            {
                copy.Open();
                connection.BackupDatabase(copy);
                using var check = copy.CreateCommand();
                if (!includeSecrets)
                {
                    check.CommandText = """
                        PRAGMA secure_delete=ON;
                        DELETE FROM settings WHERE key=$key OR key GLOB $scoped;
                        """;
                    check.Parameters.AddWithValue("$key", ProjectSettings.UnrealAesKeySetting);
                    check.Parameters.AddWithValue("$scoped", ProjectSettings.UnrealAesKeySetting + ":*");
                    check.ExecuteNonQuery();
                    check.Parameters.Clear();
                    SanitizeBackupDiagnostics(copy);
                    check.CommandText = """
                        VACUUM;
                        PRAGMA wal_checkpoint(TRUNCATE);
                        """;
                    check.ExecuteNonQuery();
                }
                check.CommandText = "PRAGMA quick_check";
                if ((string?)check.ExecuteScalar() != "ok") throw new InvalidDataException("تعذّر التحقق من نسخة المشروع.");
            }
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static void SanitizeBackupDiagnostics(SqliteConnection copy)
    {
        var runUpdates = new List<(string Id, string SupError, string PauseReason)>();
        using (var cmd = copy.CreateCommand())
        {
            cmd.CommandText = "SELECT id, supervisor_error, pause_reason FROM team_runs WHERE supervisor_error<>'' OR pause_reason<>''";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string id = reader.GetString(0);
                string sup = reader.GetString(1);
                string pause = reader.GetString(2);
                string safeSup = ProviderErrorSanitizer.SanitizeText(sup);
                string safePause = ProviderErrorSanitizer.SanitizeText(pause);
                if (!string.Equals(sup, safeSup, StringComparison.Ordinal)
                    || !string.Equals(pause, safePause, StringComparison.Ordinal))
                    runUpdates.Add((id, safeSup, safePause));
            }
        }
        foreach (var (id, sup, pause) in runUpdates)
        {
            using var upd = copy.CreateCommand();
            upd.CommandText = "UPDATE team_runs SET supervisor_error=$s, pause_reason=$p WHERE id=$id";
            upd.Parameters.AddWithValue("$s", sup);
            upd.Parameters.AddWithValue("$p", pause);
            upd.Parameters.AddWithValue("$id", id);
            upd.ExecuteNonQuery();
        }

        var batchUpdates = new List<(string RunId, int BatchId, string Error, string ReviewsJson)>();
        using (var cmd = copy.CreateCommand())
        {
            cmd.CommandText = "SELECT run_id, batch_id, error, reviews_json FROM team_batches WHERE error<>'' OR reviews_json<>''";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string runId = reader.GetString(0);
                int batchId = reader.GetInt32(1);
                string err = reader.GetString(2);
                string rev = reader.GetString(3);
                string safeErr = ProviderErrorSanitizer.SanitizeText(err);
                string safeRev = ProviderErrorSanitizer.SanitizeJsonReviewsColumn(rev);
                if (!string.Equals(err, safeErr, StringComparison.Ordinal)
                    || !string.Equals(rev, safeRev, StringComparison.Ordinal))
                    batchUpdates.Add((runId, batchId, safeErr, safeRev));
            }
        }
        foreach (var (runId, batchId, err, rev) in batchUpdates)
        {
            using var upd = copy.CreateCommand();
            upd.CommandText = "UPDATE team_batches SET error=$e, reviews_json=$r WHERE run_id=$run AND batch_id=$bid";
            upd.Parameters.AddWithValue("$e", err);
            upd.Parameters.AddWithValue("$r", rev);
            upd.Parameters.AddWithValue("$run", runId);
            upd.Parameters.AddWithValue("$bid", batchId);
            upd.ExecuteNonQuery();
        }

        var noteUpdates = new List<(long RowId, string Issue)>();
        using (var cmd = copy.CreateCommand())
        {
            cmd.CommandText = "SELECT id, issue FROM team_notes WHERE issue<>''";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                string issue = reader.GetString(1);
                string safeIssue = ProviderErrorSanitizer.SanitizeText(issue);
                if (!string.Equals(issue, safeIssue, StringComparison.Ordinal))
                    noteUpdates.Add((id, safeIssue));
            }
        }
        foreach (var (id, issue) in noteUpdates)
        {
            using var upd = copy.CreateCommand();
            upd.CommandText = "UPDATE team_notes SET issue=$i WHERE id=$id";
            upd.Parameters.AddWithValue("$i", issue);
            upd.Parameters.AddWithValue("$id", id);
            upd.ExecuteNonQuery();
        }
    }
    public void Dispose() => connection.Dispose();
}

public sealed record FilteredUnitsPage(List<Unit> Rows, int TotalCount);

public sealed record BotGlossaryEntry(string Source, string Target, string Note, string Updated);

public sealed record RecentProjectSummary(
    string Path,
    string Name,
    string Source,
    string Engine,
    int TotalUnits,
    int CompletedUnits,
    int ApprovedUnits,
    bool Exists);

public sealed class EditConflictException(Unit draft, Unit? current)
    : InvalidOperationException($"تغيّر السطر {draft.Locator}. المسودة: {draft.Target} · المحفوظ: {current?.Target ?? "السطر غير متاح"}")
{
    public Unit Draft { get; } = draft;
    public Unit? Current { get; } = current;
}
