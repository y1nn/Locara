using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class BotPreviewAndNotesTests
{
    private static ProviderOptions Options => TestHelpers.ScopedOptions with { MaxRequests = 10 };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoreScoutMinesSelectedRowsAndOnlyUpdatesThePausedRunBrief(bool alreadyTranslated)
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Look beyond the Amber Gate.", "The road to Amber Gate is open.",
            "We must defend Amber Gate tonight.", "Continue");
        var team = new TranslationTeam(store);
        store.Glossary("Silver Harbor", "المرفأ الفضي");
        store.SaveBotTerms(new Dictionary<string, string> { ["Amber Gate"] = "بوابة قديمة" }, "translator-bot");
        var plan = await PauseTeam(team, store);
        var runs = Snapshot(store, "SELECT * FROM team_runs ORDER BY rowid", skipColumn: "world_brief");
        var batches = Snapshot(store, "SELECT * FROM team_batches ORDER BY run_id, batch_id");
        var selection = store.Units().Where(unit => unit.Source != "Continue").ToArray();
        if (alreadyTranslated)
        {
            foreach (var unit in selection)
            {
                unit.Target = "بوابة العنبر";
                store.Save(unit, approve: true);
            }
        }

        var settings = new TeamSettings(Supervisor: "Scout guidance", SupervisorProfile: "Lore", SupervisorModel: "scout-model");
        var profiles = new Dictionary<string, ProviderOptions> { ["lore"] = Options };
        var tokens = new TokenUsage(8, 3, 12);
        int calls = 0;
        var result = await team.ScoutLoreOnlyAsync(selection, Options, settings, profiles, (request, _) =>
        {
            calls++;
            Assert.Equal("supervisor", request.Role);
            Assert.Equal("Lore", request.Profile);
            Assert.Equal("scout-model", request.Model);
            Assert.Contains(settings.Supervisor, request.Instructions);
            using var json = JsonDocument.Parse(request.Data);
            Assert.Equal(3, Assert.Single(json.RootElement.GetProperty("sections").EnumerateArray()).GetProperty("rows").GetInt32());
            Assert.Contains(json.RootElement.GetProperty("minedTerms").EnumerateArray(),
                term => term.GetProperty("term").GetString() == "Amber Gate" && term.GetProperty("hits").GetInt32() >= 3);
            return Task.FromResult(new StructuredResponse("""
                {"worldBrief":" عالم هادئ ","glossary":{"Amber Gate":"بوابة العنبر","SILVER HARBOR":"ترجمة خاطئة","the":"خطأ"}}
                """, tokens));
        });

        Assert.Equal(1, calls);
        Assert.Equal(tokens, result.Tokens);
        Assert.True(result.MinedCandidateCount > 0);
        Assert.Equal("عالم هادئ", result.WorldBrief);
        Assert.Equal(result.WorldBrief, new ProjectSettings(store).WorldBrief);
        Assert.Equal(result.WorldBrief, Assert.Single(store.Query("SELECT world_brief FROM team_runs", row => row.GetString(0))));
        Assert.Equal(new KeyValuePair<string, string>("Amber Gate", "بوابة العنبر"), Assert.Single(result.DiscoveredTerms));
        var entry = Assert.Single(store.BotGlossaryEntries());
        Assert.Equal(("Amber Gate", "بوابة العنبر", "lore-bot"), (entry.Source, entry.Target, entry.Note));
        Assert.Equal("المرفأ الفضي", store.Glossary()["Silver Harbor"]);
        var usage = Assert.Single(store.ProjectUsage());
        Assert.Equal(("scout-model", 1L, 12L), (usage.Model, usage.Requests, usage.TotalTokens));
        Assert.Equal(plan.Id, team.Latest?.Id);
        Assert.Equal(runs, Snapshot(store, "SELECT * FROM team_runs ORDER BY rowid", skipColumn: "world_brief"));
        Assert.Equal(batches, Snapshot(store, "SELECT * FROM team_batches ORDER BY run_id, batch_id"));
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public async Task SampleCalibratesTheActualRolesAndPreservesPausedRun(bool smartReview, bool saveDrafts, bool approve)
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Save", "Open the Amber Gate, {0}.", "Return to Silver Harbor before nightfall.");
        var team = new TranslationTeam(store);
        await PauseTeam(team, store);
        var runs = Snapshot(store, "SELECT * FROM team_runs ORDER BY rowid");
        var batches = Snapshot(store, "SELECT * FROM team_batches ORDER BY run_id, batch_id");
        const string brief = "على الساحل مدينتان متجاورتان.";
        var project = new ProjectSettings(store) { WorldBrief = brief, PlayerAddress = PlayerAddressMode.Feminine };
        store.Glossary("Silver Harbor", "المرفأ الفضي");
        store.SaveBotTerms(new Dictionary<string, string> { ["Amber Gate"] = "بوابة العنبر" }, "lore-bot");
        var settings = ArabicPromptPresets.ApplyTo(new TeamSettings(SmartReview: smartReview,
            TranslatorProfile: "translation", ReviewerProfile: "review"), "story-rpg");
        var profiles = new Dictionary<string, ProviderOptions>
        {
            ["Translation"] = Options with { Model = "translator-model" },
            ["Review"] = Options with { Model = "reviewer-model" }
        };
        var roles = new List<string>();
        var result = await team.PreviewSampleAsync(store.Units(), Options, settings, saveDrafts: saveDrafts,
            approveSaved: approve, profiles: profiles, send: (request, _) =>
            {
                roles.Add(request.Role);
                Assert.StartsWith(TranslationTeam.PromptPreview(request.Role, settings), request.Instructions);
                Assert.Contains(brief, request.Instructions);
                Assert.Contains(ProjectSettings.DescribePlayerAddressRule(project.PlayerAddress), request.Instructions);
                using var json = JsonDocument.Parse(request.Data);
                var payload = json.RootElement;
                var terms = payload.GetProperty("glossary");
                Assert.Equal("بوابة العنبر", terms.GetProperty("Amber Gate").GetString());
                Assert.Equal("المرفأ الفضي", terms.GetProperty("Silver Harbor").GetString());
                var entries = payload.GetProperty("entries").EnumerateArray().ToArray();
                if (request.Role == "translator")
                {
                    Assert.Equal(("translation", "translator-model"), (request.Profile, request.Model));
                    Assert.Contains(entries, e => Source(e) == "Open the Amber Gate, __LOCARA_0__.");
                    return Reply(entries, entry => Source(entry) switch
                    {
                        "Save" => "حفظ",
                        "Open the Amber Gate, __LOCARA_0__." => "افتحي بوابة العنبر، __LOCARA_0__.",
                        _ => "عودي إلى المرفأ الفضي قبل حلول الليل."
                    }, new(10, 4, 14));
                }

                Assert.Equal(("review", "reviewer-model"), (request.Profile, request.Model));
                Assert.Equal(smartReview ? 2 : 3, entries.Length);
                var gate = Assert.Single(entries, entry => Source(entry).StartsWith("Open the Amber Gate", StringComparison.Ordinal));
                Assert.Equal("{0}", Assert.Single(gate.GetProperty("protectedTokens").EnumerateArray()).GetString());
                Assert.Equal("افتحي بوابة العنبر، {0}.", gate.GetProperty("draft").GetString());
                return Reply(entries, entry => entry.Equals(gate)
                    ? new { ok = false, suggestion = " افتحي بوابة العنبر يا {0}. " }
                    : new { ok = true, suggestion = "" }, new(5, 2, 8));
            });

        Assert.Equal(["translator", "reviewer"], roles);
        Assert.Equal(2, result.Requests);
        Assert.Equal(new TokenUsage(15, 6, 22), result.Tokens);
        Assert.Equal(3, result.Items.Count);
        var gateItem = Assert.Single(result.Items, item => item.Source.StartsWith("Open the Amber Gate", StringComparison.Ordinal));
        Assert.Equal("افتحي بوابة العنبر يا {0}.", gateItem.Target);
        Assert.All(result.Items, item =>
        {
            Assert.True(item.QaPassed, item.QaNote);
            Assert.Empty(item.QaNote);
            Assert.NotEmpty(item.Section);
            Assert.Equal(saveDrafts, item.Saved);
            var unit = store.FindUnit(item.UnitId);
            Assert.Equal(saveDrafts ? item.Target : "", unit.Target);
            Assert.Equal(saveDrafts ? approve ? "approved" : "translated" : "pending", unit.Status);
        });
        Assert.Equal(new[] { ("reviewer-model", 1L, 8L), ("translator-model", 1L, 14L) },
            store.ProjectUsage().OrderBy(row => row.Model).Select(row => (row.Model, row.Requests, row.TotalTokens)));
        Assert.Equal(runs, Snapshot(store, "SELECT * FROM team_runs ORDER BY rowid"));
        Assert.Equal(batches, Snapshot(store, "SELECT * FROM team_batches ORDER BY run_id, batch_id"));
    }

    [Fact]
    public async Task FastSamplePrefersNarrativeAndSkipsAUnitEditedDuringTheRequest()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Save", "The bridge will collapse at dawn.");
        var candidate = store.Units();
        var narrative = Assert.Single(candidate, unit => unit.Source != "Save");
        var result = await new TranslationTeam(store).PreviewSampleAsync(candidate, Options, new(FastMode: true),
            sampleCount: 0, send: (request, _) =>
            {
                Assert.Equal("translator", request.Role);
                using var json = JsonDocument.Parse(request.Data);
                var entry = Assert.Single(json.RootElement.GetProperty("entries").EnumerateArray());
                Assert.Equal(narrative.Source, Source(entry));
                store.Save(store.FindUnit(narrative.Id), approve: false);
                return Reply([entry], _ => "سينهار الجسر عند الفجر.", new());
            });

        Assert.Equal(1, result.Requests);
        var item = Assert.Single(result.Items);
        Assert.True(item.QaPassed, item.QaNote);
        Assert.False(item.Saved);
        var current = store.FindUnit(narrative.Id);
        Assert.Empty(current.Target);
        Assert.Equal(narrative.Revision + 1, current.Revision);
        Assert.Empty(Snapshot(store, "SELECT * FROM team_runs"));
        Assert.Empty(Snapshot(store, "SELECT * FROM team_batches"));
    }

    [Fact]
    public async Task BotNotesFilterUsesDistinctFlaggedUnitIdsAndSupportsSearchAndPaging()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Save", "Load", "Exit");
        var team = new TranslationTeam(store);
        Assert.Empty(team.ReadFlaggedNoteUnitIds());
        Assert.Equal(0, team.ApplyValidNoteSuggestions());
        var plan = await PauseTeam(team, store);
        var rows = store.Units();
        var flagged = rows.Where(unit => unit.Source != "Exit").ToArray();
        foreach (var unit in flagged) AddNote(store, plan, unit.Id, unit.Source, "");
        AddNote(store, plan, flagged[0].Id, flagged[0].Source, "");
        AddNote(store, plan, "", "Run-level note", "");

        var ids = team.ReadFlaggedNoteUnitIds();
        Assert.True(ids.SetEquals(flagged.Select(unit => unit.Id)));
        var page = store.FilteredUnitsPage(statusFilter: "bot-notes", filterUnitIds: ids, limit: 1);
        var next = store.FilteredUnitsPage(statusFilter: "bot-notes", filterUnitIds: ids, offset: 1, limit: 1);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, next.TotalCount);
        Assert.True(ids.SetEquals(page.Rows.Concat(next.Rows).Select(unit => unit.Id)));
        var search = store.FilteredUnitsPage(search: "Load", statusFilter: "bot-notes", filterUnitIds: ids);
        Assert.Equal("Load", Assert.Single(search.Rows).Source);
        Assert.Empty(store.FilteredUnitsPage(statusFilter: "bot-notes").Rows);
    }

    [Fact]
    public async Task NoteSuggestionsApplyOnceAndPreserveInvalidStaleAndUnresolvedNotes()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Find {0}.", "Keep {0} nearby.", "Return to Silver Harbor.",
            "Watch the bridge.", "Wait here.");
        store.Glossary("Silver Harbor", "المرفأ الفضي");
        var team = new TranslationTeam(store);
        var plan = await PauseTeam(team, store);
        var bySource = store.Units().ToDictionary(unit => unit.Source);
        var valid = bySource["Find {0}."];
        valid.Target = "ابحث عن {0}.";
        store.Save(valid, approve: false);
        AddNote(store, plan, valid.Id, valid.Source, " اعثر على {0}. ");
        AddNote(store, plan, valid.Id, valid.Source, "اعثر عليه.");
        AddNote(store, plan, bySource["Keep {0} nearby."].Id, "Keep {0} nearby.", "أبقه بالقرب منك.");
        AddNote(store, plan, bySource["Return to Silver Harbor."].Id, "Return to Silver Harbor.", "عد إلى المرفأ الفضي.");
        AddNote(store, plan, bySource["Watch the bridge."].Id, "Watch the gate.", "راقب البوابة.");
        AddNote(store, plan, bySource["Wait here."].Id, "Wait here.", "");
        store.Glossary("Silver Harbor", "الميناء الفضي");

        Assert.Equal(1, team.ApplyValidNoteSuggestions(plan, approve: true));
        var approved = store.FindUnit(valid.Id);
        Assert.Equal("اعثر على {0}.", approved.Target);
        Assert.Equal("approved", approved.Status);
        Assert.Equal(valid.Revision + 1, approved.Revision);
        var unresolved = bySource.Values.Where(unit => unit.Id != valid.Id).ToArray();
        Assert.True(team.ReadFlaggedNoteUnitIds(plan).SetEquals(unresolved.Select(unit => unit.Id)));
        Assert.All(unresolved, unit => Assert.Empty(store.FindUnit(unit.Id).Target));
        Assert.Equal(0, team.ApplyValidNoteSuggestions());
        Assert.Equal(4, team.Notes(plan).Count);
    }

    [Fact]
    public async Task ApplyValidNoteSuggestionsProtectsApprovedConflictAndHumanEditedUnitsAndCarryForwardDeduplicates()
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Approve me.", "Human edited.", "Conflict line.", "Pending line.");
        var team = new TranslationTeam(store);
        var plan = await PauseTeam(team, store);
        var bySource = store.Units().ToDictionary(u => u.Source);

        var approved = bySource["Approve me."];
        approved.Target = "ترجمتي المعتمدة.";
        store.Save(approved, approve: true);
        store.Execute("""
            INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
            VALUES($run,1,$id,$src,'مسودة قديمة.','اقتراح قديم.','Review')
            """, ("$run", plan.Id), ("$id", approved.Id), ("$src", approved.Source));

        var humanEdited = bySource["Human edited."];
        humanEdited.Target = "تعديل بشري جديد.";
        store.Save(humanEdited, approve: false);
        store.Execute("""
            INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
            VALUES($run,1,$id,$src,'مسودة البوت.','اقتراح قديم.','Review')
            """, ("$run", plan.Id), ("$id", humanEdited.Id), ("$src", humanEdited.Source));

        var conflict = bySource["Conflict line."];
        store.Execute("UPDATE units SET status='conflict', target='تعارض.' WHERE id=$id", ("$id", conflict.Id));
        store.Execute("""
            INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
            VALUES($run,1,$id,$src,'تعارض.','اقتراح بديل.','Review')
            """, ("$run", plan.Id), ("$id", conflict.Id), ("$src", conflict.Source));

        var pending = bySource["Pending line."];
        store.Execute("""
            INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
            VALUES($run,1,$id,$src,'مسودة مرفوضة.','اقتراح سليم.','Review')
            """, ("$run", plan.Id), ("$id", pending.Id), ("$src", pending.Source));

        Assert.Equal(1, team.ApplyValidNoteSuggestions(plan, approve: false));
        Assert.Equal(("approved", "ترجمتي المعتمدة."), (store.FindUnit(approved.Id).Status, store.FindUnit(approved.Id).Target));
        Assert.Equal(("translated", "تعديل بشري جديد."), (store.FindUnit(humanEdited.Id).Status, store.FindUnit(humanEdited.Id).Target));
        Assert.Equal(("conflict", "تعارض."), (store.FindUnit(conflict.Id).Status, store.FindUnit(conflict.Id).Target));
        Assert.Equal(("translated", "اقتراح سليم."), (store.FindUnit(pending.Id).Status, store.FindUnit(pending.Id).Target));

        // CarryForwardNotes avoids duplicate unit_ids and preserves unretried notes
        var extra = new[]
        {
            new TeamNote(approved.Id, approved.Source, "", "", "Dup"),
            new TeamNote(pending.Id, pending.Source, "", "اقتراح", "Preserved")
        };
        Assert.Equal(1, team.CarryForwardNotes(plan, extra));
        Assert.Equal(0, team.CarryForwardNotes(plan, extra));
    }

    [Theory]
    [InlineData("review", true)]
    [InlineData("verify", true)]
    [InlineData("translate", false)]
    public async Task ResumeDetectsPersistedReviewerStagesBeforePreparingRun(string stage, bool required)
    {
        using var workspace = new TempWorkspace();
        using var store = CreateProject(workspace, "Start a new game");
        var plan = await PauseTeam(new TranslationTeam(store), store);
        store.Execute("UPDATE team_batches SET stage=$stage WHERE run_id=$id", ("$stage", stage), ("$id", plan.Id));
        using var view = ProjectStore.OpenReadOnly(store.DirectoryPath);
        var team = new TranslationTeam(view);
        Assert.Equal(required, team.RequiresSavedReviewer(plan));
        Assert.Equal(plan.Id, team.Latest?.Id);
    }

    private static ProjectStore CreateProject(TempWorkspace workspace, params string[] lines)
    {
        string path = workspace.PathOf("strings.json");
        File.WriteAllText(path, JsonSerializer.Serialize(lines.Select((line, i) => (line, i))
            .ToDictionary(item => $"k{item.i:D2}", item => item.line)));
        var store = ProjectStore.Create(workspace.PathOf("project"), "Bot preview", path);
        new ProjectService(store).Scan();
        return store;
    }

    private static async Task<TeamPlan> PauseTeam(TranslationTeam team, ProjectStore store)
    {
        var plan = team.Capture(store.Units(), Options, new(Workers: 1, FastMode: true));
        var result = await team.Run(plan, Options, null, drainAfterCurrentBatch: new CancellationToken(canceled: true));
        Assert.NotEmpty(result.PauseReason);
        return plan;
    }

    private static string[] Snapshot(ProjectStore store, string sql, string? skipColumn = null) => store.Query(sql, row =>
        JsonSerializer.Serialize(Enumerable.Range(0, row.FieldCount).Where(i => row.GetName(i) != skipColumn)
            .Select(row.GetValue))).ToArray();

    private static string Source(JsonElement entry) => entry.GetProperty("source").GetString()!;

    private static Task<StructuredResponse> Reply<T>(IEnumerable<JsonElement> entries, Func<JsonElement, T> answer,
        TokenUsage tokens) => Task.FromResult(new StructuredResponse(JsonSerializer.Serialize(
        entries.ToDictionary(entry => entry.GetProperty("id").GetString()!, answer)), tokens));

    private static void AddNote(ProjectStore store, TeamPlan plan, string id, string source, string suggestion) => store.Execute("""
        INSERT INTO team_notes(run_id,batch_id,unit_id,source,suggestion,issue)
        VALUES($run,1,$id,$source,$suggestion,'Review')
        """, ("$run", plan.Id), ("$id", id), ("$source", source), ("$suggestion", suggestion));
}
