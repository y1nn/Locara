using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class CostEstimatorAndLocalPresetsTests
{
    private static ProjectStore CreateScannedProject(TempWorkspace ws, Dictionary<string, string> strings, string fileName = "dialogue.json", string engine = "generic")
    {
        string sourceDir = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(sourceDir, fileName), JsonSerializer.Serialize(strings));

        string projDir = ws.PathOf("proj");
        var store = ProjectStore.Create(projDir, "CostTest", sourceDir, engine);
        new ProjectService(store).Scan();
        return store;
    }

    [Fact]
    public void SharedMemoryEstimatePrefillIsPureDryRunAndFiltersTokensAndGlossaryConflicts()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["ui/new_game"] = "New Game",
            ["ui/options"] = "Options",
            ["ui/wait"] = "Wait\\. Please",
            ["ui/potion"] = "Healing Potion"
        }, fileName: "strings.json", engine: "generic");
        new ProjectSettings(store).ScannedEngine = "rpgmaker";
        store.Glossary("Potion", "ترياق");

        using var tm = new SharedTranslationMemory(ws.PathOf("tm.db"));
        tm.RecordApproved(
        [
            ("New Game", "لعبة جديدة"),
            ("Options", "الخيارات"),
            ("Wait\\. Please", "انتظر من فضلك"), // valid under generic, missing \. token under rpgmaker
            ("Healing Potion", "جرعة شفاء") // violates project glossary ("ترياق") -> glossary conflict skip
        ], "generic");

        var statsBefore = tm.GetStats();
        long reusesBefore = statsBefore.TotalReuses;

        var estimate = tm.EstimatePrefill(store);
        Assert.Equal(2, estimate.MatchedUnits);
        Assert.Equal("New Game".Length + "Options".Length, estimate.SavedCharacters);
        Assert.Equal(1, estimate.SkippedTokenMismatches);
        Assert.Equal(1, estimate.SkippedGlossaryConflicts);
        Assert.Equal(2, estimate.MatchedUnitIds.Count);

        // Verify zero mutations to project.db and shared_tm
        var pendingAfter = store.Units(limit: -1, status: "pending");
        Assert.Equal(4, pendingAfter.Count);
        Assert.All(pendingAfter, u => Assert.Equal("", u.Target));
        Assert.Equal(reusesBefore, tm.GetStats().TotalReuses);
    }

    [Fact]
    public void CostEstimatorRespectsContentCategoriesAndSharedMemorySavings()
    {
        using var ws = new TempWorkspace();
        string sourceDir = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        File.WriteAllText(Path.Combine(sourceDir, "ui_menu.json"), JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["menu_play"] = "Play",
            ["menu_quit"] = "Quit",
            ["btn_save"] = "Save"
        }));
        File.WriteAllText(Path.Combine(sourceDir, "story_dialogue.json"), JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["dlg_01"] = "Aldric: We must leave the citadel before dawn.",
            ["dlg_02"] = "Lyra: Follow me through the hidden passage."
        }));

        string projDir = ws.PathOf("proj");
        using var store = ProjectStore.Create(projDir, "CatCost", sourceDir, "generic");
        var settings = new ProjectSettings(store);
        new ProjectService(store).Scan();

        using var tm = new SharedTranslationMemory(ws.PathOf("tm.db"));
        tm.RecordApproved([("Play", "لعب"), ("Quit", "خروج")], "generic");

        var options = new ProviderOptions("gemini", "gemini-2.5-flash", "k", BatchSize: 15);
        var teamSettings = new TeamSettings(Workers: 2, BatchSize: 15, SmartReview: true);

        // 1. All categories with Shared TM enabled
        settings.SelectedContentCategories = ContentCategory.All;
        var allWithTm = PreRunCostEstimator.Estimate(
            store, options, teamSettings, includeSharedMemoryPrefill: true, sharedMemory: tm);
        Assert.Equal(5, allWithTm.TotalScopeUnits);
        Assert.Equal(2, allWithTm.SharedTmMatchedUnits);
        Assert.Equal(3, allWithTm.UnitsToProcess);
        Assert.True(allWithTm.SharedTmSavedMinUsd > 0);
        Assert.True(allWithTm.SharedTmSavedMaxUsd >= allWithTm.SharedTmSavedMinUsd);

        // 2. All categories with Shared TM disabled -> more units and higher cost
        var allNoTm = PreRunCostEstimator.Estimate(
            store, options, teamSettings, includeSharedMemoryPrefill: false, sharedMemory: tm);
        Assert.Equal(0, allNoTm.SharedTmMatchedUnits);
        Assert.Equal(5, allNoTm.UnitsToProcess);
        Assert.True(allNoTm.MaxCostUsd > allWithTm.MaxCostUsd);

        // 3. Dialogue only -> fewer units and lower cost than All
        settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles;
        var dialogueOnly = PreRunCostEstimator.Estimate(
            store, options, teamSettings, includeSharedMemoryPrefill: true, sharedMemory: tm);
        Assert.Equal(2, dialogueOnly.TotalScopeUnits);
        Assert.Equal(0, dialogueOnly.SharedTmMatchedUnits);
        Assert.True(dialogueOnly.MaxCostUsd < allNoTm.MaxCostUsd);
    }

    [Fact]
    public void CostEstimatorAppliesAnthropicCacheDiscountOnlyAcrossMultipleBatches()
    {
        using var ws = new TempWorkspace();
        var entries = new Dictionary<string, string>();
        for (int i = 1; i <= 16; i++)
            entries[$"dlg_{i:00}"] = $"Guard {i}: Stay alert along the eastern wall.";

        using var store = CreateScannedProject(ws, entries, fileName: "strings.json");
        var anthropic = new ProviderOptions("anthropic", "claude-sonnet-4-6", "k", BatchSize: 4);
        var singleWorkerMultiBatch = new TeamSettings(Workers: 1, BatchSize: 4, FastMode: true);

        var estMulti = PreRunCostEstimator.Estimate(
            store, anthropic, singleWorkerMultiBatch, includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);
        Assert.Equal(4, estMulti.EstimatedBatches);
        Assert.True(estMulti.AnthropicCacheSavedUsd > 0);

        // Compare against manual uncached cost of those same tokens
        var price = ModelPricing.Suggest("claude-sonnet-4-6")!;
        double uncachedCost = (estMulti.MaxInputTokens / 1_000_000.0) * price.InputPerMillion
                            + (estMulti.MaxOutputTokens / 1_000_000.0) * price.OutputPerMillion;
        Assert.True(estMulti.MaxCostUsd < uncachedCost);
        Assert.Equal(uncachedCost - estMulti.MaxCostUsd, estMulti.AnthropicCacheSavedUsd, precision: 6);

        // Single batch -> 1 write, 0 reads -> 0 cache savings
        var singleBatch = new TeamSettings(Workers: 1, BatchSize: 30, FastMode: true);
        var estSingle = PreRunCostEstimator.Estimate(
            store, anthropic, singleBatch, includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);
        Assert.Equal(1, estSingle.EstimatedBatches);
        Assert.Equal(0, estSingle.AnthropicCacheSavedUsd, precision: 8);

        // Non-Anthropic provider -> 0 Anthropic cache savings
        var gemini = new ProviderOptions("gemini", "gemini-2.5-flash", "k", BatchSize: 4);
        var estGemini = PreRunCostEstimator.Estimate(
            store, gemini, singleWorkerMultiBatch, includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);
        Assert.Equal(0, estGemini.AnthropicCacheSavedUsd, precision: 8);
    }

    [Fact]
    public void CostEstimatorDifferentiatesModesRoleRoutingCustomPricesAndUnknownModels()
    {
        using var ws = new TempWorkspace();
        var entries = new Dictionary<string, string>();
        for (int i = 1; i <= 10; i++)
            entries[$"ui/btn_{i:00}"] = $"Menu Action {i}";
        for (int i = 1; i <= 10; i++)
            entries[$"dlg/line_{i:00}"] = $"Speaker: This is story dialogue line number {i}.";

        using var store = CreateScannedProject(ws, entries, fileName: "strings.json");
        var primary = new ProviderOptions("gemini", "gemini-2.5-flash", "k", BatchSize: 10);

        var fast = PreRunCostEstimator.Estimate(
            store, primary, new TeamSettings(Workers: 1, BatchSize: 10, FastMode: true),
            includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);
        var smart = PreRunCostEstimator.Estimate(
            store, primary, new TeamSettings(Workers: 1, BatchSize: 10, SmartReview: true),
            includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);
        var team = PreRunCostEstimator.Estimate(
            store, primary, new TeamSettings(Workers: 1, BatchSize: 10, FastMode: false, SmartReview: false),
            includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);

        Assert.False(fast.IsRange);
        Assert.True(smart.IsRange);
        Assert.False(team.IsRange);
        Assert.True(fast.MaxCostUsd <= smart.MinCostUsd);
        Assert.True(smart.MinCostUsd <= smart.MaxCostUsd);
        Assert.True(smart.MaxCostUsd <= team.MaxCostUsd);

        // Role routing: cheap translator + expensive reviewer + custom price override
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["Deep"] = new("anthropic", "claude-opus-4-6", "k")
        };
        var routedSettings = new TeamSettings(
            Workers: 1, BatchSize: 10, FastMode: false, SmartReview: false,
            ReviewerProfile: "Deep", ReviewerModel: "claude-opus-4-6");
        var customPrices = new Dictionary<string, ModelPrice>(StringComparer.OrdinalIgnoreCase)
        {
            ["claude-opus-4-6"] = new ModelPrice(20.0, 100.0)
        };
        var routedCustom = PreRunCostEstimator.Estimate(
            store, primary, routedSettings, profiles,
            includeSharedMemoryPrefill: false, customPrices: customPrices, hasExistingWorldBrief: true);
        Assert.True(routedCustom.MaxCostUsd > team.MaxCostUsd);
        Assert.Contains(routedCustom.Roles, r => r.Role == "reviewer" && r.Model == "claude-opus-4-6");

        // Unknown cloud model flags HasUnknownPrice
        var unknown = new ProviderOptions("openai-compatible", "my-custom-cloud-model", "k", "https://api.example.com/v1", BatchSize: 10);
        var estUnknown = PreRunCostEstimator.Estimate(
            store, unknown, new TeamSettings(Workers: 1, BatchSize: 10, FastMode: true),
            includeSharedMemoryPrefill: false, hasExistingWorldBrief: true);
        Assert.True(estUnknown.HasUnknownPrice);
        Assert.Contains("my-custom-cloud-model", estUnknown.UnknownPriceModels);
    }

    [Fact]
    public void CostEstimatorReportsZeroUsdForLocalLlmPresets()
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new Dictionary<string, string>
        {
            ["line_1"] = "Welcome back, traveler.",
            ["line_2"] = "Check your inventory before heading out."
        });

        var ollamaOpts = LocalLlmPresets.ToProviderOptions(LocalLlmPresets.Ollama, "qwen2.5:14b");
        var est = PreRunCostEstimator.Estimate(
            store, ollamaOpts, new TeamSettings(Workers: 1, BatchSize: 8, SmartReview: true),
            includeSharedMemoryPrefill: false);

        Assert.True(est.IsAllLocalFree);
        Assert.True(est.HasAnyLocalRoute);
        Assert.False(est.HasUnknownPrice);
        Assert.Equal(0.0, est.MinCostUsd);
        Assert.Equal(0.0, est.MaxCostUsd);
        Assert.True(est.MaxTotalTokens > 0);
        Assert.All(est.Roles, r =>
        {
            Assert.True(r.IsLocalFree);
            Assert.Equal(0.0, r.MaxCostUsd);
        });
    }

    [Fact]
    public async Task LocalLlmPresetsDefaultsTimeoutAndLoopbackWithoutApiKeyWork()
    {
        Assert.Equal("http://localhost:11434/v1", LocalLlmPresets.Ollama.BaseUrl);
        Assert.Equal("http://localhost:1234/v1", LocalLlmPresets.LmStudio.BaseUrl);
        Assert.Equal(1, LocalLlmPresets.Ollama.DefaultWorkers);
        Assert.Equal(8, LocalLlmPresets.Ollama.DefaultBatchSize);
        Assert.Equal(300, LocalLlmPresets.Ollama.DefaultTimeoutSeconds);
        Assert.False(LocalLlmPresets.Ollama.JsonMode);

        Assert.True(LocalLlmPresets.IsLocalEndpoint("openai-compatible", "http://localhost:11434/v1"));
        Assert.True(LocalLlmPresets.IsLocalEndpoint("openai-compatible", "http://127.0.0.1:1234/v1"));
        Assert.False(LocalLlmPresets.IsLocalEndpoint("openai-compatible", "https://api.openai.com/v1"));
        Assert.False(LocalLlmPresets.IsLocalEndpoint("gemini", "http://localhost:11434/v1"));

        Assert.Equal(TimeSpan.FromSeconds(180), ApiProvider.ResolveRequestTimeout(new ProviderOptions("openai-compatible", "m", "", "http://127.0.0.1:11434/v1")));
        Assert.Equal(TimeSpan.FromSeconds(300), ApiProvider.ResolveRequestTimeout(LocalLlmPresets.ToProviderOptions(LocalLlmPresets.Ollama, "qwen2.5:7b")));
        Assert.Equal(TimeSpan.FromSeconds(15), ApiProvider.ResolveRequestTimeout(new ProviderOptions("openai-compatible", "m", "", "http://127.0.0.1/v1", TimeoutSeconds: 2)));
        Assert.Equal(TimeSpan.FromSeconds(1800), ApiProvider.ResolveRequestTimeout(new ProviderOptions("openai-compatible", "m", "", "http://127.0.0.1/v1", TimeoutSeconds: 9999)));

        // Verify real loopback ListModels + Translate with empty ApiKey sends no Authorization header
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var seenAuthHeaders = new List<bool>();
        var serverTask = Task.Run(async () =>
        {
            for (int req = 0; req < 2; req++)
            {
                using var client = await listener.AcceptTcpClientAsync();
                using var stream = client.GetStream();
                var buf = new byte[8192];
                var ms = new MemoryStream();
                int headerEnd = -1;
                while (headerEnd < 0)
                {
                    int r = await stream.ReadAsync(buf);
                    if (r == 0) break;
                    ms.Write(buf, 0, r);
                    headerEnd = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length).IndexOf("\r\n\r\n", StringComparison.Ordinal);
                }
                string headers = headerEnd >= 0 ? Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd) : "";
                seenAuthHeaders.Add(headers.Contains("Authorization:", StringComparison.OrdinalIgnoreCase));

                bool isModels = headers.StartsWith("GET ", StringComparison.OrdinalIgnoreCase);
                if (!isModels && headerEnd >= 0)
                {
                    int bodyOffset = headerEnd + 4;
                    int contentLen = 0;
                    foreach (string line in headers.Split("\r\n"))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            int.TryParse(line["Content-Length:".Length..].Trim(), out contentLen);
                    }
                    while ((int)ms.Length - bodyOffset < contentLen)
                    {
                        int r = await stream.ReadAsync(buf);
                        if (r == 0) break;
                        ms.Write(buf, 0, r);
                    }
                }

                string json = isModels
                    ? """{"data":[{"id":"qwen2.5:14b"},{"id":"llama3.1:8b"}]}"""
                    : """{"choices":[{"message":{"content":"{\"u1\":\"ابدأ\"}"}}],"usage":{"prompt_tokens":20,"completion_tokens":5,"total_tokens":25}}""";
                byte[] body = Encoding.UTF8.GetBytes(json);
                byte[] head = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n");
                await stream.WriteAsync(head);
                await stream.WriteAsync(body);
                await stream.FlushAsync();
            }
        });

        string baseUrl = $"http://127.0.0.1:{port}/v1";
        var localOpts = new ProviderOptions("openai-compatible", "qwen2.5:14b", "", baseUrl, BatchSize: 8, TimeoutSeconds: 300);
        var models = await ApiProvider.ListModels(localOpts, CancellationToken.None);
        Assert.Equal(["llama3.1:8b", "qwen2.5:14b"], models);

        var translated = await new ApiProvider(localOpts).Translate(
            [new Unit { Id = "u1", Path = "ui.json", Locator = "start", Source = "Start" }],
            new Dictionary<string, string>(),
            CancellationToken.None);
        Assert.Equal("ابدأ", translated["u1"]);

        await serverTask;
        Assert.Equal([false, false], seenAuthHeaders);
    }

    [Theory]
    [InlineData(1, 100, false, false)]
    [InlineData(2, 100, true, true)]
    [InlineData(0, 4, false, false)]
    [InlineData(0, 5, true, true)]
    public void CostAndExecutionUseSameSupervisorAndBatchRules(int workers, int maxRequests, bool brief, bool supervisor)
    {
        using var ws = new TempWorkspace();
        using var store = CreateScannedProject(ws, new()
        {
            ["a"] = "New Game", ["b"] = "Continue", ["c"] = "Options", ["d"] = "Exit Game"
        });
        var rows = store.Units();
        Assert.Equal(4, rows.Count);
        store.Execute("UPDATE units SET path='other.json' WHERE id=$id", ("$id", rows[0].Id));
        new ProjectSettings(store).WorldBrief = brief ? "بطاقة محفوظة" : "";
        var provider = new ProviderOptions("openai-compatible", "test", "", "http://localhost:11434/v1", MaxRequests: maxRequests);
        var settings = new TeamSettings(Workers: workers);
        var actual = new TranslationTeam(store).Capture(store.Units(), provider, settings);
        var estimate = PreRunCostEstimator.Estimate(store, provider, settings);
        Assert.Equal(supervisor, actual.UseSupervisor);
        Assert.Equal(actual.UseSupervisor, estimate.Roles.Any(r => r.Role == "supervisor"));
        Assert.Equal(actual.Batches.Length, estimate.EstimatedBatches);
    }
}
