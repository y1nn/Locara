using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class TeamOutcomeTests
{
    private static readonly ProviderOptions Options = TestHelpers.ScopedOptions with { BatchSize = 8, MaxRequests = 100 };

    private static ProjectStore Create(TempWorkspace ws, int count)
    {
        string source = ws.PathOf("scope.json");
        File.WriteAllText(source, JsonSerializer.Serialize(Enumerable.Range(1, count)
            .ToDictionary(i => $"line{i:D4}", i => $"Open the blue door number {i}")));
        var store = ProjectStore.Create(ws.PathOf("project"), "Scope", source);
        new ProjectService(store).Scan();
        return store;
    }

    private static string Success(TeamRequest request, Action<string>? observe = null)
    {
        using var data = JsonDocument.Parse(request.Data);
        return JsonSerializer.Serialize(data.RootElement.GetProperty("entries").EnumerateArray().Reverse()
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, entry =>
            {
                string source = entry.GetProperty("source").GetString()!;
                observe?.Invoke(source);
                return "افتح الباب الأزرق رقم " + source.Split(' ')[^1];
            }));
    }

    [Fact]
    public async Task TerminalBatchesWithEightMissingRemainIncompleteAfterReload()
    {
        using var ws = new TempWorkspace();
        using (var store = Create(ws, 768))
        {
            var selected = store.Units().Take(16).ToArray();
            store.Execute("UPDATE units SET target='نص سابق',status='translated',revision=revision+1 WHERE id NOT IN (SELECT value FROM json_each($ids))",
                ("$ids", JsonSerializer.Serialize(selected.Select(u => u.Id))));
            var team = new TranslationTeam(store);
            var plan = team.Capture(selected, Options, new(Workers: 1, FastMode: true));
            int calls = 0;
            var status = await team.Run(plan, Options, null,
                send: (request, _) => Task.FromResult(++calls == 1 ? Success(request) : "{"));
            Assert.True(calls >= 4);
            Assert.Equal(2, status.Total);
            Assert.Equal(2, status.Completed);
            Assert.Equal(8, status.Saved);
            Assert.Equal(760, store.Units(limit: 1000).Count(u => u.Status == "translated"));
            store.Execute("DELETE FROM team_notes WHERE run_id=$id", ("$id", plan.Id));
        }
        using var reopened = new ProjectStore(ws.PathOf("project"));
        var resumed = new TranslationTeam(reopened);
        var saved = resumed.Latest!;
        Assert.Empty(resumed.Notes(saved));
        var after = resumed.Summary(saved);
        Assert.False(RunOutcome.IsComplete(after));
        Assert.Equal(new TeamOutcome(16, 8, Failed: 8, Retryable: 8), after.Outcome);
        Assert.Contains("Pending 8", RunOutcome.Summary(after.Outcome!, true));
        Assert.Contains("معلّق 8", RunOutcome.Summary(after.Outcome!, false));

        var before = reopened.Units(limit: -1);
        var missing = before.Where(u => u.Status == "pending").Select(u => u.Source).Order().ToArray();
        var sent = new List<string>();
        var recovered = await resumed.Run(saved, Options, null,
            send: (request, _) => Task.FromResult(Success(request, sent.Add)), retryMissing: true);
        Assert.Equal(missing, sent.Order());
        Assert.Equal(after.Usage.Requests + 1, recovered.Usage.Requests);
        Assert.True(RunOutcome.IsComplete(recovered));
        Assert.Equal(new TeamOutcome(16, 16), recovered.Outcome);
        var current = reopened.Units(limit: -1).ToDictionary(u => u.Id);
        Assert.Equal(768, current.Count);
        foreach (var u in before.Where(u => u.Status == "translated"))
            Assert.Equal((u.Target, u.Status, u.Revision), (current[u.Id].Target, current[u.Id].Status, current[u.Id].Revision));
        foreach (var u in before.Where(u => u.Status == "pending"))
            Assert.Equal(("افتح الباب الأزرق رقم " + u.Source.Split(' ')[^1], "translated", u.Revision + 1),
                (current[u.Id].Target, current[u.Id].Status, current[u.Id].Revision));
        var again = await resumed.Run(saved, Options, null, retryMissing: true,
            send: (_, _) => throw new InvalidOperationException("Replayed a saved translation."));
        Assert.Equal(recovered.Usage, again.Usage);
        Assert.Equal(16, again.Saved);
    }

    [Fact]
    public async Task PreviewFailureAndRetryNeverReplayTranslation()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 2);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
        var result = await team.Run(plan, Options, null, send: (r, _) => Task.FromResult(Success(r)));
        Assert.True(RunOutcome.IsComplete(result));
        var rows = store.Units().Select(u => (u.Id, u.Target, u.Revision, u.Status)).ToArray();
        var service = new ProjectService(store);
        var source = store.Info.Source;
        var original = File.ReadAllBytes(source);
        File.WriteAllText(source, "{}");
        var failure = Record.Exception(() => service.BuildDraftPreview(null, default));
        Assert.NotNull(failure);
        Assert.Empty(store.LastOutput);
        File.WriteAllBytes(source, original);
        var stages = new StageLog();
        var output = service.BuildDraftPreview(null, default, stages);
        Assert.NotNull(output);
        Assert.Equal(output.Directory, store.LastOutput);
        Assert.Equal([DraftPreviewStage.Preparing, DraftPreviewStage.Building, DraftPreviewStage.Validating], stages.Items);
        Assert.Equal(rows, store.Units().Select(u => (u.Id, u.Target, u.Revision, u.Status)));
        Assert.Equal(result.Usage, team.Summary(plan).Usage);
    }

    private sealed class StageLog : IProgress<DraftPreviewStage>
    {
        internal readonly List<DraftPreviewStage> Items = [];
        public void Report(DraftPreviewStage value) => Items.Add(value);
    }

    private sealed class Monitor : IProgress<TeamProgress>
    {
        public ConcurrentQueue<TeamProgress> Samples { get; } = new();
        public void Report(TeamProgress value) => Samples.Enqueue(value);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 4)]
    [InlineData(false, 1)]
    [InlineData(false, 4)]
    public async Task DelayedWorkersReportAndRecoverFromContention(bool fast, int workers)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 32);
        var team = new TranslationTeam(store);
        var limits = Options with { MaxCharacters = 500_000 };
        var plan = team.Capture(store.Units(), limits,
            new(Workers: workers, BatchSize: 2, FastMode: fast, SmartReview: !fast));
        var monitor = new Monitor();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int translations = 0, successes = 0;
        var status = await team.Run(plan, limits, monitor, send: async (req, token) =>
        {
            if (req.Role == "supervisor")
            {
                Interlocked.Increment(ref successes);
                return """{"worldBrief":"Synthetic scene","sections":{}}""";
            }
            if (req.Role == "reviewer")
            {
                Interlocked.Increment(ref successes);
                using var data = JsonDocument.Parse(req.Data);
                return JsonSerializer.Serialize(data.RootElement.GetProperty("entries").EnumerateArray()
                    .ToDictionary(e => e.GetProperty("id").GetString()!, _ => new { ok = true }));
            }
            int call = Interlocked.Increment(ref translations);
            if (call == workers) started.TrySetResult();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            if (call == 1)
                throw new ProviderHttpException("sensitive provider payload", HttpStatusCode.InternalServerError,
                    kind: ProviderErrorKind.CapacityExhausted);
            await Task.Delay(25, token);
            Interlocked.Increment(ref successes);
            return Success(req);
        });
        Assert.True(RunOutcome.IsComplete(status), $"{status.Outcome} {status.PauseReason}");
        Assert.Equal(32, status.Saved);
        Assert.Equal(successes, store.ProjectUsage().Sum(row => row.Requests));
        Assert.Equal(successes + 1, status.Usage.Requests);
        Assert.Equal(workers, status.Capacity!.EffectiveWorkers);
        Assert.Equal(0, status.Capacity.ActiveWorkers);
        Assert.Contains(monitor.Samples, s => s.Capacity?.ActiveWorkers == workers);
        if (workers == 4)
            Assert.Contains(monitor.Samples, s => s.Capacity is { EffectiveWorkers: 2, Reason: ProviderErrorKind.CapacityExhausted });
        Assert.DoesNotContain("sensitive provider payload", File.ReadAllText(team.LogPath));
    }

    [Fact]
    public async Task InterruptedSupervisorRequiresConsentAndDoesNotRestartOnReload()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 12);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1));
        await Assert.ThrowsAsync<TimeoutException>(() => team.Run(plan, Options, null, send: (req, _) =>
        {
            Assert.Equal("supervisor", req.Role);
            throw new TimeoutException("private request body");
        }));
        using var second = new ProjectStore(store.DirectoryPath);
        var reopened = new TranslationTeam(second);
        var blocked = await reopened.Run(reopened.Latest!, Options, null, send: (_, _) => throw new InvalidOperationException());
        Assert.Equal((1, 1, 0), (blocked.Unknown, blocked.Usage.Requests, blocked.Saved));
        Assert.False(RunOutcome.IsComplete(blocked));
        Assert.Empty(second.ProjectUsage());
        Assert.DoesNotContain(reopened.Notes(plan), n => n.Issue.Contains("private request body"));
    }

    [Fact]
    public async Task InterruptedRetryDoesNotExpandIntoUnstartedBatches()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 4);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true, BatchSize: 2));
        // Two bad singletons exhaust the first batch. No budget remains for the second.
        var paused = await team.Run(plan, Options with { MaxRequests = 3 }, null, send: (_, _) => Task.FromResult("{"));
        Assert.Equal((1, 2), (paused.Completed, paused.Outcome!.Retryable));
        using var drain = new CancellationTokenSource();
        var partial = await team.Run(plan, Options, null, retryMissing: true, drainAfterCurrentBatch: drain.Token,
            send: (_, _) => { drain.Cancel(); return Task.FromResult("{"); });
        Assert.Equal(0, partial.Completed);
        var sent = new List<string>();
        var next = await team.Run(team.Latest!, Options, null,
            send: (req, _) => Task.FromResult(Success(req, sent.Add)));
        Assert.Equal(plan.Batches[0].Rows.Select(r => r.Source).Order(), sent.Order());
        Assert.Equal((1, 2, 2), (next.Completed, next.Saved, next.Outcome!.Unresolved));
        Assert.False(RunOutcome.IsComplete(next));
        Assert.All(plan.Batches[1].Rows, r => Assert.Equal("pending", store.FindUnit(r.Id).Status));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, 1)]
    [InlineData(HttpStatusCode.Unauthorized, 1)]
    [InlineData(HttpStatusCode.TooManyRequests, 3)]
    [InlineData(HttpStatusCode.InternalServerError, 3)]
    public async Task HttpErrorsRespectBoundedAttemptsAndNeverLeakResponseText(HttpStatusCode code, int limit)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 2);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
        int sends = 0;
        await Assert.ThrowsAsync<HttpRequestException>(() => team.Run(plan, Options, null, send: (_, _) =>
        {
            sends++;
            throw new HttpRequestException("private response", null, code);
        }));
        var paused = team.Summary(plan);
        Assert.Equal((limit, limit, 0, 0), (sends, paused.Usage.Requests, paused.Unknown, paused.Saved));
        Assert.Empty(store.ProjectUsage());
        Assert.DoesNotContain("private response", File.ReadAllText(team.LogPath));
        Assert.DoesNotContain("private response", Assert.Single(team.Notes(plan)).Issue);
    }

    [Fact]
    public async Task CurrentSelectionAndReviewNotesCannotChangeSavedMembership()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws, 10);
        var team = new TranslationTeam(store);
        var units = store.Units().ToArray();
        var plan = team.Capture(units.Take(8), Options, new(Workers: 1, FastMode: true));
        await team.Run(plan, Options, null, send: (_, _) => Task.FromResult("{"));
        store.Execute("DELETE FROM team_notes");
        void Note(Unit u, string source) => store.Execute("""
            INSERT INTO team_notes(run_id,batch_id,unit_id,source,suggestion) VALUES($id,1,$unit,$source,'اقتراح')
            """, ("$id", plan.Id), ("$unit", u.Id), ("$source", source));
        Note(units[0], units[0].Source);
        Note(units[0], units[0].Source);
        Note(units[1], "Old source");
        Note(units[9], units[9].Source);
        new ProjectSettings(store).SelectedContentCategories = ContentCategory.DialogueAndSubtitles;
        units[2].Target = "ترجمة معتمدة";
        store.Save(units[2], approve: true);
        units[3].Target = "تعديل يدوي";
        store.Save(units[3], approve: false);
        store.Execute("UPDATE units SET active=2 WHERE id=$id", ("$id", units[4].Id));
        store.Execute("UPDATE units SET source='Replacement' WHERE id=$id", ("$id", units[5].Id));
        store.Execute("UPDATE team_batches SET skipped_json=$skip", ("$skip", JsonSerializer.Serialize(new[] { units[6].Id })));
        store.Execute("DELETE FROM units WHERE id=$id", ("$id", units[7].Id));
        var partial = team.Summary(plan with { Batches = [] });
        Assert.Equal(new TeamOutcome(4, 2, 1, 2, 2, 1, 1, 3), partial.Outcome);
        Assert.False(RunOutcome.IsComplete(partial));
        var sent = new List<string>();
        var result = await team.Run(team.Latest!, Options, null, overrideWorkers: 4, overrideFastMode: true,
            send: (request, _) => Task.FromResult(Success(request, sent.Add)), retryMissing: true);
        Assert.Equal(units.Take(2).Select(u => u.Source).Order(), sent.Order());
        Assert.False(RunOutcome.IsComplete(result));
        Assert.Equal(0, result.Outcome!.Unresolved);
        Assert.Equal(8, team.Latest!.Batches.Single().Rows.Length);
        Assert.Equal(1, team.Latest!.Workers);
        foreach (var u in new[] { units[2], units[3], units[8], units[9] })
        {
            var current = store.UnitsById(u.Id)!;
            Assert.Equal((u.Target, u.Status, u.Revision), (current.Target, current.Status, current.Revision));
        }
    }
}
