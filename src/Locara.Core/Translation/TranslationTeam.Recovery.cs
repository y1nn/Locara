namespace Locara.Core;

// Optional checkpoint on the first row of a schema-v6 batch. A restart must not
// expand a retry to previously saved rows, or reset the automatic split budget.
internal sealed record TeamRecovery(string[]? OnlyIds = null, int Width = 0, int Requests = 0,
    int Failures = 0, string[]? Processed = null, bool MissingOnly = false, string[]? RetryIds = null);

public sealed partial class TranslationTeam
{
    // At most a full 8 -> 4 -> 2 -> 1 tree per stage, also bounded by run-wide limits.
    private const int MaxStageRequests = 15;
    internal const string OversizedRow = "تجاوز السطر حدّ سياق النموذج. استخدم نموذجاً بسياق أكبر أو ترجمه يدوياً دون اقتطاعه.";
    private const string InvalidReply = "تعذّر الحصول على رد صالح بعد إعادة المحاولة. راجع السطر أو أعد محاولة الناقص فقط.";

    private static Work SkipChangedRows(ProjectStore worker, TeamPlan plan, TeamBatch batch, Work work)
    {
        var skipped = (work.Skipped ?? []).ToHashSet(StringComparer.Ordinal);
        var selected = batch.Rows.Where(row => work.Selected(row.Id) && !skipped.Contains(row.Id)).ToArray();
        var current = worker.UnitsByExactIds(selected.Select(row => row.Id).ToArray()).ToDictionary(unit => unit.Id);
        foreach (var row in selected)
        {
            if (!Unchanged(current.GetValueOrDefault(row.Id), row, plan.Settings.ReviewDrafts, plan.Settings.IncludeApproved)
                || (work.DraftRevisions?.TryGetValue(row.Id, out long revision) == true && revision != row.Revision))
                skipped.Add(row.Id);
        }
        return work with { Skipped = [.. skipped] };
    }

    private static Work AdvanceStage(TeamPlan plan, TeamBatch batch, Work work, LiveGlossary liveGlossary,
        bool fastMode, bool smartReview)
    {
        TeamRecovery? nextStage = work.Recovery is { OnlyIds: { } ids } state
            ? new(ids, MissingOnly: state.MissingOnly) : null;
        var next = work.Stage switch
        {
            "translate" => FinishTranslation(plan, batch, work, liveGlossary, fastMode, smartReview),
            "review" or "verify" => FinishReview(plan, batch, work),
            "correct" => work with { Stage = !fastMode && SelectRequestRows(batch,
                work with { Recovery = nextStage }).Length > 0 ? "verify" : "apply" },
            _ => throw new InvalidDataException("مرحلة الفريق المحفوظة غير صالحة.")
        };
        return next with { Recovery = nextStage, Error = "" };
    }

    private static Work Unavailable(Work work, IEnumerable<TeamRow> rows, string issue)
    {
        var reviews = work.Reviews ?? new(StringComparer.Ordinal);
        foreach (var row in rows) reviews[row.Id] = new(false, issue, Unavailable: true);
        return work with { Reviews = reviews };
    }

    private static Work ShrinkOrStop(Work work, TeamRow[] rows, string issue, bool oversized)
    {
        var state = work.Recovery ?? new();
        if (work.Stage == "translate")
            state = MarkRetry(state, rows);
        if (rows.Length > 1)
        {
            state = state with { Width = (rows.Length + 1) / 2, Failures = 0 };
        }
        else if (oversized || state.Width > 0 || state.Failures >= 2)
        {
            work = Unavailable(work, rows, issue);
            state = state with { Failures = 0 };
        }
        else state = state with { Failures = state.Failures + 1 };
        return work with { InFlight = false, Error = issue, Recovery = state };
    }

    private static TeamRecovery MarkRetry(TeamRecovery state, IEnumerable<TeamRow> rows) =>
        state with { RetryIds = (state.RetryIds ?? []).Concat(rows.Select(row => row.Id)).Distinct().ToArray() };

    private static Work CheckpointReply(Work work, BatchRequest pending, List<string> missing)
    {
        var state = work.Recovery ?? new();
        var missingRows = pending.Rows.Where(row => missing.Contains(pending.RealToWire[row.Id])).ToArray();
        if (work.Stage is "correct" or "verify")
        {
            // A missing correction must never be treated as an answer to verify.
            work = Unavailable(work, missingRows, InvalidReply);
            state = state with { Processed = [.. state.Processed ?? [], .. pending.Rows.Select(row => row.Id)] };
        }
        else if (missingRows.Length > 0)
        {
            if (state.Failures >= 2)
                work = Unavailable(work, missingRows, InvalidReply);
            else
            {
                if (work.Stage == "translate") state = MarkRetry(state, missingRows);
                state = state with { Failures = state.Failures + 1,
                    Width = state.Failures == 0 ? state.Width : (pending.Rows.Length + 1) / 2 };
                return work with { Recovery = state, InFlight = false,
                    Error = $"نقصت {missingRows.Length} نصوص من الرد؛ يتم استكمال النواقص فقط." };
            }
        }
        return work with { InFlight = false, Error = "", Recovery = state with { Failures = 0 } };
    }

    private static void PauseOnPressure(ProjectStore worker, TeamPlan plan, TeamBatch batch, Work work,
        string reason, RunTelemetry telemetry)
    {
        telemetry.BudgetStopped = true;
        worker.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(worker, plan);
            WriteWork(worker, plan.Id, batch, work, syncNotes: false);
            worker.Execute("UPDATE team_runs SET pause_reason=$p WHERE id=$id", ("$p", reason), ("$id", plan.Id));
            worker.Execute("COMMIT");
        }
        catch { worker.Execute("ROLLBACK"); throw; }
    }

    private static Work CommitReply(ProjectStore worker, TeamPlan plan, TeamBatch batch, Work work,
        BatchRequest pending, StructuredResponse response, RunTelemetry telemetry)
    {
        // The reservation remains in flight until the checkpoint and ledger commit
        // together. A local write failure must never enter a provider retry loop.
        worker.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(worker, plan);
            var route = pending.Route;
            worker.RecordUsage(route.Options.Provider, route.Model, response.Tokens, pending.Request.InputCharacters);
            RecordTokens(worker, plan.Id, response.Tokens, telemetry);
            work = WriteWork(worker, plan.Id, batch, work, syncNotes: false);
            worker.Execute("COMMIT");
            return work;
        }
        catch { worker.Execute("ROLLBACK"); throw; }
    }
}
