using System.Net;
using System.Text.Json;
using Locara.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Locara.Checks;

public sealed class TeamRecoveryTests
{
    private static ProviderOptions Options => TestHelpers.ScopedOptions with
        { MaxRequests = 100, MaxCharacters = 500_000, BatchSize = 8 };

    private static ProjectStore Create(TempWorkspace ws, int count)
    {
        string path = ws.PathOf("ui.json");
        File.WriteAllText(path, JsonSerializer.Serialize(Enumerable.Range(1, count)
            .ToDictionary(i => $"item{i}", i => $"Open the window number {i}")));
        var store = ProjectStore.Create(ws.PathOf("project"), "Checkpoint", path);
        new ProjectService(store).Scan();
        return store;
    }

    private static Dictionary<string, string> Entries(TeamRequest request)
    {
        using var doc = JsonDocument.Parse(request.Data);
        return doc.RootElement.GetProperty("entries").EnumerateArray().ToDictionary(
            entry => entry.GetProperty("id").GetString()!, entry => entry.GetProperty("source").GetString()!);
    }

    private static string Target(string source) => "افتح النافذة رقم " + source.Split(' ')[^1];

    private static Task<string> Success(TeamRequest request) => Task.FromResult(JsonSerializer.Serialize(
        Entries(request).Reverse().ToDictionary(entry => entry.Key, entry => Target(entry.Value))));

    [Fact]
    public async Task SplitTreeSurvivesRequestCapAndReloadWithoutReplayingCheckpointedDrafts()
    {
        using var ws = new TempWorkspace();
        var counts = new List<int>();
        var received = new HashSet<string>();
        Task<string> Send(TeamRequest request, CancellationToken _)
        {
            var entries = Entries(request);
            counts.Add(entries.Count);
            if (entries.Count > 1) return Task.FromResult("{");
            Assert.True(received.Add(entries.Single().Value));
            return Success(request);
        }
        using (var store = Create(ws, 8))
        {
            var team = new TranslationTeam(store);
            var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
            var paused = await team.Run(plan, Options with { MaxRequests = 5 }, null, send: Send);
            Assert.Equal([8, 4, 2, 1, 1], counts);
            Assert.Equal((0, 0, 5), (paused.Completed, paused.Unknown, paused.Usage.Requests));
            Assert.NotEmpty(paused.PauseReason);
            Assert.Equal(5, Assert.Single(store.ProjectUsage()).Requests);
        }
        using var reopened = new ProjectStore(ws.PathOf("project"));
        var resumed = new TranslationTeam(reopened);
        var finished = await resumed.Run(resumed.Latest!, Options, null, send: Send);
        Assert.Equal((1, 8, 11), (finished.Completed, finished.Saved, finished.Usage.Requests));
        Assert.Equal(11, Assert.Single(reopened.ProjectUsage()).Requests);
        Assert.All(reopened.Units(), unit => Assert.Equal(Target(unit.Source), unit.Target));
    }

    [Fact]
    public async Task ReplyCheckpointRollbackLeavesUnknownWithoutLedgerEntryOrAutomaticReplay()
    {
        using var ws = new TempWorkspace();
        using (var store = Create(ws, 1))
        {
            var team = new TranslationTeam(store);
            var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
            store.Execute("""
                CREATE TRIGGER interrupt_reply BEFORE UPDATE ON team_batches
                WHEN OLD.in_flight=1 AND NEW.in_flight=0
                BEGIN SELECT RAISE(ABORT, 'interrupted'); END
                """);
            await Assert.ThrowsAsync<SqliteException>(() => team.Run(plan, Options, null, send: (req, _) => Success(req)));
            Assert.Empty(store.ProjectUsage());
            Assert.Equal("pending", Assert.Single(store.Units()).Status);
            store.Execute("DROP TRIGGER interrupt_reply");
        }
        using var reopened = new ProjectStore(ws.PathOf("project"));
        var resumed = new TranslationTeam(reopened);
        var savedPlan = resumed.Latest!;
        foreach (bool retry in new[] { false, true })
        {
            var blocked = await resumed.Run(savedPlan, Options, null, retryMissing: retry,
                send: (_, _) => throw new InvalidOperationException("Replayed ambiguous delivery."));
            Assert.Equal((1, 1, 0), (blocked.Unknown, blocked.Usage.Requests, blocked.Saved));
        }
        resumed.Acknowledge(savedPlan);
        var done = await resumed.Run(savedPlan, Options, null, send: (req, _) => Success(req));
        Assert.Equal((0, 2, 1), (done.Unknown, done.Usage.Requests, done.Saved));
        Assert.Equal(1, Assert.Single(reopened.ProjectUsage()).Requests);
    }

    [Fact]
    public async Task InterruptedApplyRollsBackAllUnitWritesThenResumesWithoutResend()
    {
        using var ws = new TempWorkspace();
        using (var store = Create(ws, 3))
        {
            var team = new TranslationTeam(store);
            var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
            store.Execute("""
                CREATE TRIGGER interrupt_apply BEFORE UPDATE ON team_batches
                WHEN NEW.stage='complete'
                BEGIN SELECT RAISE(ABORT, 'interrupted'); END
                """);
            await Assert.ThrowsAsync<SqliteException>(() => team.Run(plan, Options, null, send: (req, _) => Success(req)));
            Assert.All(store.Units(), unit => Assert.Equal("pending", unit.Status));
            Assert.Equal(1, Assert.Single(store.ProjectUsage()).Requests);
            store.Execute("DROP TRIGGER interrupt_apply");
        }
        using var reopened = new ProjectStore(ws.PathOf("project"));
        var resumed = new TranslationTeam(reopened);
        var planOnDisk = resumed.Latest!;
        var done = await resumed.Run(planOnDisk, Options, null,
            send: (_, _) => throw new InvalidOperationException("Repeated confirmed request."));
        Assert.Equal((1, 1, 3), (done.Completed, done.Usage.Requests, done.Saved));
        Assert.Equal(1, Assert.Single(reopened.ProjectUsage()).Requests);
        foreach (var row in planOnDisk.Batches.Single().Rows)
        {
            var unit = reopened.FindUnit(row.Id);
            Assert.Equal((Target(row.Source), row.Revision + 1), (unit.Target, unit.Revision));
        }
    }

    [Fact]
    public async Task InterruptedSelectiveRetryKeepsOriginalMembershipAndConcurrentEdits()
    {
        using var ws = new TempWorkspace();
        using var drain = new CancellationTokenSource();
        using (var store = Create(ws, 5))
        {
            var team = new TranslationTeam(store);
            var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
            var initial = await team.Run(plan, Options, null, send: (_, _) => Task.FromResult("invalid"));
            Assert.Equal(5, initial.Outcome!.Retryable);
            var existing = store.FindUnit(plan.Batches.Single().Rows[0].Id);
            existing.Target = "اعتماد سابق";
            store.Save(existing, approve: true);
            var paused = await team.Run(plan, Options, null, retryMissing: true, drainAfterCurrentBatch: drain.Token,
                send: (req, _) =>
                {
                    Assert.Equal(["2", "3", "4", "5"], Entries(req).Keys);
                    drain.Cancel();
                    return Task.FromResult(JsonSerializer.Serialize(new Dictionary<string, string> { ["2"] = Target(Entries(req)["2"]) }));
                });
            Assert.Equal((0, 0), (paused.Completed, paused.Unknown));
            Assert.NotEmpty(paused.PauseReason);
        }
        using var reopened = new ProjectStore(ws.PathOf("project"));
        var resumed = new TranslationTeam(reopened);
        var saved = resumed.Latest!;
        var rows = Assert.Single(saved.Batches).Rows;
        Assert.Equal(5, rows.Length);
        Assert.True(rows[0].Recovery!.MissingOnly);
        var done = await resumed.Run(saved, Options, null, approveReviewed: true, send: (req, _) =>
        {
            Assert.Equal(["3", "4", "5"], Entries(req).Keys);
            using var concurrent = new ProjectStore(ws.PathOf("project"));
            foreach (var row in rows[2..4])
            {
                var current = concurrent.FindUnit(row.Id);
                current.Target = "تحرير يدوي";
                concurrent.Save(current, approve: row == rows[2]);
            }
            return Success(req);
        });
        Assert.Equal((1, 2, 5, 2), (done.Completed, done.Saved, done.Outcome!.Translated, done.Outcome.Approved));
        Assert.Equal("اعتماد سابق", reopened.FindUnit(rows[0].Id).Target);
        Assert.Equal("تحرير يدوي", reopened.FindUnit(rows[2].Id).Target);
        Assert.Equal("تحرير يدوي", reopened.FindUnit(rows[3].Id).Target);
        Assert.All(rows, row => Assert.Equal(row.Revision + 1, reopened.FindUnit(row.Id).Revision));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QuarantineAmbiguousTranslationAndReviewIdsButKeepIndependentResults(bool review)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 4);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: !review));
        int attempts = 0;
        var done = await team.Run(plan, Options, null, send: (req, _) =>
        {
            if (review && req.Role == "translator") return Success(req);
            var entries = Entries(req);
            if (++attempts == 1)
            {
                Assert.Equal(4, entries.Count);
                return Task.FromResult(review
                    ? """{"4":{"ok":true},"1":{"ok":true},"1":{"ok":false},"2":{"id":"3","ok":true},"3":{"ok":true},"99":{"ok":true}}"""
                    : """{"4":"افتح النافذة رقم 4","1":"خطأ","1":"آخر","2":{"id":"3","target":"خطأ"},"3":"خطأ","99":"خطأ"}""");
            }
            Assert.Equal(["1", "2", "3"], entries.Keys);
            return review
                ? Task.FromResult(JsonSerializer.Serialize(entries.Keys.Reverse().ToDictionary(id => id, _ => new { ok = true })))
                : Success(req);
        });
        Assert.Equal(2, attempts);
        Assert.Equal(4, done.Saved);
        Assert.All(store.Units(), unit => Assert.Equal(Target(unit.Source), unit.Target));
    }

    [Fact]
    public async Task OversizedSingleSourceStaysIntactAndUnresolved()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 1);
        string source = new('X', 9000);
        store.Execute("UPDATE units SET source=$src", ("$src", source));
        var team = new TranslationTeam(store);
        var options = Options with { ContextWindowTokens = 512 };
        var plan = team.Capture(store.Units(), options, new(Workers: 1, FastMode: true));
        var done = await team.Run(plan, options, null,
            send: (_, _) => throw new InvalidOperationException("Oversized source was sent."));
        Assert.Equal((0, 0, 1), (done.Saved, done.Usage.Requests, done.Outcome!.Unresolved));
        Assert.Empty(store.ProjectUsage());
        Assert.Equal(TranslationTeam.OversizedRow, Assert.Single(team.Notes(plan)).Issue);
        var current = Assert.Single(store.Units());
        Assert.Equal((source, "pending", ""), (current.Source, current.Status, current.Target));
    }

    [Fact]
    public async Task TimeoutDoesNotResendOrChargeAConfirmedResponse()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 2);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
        int sends = 0;
        await Assert.ThrowsAsync<TimeoutException>(() => team.Run(plan, Options, null, send: (_, _) =>
        {
            sends++;
            throw new TimeoutException("private message");
        }));
        var blocked = await team.Run(plan, Options, null, send: (_, _) => throw new InvalidOperationException("Resent unknown."));
        Assert.Equal((1, 1, 1), (sends, blocked.Unknown, blocked.Usage.Requests));
        Assert.Empty(store.ProjectUsage());
        Assert.DoesNotContain("private message", File.ReadAllText(team.LogPath));
        Assert.DoesNotContain("private message", Assert.Single(team.Notes(plan)).Issue);
    }

    [Theory]
    [InlineData(ProviderErrorKind.CapacityExhausted, 2)]
    [InlineData(ProviderErrorKind.ContextLengthExceeded, 4)]
    public async Task PersistentProviderPressurePausesBeforeFanOutAndKeepsTheRemainingRows(
        ProviderErrorKind kind, int expectedRequests)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 8);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
        var sizes = new List<int>();
        var paused = await team.Run(plan, Options, null, send: (req, _) =>
        {
            sizes.Add(Entries(req).Count);
            throw new ProviderHttpException("fixture", HttpStatusCode.InternalServerError, kind: kind);
        });
        Assert.Equal(new[] { 8, 4, 2, 1 }.Take(expectedRequests), sizes);
        Assert.Equal((0, 0, expectedRequests), (paused.Completed, paused.Unknown, paused.Usage.Requests));
        Assert.Contains(ProviderErrorSanitizer.Describe(kind, english: true), paused.PauseReason);
        Assert.Empty(store.ProjectUsage());
        var done = await team.Run(team.Latest!, Options, null, send: (req, _) => Success(req));
        int withheld = kind == ProviderErrorKind.ContextLengthExceeded ? 1 : 0;
        Assert.Equal((1, 8 - withheld, withheld), (done.Completed, done.Saved, done.Outcome!.Unresolved));
        if (withheld > 0) Assert.Equal(TranslationTeam.OversizedRow, Assert.Single(team.Notes(plan)).Issue);
    }

    [Fact]
    public async Task CompetingReviewEnvelopesCannotOverrideAnIndependentDraft()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 1);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1));
        var done = await team.Run(plan, Options, null, send: (req, _) => req.Role == "translator"
            ? Success(req)
            : Task.FromResult("""{"1":{"ok":true},"reviews":{"1":{"ok":false}}}"""));
        Assert.Equal((0, 1), (done.Saved, done.Outcome!.Unresolved));
        var note = Assert.Single(team.Notes(plan));
        Assert.Equal(Target(note.Source), note.Draft);
    }
}
