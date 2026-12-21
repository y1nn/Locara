using System.Text.Encodings.Web;
using System.Text.Json;

namespace Locara.Core;

public sealed partial class TranslationTeam
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed record Assignment(int Worker, string Guidance);
    private sealed record Work(string Stage = "translate", bool InFlight = false, string Error = "",
        Dictionary<string, string>? Drafts = null, Dictionary<string, Review>? Reviews = null,
        Dictionary<string, long>? Saved = null, TeamNote[]? Notes = null, string[]? Skipped = null, int Corrections = 0,
        Dictionary<string, long>? DraftRevisions = null, TeamRecovery? Recovery = null)
    {
        public bool Selected(string id) => Recovery?.OnlyIds is not { } ids || ids.Contains(id, StringComparer.Ordinal);
        public bool HasDraftOrReview(string id) => Drafts?.ContainsKey(id) == true || Reviews?.ContainsKey(id) == true;
    }
    private sealed record SupervisorState(bool InFlight = false, Dictionary<string, Assignment>? Sections = null,
        string Error = "", string WorldBrief = "", Dictionary<string, string>? AutoGlossary = null);

    public TeamSettings Settings
    {
        get => Deserialize<TeamSettings>(store.Get("team-settings")) ?? new(SmartReview: true);
        set => store.Set("team-settings", Serialize(value));
    }

    // Fast mode skips new reviews, but a resumed batch retains its persisted stage.
    public bool RequiresSavedReviewer(TeamPlan plan) => store.Query(
        "SELECT 1 FROM team_batches WHERE run_id=$id AND stage IN ('review','verify') LIMIT 1",
        row => row.GetInt32(0), ("$id", plan.Id)).Count != 0;

    public TeamPlan? Latest
    {
        get
        {
            string? id = store.Query(
                "SELECT id FROM team_runs WHERE scope=$s AND active=1 ORDER BY rowid DESC LIMIT 1",
                row => row.GetString(0), ("$s", store.Get("source_scope"))).FirstOrDefault();
            return id == null ? null : ReadPlan(store, id);
        }
    }

    private static Dictionary<string, Unit> LoadResumeCandidates(
        ProjectStore store,
        IEnumerable<string> rowIds,
        bool reviewDrafts,
        bool includeApproved)
    {
        string[] ids = rowIds.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
            return new Dictionary<string, Unit>(StringComparer.Ordinal);

        string idsJson = JsonSerializer.Serialize(ids);
        string sql = reviewDrafts
            ? (includeApproved
                ? """
                  SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
                  FROM json_each($ids) ids
                  JOIN units u ON u.id = ids.value
                  WHERE u.active=1 AND u.status IN ('translated','imported','approved') AND u.target<>''
                  """
                : """
                  SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
                  FROM json_each($ids) ids
                  JOIN units u ON u.id = ids.value
                  WHERE u.active=1 AND u.status IN ('translated','imported') AND u.warning='' AND u.target<>''
                  """)
            : """
              SELECT u.id,u.path,u.locator,u.source,u.target,u.context,u.status,u.warning,u.revision,u.imported
              FROM json_each($ids) ids
              JOIN units u ON u.id = ids.value
              WHERE u.active=1 AND u.status='pending'
              """;

        var result = new Dictionary<string, Unit>(ids.Length, StringComparer.Ordinal);
        foreach (var unit in store.Query(sql, ProjectStore.ReadUnit, ("$ids", idsJson)))
            result[unit.Id] = unit;
        return result;
    }

    private TeamPlan PrepareRun(TeamPlan requested, CancellationToken cancellation,
        TeamSettings? overrideSettings = null, string? overrideConnection = null, HashSet<int>? retryBatchIds = null)
    {
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(store, requested);
            var existing = ReadPlan(store, requested.Id);
            var plan = existing ?? requested;
            if (retryBatchIds != null && (existing == null || existing.Settings.ReviewDrafts))
                throw new InvalidOperationException("تتطلب إعادة المحاولة خطة ترجمة محفوظة.");
            var unique = new HashSet<string>(StringComparer.Ordinal);
            if (plan.Batches.SelectMany(batch => batch.Rows).Any(row => !unique.Add(row.Id)))
                throw new InvalidDataException("خطة الفريق تحتوي على معرّفات مكررة. ابدأ خطة جديدة دون تغيير المسودات المحفوظة.");
            if (existing != null)
            {
                RequireScope(store, existing);
                if (ReadSummary(store, existing).Unknown > 0)
                {
                    store.Execute("UPDATE team_runs SET pause_reason=$p WHERE id=$id",
                        ("$p", "نتيجة طلب سابق غير معروفة. تحقّق من الاستخدام قبل السماح بإعادة الإرسال."), ("$id", plan.Id));
                    store.Execute("COMMIT");
                    return existing;
                }
                if (overrideSettings != null) plan = plan with { Settings = overrideSettings };
                if (overrideConnection != null) plan = plan with { Connection = overrideConnection };
                bool reviewDrafts = plan.Settings.ReviewDrafts;
                bool includeApproved = reviewDrafts && plan.Settings.IncludeApproved;
                var terminal = store.Query("SELECT batch_id FROM team_batches WHERE run_id=$id AND stage='complete'",
                    row => row.GetInt32(0), ("$id", plan.Id)).ToHashSet();
                // Ordinary resume continues the interrupted stages, never reopening already
                // exhausted work alongside them. Explicit retry is scoped to terminal failures.
                if (retryBatchIds == null && terminal.Count != plan.Batches.Length) terminal.Clear();
                foreach (var page in plan.Batches.Where(batch => terminal.Contains(batch.Id)).Chunk(64))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var candidates = LoadResumeCandidates(store, page.SelectMany(batch => batch.Rows).Select(row => row.Id),
                        reviewDrafts, includeApproved);
                    foreach (var batch in page)
                    {
                        if (!batch.Rows.Any(row => candidates.ContainsKey(row.Id))) continue;
                        var work = ReadWork(store, plan.Id, batch.Id);
                        var notes = (work.Notes ?? []).GroupBy(note => note.Id, StringComparer.Ordinal)
                            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
                        var retry = batch.Rows.Where(row =>
                            work.Skipped?.Contains(row.Id) != true
                            && candidates.TryGetValue(row.Id, out var current)
                            && (reviewDrafts ? Unchanged(current, row, true, includeApproved) : CanRecover(row, current))
                            && (retryBatchIds != null || (notes.TryGetValue(row.Id, out var note) && note.Source == row.Source
                                && (note.Draft.Length == 0 || work.Corrections == 0)))).ToArray();
                        if (retry.Length == 0) continue;

                        // Keep the entire batch in rows_json. OnlyIds limits work, even after a crash.
                        var ids = retry.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
                        bool correct = !reviewDrafts && retryBatchIds == null && retry.All(row => notes[row.Id].Draft.Length > 0);
                        var reset = new Work(
                            Stage: reviewDrafts ? "review" : correct ? "correct" : "translate",
                            Drafts: reviewDrafts ? retry.ToDictionary(row => row.Id, row => row.ExistingTarget)
                                : correct ? retry.ToDictionary(row => row.Id, row => notes[row.Id].Draft) : null,
                            Reviews: correct ? retry.ToDictionary(row => row.Id,
                                row => new Review(false, notes[row.Id].Issue, notes[row.Id].Suggestion)) : null,
                            Saved: work.Saved, Skipped: work.Skipped,
                            Notes: (work.Notes ?? []).Where(note => !ids.Contains(note.Id)).ToArray(),
                            Recovery: new(OnlyIds: [.. ids], MissingOnly: retryBatchIds != null));
                        WriteWork(store, plan.Id, batch, reset, syncNotes: true);
                        retryBatchIds?.Add(batch.Id);
                    }
                }
                plan = plan with { Glossary = store.Glossary() };
                store.Execute("UPDATE team_runs SET pause_reason='', active=1, connection=$conn, settings_json=$set, glossary_json=$gl WHERE id=$id",
                    ("$conn", plan.Connection), ("$set", Serialize(plan.Settings)), ("$gl", Serialize(plan.Glossary)), ("$id", plan.Id));
            }
            else
            {
                if (overrideSettings != null) plan = plan with { Settings = overrideSettings };
                if (overrideConnection != null) plan = plan with { Connection = overrideConnection };
                // Remove older team runs for the same source scope so state does not accumulate indefinitely.
                store.Execute("DELETE FROM team_runs WHERE scope=$scope AND id<>$id",
                    ("$scope", plan.Scope), ("$id", plan.Id));
                store.Execute("""
                    INSERT INTO team_runs(id,scope,package,engine,connection,settings_json,prompts_json,glossary_json,workers,active)
                    VALUES($id,$scope,$pkg,$eng,$conn,$set,$pr,$gl,$w,1)
                    """, ("$id", plan.Id), ("$scope", plan.Scope), ("$pkg", plan.Package), ("$eng", plan.Engine),
                    ("$conn", plan.Connection), ("$set", Serialize(plan.Settings)), ("$pr", Serialize(plan.Prompts)),
                    ("$gl", Serialize(plan.Glossary)), ("$w", plan.Workers));
                bool reviewDrafts = plan.Settings.ReviewDrafts;
                foreach (var batch in plan.Batches)
                {
                    string initialStage = reviewDrafts ? "review" : "translate";
                    var initialDrafts = reviewDrafts ? batch.Rows.ToDictionary(row => row.Id, row => row.ExistingTarget) : null;
                    store.Execute("""
                        INSERT INTO team_batches(run_id,batch_id,section,rows_json,stage,drafts_json)
                        VALUES($run,$bid,$sec,$rows,$st,$dr)
                        """, ("$run", plan.Id), ("$bid", batch.Id), ("$sec", batch.Section),
                        ("$rows", SerializeBatchRows(batch, TrackDraftRevisions(batch, new Work(Drafts: initialDrafts)))),
                        ("$st", initialStage), ("$dr", initialDrafts == null ? "" : Serialize(initialDrafts)));
                }
            }
            store.Execute("COMMIT");
            return plan;
        }
        catch { store.Execute("ROLLBACK"); throw; }
    }

    private static int Apply(ProjectStore worker, TeamPlan plan, TeamBatch batch, Work work, bool approveReviewed,
        SceneSessionState laneSession, LiveTranslationMemory liveTm)
    {
        bool reviewDrafts = plan.Settings.ReviewDrafts;
        if (work.Recovery?.MissingOnly == true) approveReviewed = false;
        var completedContext = new List<ContextLine>();
        var memoryUpdates = new List<(Unit Unit, string Target)>();
        int newlySaved = 0;
        worker.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(worker, plan);
            var saved = work.Saved ?? new Dictionary<string, long>();
            var notes = (work.Notes ?? []).ToList();
            for (int idx = 0; idx < batch.Rows.Length; idx++)
            {
                var row = batch.Rows[idx];
                if (!work.Selected(row.Id)) continue;
                bool skipped = work.Skipped?.Contains(row.Id) == true;
                if (skipped && !work.HasDraftOrReview(row.Id))
                {
                    notes.Add(new(row.Id, row.Source, "", "", "تغيّر السطر قبل إرساله إلى الفريق."));
                    continue;
                }
                string target = work.Drafts?.GetValueOrDefault(row.Id) ?? "";
                var verdict = work.Reviews != null && work.Reviews.TryGetValue(row.Id, out var existingVerdict)
                    ? existingVerdict
                    : new Review(false, "لم تكتمل مراجعة هذا السطر.", "");
                var current = worker.UnitsById(row.Id);
                if (skipped || current == null || !Unchanged(current, row, reviewDrafts, plan.Settings.IncludeApproved)
                    || (work.DraftRevisions?.TryGetValue(row.Id, out long draftRevision) == true && current.Revision != draftRevision))
                    notes.Add(new(row.Id, row.Source, target, verdict.Suggestion ?? "", "تغيّر السطر أثناء عمل الفريق."));
                else if (!verdict.Ok)
                    notes.Add(new(row.Id, row.Source, target, verdict.Suggestion ?? "", verdict.Reason ?? ""));
                else if (plan.Settings.ShortenLength && string.Equals(target, current.Target, StringComparison.Ordinal))
                {
                    // Shorten-only mode: unchanged lines are left untouched (never re-saved or downgraded).
                    if (!string.IsNullOrWhiteSpace(row.Source) && !string.IsNullOrWhiteSpace(target))
                        completedContext.Add(ContextFor(row.Source, row.Context, target));
                }
                else
                {
                    current.Target = target;
                    worker.Save(current, approveReviewed, pendingOnly: plan.Settings.ShortenLength ? false : !reviewDrafts);
                    saved[row.Id] = current.Revision;
                    if (current.Warning.Length == 0 && LocalIssue(plan, row, target).Length == 0)
                        memoryUpdates.Add((current, target));
                    newlySaved++;
                    if (!string.IsNullOrWhiteSpace(row.Source) && !string.IsNullOrWhiteSpace(target))
                        completedContext.Add(ContextFor(row.Source, row.Context, target));
                }
            }
            var tailToPersist = completedContext.Count <= 6 ? completedContext : completedContext[^6..];
            WriteWork(worker, plan.Id, batch,
                new Work("complete", Saved: saved, Notes: notes.ToArray(), Skipped: work.Skipped, Corrections: Math.Max(1, work.Corrections)),
                syncNotes: true);
            if (tailToPersist.Count > 0)
            {
                worker.Execute("UPDATE team_batches SET context_tail_json=$tail WHERE run_id=$run AND batch_id=$bid",
                    ("$tail", Serialize(tailToPersist)), ("$run", plan.Id), ("$bid", batch.Id));
            }
            worker.Execute("COMMIT");
        }
        catch { worker.Execute("ROLLBACK"); throw; }
        foreach (var (unit, target) in memoryUpdates)
            liveTm.Record(unit.Path, unit.Locator, unit.Source, unit.Context, target, plan.Engine, authoritative: approveReviewed);
        laneSession.RecordCompletedBatch(completedContext);
        return newlySaved;
    }

    private static ContextLine ContextFor(string source, string context, string target) =>
        new(source, target, GameTermMiner.TryExtractSpeaker(source, context, out var speaker) ? speaker : null);

    private static bool Unchanged(Unit? current, TeamRow row, bool reviewDrafts, bool includeApproved = false) =>
        current != null
        && (reviewDrafts
            ? (current.Status is "translated" or "imported" || (includeApproved && current.Status == "approved"))
            : current.Status == "pending" && string.IsNullOrWhiteSpace(current.Target))
        && current.Revision == row.Revision && current.Source == row.Source && current.Context == row.Context
        && (string.IsNullOrEmpty(row.Path) || row.Path == current.Path)
        && (string.IsNullOrEmpty(row.Locator) || row.Locator == current.Locator);

    internal static bool CanRecover(TeamRow row, Unit unit) =>
        !string.IsNullOrWhiteSpace(row.Source) && Unchanged(unit, row, reviewDrafts: false);

    private static bool ReserveSupervisor(ProjectStore worker, TeamPlan plan, ProviderOptions options, TeamRequest request, RunTelemetry telemetry) =>
        Reserve(worker, plan, options, request, telemetry, () => worker.Execute(
            "UPDATE team_runs SET supervisor_inflight=1, supervisor_error='' WHERE id=$id", ("$id", plan.Id))) == true;

    private static bool? ReserveBatch(ProjectStore worker, TeamPlan plan, ProviderOptions options, TeamRequest request,
        TeamBatch batch, TeamRow[] rows, Work reserved, RunTelemetry telemetry, WorldMemory references) =>
        Reserve(worker, plan, options, request, telemetry,
            () => WriteWork(worker, plan.Id, batch, reserved, syncNotes: false),
            () =>
            {
                // Revocation or replacement while queued invalidates the payload before reserving any budget.
                if (references.IncludeInRequests)
                {
                    var latest = WorldMemory.Load(worker, plan.Scope);
                    if (!latest.IncludeInRequests || !latest.Facts.SequenceEqual(references.Facts)) return false;
                }
                var current = worker.UnitsByExactIds(rows.Select(row => row.Id).ToArray()).ToDictionary(unit => unit.Id);
                return rows.All(row => Unchanged(current.GetValueOrDefault(row.Id), row,
                    plan.Settings.ReviewDrafts, plan.Settings.IncludeApproved));
            });

    private static bool? Reserve(ProjectStore worker, TeamPlan plan, ProviderOptions options, TeamRequest request,
        RunTelemetry telemetry, Action markReserved, Func<bool>? stillEligible = null)
    {
        worker.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(worker, plan);
            if (stillEligible != null && !stillEligible())
            {
                worker.Execute("ROLLBACK");
                return null;
            }
            var usage = ReadUsage(worker, plan.Id);
            bool fits = usage.Requests < options.MaxRequests && request.InputCharacters <= options.MaxCharacters - usage.Characters;
            if (fits)
            {
                int newChars = usage.Characters + request.InputCharacters;
                int newReqs = usage.Requests + 1;
                worker.Execute("UPDATE team_runs SET used_characters=$c, used_requests=$r WHERE id=$id",
                    ("$c", newChars), ("$r", newReqs), ("$id", plan.Id));
                markReserved();
                Volatile.Write(ref telemetry.Characters, newChars);
                Volatile.Write(ref telemetry.Requests, newReqs);
            }
            else
            {
                var limits = new List<string>();
                if (usage.Requests >= options.MaxRequests) limits.Add($"حد الطلبات إلى {usage.Requests + 1L}");
                if (request.InputCharacters > options.MaxCharacters - usage.Characters)
                    limits.Add($"حد الأحرف إلى {usage.Characters + (long)request.InputCharacters}");
                string reason = "بلغ الفريق السقف المحدد. لإرسال الطلب التالي ارفع "
                    + string.Join(" و", limits) + " على الأقل ثم استأنف الفريق.";
                worker.Execute("UPDATE team_runs SET pause_reason=$p WHERE id=$id", ("$p", reason), ("$id", plan.Id));
            }
            worker.Execute("COMMIT");
            return fits;
        }
        catch { worker.Execute("ROLLBACK"); throw; }
    }

    private static void RecordTokens(ProjectStore worker, string runId, TokenUsage tokens, RunTelemetry telemetry)
    {
        if (tokens.InputTokens == 0 && tokens.OutputTokens == 0 && tokens.TotalTokens == 0) return;
        worker.Execute("""
            UPDATE team_runs
            SET used_input_tokens = used_input_tokens + $in,
                used_output_tokens = used_output_tokens + $out,
                used_total_tokens = used_total_tokens + $tot
            WHERE id=$id
            """, ("$in", tokens.InputTokens), ("$out", tokens.OutputTokens), ("$tot", tokens.TotalTokens), ("$id", runId));
        Interlocked.Add(ref telemetry.InputTokens, tokens.InputTokens);
        Interlocked.Add(ref telemetry.OutputTokens, tokens.OutputTokens);
        Interlocked.Add(ref telemetry.TotalTokens, tokens.TotalTokens);
        Interlocked.Add(ref telemetry.CachedTokens, tokens.CachedInputTokens);
    }

    private static TeamProgress ReadSummary(ProjectStore store, TeamPlan plan)
    {
        var run = store.Query("""
            SELECT used_characters, used_requests, supervisor_inflight, pause_reason,
                   used_input_tokens, used_output_tokens, used_total_tokens
            FROM team_runs WHERE id=$id
            """, row => (
                Characters: row.GetInt32(0), Requests: row.GetInt32(1),
                SupervisorInFlight: row.GetBoolean(2), Pause: row.GetString(3),
                InputTokens: row.GetInt64(4), OutputTokens: row.GetInt64(5), TotalTokens: row.GetInt64(6)
            ), ("$id", plan.Id)).FirstOrDefault();
        var batchStats = store.Query("""
            SELECT
                COALESCE(SUM(CASE WHEN stage='complete' THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN in_flight=1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN saved_json<>'' THEN (SELECT COUNT(*) FROM json_each(team_batches.saved_json)) ELSE 0 END), 0)
            FROM team_batches WHERE run_id=$id
            """, row => (Completed: row.GetInt32(0), InFlight: row.GetInt32(1), Saved: row.GetInt32(2)),
            ("$id", plan.Id)).Single();
        return new(batchStats.Completed, plan.Batches.Length, batchStats.InFlight + (run.SupervisorInFlight ? 1 : 0),
            batchStats.Saved, new TranslationUsage(run.Characters, run.Requests, run.InputTokens, run.OutputTokens, run.TotalTokens),
            PauseReason: run.Pause ?? "");
    }

    public TranslationUsage EstimateResumeBudget(TeamPlan plan)
    {
        bool reviewDrafts = plan.Settings.ReviewDrafts;
        bool includeApproved = reviewDrafts && plan.Settings.IncludeApproved;
        var candidates = includeApproved
            ? store.Units(limit: -1).Where(row => row.Status is "translated" or "imported" or "approved" && row.Target.Length > 0).ToDictionary(row => row.Id)
            : store.Units(limit: -1, status: reviewDrafts ? "review" : "pending").ToDictionary(row => row.Id);
        var usage = ReadUsage(store, plan.Id);
        long requests = usage.Requests, characters = usage.Characters;
        long average = usage.Requests == 0 ? 0 : usage.Characters / usage.Requests;
        long glossarySize = JsonSerializer.Serialize(plan.Glossary, Json).Length;
        foreach (var batch in plan.Batches)
        {
            var rows = batch.Rows.Where(row => candidates.TryGetValue(row.Id, out var unit)
                && row.Source == unit.Source && row.Context == unit.Context).ToArray();
            if (rows.Length == 0) continue;
            long entrySize = rows.Sum(row => 120L + row.Id.Length + row.Source.Length * 2L + row.Context.Length);
            long promptSize = Math.Max(plan.Prompts["translator"].Length, plan.Prompts["reviewer"].Length);
            int models = TeamBatchPlanner.UsesCategoryModels(plan.Settings) && !reviewDrafts
                ? rows.Select(row => TeamBatchPlanner.TranslationModel(plan.Settings, "", plan.Engine,
                    row.Path, row.Locator, row.Context, row.Source)).Distinct(StringComparer.Ordinal).Count() : 1;
            int requestsPerBatch = (plan.Settings.FastMode ? 2 : 4) + models - 1;
            requests += requestsPerBatch;
            characters += requestsPerBatch * Math.Max(average, promptSize + glossarySize + entrySize + batch.Section.Length);
        }
        if (plan.UseSupervisor && ReadSupervisor(store, plan.Id).Sections == null)
        {
            requests++;
            characters += plan.Prompts["supervisor"].Length + glossarySize + 300L * plan.Batches.Select(batch => batch.Section).Distinct().Count();
        }
        return new((int)Math.Clamp(characters, 1, int.MaxValue), (int)Math.Clamp(requests, 1, int.MaxValue),
            usage.InputTokens, usage.OutputTokens, usage.TotalTokens);
    }

    public IEnumerable<(string Section, int Completed, int Total)> Sections(TeamPlan plan) =>
        store.Query("""
            SELECT section, SUM(CASE WHEN stage='complete' THEN 1 ELSE 0 END), COUNT(*)
            FROM team_batches WHERE run_id=$id
            GROUP BY section ORDER BY MIN(batch_id)
            """, row => (row.GetString(0), row.GetInt32(1), row.GetInt32(2)), ("$id", plan.Id));

    public IReadOnlyList<TeamNote> Notes(TeamPlan plan)
    {
        var notes = new List<TeamNote>();
        var supervisor = ReadSupervisor(store, plan.Id);
        if (supervisor is { Sections: null, Error.Length: > 0 })
            notes.Add(new("", "المشرف", "", "", supervisor.Error));
        var batchErrors = store.Query("""
            SELECT section, error FROM team_batches
            WHERE run_id=$id AND stage<>'complete' AND error<>''
            ORDER BY batch_id
            """, row => (Section: row.GetString(0), Error: row.GetString(1)), ("$id", plan.Id));
        foreach (var item in batchErrors.Distinct())
            notes.Add(new("", item.Section, "", "", item.Error));
        var storedNotes = store.Query("""
            SELECT unit_id, source, draft, suggestion, issue
            FROM team_notes WHERE run_id=$id
            ORDER BY batch_id, id
            """, row => new TeamNote(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetString(4)),
            ("$id", plan.Id));
        notes.AddRange(storedNotes);
        return notes;
    }

    public int ApproveReady(TeamPlan plan)
    {
        RequireScope(store, plan);
        var edits = new List<(Unit Unit, bool Approve)>();
        var savedJsonRows = store.Query(
            "SELECT saved_json FROM team_batches WHERE run_id=$id AND saved_json<>'' ORDER BY batch_id",
            row => row.GetString(0), ("$id", plan.Id));
        foreach (string json in savedJsonRows)
        {
            foreach (var saved in Deserialize<Dictionary<string, long>>(json) ?? [])
                if (store.UnitsById(saved.Key) is { Status: "translated", Warning: "" } row && row.Revision == saved.Value)
                    edits.Add((row, true));
        }
        store.SavePage(edits);
        return edits.Count;
    }

    public void Acknowledge(TeamPlan plan) => Acknowledge(plan, null);

    public void Acknowledge(TeamPlan plan, TeamProgress? expected)
    {
        using var requestLock = new TranslationRunner(store).LockRequests();
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(store, plan);
            var current = ReadSummary(store, plan);
            if (expected != null && (current.Unknown != expected.Unknown || current.Usage != expected.Usage))
                throw new InvalidOperationException("تغيّرت حالة الجلسة. راجع الطلبات المنقطعة مجددًا.");
            store.Execute("UPDATE team_runs SET supervisor_inflight=0, supervisor_error='' WHERE id=$id AND supervisor_inflight=1",
                ("$id", plan.Id));
            store.Execute("UPDATE team_batches SET in_flight=0, error='' WHERE run_id=$id AND in_flight=1",
                ("$id", plan.Id));
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }
    }

    internal static void MigrateLegacySettings(ProjectStore store)
    {
        var activeRuns = store.Query(
            "SELECT key, value FROM settings WHERE key LIKE 'team-active:%'",
            row => (Key: row.GetString(0), RunId: row.GetString(1)));
        foreach (var (_, runId) in activeRuns)
        {
            if (string.IsNullOrWhiteSpace(runId)) continue;
            string planJson = store.Get($"translation-team:{runId}:plan");
            if (planJson.Length == 0) continue;
            TeamPlan? plan;
            try { plan = Deserialize<TeamPlan>(planJson); }
            catch (JsonException) { continue; }
            if (plan == null) continue;

            var supervisor = DeserializeSafe<SupervisorState>(store.Get($"translation-team:{runId}:supervisor")) ?? new();
            var usage = DeserializeSafe<TranslationUsage>(store.Get($"translation-team:{runId}:usage")) ?? new(0, 0);
            string pause = store.Get($"translation-team:{runId}:pause");

            store.Execute("""
                INSERT OR IGNORE INTO team_runs(
                    id,scope,package,engine,connection,settings_json,prompts_json,glossary_json,workers,
                    supervisor_inflight,supervisor_sections_json,supervisor_error,used_characters,used_requests,pause_reason,active)
                VALUES($id,$scope,$pkg,$eng,$conn,$set,$pr,$gl,$w,$sinf,$ssec,$serr,$uc,$ur,$pause,1)
                """,
                ("$id", plan.Id), ("$scope", plan.Scope), ("$pkg", plan.Package), ("$eng", plan.Engine),
                ("$conn", plan.Connection), ("$set", Serialize(plan.Settings)), ("$pr", Serialize(plan.Prompts)),
                ("$gl", Serialize(plan.Glossary)), ("$w", plan.Workers),
                ("$sinf", supervisor.InFlight ? 1 : 0),
                ("$ssec", supervisor.Sections == null ? "" : Serialize(supervisor.Sections)),
                ("$serr", supervisor.Error ?? ""),
                ("$uc", usage.Characters), ("$ur", usage.Requests), ("$pause", pause));

            foreach (var batch in plan.Batches)
            {
                var work = DeserializeSafe<Work>(store.Get($"translation-team:{runId}:{batch.Id}")) ?? new();
                store.Execute("""
                    INSERT OR IGNORE INTO team_batches(
                        run_id,batch_id,section,rows_json,stage,in_flight,error,drafts_json,reviews_json,saved_json,skipped_json,corrections)
                    VALUES($run,$bid,$sec,$rows,$st,$inf,$err,$dr,$rv,$sv,$sk,$cor)
                    """,
                    ("$run", plan.Id), ("$bid", batch.Id), ("$sec", batch.Section),
                    ("$rows", SerializeBatchRows(batch, TrackDraftRevisions(batch, work))),
                    ("$st", work.Stage), ("$inf", work.InFlight ? 1 : 0), ("$err", work.Error ?? ""),
                    ("$dr", work.Drafts == null ? "" : Serialize(work.Drafts)),
                    ("$rv", work.Reviews == null ? "" : Serialize(work.Reviews)),
                    ("$sv", work.Saved == null ? "" : Serialize(work.Saved)),
                    ("$sk", work.Skipped == null ? "" : Serialize(work.Skipped)),
                    ("$cor", work.Corrections));
                if (work.Notes is { Length: > 0 })
                {
                    foreach (var note in work.Notes)
                    {
                        store.Execute("""
                            INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
                            VALUES($run,$bid,$uid,$src,$dr,$sug,$iss)
                            """, ("$run", plan.Id), ("$bid", batch.Id), ("$uid", note.Id), ("$src", note.Source),
                            ("$dr", note.Draft), ("$sug", note.Suggestion), ("$iss", note.Issue));
                    }
                }
            }
        }
        store.Execute("DELETE FROM settings WHERE key LIKE 'translation-team:%' OR key LIKE 'team-active:%'");
    }

    private static TeamPlan? ReadPlan(ProjectStore worker, string runId)
    {
        var run = worker.Query("""
            SELECT id,scope,package,engine,connection,settings_json,prompts_json,glossary_json,workers
            FROM team_runs WHERE id=$id
            """, row => (
                Id: row.GetString(0), Scope: row.GetString(1), Package: row.GetString(2), Engine: row.GetString(3),
                Connection: row.GetString(4), Settings: Deserialize<TeamSettings>(row.GetString(5)) ?? new(),
                Prompts: Deserialize<Dictionary<string, string>>(row.GetString(6)) ?? [],
                Glossary: Deserialize<Dictionary<string, string>>(row.GetString(7)) ?? [],
                Workers: row.GetInt32(8)
            ), ("$id", runId)).FirstOrDefault();
        if (run.Id == null) return null;
        var batches = worker.Query("""
            SELECT batch_id, section, rows_json FROM team_batches
            WHERE run_id=$id ORDER BY batch_id
            """, row => new TeamBatch(row.GetInt32(0), row.GetString(1), Deserialize<TeamRow[]>(row.GetString(2)) ?? []),
            ("$id", runId)).ToArray();
        return new(run.Id, run.Scope, run.Package, run.Engine, run.Connection, run.Settings, run.Prompts, run.Glossary, batches, run.Workers);
    }

    private static SupervisorState ReadSupervisor(ProjectStore worker, string runId) =>
        worker.Query("""
            SELECT supervisor_inflight, supervisor_sections_json, supervisor_error, world_brief, auto_glossary_json
            FROM team_runs WHERE id=$id
            """, row => new SupervisorState(
                row.GetBoolean(0),
                row.GetString(1) is { Length: > 0 } json ? Deserialize<Dictionary<string, Assignment>>(json) : null,
                row.GetString(2),
                row.GetString(3),
                row.GetString(4) is { Length: > 0 } glJson ? DeserializeSafe<Dictionary<string, string>>(glJson) : null),
            ("$id", runId)).FirstOrDefault() ?? new();

    private static void WriteSupervisor(ProjectStore worker, string runId, SupervisorState state) =>
        worker.Execute("""
            UPDATE team_runs
            SET supervisor_inflight=$inf, supervisor_sections_json=$sec, supervisor_error=$err,
                world_brief=$wb, auto_glossary_json=$ag
            WHERE id=$id
            """, ("$inf", state.InFlight ? 1 : 0),
            ("$sec", state.Sections == null ? "" : Serialize(state.Sections)),
            ("$err", state.Error ?? ""),
            ("$wb", state.WorldBrief ?? ""),
            ("$ag", state.AutoGlossary == null ? "" : Serialize(state.AutoGlossary)),
            ("$id", runId));

    private static List<ContextLine> ReadBatchContextTail(ProjectStore worker, string runId, int batchId, TeamBatch batch)
    {
        string raw = worker.Query("SELECT context_tail_json FROM team_batches WHERE run_id=$run AND batch_id=$bid",
            r => r.GetString(0), ("$run", runId), ("$bid", batchId)).FirstOrDefault() ?? "";
        if (raw.Length > 0 && DeserializeSafe<List<ContextLine>>(raw) is { Count: > 0 } persisted)
            return persisted;

        var fallback = new List<ContextLine>();
        foreach (var row in batch.Rows.TakeLast(6))
        {
            var unit = worker.UnitsById(row.Id);
            if (unit != null && unit.Warning.Length == 0 && unit.Status != "conflict"
                && !string.IsNullOrWhiteSpace(unit.Source) && !string.IsNullOrWhiteSpace(unit.Target))
                fallback.Add(ContextFor(unit.Source, unit.Context, unit.Target));
        }
        return fallback;
    }

    private static TranslationUsage ReadUsage(ProjectStore worker, string runId) =>
        worker.Query("SELECT used_characters, used_requests, used_input_tokens, used_output_tokens, used_total_tokens FROM team_runs WHERE id=$id",
            row => new TranslationUsage(row.GetInt32(0), row.GetInt32(1), row.GetInt64(2), row.GetInt64(3), row.GetInt64(4)),
            ("$id", runId)).FirstOrDefault() ?? new(0, 0);

    private static string ReadBatchStage(ProjectStore worker, string runId, int batchId) =>
        worker.Query("SELECT stage FROM team_batches WHERE run_id=$run AND batch_id=$bid",
            row => row.GetString(0), ("$run", runId), ("$bid", batchId)).FirstOrDefault() ?? "translate";

    private static Work ReadWork(ProjectStore worker, string runId, int batchId)
    {
        var work = worker.Query("""
            SELECT stage, in_flight, error, drafts_json, reviews_json, saved_json, skipped_json, corrections, rows_json
            FROM team_batches WHERE run_id=$run AND batch_id=$bid
            """, row =>
            {
                var snapshot = Deserialize<TeamRow[]>(row.GetString(8)) ?? [];
                return new Work(
                Stage: row.GetString(0),
                InFlight: row.GetBoolean(1),
                Error: row.GetString(2),
                Drafts: row.GetString(3) is { Length: > 0 } dr ? Deserialize<Dictionary<string, string>>(dr) : null,
                Reviews: row.GetString(4) is { Length: > 0 } rv ? Deserialize<Dictionary<string, Review>>(rv) : null,
                Saved: row.GetString(5) is { Length: > 0 } sv ? Deserialize<Dictionary<string, long>>(sv) : null,
                Skipped: row.GetString(6) is { Length: > 0 } sk ? Deserialize<string[]>(sk) : null,
                Corrections: row.GetInt32(7),
                DraftRevisions: ReadDraftRevisions(snapshot), Recovery: snapshot.FirstOrDefault()?.Recovery);
            }, ("$run", runId), ("$bid", batchId)).FirstOrDefault() ?? new();
        var notes = worker.Query("""
            SELECT unit_id, source, draft, suggestion, issue FROM team_notes
            WHERE run_id=$run AND batch_id=$bid ORDER BY id
            """, row => new TeamNote(row.GetString(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetString(4)),
            ("$run", runId), ("$bid", batchId)).ToArray();
        return notes.Length == 0 ? work : work with { Notes = notes };
    }

    private static Dictionary<string, long>? ReadDraftRevisions(TeamRow[] rows)
    {
        var revisions = rows.Where(row => row.DraftRevision.HasValue)
            .ToDictionary(row => row.Id, row => row.DraftRevision.GetValueOrDefault());
        return revisions.Count > 0 ? revisions : null;
    }

    private static Work TrackDraftRevisions(TeamBatch batch, Work work)
    {
        if (work.Drafts is not { Count: > 0 } && work.Reviews is not { Count: > 0 }) return work;
        var revisions = work.DraftRevisions;
        foreach (var row in batch.Rows)
        {
            if (!work.HasDraftOrReview(row.Id)) continue;
            revisions ??= new(StringComparer.Ordinal);
            revisions.TryAdd(row.Id, row.Revision);
        }
        return work with { DraftRevisions = revisions };
    }

    // Keep draft origins in optional row fields alongside their batch snapshot in schema v6.
    private static string SerializeBatchRows(TeamBatch batch, Work work) => Serialize(batch.Rows.Select((row, index) => row with
    {
        Recovery = index == 0 ? work.Recovery : null,
        DraftRevision = work.DraftRevisions?.TryGetValue(row.Id, out long revision) == true ? revision : null
    }));

    private static Work WriteWork(ProjectStore worker, string runId, TeamBatch batch, Work work, bool syncNotes)
    {
        work = TrackDraftRevisions(batch, work);
        worker.Execute("""
            UPDATE team_batches
            SET rows_json=$rows, stage=$st, in_flight=$inf, error=$err,
                drafts_json=$dr, reviews_json=$rv, saved_json=$sv, skipped_json=$sk, corrections=$cor
            WHERE run_id=$run AND batch_id=$bid
            """,
            ("$rows", SerializeBatchRows(batch, work)),
            ("$st", work.Stage), ("$inf", work.InFlight ? 1 : 0), ("$err", work.Error ?? ""),
            ("$dr", work.Drafts == null ? "" : Serialize(work.Drafts)),
            ("$rv", work.Reviews == null ? "" : Serialize(work.Reviews)),
            ("$sv", work.Saved == null ? "" : Serialize(work.Saved)),
            ("$sk", work.Skipped == null ? "" : Serialize(work.Skipped)),
            ("$cor", work.Corrections),
            ("$run", runId), ("$bid", batch.Id));
        if (!syncNotes) return work;
        worker.Execute("DELETE FROM team_notes WHERE run_id=$run AND batch_id=$bid", ("$run", runId), ("$bid", batch.Id));
        foreach (var note in work.Notes ?? [])
        {
            worker.Execute("""
                INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
                VALUES($run,$bid,$uid,$src,$dr,$sug,$iss)
                """, ("$run", runId), ("$bid", batch.Id), ("$uid", note.Id), ("$src", note.Source),
                ("$dr", note.Draft), ("$sug", note.Suggestion), ("$iss", note.Issue));
        }
        return work;
    }

    private static void RequireScope(ProjectStore worker, TeamPlan plan)
    {
        RequireScan(worker);
        if (worker.Get("source_scope") != plan.Scope || worker.Get("scanned_package") != plan.Package
            || worker.Get("scanned_engine") != plan.Engine)
            throw new InvalidOperationException("تغيّر المصدر أو الحزمة بعد بدء تشغيل الفريق.");
    }

    private static void RequireScan(ProjectStore worker)
    {
        if (worker.Get("scanned_source") is not { Length: > 0 } source || source != worker.Get("source"))
            throw new InvalidOperationException("افحص المصدر أولاً.");
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
    private static T? Deserialize<T>(string json) where T : class =>
        json.Length > 0 ? JsonSerializer.Deserialize<T>(json, Json) : null;
    private static T? DeserializeSafe<T>(string json) where T : class
    {
        if (json.Length == 0) return null;
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }
}
