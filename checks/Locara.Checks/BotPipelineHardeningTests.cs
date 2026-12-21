using System.Net;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class BotPipelineHardeningTests
{
    private static ProviderOptions Options => TestHelpers.ScopedOptions with
        { BatchSize = 10, MaxRequests = 100, MaxCharacters = 500_000 };

    private static ProjectStore Project(TempWorkspace ws, params string[] lines)
    {
        string path = ws.PathOf("ui.json");
        File.WriteAllText(path, JsonSerializer.Serialize(lines.Select((line, i) => (line, i))
            .ToDictionary(item => $"k{item.i:D2}", item => item.line)));
        var store = ProjectStore.Create(ws.PathOf("project"), "Pipeline", path);
        new ProjectService(store).Scan();
        return store;
    }

    private static (string Stage, JsonElement[] Entries) Read(TeamRequest request)
    {
        using var json = JsonDocument.Parse(request.Data);
        var root = json.RootElement;
        return (root.GetProperty("stage").GetString()!,
            root.GetProperty("entries").EnumerateArray().Select(e => e.Clone()).ToArray());
    }

    private static Task<string> Reply<T>(IEnumerable<JsonElement> entries, Func<JsonElement, T> answer) =>
        Task.FromResult(JsonSerializer.Serialize(entries.ToDictionary(e => e.GetProperty("id").GetString()!, answer)));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TerminalPartialTranslationSavesEveryReceivedDraft(bool fast)
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Save", "Exit", "Continue", "Options");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: fast, SmartReview: !fast));
        var counts = new List<int>();
        var result = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            Assert.Equal("translate", stage);
            counts.Add(entries.Length);
            return Reply(entries.Take(1), _ => "حفظ");
        });
        Assert.Equal([4, 3, 2], counts);
        Assert.Equal(3, result.Saved);
        var note = Assert.Single(team.Notes(plan));
        Assert.Equal("Options", note.Source);
        Assert.Equal("pending", store.UnitsById(note.Id)!.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialCorrectionKeepsMissingRowsOutOfVerification(bool fast)
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Play", "Return to Crimson Citadel");
        store.Glossary("Crimson Citadel", "القلعة القرمزية");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: fast));
        var stages = new List<string>();
        var result = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            stages.Add(stage);
            switch (stage)
            {
                case "translate":
                    return Reply(entries, e => e.GetProperty("source").GetString() == "Play" ? "مسرحية" : "عد إلى الحصن");
                case "review":
                    return Reply(entries, _ => new { ok = false, reason = "راجع المعنى" });
                case "correct":
                    Assert.Equal(2, entries.Length);
                    return Reply(entries.Take(1), _ => "لعب");
                default:
                    Assert.Equal("verify", stage);
                    Assert.Equal("Play", Assert.Single(entries).GetProperty("source").GetString());
                    return Reply(entries, _ => new { ok = true });
            }
        });
        Assert.Equal(fast ? ["translate", "correct"] : new[] { "translate", "review", "correct", "verify" }, stages);
        Assert.Equal(1, result.Saved);
        Assert.Equal("لعب", store.Units().Single(u => u.Source == "Play").Target);
        Assert.Equal("Return to Crimson Citadel", Assert.Single(team.Notes(plan)).Source);
    }

    [Fact]
    public async Task InvalidReviewerSuggestionsAreDiscardedAndSemanticRejectionsAreVerified()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Play", "Return to Crimson Citadel");
        store.Glossary("Crimson Citadel", "القلعة القرمزية");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1));
        static string Good(JsonElement e) => e.GetProperty("source").GetString() == "Play" ? "لعب" : "عد إلى القلعة القرمزية";
        var stages = new List<string>();
        var result = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            stages.Add(stage);
            Assert.Equal(2, entries.Length);
            if (stage == "review")
                return Reply(entries, e => new { ok = false, reason = "راجع المعنى",
                    suggestion = e.GetProperty("source").GetString() == "Play" ? "مسرحية" : "عد إلى الحصن" });
            if (stage == "verify") return Reply(entries, _ => new { ok = true });
            if (stage == "correct") Assert.All(entries, e => Assert.False(e.TryGetProperty("suggested", out var ignored)));
            return Reply(entries, Good);
        });
        Assert.Equal(["translate", "review", "correct", "verify"], stages);
        Assert.Equal(2, result.Saved);
    }

    [Fact]
    public async Task LocalOnlyCorrectionRemasksDraftAndSavesWithoutVerification()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Return to Crimson Citadel {0}");
        store.Glossary("Crimson Citadel", "القلعة القرمزية");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1));
        var stages = new List<string>();
        var result = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            stages.Add(stage);
            if (stage == "review") return Reply(entries, _ => new { ok = true });
            if (stage == "translate") return Reply(entries, _ => "عد إلى الحصن __LOCARA_0__");
            Assert.Equal("correct", stage);
            Assert.Contains("__LOCARA_0__", entries.Single().GetProperty("draft").GetString());
            return Reply(entries, _ => "عد إلى القلعة القرمزية __LOCARA_0__");
        });
        Assert.Equal(["translate", "review", "correct"], stages);
        Assert.Equal(1, result.Saved);
        Assert.Contains("{0}", store.Units().Single().Target);
    }

    [Fact]
    public async Task ScopedDuplicatesUseOneWireItemAcrossTwoUnapprovedBatches()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Play", "Save", "Back", "Exit", "Continue");
        store.Execute("UPDATE units SET source='Locked.', context='row ' || rowid");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, BatchSize: 3, FastMode: true));
        Assert.Equal(2, plan.Batches.Length);
        int wireItems = 0;
        var result = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            Assert.Equal("translate", stage);
            wireItems += entries.Length;
            return Reply(entries, _ => "مقفل.");
        });
        Assert.Equal(1, wireItems);
        Assert.Equal(1, result.Usage.Requests);
        Assert.Equal(5, result.Saved);
        Assert.All(store.Units(), u => Assert.Equal(("translated", "مقفل."), (u.Status, u.Target)));
    }

    [Fact]
    public async Task GracefulPauseCompletesActiveBatchBeforePausingAndResumes()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Save", "Exit", "Continue");
        using var drain = new CancellationTokenSource();
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, BatchSize: 2));
        var stages = new List<string>();
        var paused = await team.Run(plan, Options, null, drainAfterCurrentBatch: drain.Token, send: (req, hard) =>
        {
            var (stage, entries) = Read(req);
            stages.Add(stage);
            Assert.Equal(2, entries.Length);
            drain.Cancel();
            Assert.False(hard.IsCancellationRequested);
            return stage == "review" ? Reply(entries, _ => new { ok = true }) : Reply(entries, _ => "حفظ");
        });
        Assert.Equal(["translate", "review"], stages);
        Assert.Equal((1, 2, 0), (paused.Completed, paused.Saved, paused.Unknown));
        Assert.Equal("أُوقف الفريق مؤقتاً بأمان بعد إتمام الدفعات الجارية.", team.Summary(plan).PauseReason);
        var finished = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            Assert.Single(entries);
            return stage == "review" ? Reply(entries, _ => new { ok = true }) : Reply(entries, _ => "متابعة");
        });
        Assert.Equal((2, 3, ""), (finished.Completed, finished.Saved, finished.PauseReason));
    }

    [Fact]
    public async Task TerminalRouteErrorIsVisibleWhileHealthySiblingFinishes()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "First", "Second");
        var team = new TranslationTeam(store);
        var settings = new TeamSettings(Workers: 2, BatchSize: 1, FastMode: true,
            WorkerTargets: new() { [1] = new(Model: "offline") });
        var plan = team.Capture(store.Units(), Options, settings);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var collector = new ActivityCollector();
        var result = await team.Run(plan, Options, collector, send: async (req, hard) =>
        {
            if (req.Model == "offline")
            {
                await healthy.Task.WaitAsync(TimeSpan.FromSeconds(5), hard);
                failed.SetResult();
                throw new HttpRequestException("route denied", null, HttpStatusCode.Forbidden);
            }
            healthy.SetResult();
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(5), hard);
            return await Reply(Read(req).Entries, _ => "جاهز");
        });
        Assert.Equal((1, 1, 0), (result.Completed, result.Saved, result.Unknown));
        Assert.Contains(collector.Activities, a => a.Stage == "متوقف");
        Assert.Contains("HTTP 403", Assert.Single(team.Notes(plan)).Issue);
        Assert.Contains("HTTP 403", result.PauseReason);
        Assert.DoesNotContain("route denied", result.PauseReason);
        store.Execute("UPDATE team_runs SET supervisor_error='scout denied', supervisor_inflight=0 WHERE id=$id", ("$id", plan.Id));
        Assert.Contains(team.Notes(plan), n => n.Issue == "scout denied");
    }

    [Fact]
    public async Task MalformedRetriesForLastMissingIdPreserveEarlierFastDrafts()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Save", "Exit");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
        var result = await team.Run(plan, Options, null, send: (req, _) =>
        {
            var (stage, entries) = Read(req);
            Assert.Equal("translate", stage);
            return entries.Length == 2 ? Reply(entries.Take(1), _ => "حفظ") : Task.FromResult("{}");
        });
        Assert.Equal(1, result.Saved);
        Assert.Equal("Exit", Assert.Single(team.Notes(plan)).Source);
    }

    private sealed class ActivityCollector : IProgress<TeamProgress>
    {
        public System.Collections.Concurrent.ConcurrentBag<AgentActivity> Activities { get; } = [];

        public void Report(TeamProgress value)
        {
            if (value.Activity != null) Activities.Add(value.Activity);
        }
    }

    private sealed class ScoutProgress : IProgress<TeamProgress>
    {
        public AgentActivity? Latest { get; private set; }

        public void Report(TeamProgress value)
        {
            if (value.Activity is { WorkerId: 0 } scout) Latest = scout;
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, 3)]
    [InlineData(HttpStatusCode.Unauthorized, true, 1)]
    [InlineData(HttpStatusCode.Forbidden, false, 1)]
    public async Task SupervisorFallbackHonorsRouteAndCredentialFailures(HttpStatusCode status, bool distinct, int expectedAttempts)
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, Enumerable.Range(1, 12).Select(i => $"Welcome back, traveler {i}!").ToArray());
        var project = new ProjectSettings(store) { WorldBrief = "عالم محفوظ" };
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, SupervisorModel: distinct ? "scout" : ""));
        int attempts = 0;
        bool sharedAuthFailure = status == HttpStatusCode.Forbidden && !distinct;
        Task<string> Send(TeamRequest req, CancellationToken token)
        {
            if (req.Role == "supervisor")
            {
                attempts++;
                throw new HttpRequestException("scout unavailable", null, status);
            }
            Assert.False(sharedAuthFailure);
            Assert.Contains(project.WorldBrief, req.Instructions);
            var (stage, entries) = Read(req);
            return stage == "review" ? Reply(entries, _ => new { ok = true }) : Reply(entries, _ => "مرحباً بعودتك!");
        }
        if (sharedAuthFailure)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => team.Run(plan, Options, null, send: Send));
            var issue = Assert.Single(team.Notes(plan)).Issue;
            Assert.Contains("HTTP 403", issue);
            Assert.DoesNotContain("scout unavailable", issue);
        }
        else
        {
            var progress = new ScoutProgress();
            var result = await team.Run(plan, Options, progress, send: Send);
            Assert.Equal(TranslationTeam.ScoutFallbackStage, progress.Latest?.Stage);
            Assert.Contains("تلقائياً", progress.Latest?.Detail);
            Assert.Equal(12, result.Saved);
            Assert.Equal(project.WorldBrief, team.WorldBrief(plan));
        }
        Assert.Equal(expectedAttempts, attempts);
    }

    [Fact]
    public async Task TranslatorTermsStayOutOfStaticPrefixAndConflictsRemainVisibleAfterReopen()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, "Find the Aether Core", "Use the Aether Core");
        store.Glossary("Crimson Citadel", "القلعة القرمزية");
        store.SaveBotTerms(new Dictionary<string, string> { ["Iron Warden"] = "الحارس الحديدي" }, "lore-bot");
        store.Execute("UPDATE units SET context='row ' || rowid");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, BatchSize: 1, FastMode: true));
        var prompts = new List<string>();
        await team.Run(plan, Options, null, send: (req, token) =>
        {
            prompts.Add(req.Instructions);
            // Unrelated manual and scout terms belong in neither the static prefix nor the matched payload.
            Assert.DoesNotContain("Crimson Citadel", req.Instructions + req.Data);
            Assert.DoesNotContain("Iron Warden", req.Instructions + req.Data);
            Assert.DoesNotContain("Aether Core", req.Instructions);
            using var json = JsonDocument.Parse(req.Data);
            var root = json.RootElement;
            var entry = Assert.Single(root.GetProperty("entries").EnumerateArray());
            Assert.False(entry.TryGetProperty("context", out _));
            if (prompts.Count == 2)
            {
                var matched = root.GetProperty("glossary");
                Assert.Equal("نواة الأثير", matched.GetProperty("Aether Core").GetString());
                Assert.False(matched.TryGetProperty("Crimson Citadel", out _));
            }
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                translations = new Dictionary<string, string> { [entry.GetProperty("id").GetString()!] = "نواة الأثير" },
                newTerms = new Dictionary<string, string> { ["Aether Core"] = prompts.Count == 1 ? "نواة الأثير" : "قلب الأثير" }
            }));
        });
        Assert.Equal(2, prompts.Count);
        Assert.Equal(prompts[0], prompts[1]);
        using var reopened = new ProjectStore(store.DirectoryPath);
        var note = Assert.Single(new TranslationTeam(reopened).Notes(plan));
        Assert.Equal("Aether Core", note.Source);
        Assert.Contains("نواة الأثير", note.Issue);
        Assert.Contains("قلب الأثير", note.Issue);
    }

    [Fact]
    public async Task WorldBriefAndAddressCarryIntoReviewAndShortening()
    {
        using var ws = new TempWorkspace();
        using var store = Project(ws, Enumerable.Range(1, 12).Select(i => $"Elena: Welcome back, traveler {i}!").ToArray());
        var project = new ProjectSettings(store) { PlayerAddress = PlayerAddressMode.Feminine };
        var team = new TranslationTeam(store);
        const string brief = "إيلينا قائدة الحراس.";
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, BatchSize: 6));
        bool sawSpeaker = false;
        await team.Run(plan, Options, null, send: (req, _) =>
        {
            if (req.Role == "supervisor")
                return Task.FromResult(JsonSerializer.Serialize(new { worldBrief = brief, sections = new { } }));
            using var json = JsonDocument.Parse(req.Data);
            if (json.RootElement.TryGetProperty("previousLines", out var previous))
            {
                Assert.All(previous.EnumerateArray(), p => Assert.Equal("Elena", p.GetProperty("speaker").GetString()));
                sawSpeaker = true;
            }
            var (stage, entries) = Read(req);
            return stage == "review" ? Reply(entries, _ => new { ok = true }) : Reply(entries, _ => "إيلينا: مرحباً بعودتك!");
        });
        Assert.True(sawSpeaker);
        Assert.Equal(brief, project.WorldBrief);
        foreach (bool shorten in new[] { false, true })
        {
            var secondary = team.Capture(store.Units(), Options, new(Workers: 1, ReviewDrafts: true, ShortenLength: shorten));
            await team.Run(secondary, Options, null, send: (req, _) =>
            {
                Assert.Equal("reviewer", req.Role);
                Assert.Contains(brief, req.Instructions);
                Assert.Contains(ProjectSettings.DescribePlayerAddressRule(PlayerAddressMode.Feminine), req.Instructions);
                Assert.Contains("تم + المصدر", req.Instructions);
                return Reply(Read(req).Entries, _ => new { ok = true });
            });
            Assert.Equal(brief, team.WorldBrief(secondary));
        }
    }

    [Fact]
    public async Task SpeakerlessDialogueDoesNotDeduplicateWireItemsAndDrainDoesNotOverwriteCompletedOrErrorReason()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        string path = Path.Combine(gameDir, "dialogue", "ch1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["line_01"] = "I'm ready.",
            ["line_02"] = "I'm ready."
        }));
        using var store = ProjectStore.Create(ws.PathOf("project"), "DialogueIsolation", gameDir);
        new ProjectService(store).Scan();

        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, BatchSize: 5, FastMode: true));
        using var drain = new CancellationTokenSource();
        int wireCount = 0;
        var result = await team.Run(plan, Options, null, drainAfterCurrentBatch: drain.Token, send: (req, _) =>
        {
            var (_, entries) = Read(req);
            wireCount += entries.Length;
            drain.Cancel(); // Trigger safe drain while the single final batch is already in-flight
            return Reply(entries, e => e.GetProperty("id").GetString() == entries[0].GetProperty("id").GetString()
                ? "أنا مستعد." : "أنا مستعدة.");
        });

        Assert.Equal(2, wireCount);
        Assert.Equal((1, 1, 2, ""), (result.Completed, result.Total, result.Saved, result.PauseReason));
        var targets = store.Units().OrderBy(u => u.Locator).Select(u => u.Target).ToArray();
        Assert.Equal(["أنا مستعد.", "أنا مستعدة."], targets);
    }
}
