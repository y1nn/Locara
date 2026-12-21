using Locara.Core;
using System.Text.Json;
using Xunit;

namespace Locara.Checks;

public class WorldMemoryTests
{
    private static ProjectStore Fixture(TempWorkspace ws)
    {
        var path = ws.PathOf("seed.json");
        File.WriteAllText(path, """{"dialogue":"Meet Nora at the mill."}""");
        var store = ProjectStore.Create(ws.PathOf("project"), "Fixture", path);
        new ProjectService(store).Scan();
        return store;
    }

    [Fact]
    public void NotesAreScopedOptInAndGuardedAgainstStaleEditors()
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        string scope = project.Get("source_scope");
        var initial = WorldMemory.Load(project, scope);
        Assert.False(initial.IncludeInRequests);
        var edit = initial with { Facts = [new(WorldFactKind.Style, "Nora", "Formal")] };
        Assert.True(edit.TrySave(project, initial));
        Assert.False(initial.TrySave(project, initial));
        using var second = new ProjectStore(ws.PathOf("project"));
        Assert.Equal(edit.Facts, WorldMemory.Load(second, scope).Facts);
        Assert.Null(edit.Relevant([new("1", 0, "Nora speaks", "")], 1200, new()));
        Assert.Throws<ArgumentException>(() => (edit with { Facts = [new(WorldFactKind.Style, "", "empty")] }).TrySave(project, edit));
        project.Set("source_scope", "changed");
        Assert.Empty(WorldMemory.Load(project, "changed").Facts);
        Assert.Throws<InvalidOperationException>(() => edit.TrySave(project, edit));
    }

    [Fact]
    public async Task OptionalMemoryYieldsToTheCharacterBudget()
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var team = new TranslationTeam(project);
        var memory = WorldMemory.Load(project, project.Get("source_scope"));
        var settings = new TeamSettings(Workers: 1, FastMode: true);
        var options = TestHelpers.ScopedOptions;
        var seen = new List<TeamRequest>();
        Task<StructuredResponse> Reply(TeamRequest request, CancellationToken _)
        {
            seen.Add(request);
            using var json = JsonDocument.Parse(request.Data);
            string id = json.RootElement.GetProperty("entries")[0].GetProperty("id").GetString()!;
            var answer = JsonSerializer.Serialize(new Dictionary<string, string> { [id] = "قابل نورا عند الطاحونة." });
            return Task.FromResult(new StructuredResponse(answer, new()));
        }
        await team.PreviewSampleAsync(project.Units(), options, settings, saveDrafts: false, send: Reply);
        int limit = Assert.Single(seen).InputCharacters;
        Assert.True((memory with { IncludeInRequests = true, Facts = [new(WorldFactKind.Location, "mill", "harbor")] })
            .TrySave(project, memory));
        await team.PreviewSampleAsync(project.Units(), options with { MaxCharacters = limit }, settings, saveDrafts: false, send: Reply);
        Assert.Equal(2, seen.Count);
        Assert.Equal(seen[0].Data, seen[1].Data);
        await team.PreviewSampleAsync(project.Units(), options, settings, saveDrafts: false, send: Reply);
        Assert.Contains("harbor", seen[2].Data);
    }

    [Fact]
    public void SelectsWholeSourceOrContextMatchesWithinSerializedBudget()
    {
        var notes = Enum.GetValues<WorldFactKind>().Select(kind => new WorldFact(kind, "Nora", "ملاحظة")).ToArray();
        var reference = new WorldMemory("scope", true, [.. notes, new(WorldFactKind.Style, "market", "friendly")]);
        TeamRow[] rows = [new("1", 0, "NORa has a key", "scene_market_2")];
        var json = new JsonSerializerOptions();
        Assert.Equal(7, reference.Relevant(rows, 2048, json)!.Length);
        var reduced = reference.Relevant(rows, 230, json)!;
        Assert.NotEmpty(reduced);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(reduced).Length <= 230);
        Assert.Null(reference.Relevant(rows, 20, json));
        Assert.Null(reference.Relevant([new("1", 0, "Noraline", "supermarket")], 2048, json));
        Assert.Equal(6, reference.Relevant([new TeamRow("2", 0, "Ready?", "") { Locator = "speaker=Nora" }], 2048, json)!.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevokingPermissionDuringTranslationWithholdsNotesFromReview(bool preview)
    {
        using var ws = new TempWorkspace();
        using var project = Fixture(ws);
        var original = WorldMemory.Load(project, project.Get("source_scope"));
        var optedIn = original with { IncludeInRequests = true, Facts = [new(WorldFactKind.Speaker, "Nora", "captain")] };
        Assert.True(optedIn.TrySave(project, original));
        var team = new TranslationTeam(project);
        var options = TestHelpers.ScopedOptions with { MaxRequests = 8 };
        var settings = new TeamSettings(Workers: 1);
        var roles = new List<string>();
        string Respond(TeamRequest request)
        {
            if (request.Role == "supervisor") return """{"sections":{}}""";
            roles.Add(request.Role);
            using var json = JsonDocument.Parse(request.Data);
            string id = json.RootElement.GetProperty("entries")[0].GetProperty("id").GetString()!;
            if (request.Role == "translator")
            {
                Assert.Contains("captain", request.Data);
                using var another = new ProjectStore(project.DirectoryPath);
                Assert.True((optedIn with { IncludeInRequests = false }).TrySave(another, optedIn));
                return JsonSerializer.Serialize(new Dictionary<string, string> { [id] = "قابل نورا عند الطاحونة." });
            }
            Assert.DoesNotContain("captain", request.Data);
            return JsonSerializer.Serialize(new Dictionary<string, object> { [id] = new { ok = true } });
        }
        if (preview)
            await team.PreviewSampleAsync(project.Units(), options, settings, saveDrafts: false,
                send: (r, _) => Task.FromResult(new StructuredResponse(Respond(r), new())));
        else
            await team.Run(team.Capture(project.Units(), options, settings), options, null,
                send: (r, _) => Task.FromResult(Respond(r)));
        Assert.Equal(new[] { "translator", "reviewer" }, roles);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TeamRequestIncludesOnlyMatchingAllowedContext(bool allow)
    {
        using var ws = new TempWorkspace();
        using var store = Fixture(ws);
        store.Glossary("mill", "الطاحونة");
        store.Glossary("irrelevant", "unrelated");
        var memory = WorldMemory.Load(store, store.Get("source_scope"));
        Assert.True((memory with { IncludeInRequests = allow, Facts = [
            new(WorldFactKind.Speaker, "Nora", "captain"), new(WorldFactKind.PriorEvent, "desert", "secret")] }).TrySave(store, memory));
        var options = TestHelpers.ScopedOptions;
        var team = new TranslationTeam(store);
        var plan = team.Capture(store.Units(), options, new(Workers: 1, FastMode: true));
        TeamRequest? observed = null;
        var result = await team.Run(plan, options, null, send: (req, _) =>
        {
            observed = req;
            using var json = JsonDocument.Parse(req.Data);
            string id = json.RootElement.GetProperty("entries")[0].GetProperty("id").GetString()!;
            return Task.FromResult(JsonSerializer.Serialize(new Dictionary<string, string> { [id] = "قابل نورا عند الطاحونة." }));
        });
        Assert.Equal(1, result.Saved);
        Assert.NotNull(observed);
        Assert.Equal(allow, observed.Data.Contains("captain"));
        Assert.Contains("الطاحونة", observed.Data);
        Assert.DoesNotContain("secret", observed.Data);
        Assert.DoesNotContain("unrelated", observed.Instructions + observed.Data);
        Assert.DoesNotContain("captain", JsonSerializer.Serialize(plan));
    }
}
