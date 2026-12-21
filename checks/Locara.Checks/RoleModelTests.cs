using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Locara.Core;
using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public sealed class RoleModelTests
{
    private static ProviderOptions Local => TestHelpers.ScopedOptions with { BatchSize = 8, MaxRequests = 16, MaxCharacters = 100_000 };
    private static TeamSettings Roles => new TeamSettings(Workers: 1, FastMode: true, SupervisorModel: "scout", ReviewerModel: "proof")
        { UiModel = "menu", DialogueModel = "story", RecoveryModel = "repair" };

    private static ProjectStore Create(TempWorkspace ws)
    {
        var path = ws.PathOf("strings.json");
        File.WriteAllText(path, """{"a_menu":"Open the settings","b_dialogue":"We must leave before dawn.","c_quest":"Return the missing compass"}""");
        var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic", path);
        new ProjectService(store).Scan();
        Assert.Equal(3, store.Units().Count);
        return store;
    }

    private static Dictionary<string, string> Entries(TeamRequest request)
    {
        using var doc = JsonDocument.Parse(request.Data);
        return doc.RootElement.GetProperty("entries").EnumerateArray().ToDictionary(
            e => e.GetProperty("id").GetString()!, e => e.GetProperty("source").GetString()!);
    }

    private static string Success(TeamRequest request) => request.Role == "reviewer"
        ? JsonSerializer.Serialize(Entries(request).ToDictionary(e => e.Key, e => new { ok = true }))
        : JsonSerializer.Serialize(Entries(request).ToDictionary(e => e.Key, e => "ترجمة"));

    [Fact]
    public async Task MixedSavedBatchUsesSpecialistsAfterReloadAndAccountsForEachCall()
    {
        using var ws = new TempWorkspace();
        var seen = new List<string>();
        Task<string> Reply(TeamRequest request, CancellationToken _)
        {
            seen.Add(request.Model);
            Assert.Empty(request.Profile);
            string source = Assert.Single(Entries(request)).Value;
            Assert.Equal(source switch
            {
                "Open the settings" => "menu",
                "We must leave before dawn." => "story",
                "Return the missing compass" => Local.Model,
                _ => throw new InvalidOperationException()
            }, request.Model);
            return Task.FromResult(Success(request));
        }
        using (var store = Create(ws))
        {
            var team = new TranslationTeam(store) { Settings = Roles };
            var estimate = PreRunCostEstimator.EstimateUnits(store.Units(), "", store.Glossary(), Local, Roles);
            Assert.Equal(1, estimate.EstimatedBatches);
            Assert.Equal(3, Assert.Single(estimate.Roles).MaxCalls);
            var plan = team.Capture(store.Units(), Local, new(Workers: 1, FastMode: true));
            Assert.Equal(3, Assert.Single(plan.Batches).Rows.Length);
            var paused = await team.Run(plan, Local with { MaxRequests = 1 }, null, send: Reply, overrideSettings: Roles);
            Assert.Equal((0, 1), (paused.Completed, paused.Usage.Requests));
            Assert.Single(seen);
        }
        using var reopened = new ProjectStore(ws.PathOf("project"));
        var resumed = new TranslationTeam(reopened);
        Assert.Equal(Roles, resumed.Settings);
        Assert.Equal(Roles, resumed.Latest!.Settings);
        var done = await resumed.Run(resumed.Latest!, Local, null, send: Reply);
        Assert.Equal((1, 3, 3), (done.Completed, done.Saved, done.Usage.Requests));
        Assert.Equal(3, seen.Distinct().Count());
        Assert.Equal(3, reopened.ProjectUsage().Count());
    }

    [Fact]
    public async Task SingleModelFallbackAndEqualOverridesDoNotSplitTheBatch()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        store.Set("team-settings", """{"workers":1,"fastMode":true}""");
        foreach (var settings in new[] { team.Settings, Roles with { UiModel = Local.Model, DialogueModel = Local.Model } })
        {
            var result = await team.PreviewSampleAsync(store.Units(), Local, settings, saveDrafts: false, send: (req, _) =>
            {
                Assert.Equal(Local.Model, req.Model);
                Assert.Equal(3, Entries(req).Count);
                return Task.FromResult(new StructuredResponse(Success(req), new()));
            });
            Assert.Equal(1, result.Requests);
        }
    }

    [Fact]
    public async Task RecoveryIsLimitedToTheMalformedGroupEvenAcrossAPause()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Local, Roles);
        var calls = new List<string>();
        Task<string> Send(TeamRequest req, CancellationToken _)
        {
            calls.Add(req.Model);
            if (req.Model == "repair") Assert.Equal("Open the settings", Assert.Single(Entries(req)).Value);
            return Task.FromResult(req.Model == "menu" ? "{" : Success(req));
        }
        await team.Run(plan, Local with { MaxRequests = 1 }, null, send: Send);
        Assert.Equal(["menu"], calls);
        var done = await team.Run(team.Latest!, Local, null, send: Send);
        Assert.Equal(["menu", "repair", "story", Local.Model], calls);
        Assert.Equal(3, done.Saved);
    }

    [Fact]
    public async Task MissingOnlyRetryUsesRecoveryWithoutReplayingOtherRows()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Local, Roles with { RecoveryModel = "" });
        var failed = await team.Run(plan, Local, null, send: (req, _) =>
            Task.FromResult(req.Model == "story" ? "{" : Success(req)));
        Assert.Equal(2, failed.Saved);
        int retries = 0;
        var done = await team.Run(team.Latest!, Local, null, retryMissing: true, overrideSettings: Roles, send: (req, _) =>
        {
            retries++;
            Assert.Equal("repair", req.Model);
            Assert.Equal("We must leave before dawn.", Assert.Single(Entries(req)).Value);
            return Task.FromResult(Success(req));
        });
        Assert.Equal(1, retries);
        Assert.Equal(3, done.Saved);
    }

    [Fact]
    public async Task PreviewHonorsBothCapsAndRechecksWorldConsentForEveryModel()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        var memory = WorldMemory.Load(store, store.Get("source_scope"));
        var shared = memory with { IncludeInRequests = true, Facts = [new(WorldFactKind.Style, "the", "shared-note")] };
        Assert.True(shared.TrySave(store, memory));
        var seen = new List<string>();
        Task<StructuredResponse> Send(TeamRequest req, CancellationToken _)
        {
            if (seen.Count == 0)
            {
                Assert.Contains("shared-note", req.Data);
                Assert.True(memory.TrySave(store, shared));
            }
            else Assert.DoesNotContain("shared-note", req.Data);
            seen.Add(req.Model);
            return Task.FromResult(new StructuredResponse(Success(req), new()));
        }
        var result = await team.PreviewSampleAsync(store.Units(), Local, Roles with { FastMode = false }, saveDrafts: false, send: Send);
        Assert.Equal(4, result.Requests);
        Assert.Equal("proof", seen.Last());
        Assert.Equal(4, store.ProjectUsage().Sum(u => u.Requests));
        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(store.Units(),
            Local with { MaxRequests = 1 }, Roles, send: Send));
        Assert.Equal(4, seen.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(store.Units(),
            Local with { MaxRequests = 3 }, Roles with { FastMode = false }, send: Send));
        Assert.Equal(4, seen.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(store.Units(),
            Local with { MaxCharacters = 1 }, Roles, send: Send));
        Assert.Equal(4, seen.Count);
        Assert.Equal(4, store.ProjectUsage().Sum(u => u.Requests));
        Assert.All(store.Units(), unit => Assert.Equal("pending", unit.Status));
    }

    [Fact]
    public async Task PreviewPreflightRejectsInsufficientMaxRequestsWithZeroSendsAndZeroUsage()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        int sends = 0;
        Task<StructuredResponse> Send(TeamRequest req, CancellationToken _)
        {
            Interlocked.Increment(ref sends);
            return Task.FromResult(new StructuredResponse(Success(req), new()));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(
            store.Units(), Local with { MaxRequests = 2 }, Roles with { FastMode = true }, send: Send));
        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(
            store.Units(), Local with { MaxRequests = 3 }, Roles with { FastMode = false, SmartReview = false }, send: Send));

        Assert.Equal(0, sends);
        Assert.Empty(store.ProjectUsage());
        Assert.All(store.Units(), unit => Assert.Equal("pending", unit.Status));
    }

    [Fact]
    public async Task PreviewExactFitSucceedsAcrossFastFullReviewAndSmartReviewNoFlags()
    {
        using var ws = new TempWorkspace();
        using (var store = Create(ws))
        {
            var team = new TranslationTeam(store);
            var fast = await team.PreviewSampleAsync(store.Units(), Local with { MaxRequests = 3 },
                Roles with { FastMode = true }, saveDrafts: false,
                send: (req, _) => Task.FromResult(new StructuredResponse(Success(req), new())));
            Assert.Equal(3, fast.Requests);
            Assert.Equal(3, store.ProjectUsage().Sum(u => u.Requests));

            var full = await team.PreviewSampleAsync(store.Units(), Local with { MaxRequests = 4 },
                Roles with { FastMode = false, SmartReview = false }, saveDrafts: false,
                send: (req, _) => Task.FromResult(new StructuredResponse(Success(req), new())));
            Assert.Equal(4, full.Requests);
            Assert.Equal(7, store.ProjectUsage().Sum(u => u.Requests));
        }

        using var wsSmart = new TempWorkspace();
        var srcDir = wsSmart.PathOf("source");
        Directory.CreateDirectory(srcDir);
        File.WriteAllText(Path.Combine(srcDir, "ui.json"), """{"btn_save":"Save"}""");
        File.WriteAllText(Path.Combine(srcDir, "dialogue.json"), """{"btn_open":"Open"}""");
        File.WriteAllText(Path.Combine(srcDir, "quest.json"), """{"item_1":"Return the missing compass"}""");
        using var smartStore = ProjectStore.Create(wsSmart.PathOf("project"), "Synthetic", srcDir);
        new ProjectService(smartStore).Scan();
        var smartTeam = new TranslationTeam(smartStore);
        var smartResult = await smartTeam.PreviewSampleAsync(smartStore.Units(), Local with { MaxRequests = 3 },
            Roles with { FastMode = false, SmartReview = true }, saveDrafts: false,
            send: (req, _) => Task.FromResult(new StructuredResponse(
                JsonSerializer.Serialize(Entries(req).ToDictionary(e => e.Key, _ => "حفظ")), new())));
        Assert.Equal(3, smartResult.Requests);
        Assert.Equal(3, smartStore.ProjectUsage().Sum(u => u.Requests));
    }

    [Fact]
    public async Task PreviewSmartReviewEnforcesMaxRequestsAfterTranslationAndPreservesUsageAndPendingUnits()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        var seen = new List<string>();
        Task<StructuredResponse> Send(TeamRequest req, CancellationToken _)
        {
            seen.Add(req.Role);
            return Task.FromResult(new StructuredResponse(Success(req), new()));
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(
            store.Units(), Local with { MaxRequests = 3 },
            Roles with { FastMode = false, SmartReview = true }, saveDrafts: true, send: Send));

        Assert.Equal(["translator", "translator", "translator"], seen);
        Assert.Equal(3, store.ProjectUsage().Sum(u => u.Requests));
        Assert.All(store.Units(), unit => Assert.Equal("pending", unit.Status));
    }

    [Fact]
    public async Task PreviewEnforcesMaxCharactersPreflightAndMidPreviewCap()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        int impossibleSends = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => team.PreviewSampleAsync(
            store.Units(), Local with { MaxCharacters = 1 }, Roles with { FastMode = true },
            send: (req, _) =>
            {
                Interlocked.Increment(ref impossibleSends);
                return Task.FromResult(new StructuredResponse(Success(req), new()));
            }));
        Assert.Equal(0, impossibleSends);
        Assert.Empty(store.ProjectUsage());

        int totalTranslationChars = 0;
        await team.PreviewSampleAsync(store.Units(), Local, Roles with { FastMode = true }, saveDrafts: false,
            send: (req, _) =>
            {
                totalTranslationChars += req.InputCharacters;
                return Task.FromResult(new StructuredResponse(Success(req), new()));
            });

        using var wsPreflight = new TempWorkspace();
        using var storePreflight = Create(wsPreflight);
        var teamPreflight = new TranslationTeam(storePreflight);
        int partialPreflightSends = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => teamPreflight.PreviewSampleAsync(
            storePreflight.Units(), Local with { MaxCharacters = totalTranslationChars - 1 },
            Roles with { FastMode = true }, saveDrafts: true,
            send: (req, _) =>
            {
                Interlocked.Increment(ref partialPreflightSends);
                return Task.FromResult(new StructuredResponse(Success(req), new()));
            }));
        Assert.Equal(0, partialPreflightSends);
        Assert.Empty(storePreflight.ProjectUsage());

        using var ws2 = new TempWorkspace();
        using var store2 = Create(ws2);
        var team2 = new TranslationTeam(store2);
        var seen = new List<string>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => team2.PreviewSampleAsync(
            store2.Units(), Local with { MaxCharacters = totalTranslationChars + 10 },
            Roles with { FastMode = false, SmartReview = false }, saveDrafts: true,
            send: (req, _) =>
            {
                seen.Add(req.Role);
                return Task.FromResult(new StructuredResponse(Success(req), new()));
            }));
        Assert.Equal(["translator", "translator", "translator"], seen);
        Assert.Equal(3, store2.ProjectUsage().Sum(u => u.Requests));
        Assert.All(store2.Units(), unit => Assert.Equal("pending", unit.Status));
    }

    [Fact]
    public async Task PreviewRevokingWorldMemoryConsentOmitsFactsFromSubsequentGroupsAndReview()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        var scope = store.Get("source_scope");
        var initial = WorldMemory.Load(store, scope);
        var shared = initial with
        {
            IncludeInRequests = true,
            Facts =
            [
                new(WorldFactKind.Style, "settings", "fact-ui"),
                new(WorldFactKind.Style, "dawn", "fact-dialogue"),
                new(WorldFactKind.Style, "compass", "fact-quest")
            ]
        };
        Assert.True(shared.TrySave(store, initial));

        var seen = new List<(string Role, string Model, bool HasMemory)>();
        var result = await team.PreviewSampleAsync(store.Units(), Local, Roles with { FastMode = false }, saveDrafts: false,
            send: (req, _) =>
            {
                bool hasMemory = req.Data.Contains("fact-ui") || req.Data.Contains("fact-dialogue") || req.Data.Contains("fact-quest");
                seen.Add((req.Role, req.Model, hasMemory));
                if (seen.Count == 1)
                {
                    Assert.True(hasMemory);
                    Assert.True(initial.TrySave(store, shared));
                }
                else
                {
                    Assert.False(hasMemory);
                }
                return Task.FromResult(new StructuredResponse(Success(req), new()));
            });
        Assert.Equal(4, result.Requests);
        Assert.Equal(4, seen.Count);
        Assert.Equal("reviewer", seen[^1].Role);
        Assert.False(seen[^1].HasMemory);
    }

    [Fact]
    public async Task SpecialistUsesWorkerOriginAndDoesNotTransferToRemoteWithoutConsent()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["local"] = Local,
            ["other"] = new("openai-compatible", "remote", "synthetic-secret", "https://example.invalid/v1")
        };
        var settings = Roles with { TranslatorProfile = "other", WorkerTargets = new() { [1] = new("local") } };
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Local, settings, profiles);
        var done = await team.Run(plan, Local, null, profiles: profiles, send: (req, _) =>
        {
            Assert.Equal("local", req.Profile);
            Assert.Contains(req.Model, new[] { "menu", "story", Local.Model });
            return Task.FromResult(Success(req));
        });
        Assert.Equal(3, done.Saved);
        profiles["other"] = profiles["other"] with { ApiKey = "" };
        Assert.Throws<SetupException>(() => ProviderReadiness.CheckRoutes(Local, settings with { WorkerTargets = null }, profiles, 1, false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServiceUnavailableTransfersASpecialistRequestOnlyWithConsent(bool allow)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["local"] = Local,
            ["other"] = new("openai-compatible", "remote", "synthetic-secret", "https://example.invalid/v1")
        };
        var settings = Roles with { Workers = 2, BatchSize = 1, WorkerTargets = new() { [1] = new("local"), [2] = new("other") } };
        var team = new TranslationTeam(store) { AllowWorkerFailover = allow };
        var plan = team.Capture(store.Units().Where(unit => !unit.Source.Contains("compass")), Local, settings, profiles);
        var transferred = new List<string>();
        var remoteSources = new List<string>();
        var progress = new TransferLog();
        var attempts = 0;
        var done = await team.Run(plan, Local, progress, profiles: profiles, send: (req, _) =>
        {
            string source = Assert.Single(Entries(req)).Value;
            Assert.Equal(source == "Open the settings" ? "menu" : "story", req.Model);
            if (req.Profile == "local")
                throw new ProviderHttpException("unavailable", ++attempts == 1
                    ? System.Net.HttpStatusCode.ServiceUnavailable : System.Net.HttpStatusCode.Unauthorized);
            remoteSources.Add(source);
            if (source == "Open the settings") transferred.Add(req.Model);
            return Task.FromResult(Success(req));
        });
        Assert.Equal(allow ? 2 : 1, done.Completed);
        Assert.Equal(allow ? 1 : 0, transferred.Count);
        Assert.Equal(3, done.Usage.Requests);
        if (allow)
        {
            var activity = Assert.Single(progress.Transfers);
            Assert.Equal(("other", "menu", false), (activity.Profile, activity.Model, activity.LocalRoute));
            string logText = File.ReadAllText(team.LogPath);
            Assert.Contains("FAILOVER", logText);
            Assert.Contains("local/menu", logText);
            Assert.Contains("other/menu", logText);
            Assert.DoesNotContain("synthetic-secret", logText);
            Assert.DoesNotContain("example.invalid", logText);
            Assert.DoesNotContain("Open the settings", logText);
        }
        else
        {
            Assert.Empty(progress.Transfers);
            Assert.DoesNotContain("Open the settings", remoteSources);
            if (File.Exists(team.LogPath))
                Assert.DoesNotContain("FAILOVER", File.ReadAllText(team.LogPath));
        }
    }

    private sealed class TransferLog : IProgress<TeamProgress>
    {
        public readonly ConcurrentQueue<AgentActivity> Transfers = new();
        public readonly ConcurrentQueue<AgentActivity> Pauses = new();
        public void Report(TeamProgress value)
        {
            if (value.Activity is { Stage: "تحويل احتياطي" } activity) Transfers.Enqueue(activity);
            if (value.Activity is { Stage: "متوقف" } paused) Pauses.Enqueue(paused);
        }
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("story")]
    [InlineData("repair")]
    public async Task ServiceUnavailableFailoverLogsActualModelInActivityAndLiveLogForAllSpecialists(string specialist)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["local"] = Local,
            ["other"] = Local with { BaseUrl = "http://127.0.0.1:11435/v1" }
        };
        var settings = Roles with { Workers = 2, BatchSize = 1, WorkerTargets = new() { [1] = new("local"), [2] = new("other") } };
        var team = new TranslationTeam(store) { AllowWorkerFailover = true };
        var plan = team.Capture(store.Units().Where(unit => !unit.Source.Contains("compass")), Local, settings, profiles);
        var progress = new TransferLog();
        int failoverAttempted = 0;
        var done = await team.Run(plan, Local, progress, profiles: profiles, send: (req, _) =>
        {
            if (specialist == "repair" && req.Model == "menu" && req.Profile == "local")
                return Task.FromResult("{");
            if (req.Model == specialist && Interlocked.Exchange(ref failoverAttempted, 1) == 0)
                throw new ProviderHttpException("unavailable", HttpStatusCode.ServiceUnavailable);
            return Task.FromResult(Success(req));
        });
        Assert.Equal(2, done.Completed);
        Assert.Equal(2, done.Saved);
        var activity = Assert.Single(progress.Transfers);
        string expectedTargetProfile = specialist == "story" ? "local" : "other";
        string expectedSourceProfile = specialist == "story" ? "other" : "local";
        Assert.Equal((expectedTargetProfile, specialist, true), (activity.Profile, activity.Model, activity.LocalRoute));
        string logText = File.ReadAllText(team.LogPath);
        Assert.Contains($"{expectedSourceProfile}/{specialist}", logText);
        Assert.Contains($"{expectedTargetProfile}/{specialist}", logText);
        Assert.DoesNotContain("127.0.0.1", logText);
        Assert.DoesNotContain("Open the settings", logText);
        Assert.DoesNotContain("We must leave before dawn.", logText);
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("story")]
    [InlineData("repair")]
    public async Task SharedSpecialistFailureDoesNotTransferBetweenDifferentDefaultsOrPauseOnlyOneLane(string specialist)
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["a"] = Local with { Model = "first-base" },
            ["b"] = Local with { Model = "second-base" }
        };
        var settings = Roles with { Workers = 2, BatchSize = 1, WorkerTargets = new() { [1] = new("a"), [2] = new("b") } };
        var team = new TranslationTeam(store) { AllowWorkerFailover = true };
        var plan = team.Capture(store.Units().Where(unit => !unit.Source.Contains("compass")), Local, settings, profiles);
        var progress = new TransferLog();
        var attemptedProfiles = new ConcurrentQueue<string>();
        var error = await Assert.ThrowsAsync<ProviderHttpException>(() =>
            team.Run(plan, Local, progress, profiles: profiles, send: (req, _) =>
            {
                if (specialist == "repair" && req.Model == "menu") return Task.FromResult("{");
                if (req.Model != specialist) return Task.FromResult(Success(req));
                attemptedProfiles.Enqueue(req.Profile);
                throw new ProviderHttpException("unavailable", attemptedProfiles.Count == 1
                    ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Unauthorized);
            }));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Equal(2, attemptedProfiles.Count);
        Assert.Single(attemptedProfiles.Distinct());
        Assert.Empty(progress.Transfers);
    }

    [Fact]
    public async Task MixedThreeWorkerTopologyPausesSharedFailedRouteWithoutDuplicateSendsWhileDistinctRouteCompletes()
    {
        using var ws = new TempWorkspace();
        var srcDir = ws.PathOf("source");
        Directory.CreateDirectory(srcDir);
        var sec1 = Path.Combine(srcDir, "sec1.json");
        var sec2 = Path.Combine(srcDir, "sec2.json");
        var sec3 = Path.Combine(srcDir, "sec3.json");
        File.WriteAllText(sec1, """{"q1":"Return the missing compass"}""");
        File.WriteAllText(sec2, """{"q2":"Deliver the sealed parcel"}""");
        File.WriteAllText(sec3, """{"a_menu":"Open the settings","q3":"Find the harbor key"}""");
        using var store = ProjectStore.Create(ws.PathOf("project"), "Synthetic", srcDir);
        new ProjectService(store).Scan();

        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["a"] = Local with { Model = "first-base" },
            ["b"] = Local with { BaseUrl = "http://127.0.0.1:11435/v1", Model = "second-base" }
        };
        var settings = new TeamSettings(Workers: 3, BatchSize: 1, FastMode: true,
            WorkerTargets: new() { [1] = new("a"), [2] = new("b"), [3] = new("a") })
        { UiModel = "menu" };
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), Local, settings, profiles);
        Assert.Equal(4, plan.Batches.Length);

        var worker1Paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new Progress<TeamProgress>(value =>
        {
            if (value.Activity is { WorkerId: 1, Stage: "متوقف" })
                worker1Paused.TrySetResult();
        });

        int aBaseCalls = 0;
        int bCalls = 0;
        var done = await team.Run(plan, Local, progress, profiles: profiles, send: async (req, ct) =>
        {
            if (req.Profile == "b")
            {
                Interlocked.Increment(ref bCalls);
                return Success(req);
            }
            if (req.Model == "menu")
            {
                await worker1Paused.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return Success(req);
            }
            Interlocked.Increment(ref aBaseCalls);
            throw new ProviderHttpException("unauthorized", HttpStatusCode.Unauthorized);
        });

        Assert.Equal(1, aBaseCalls);
        Assert.Equal(1, bCalls);
        Assert.Equal(2, done.Completed);
        Assert.Equal(2, done.Saved);
        Assert.NotEmpty(done.PauseReason);
    }

    [Fact]
    public async Task ReviewDraftsWithFastModeMasksFastModeAndStopsOnSharedReviewerFailure()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        foreach (var unit in store.Units())
        {
            unit.Target = "مسودة";
            store.Save(unit, approve: false, pendingOnly: false);
        }
        var settings = new TeamSettings(Workers: 2, BatchSize: 1, FastMode: false, ReviewDrafts: true, ReviewerModel: "proof");
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units().Take(2), Local, settings);
        var error = await Assert.ThrowsAsync<ProviderHttpException>(() =>
            team.Run(plan, Local, null, overrideFastMode: true,
                send: (_, _) => throw new ProviderHttpException("unauthorized", HttpStatusCode.Unauthorized)));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task RejectedLineUsesRecoveryAndIndependentVerification()
    {
        using var ws = new TempWorkspace();
        using var store = Create(ws);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units().Where(unit => unit.Source.Contains("settings")), Local, Roles with { FastMode = false });
        var calls = new List<string>();
        var done = await team.Run(plan, Local, null, send: (req, _) =>
        {
            calls.Add(req.Model);
            if (calls.Count == 2)
                return Task.FromResult(JsonSerializer.Serialize(Entries(req).ToDictionary(e => e.Key, e => new { ok = false, reason = "tone" })));
            return Task.FromResult(Success(req));
        });
        Assert.Equal(["menu", "proof", "repair", "proof"], calls);
        Assert.Equal(1, done.Saved);
    }

    [Theory]
    [InlineData("synthetic-secret")]
    [InlineData("Bearer synthetic-value")]
    [InlineData("https://example.invalid/v1")]
    [InlineData("broken\r\nvalue")]
    public void ModelIdsRejectSecretsAddressesAndHeaderCharacters(string model)
    {
        var profiles = new Dictionary<string, ProviderOptions> { ["other"] = Local with { ApiKey = "synthetic-secret" } };
        var error = Assert.Throws<ArgumentException>(() =>
            TranslationTeam.ValidateConfiguration(Local, Roles with { RecoveryModel = model }, profiles));
        Assert.DoesNotContain(model, error.Message);
    }
}
