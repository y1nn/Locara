using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class UiLengthShorteningTests
{
    private const string Overflow4 = "انقر هنا لبدء اللعب الآن"; // vs "Play"/"Back": safeMax 8, warnMax 12 -> Overflow
    private const string Warning4 = "ابدأ اللعب";                // 10 chars -> Warning
    private const string Safe4 = "العب";                         // 4 chars -> Safe

    private static ProviderOptions Options => new("openai-compatible", "test-model", "test-key",
        BaseUrl: "http://127.0.0.1:11434/v1", BatchSize: 10, MaxCharacters: 200000, MaxRequests: 50);

    private static ProjectStore CreateStore(TempWorkspace ws, string name, string json)
    {
        string gameDir = Directory.CreateDirectory(ws.PathOf("Game")).FullName;
        File.WriteAllText(Path.Combine(gameDir, "ui.json"), json, Encoding.UTF8);
        var store = ProjectStore.Create(ws.PathOf(name + ".locara"), name, gameDir);
        new ProjectService(store).Scan();
        return store;
    }

    // ───────────────────────── 1. PreBuildQaGate ─────────────────────────

    [Fact]
    public void PreBuildQaGateReportsExactOverflowUnitIdsExcludingMildWarnings()
    {
        using var ws = new TempWorkspace();
        using var store = CreateStore(ws, "gate",
            """
            {
              "a_warn": "Play",
              "b_overflow": "Back",
              "c_safe": "Menu",
              "d_overflow": "Exit"
            }
            """);

        var bySource = store.Units(limit: -1).ToDictionary(u => u.Source);
        bySource["Play"].Target = Warning4;
        bySource["Back"].Target = "العودة إلى القائمة السابقة";
        bySource["Menu"].Target = "القائمة";
        bySource["Exit"].Target = "الخروج من اللعبة الآن بالتأكيد";
        store.SavePage([
            (bySource["Play"], Approve: true),
            (bySource["Back"], Approve: true),
            (bySource["Menu"], Approve: true),
            (bySource["Exit"], Approve: true)
        ]);

        var report = PreBuildQaGate.Evaluate(store);

        Assert.Equal(3, report.LengthWarnings.Count);
        Assert.Equal(2, report.LengthOverflowCount);

        var overflowIds = Assert.IsAssignableFrom<IReadOnlyList<string>>(report.LengthOverflowUnitIds);
        Assert.Equal(2, overflowIds.Count);
        Assert.Equal(
            new[] { bySource["Back"].Id, bySource["Exit"].Id }.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
            overflowIds.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(bySource["Play"].Id, overflowIds);
        Assert.DoesNotContain(bySource["Menu"].Id, overflowIds);
        Assert.Equal(overflowIds, report.OverflowUnitIds);

        // LengthWarnings.UnitIds keeps overflow first, then the mild warning.
        Assert.Equal(3, report.LengthWarnings.UnitIds.Count);
        Assert.Equal(overflowIds, report.LengthWarnings.UnitIds.Take(2).ToArray());
        Assert.Equal(bySource["Play"].Id, report.LengthWarnings.UnitIds[2]);
        Assert.DoesNotContain(bySource["Menu"].Id, report.LengthWarnings.UnitIds);
    }

    [Fact]
    public void PreBuildQaGateHasNoOverflowIdsWhenOnlyMildWarningsExist()
    {
        using var ws = new TempWorkspace();
        using var store = CreateStore(ws, "gate-mild", """{"a":"Play","b":"Menu"}""");

        var bySource = store.Units(limit: -1).ToDictionary(u => u.Source);
        bySource["Play"].Target = Warning4;
        bySource["Menu"].Target = "القائمة";
        store.SavePage([(bySource["Play"], Approve: true), (bySource["Menu"], Approve: true)]);

        var report = PreBuildQaGate.Evaluate(store);

        Assert.Equal(1, report.LengthWarnings.Count);
        Assert.Equal(0, report.LengthOverflowCount);
        Assert.Empty(report.OverflowUnitIds);
        Assert.Equal([bySource["Play"].Id], report.LengthWarnings.UnitIds);
    }

    // ───────────────────────── 2. SmartQaEvaluator ─────────────────────────

    [Fact]
    public void SmartQaNeedsReviewFlagsOverflowButNotSafeOrMildWarningLabels()
    {
        var row = new TeamRow("u1", 1, "Play", "");

        Assert.Equal(UiLengthSeverity.Overflow, UiLengthGuard.Evaluate("Play", Overflow4).Severity);
        Assert.True(SmartQaEvaluator.NeedsReview(row, Overflow4, null));

        Assert.Equal(UiLengthSeverity.Warning, UiLengthGuard.Evaluate("Play", Warning4).Severity);
        Assert.False(SmartQaEvaluator.NeedsReview(row, Warning4, null));

        Assert.Equal(UiLengthSeverity.Safe, UiLengthGuard.Evaluate("Play", Safe4).Severity);
        Assert.False(SmartQaEvaluator.NeedsReview(row, Safe4, null));

        var menu = new TeamRow("u2", 1, "Menu", "");
        Assert.Equal(UiLengthSeverity.Safe, UiLengthGuard.Evaluate("Menu", "القائمة").Severity);
        Assert.False(SmartQaEvaluator.NeedsReview(menu, "القائمة", null));
    }

    // ───────────────────────── 3. TranslationTeam ShortenLength ─────────────────────────

    [Fact]
    public async Task ShortenLengthSendsCharLimitsSavesOnlyStrictlyShorterAndLeavesOkLinesUntouched()
    {
        using var ws = new TempWorkspace();
        using var store = CreateStore(ws, "shorten",
            """
            {
              "play": "Play",
              "back": "Back",
              "menu": "Menu",
              "coins": "Collect {0} Coins",
              "exit": "Exit"
            }
            """);

        string playDraft = Overflow4;
        string backDraft = "العودة إلى القائمة السابقة";
        string menuDraft = "القائمة";
        string coinsDraft = "اجمع {0} من العملات الذهبية الآن";
        string exitDraft = "الخروج من اللعبة الآن";
        string exitSameLen = "الخروج من اللعبة الأن"; // identical length -> not strictly shorter

        string playShort = Safe4;
        string backLonger = backDraft + " مباشرة";
        string coinsShort = "اجمع {0} عملات";
        Assert.Equal(exitDraft.Length, exitSameLen.Length);
        Assert.True(playShort.Length < playDraft.Length);
        Assert.True(backLonger.Length > backDraft.Length);
        Assert.True(coinsShort.Length < coinsDraft.Length);

        var bySource = store.Units(limit: -1).ToDictionary(u => u.Source);
        bySource["Play"].Target = playDraft;          // approved, shortened
        bySource["Back"].Target = backDraft;          // translated, suggestion longer -> ignored
        bySource["Menu"].Target = menuDraft;          // approved, ok=true -> untouched
        bySource["Collect {0} Coins"].Target = coinsDraft; // translated, shortened with token kept
        bySource["Exit"].Target = exitDraft;          // translated, same-length suggestion -> ignored
        store.SavePage([
            (bySource["Play"], Approve: true),
            (bySource["Back"], Approve: false),
            (bySource["Menu"], Approve: true),
            (bySource["Collect {0} Coins"], Approve: false),
            (bySource["Exit"], Approve: false)
        ]);

        var settings = new TeamSettings(Workers: 1, BatchSize: 10, ReviewDrafts: true, IncludeApproved: true,
            ShortenLength: true);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(limit: -1), Options, settings);
        Assert.Single(plan.Batches);
        Assert.Equal(5, plan.Batches[0].Rows.Length);

        var requests = new List<(string Role, JsonElement Entries)>();
        var progress = await team.Run(plan, Options, progress: null, send: (req, _) =>
        {
            Assert.Equal("reviewer", req.Role);
            var doc = JsonDocument.Parse(req.Data);
            var entries = doc.RootElement.GetProperty("entries").Clone();
            requests.Add((req.Role, entries));

            var answer = new Dictionary<string, object>();
            foreach (var entry in entries.EnumerateArray())
            {
                string wireId = entry.GetProperty("id").GetString()!;
                string source = entry.GetProperty("source").GetString()!;
                answer[wireId] = source switch
                {
                    "Play" => new { ok = false, reason = "طويل", suggestion = playShort },
                    "Back" => new { ok = false, reason = "طويل", suggestion = backLonger },
                    "Collect {0} Coins" => new { ok = false, reason = "طويل", suggestion = coinsShort },
                    "Exit" => new { ok = false, reason = "طويل", suggestion = exitSameLen },
                    _ => new { ok = true, reason = "", suggestion = "" }
                };
            }
            return Task.FromResult(JsonSerializer.Serialize(answer));
        });

        // Single pass: exactly one reviewer request for the single batch.
        var request = Assert.Single(requests);
        Assert.Equal(1, progress.Usage.Requests);

        var sent = request.Entries.EnumerateArray().ToDictionary(e => e.GetProperty("source").GetString()!);
        Assert.Equal(5, sent.Count);
        Assert.Equal(8, sent["Play"].GetProperty("maxChars").GetInt32());
        Assert.Equal(playDraft.Length, sent["Play"].GetProperty("currentChars").GetInt32());
        Assert.Equal(backDraft.Length, sent["Back"].GetProperty("currentChars").GetInt32());
        Assert.Equal(menuDraft.Length, sent["Menu"].GetProperty("currentChars").GetInt32());
        Assert.Equal("{0}", sent["Collect {0} Coins"].GetProperty("protectedTokens")[0].GetString());
        foreach (var entry in sent.Values)
        {
            Assert.True(entry.GetProperty("maxChars").GetInt32() > 0);
            Assert.True(entry.GetProperty("currentChars").GetInt32() > 0);
        }

        // Valid shorter suggestions are saved (tokens preserved).
        Assert.Equal(playShort, store.FindUnit(bySource["Play"].Id).Target);
        var coins = store.FindUnit(bySource["Collect {0} Coins"].Id);
        Assert.Equal(coinsShort, coins.Target);
        Assert.Contains("{0}", coins.Target, StringComparison.Ordinal);
        Assert.Equal(2, progress.Saved);

        // Not-strictly-shorter suggestions leave the original drafts untouched.
        Assert.Equal(backDraft, store.FindUnit(bySource["Back"].Id).Target);
        Assert.Equal("translated", store.FindUnit(bySource["Back"].Id).Status);
        Assert.Equal(exitDraft, store.FindUnit(bySource["Exit"].Id).Target);
        Assert.Equal("translated", store.FindUnit(bySource["Exit"].Id).Status);

        // ok=true line is untouched and keeps its approved status.
        var menu = store.FindUnit(bySource["Menu"].Id);
        Assert.Equal(menuDraft, menu.Target);
        Assert.Equal("approved", menu.Status);
    }

    [Fact]
    public async Task ShortenLengthRejectsSuggestionThatDropsProtectedTokenAndRunsSinglePass()
    {
        using var ws = new TempWorkspace();
        using var store = CreateStore(ws, "shorten-token", """{"coins":"Collect {0} Coins"}""");

        string draft = "اجمع {0} من العملات الذهبية الآن";
        var unit = store.Units(limit: -1).Single();
        unit.Target = draft;
        store.SavePage([(unit, Approve: false)]);

        var settings = new TeamSettings(Workers: 1, BatchSize: 10, ReviewDrafts: true, ShortenLength: true);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(limit: -1), Options, settings);

        int calls = 0;
        var progress = await team.Run(plan, Options, progress: null, send: (req, _) =>
        {
            calls++;
            using var doc = JsonDocument.Parse(req.Data);
            string wireId = doc.RootElement.GetProperty("entries")[0].GetProperty("id").GetString()!;
            return Task.FromResult(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                [wireId] = new { ok = false, reason = "طويل", suggestion = "اجمع العملات" } // shorter but dropped {0}
            }));
        });

        Assert.Equal(1, calls);
        Assert.Equal(1, progress.Usage.Requests);
        Assert.Equal(0, progress.Saved);
        var after = store.FindUnit(unit.Id);
        Assert.Equal(draft, after.Target);
        Assert.Contains("{0}", after.Target, StringComparison.Ordinal);
    }

    // ───────────────────────── 4. Initial translation maxChars ─────────────────────────

    [Fact]
    public async Task InitialTranslationSendsMaxCharsForShortUiOnlyAndOmitsItForLongDialogue()
    {
        using var ws = new TempWorkspace();
        const string dialogue = "Welcome, traveler. The storm is coming, so hide in the cellar until dawn.";
        using var store = CreateStore(ws, "initial",
            $$"""{"btn_play":"Play","npc_line":"{{dialogue}}"}""");

        var settings = new TeamSettings(Workers: 1, BatchSize: 10, FastMode: true);
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(limit: -1), Options, settings);

        var seen = new List<Dictionary<string, JsonElement>>();
        await team.Run(plan, Options, progress: null, send: (req, _) =>
        {
            Assert.Equal("translator", req.Role);
            using var doc = JsonDocument.Parse(req.Data);
            var entries = doc.RootElement.GetProperty("entries").EnumerateArray()
                .Select(e => e.Clone()).ToList();
            seen.Add(entries.ToDictionary(e => e.GetProperty("source").GetString()!));

            var answer = new Dictionary<string, string>();
            foreach (var entry in entries)
            {
                string source = entry.GetProperty("source").GetString()!;
                answer[entry.GetProperty("id").GetString()!] = source == "Play"
                    ? "العب"
                    : "أهلاً بك أيها المسافر. العاصفة قادمة فاختبئ في القبو حتى الفجر.";
            }
            return Task.FromResult(JsonSerializer.Serialize(answer));
        });

        var all = seen.SelectMany(d => d).ToDictionary(kv => kv.Key, kv => kv.Value);
        Assert.Equal(2, all.Count);

        var play = all["Play"];
        Assert.True(play.TryGetProperty("maxChars", out var max));
        Assert.Equal(8, max.GetInt32());
        Assert.False(play.TryGetProperty("currentChars", out _));

        var story = all[dialogue];
        Assert.False(story.TryGetProperty("maxChars", out _));
        Assert.False(story.TryGetProperty("currentChars", out _));
    }
}
