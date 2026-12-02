using System.Net.Http.Headers;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class TeamResumeIntegrityTests
{
    private const string Draft = "مسودة الفريق";
    private const string ManualTarget = "ترجمة يدوية أحدث";
    private const string ChangedDuringRun = "تغيّر السطر أثناء عمل الفريق.";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("apply")]
    [InlineData("review")]
    public async Task ResumingLegacyBatchPreservesNewerManualTranslation(string stage)
    {
        using var workspace = new TempWorkspace();
        using var store = CreateScannedProject(workspace);
        var unit = Assert.Single(store.Units());
        unit.Target = Draft;
        store.Save(unit, approve: false);

        var team = new TranslationTeam(store);
        var options = TestHelpers.ScopedOptions;
        var plan = team.Capture([unit], options, new(ReviewDrafts: true));
        SeedBatch(store, plan, stage);

        unit.Target = ManualTarget;
        store.Save(unit, approve: false);
        Assert.Equal("translated", unit.Status);

        var result = await team.Run(team.Latest!, options, null, send: UnexpectedRequest);

        Assert.Equal(1, result.Completed);
        Assert.Equal(0, result.Saved);
        Assert.Equal(0, result.Usage.Requests);
        AssertManualEditPreserved(store, unit);
        Assert.Equal(ChangedDuringRun, Assert.Single(team.Notes(plan)).Issue);
        Assert.Equal(unit.Revision - 1, Assert.Single(Assert.Single(team.Latest!.Batches).Rows).Revision);
    }

    [Fact]
    public async Task ResumingLegacyApplyBatchSavesUnchangedRow()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateScannedProject(workspace);
        var unit = Assert.Single(store.Units());
        var team = new TranslationTeam(store);
        var options = TestHelpers.ScopedOptions;
        var plan = team.Capture([unit], options, new());
        SeedBatch(store, plan, "apply");

        var result = await team.Run(team.Latest!, options, null, send: UnexpectedRequest);

        Assert.Equal(1, result.Completed);
        Assert.Equal(1, result.Saved);
        Assert.Empty(team.Notes(plan));
        var saved = Assert.Single(store.Units());
        Assert.Equal(Draft, saved.Target);
        Assert.Equal("translated", saved.Status);
        Assert.Equal(unit.Revision + 1, saved.Revision);
    }

    [Fact]
    public async Task ApplyRejectsOlderDraftRevisionWhenCurrentRevisionMatchesBatchRow()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateScannedProject(workspace);
        var unit = Assert.Single(store.Units());
        long draftRevision = unit.Revision;
        unit.Target = ManualTarget;
        store.Save(unit, approve: false);

        var team = new TranslationTeam(store);
        var options = TestHelpers.ScopedOptions;
        var plan = team.Capture([unit], options, new(ReviewDrafts: true));
        SeedBatch(store, plan, "apply", draftRevision);

        var result = await team.Run(team.Latest!, options, null, send: UnexpectedRequest);

        Assert.Equal(1, result.Completed);
        Assert.Equal(0, result.Saved);
        AssertManualEditPreserved(store, unit);
        Assert.Equal(ChangedDuringRun, Assert.Single(team.Notes(plan)).Issue);
    }

    [Fact]
    public async Task TranslationPersistsDraftRevisionBeforeReviewReservation()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateScannedProject(workspace);
        var unit = Assert.Single(store.Units());
        var team = new TranslationTeam(store);
        var options = TestHelpers.ScopedOptions with { MaxRequests = 1 };
        var plan = team.Capture([unit], options, new());

        Task<string> Translate(TeamRequest request, CancellationToken _)
        {
            Assert.Equal("translator", request.Role);
            using var data = JsonDocument.Parse(request.Data);
            string id = data.RootElement.GetProperty("entries")[0].GetProperty("id").GetString()!;
            return Task.FromResult(JsonSerializer.Serialize(new Dictionary<string, string> { [id] = Draft }, Json));
        }

        var result = await team.Run(plan, options, null, send: Translate);

        Assert.Equal(0, result.Completed);
        Assert.Equal(1, result.Usage.Requests);
        var persistedRow = Assert.Single(Assert.Single(team.Latest!.Batches).Rows);
        Assert.Equal(unit.Revision, persistedRow.DraftRevision);
    }

    [Theory]
    [InlineData(12, 12)]
    [InlineData(300, 120)]
    public void ParseRetryAfterDeltaSeconds(int seconds, int expected)
    {
        var header = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
        Assert.Equal(TimeSpan.FromSeconds(expected), ApiProvider.ParseRetryAfter(header, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData(42, 42)]
    [InlineData(-7, 0)]
    [InlineData(300, 120)]
    public void ParseRetryAfterHttpDate(int seconds, int expected)
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var header = new RetryConditionHeaderValue(now.AddSeconds(seconds));
        Assert.Equal(TimeSpan.FromSeconds(expected), ApiProvider.ParseRetryAfter(header, now));
    }

    [Fact]
    public void ParseRetryAfterReturnsNullForAbsentHeader() =>
        Assert.Null(ApiProvider.ParseRetryAfter(null, DateTimeOffset.UnixEpoch));

    [Fact]
    public async Task RouteCooldownSharesExtendedDeadlineAcrossWaitersAndHonorsCancellation()
    {
        var gate = new RouteCooldownGate();
        using var cancellation = new CancellationTokenSource();
        gate.RecordCooldown("shared", TimeSpan.FromSeconds(1));
        Task first = gate.WaitIfNeededAsync("shared", cancellation.Token);
        Task second = gate.WaitIfNeededAsync("shared", cancellation.Token);

        gate.RecordCooldown("shared", TimeSpan.FromMinutes(1));
        gate.RecordCooldown("shared", TimeSpan.Zero);
        try
        {
            Assert.True(gate.WaitIfNeededAsync("independent", CancellationToken.None).IsCompletedSuccessfully);
            await Assert.ThrowsAsync<TimeoutException>(() => Task.WhenAll(first, second).WaitAsync(TimeSpan.FromMilliseconds(1250)));
            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    [Fact]
    public async Task RouteCooldownReleasesWaitersAfterDeadline()
    {
        var gate = new RouteCooldownGate();
        gate.RecordCooldown("shared", TimeSpan.FromMilliseconds(50));

        await gate.WaitIfNeededAsync("shared", CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(gate.WaitIfNeededAsync("shared", CancellationToken.None).IsCompletedSuccessfully);
    }

    private static ProjectStore CreateScannedProject(TempWorkspace workspace)
    {
        string source = workspace.PathOf("team.json");
        File.WriteAllText(source, """{"one":"Open the door"}""");
        var store = ProjectStore.Create(workspace.PathOf("team"), "Team resume", source);
        new ProjectService(store).Scan();
        return store;
    }

    private static void SeedBatch(ProjectStore store, TeamPlan plan, string stage, long? draftRevision = null)
    {
        var batch = Assert.Single(plan.Batches);
        var row = Assert.Single(batch.Rows) with { DraftRevision = draftRevision };
        string drafts = JsonSerializer.Serialize(new Dictionary<string, string> { [row.Id] = Draft }, Json);
        string reviews = stage == "apply"
            ? JsonSerializer.Serialize(new Dictionary<string, object> { [row.Id] = new { ok = true } }, Json)
            : "";

        store.Execute("""
            INSERT INTO team_runs(id,scope,package,engine,connection,settings_json,prompts_json,glossary_json,workers,active)
            VALUES($id,$scope,$pkg,$engine,$connection,$settings,$prompts,$glossary,$workers,1)
            """, ("$id", plan.Id), ("$scope", plan.Scope), ("$pkg", plan.Package),
            ("$engine", plan.Engine), ("$connection", plan.Connection), ("$workers", plan.Workers),
            ("$settings", JsonSerializer.Serialize(plan.Settings, Json)), ("$prompts", JsonSerializer.Serialize(plan.Prompts, Json)),
            ("$glossary", JsonSerializer.Serialize(plan.Glossary, Json)));
        store.Execute("""
            INSERT INTO team_batches(run_id,batch_id,section,rows_json,stage,drafts_json,reviews_json)
            VALUES($id,$batch,$section,$rows,$stage,$drafts,$reviews)
            """, ("$id", plan.Id), ("$batch", batch.Id), ("$section", batch.Section), ("$stage", stage),
            ("$rows", JsonSerializer.Serialize(new[] { row }, Json)), ("$drafts", drafts), ("$reviews", reviews));
    }

    private static void AssertManualEditPreserved(ProjectStore store, Unit edited)
    {
        var saved = Assert.Single(store.Units());
        Assert.Equal(ManualTarget, saved.Target);
        Assert.Equal(edited.Status, saved.Status);
        Assert.Equal(edited.Revision, saved.Revision);
    }

    private static Task<string> UnexpectedRequest(TeamRequest request, CancellationToken _) =>
        throw new InvalidOperationException($"Unexpected provider request from {request.Role}.");
}
