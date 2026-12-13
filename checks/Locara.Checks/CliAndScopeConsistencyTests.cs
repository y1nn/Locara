using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class CliAndScopeConsistencyTests
{
    private const string DialogueJson = """
        {
          "hero_intro": "I can't believe we made it out alive!",
          "elder_reply": "You must hurry before night falls."
        }
        """;

    private const string SettingsJson = """
        {
          "audio_volume": "Master Volume",
          "video_fullscreen": "Fullscreen"
        }
        """;

    private static (ProjectStore Store, List<Unit> DialogueUnits, List<Unit> UiUnits) CreateMixedCategoryProject(TempWorkspace ws)
    {
        string gameDir = ws.PathOf("game");
        string localesDir = Path.Combine(gameDir, "locales", "en");
        Directory.CreateDirectory(localesDir);

        File.WriteAllText(Path.Combine(localesDir, "dialogue.json"), DialogueJson, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(localesDir, "settings.json"), SettingsJson, new UTF8Encoding(false));

        var store = ProjectStore.Create(ws.PathOf("project.locara"), "ScopeTest", gameDir);
        var scan = new ProjectService(store).Scan();
        Assert.Equal(4, scan.Units);

        string engine = new ProjectSettings(store).ScannedEngine;
        var allUnits = store.Units(limit: -1);
        var dialogueUnits = allUnits
            .Where(u => ContentCategoryClassifier.ClassifyUnit(u, engine) == ContentCategory.DialogueAndSubtitles)
            .ToList();
        var uiUnits = allUnits
            .Where(u => ContentCategoryClassifier.ClassifyUnit(u, engine) == ContentCategory.UiAndSettings)
            .ToList();

        Assert.Equal(2, dialogueUnits.Count);
        Assert.Equal(2, uiUnits.Count);

        return (store, dialogueUnits, uiUnits);
    }

    [Fact]
    public void PendingWindowTracksSavedRowsCategoryChangesAndExternalWrites()
    {
        using var ws = new TempWorkspace();
        var (store, dialogue, ui) = CreateMixedCategoryProject(ws);
        using var project = store;
        var settings = new ProjectSettings(store);
        var runner = new TranslationRunner(store);
        settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles;
        Unit First() => Assert.Single(runner.ResolveProjectPendingUnits(limit: 1));
        var first = First();
        Assert.Equal(dialogue[0].Id, first.Id);
        first.Target = "مسودة";
        store.Save(first, false);
        Assert.Equal(dialogue[1].Id, First().Id);
        using (var other = new ProjectStore(store.DirectoryPath))
        {
            var row = other.FindUnit(first.Id);
            row.Target = "";
            other.Save(row, false);
        }
        Assert.Equal(dialogue[0].Id, First().Id);
        settings.SelectedContentCategories = ContentCategory.UiAndSettings;
        Assert.Equal(ui[0].Id, First().Id);
        Assert.Equal(ui.Select(r => r.Id), runner.ResolveProjectPendingUnits(limit: 10).Select(r => r.Id));
        new ProjectService(store).SetFileIncluded(ui[0].Path, false);
        Assert.Empty(runner.ResolveProjectPendingUnits(limit: 1));
    }

    [Fact]
    public void ApprovedCountInSelectedCategoryNeverExceedsDenominator()
    {
        using var ws = new TempWorkspace();
        var (store, _, _) = CreateMixedCategoryProject(ws);
        using var project = store;
        foreach (var unit in store.Units())
        {
            unit.Target = "انطلق";
            store.Save(unit, true);
        }
        new ProjectSettings(store).SelectedContentCategories = ContentCategory.DialogueAndSubtitles;
        var report = PreBuildQaGate.Evaluate(store);
        Assert.Equal(4, report.ApprovedUnits);
        Assert.Equal(2, report.ExcludedCategoryUnits);
        Assert.Contains("(2/2)", report.Summary);
    }

    private sealed class RecordingProvider : ITranslationProvider
    {
        public List<string> TranslatedIds { get; } = [];

        public Task<Dictionary<string, string>> Translate(IReadOnlyList<Unit> units,
            IReadOnlyDictionary<string, string> glossary, CancellationToken cancellation)
        {
            foreach (var unit in units)
                TranslatedIds.Add(unit.Id);
            return Task.FromResult(units.ToDictionary(u => u.Id, u => u.Source + " [AR]", StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task EstimateAndRunRespectSelectedContentCategoriesByDefaultAndHonorOverride()
    {
        using var ws = new TempWorkspace();
        var (store, dialogueUnits, uiUnits) = CreateMixedCategoryProject(ws);
        using var _ = store;

        new ProjectSettings(store).SelectedContentCategories = ContentCategory.DialogueAndSubtitles;

        var runner = new TranslationRunner(store);
        int expectedDialogueChars = dialogueUnits.Sum(u => u.Source.Length);
        int expectedAllChars = dialogueUnits.Sum(u => u.Source.Length) + uiUnits.Sum(u => u.Source.Length);

        // Estimate() respects SelectedContentCategories by default
        Assert.Equal((2, expectedDialogueChars), runner.Estimate());
        Assert.Equal((2, expectedDialogueChars), runner.Estimate(includeExcludedCategories: false));
        // Estimate(includeExcludedCategories: true) counts all pending units
        Assert.Equal((4, expectedAllChars), runner.Estimate(includeExcludedCategories: true));

        // Shared helpers match category scope and honor limits
        var scopedPending = runner.ResolveProjectPendingUnits();
        Assert.Equal(dialogueUnits.Select(u => u.Id), scopedPending.Select(u => u.Id));
        Assert.Single(runner.ResolveProjectPendingUnits(limit: 1));
        Assert.Empty(runner.ResolveProjectPendingUnits(limit: 0));

        var allPending = runner.ResolveProjectPendingUnits(includeExcludedCategories: true);
        Assert.Equal(4, allPending.Count);
        Assert.Equal(2, runner.ResolveProjectPendingUnits(includeExcludedCategories: true, limit: 2).Count);

        var allUnits = store.Units(limit: -1);
        Assert.Equal(2, TranslationRunner.FilterUnitsByProjectCategories(store, allUnits).Count);
        Assert.Equal(4, TranslationRunner.FilterUnitsByProjectCategories(store, allUnits, includeExcludedCategories: true).Count);

        // Default Run translates ONLY dialogue units
        var defaultProvider = new RecordingProvider();
        var progressUpdates = new List<TranslationProgress>();
        await runner.Run(
            new("fixture", "fixture", "", BatchSize: 10),
            new InlineProgress(progressUpdates.Add),
            provider: defaultProvider);

        Assert.Equal(2, defaultProvider.TranslatedIds.Count);
        Assert.All(dialogueUnits, u => Assert.Contains(u.Id, defaultProvider.TranslatedIds));
        Assert.All(uiUnits, u => Assert.DoesNotContain(u.Id, defaultProvider.TranslatedIds));
        Assert.All(dialogueUnits, u => Assert.Equal("translated", store.FindUnit(u.Id).Status));
        Assert.All(uiUnits, u => Assert.Equal("pending", store.FindUnit(u.Id).Status));
        Assert.Contains(progressUpdates, p => p.Completed == 2 && p.Total == 2);

        // After default run, scoped pending is 0 while override still sees the 2 UI units
        Assert.Equal((0, 0), runner.Estimate());
        Assert.Equal((2, uiUnits.Sum(u => u.Source.Length)), runner.Estimate(includeExcludedCategories: true));

        // Run with includeExcludedCategories: true translates remaining excluded UI units
        var overrideProvider = new RecordingProvider();
        await runner.Run(
            new("fixture", "fixture", "", BatchSize: 10),
            provider: overrideProvider,
            includeExcludedCategories: true);

        Assert.Equal(2, overrideProvider.TranslatedIds.Count);
        Assert.All(uiUnits, u => Assert.Contains(u.Id, overrideProvider.TranslatedIds));
        Assert.All(uiUnits, u => Assert.Equal("translated", store.FindUnit(u.Id).Status));
        Assert.Equal((0, 0), runner.Estimate(includeExcludedCategories: true));
    }

    [Fact]
    public async Task RunWithIncludeExcludedCategoriesTrueTranslatesAllPendingFromScratch()
    {
        using var ws = new TempWorkspace();
        var (store, dialogueUnits, uiUnits) = CreateMixedCategoryProject(ws);
        using var _ = store;

        new ProjectSettings(store).SelectedContentCategories = ContentCategory.DialogueAndSubtitles;

        var runner = new TranslationRunner(store);
        var provider = new RecordingProvider();
        await runner.Run(
            new("fixture", "fixture", "", BatchSize: 10),
            provider: provider,
            includeExcludedCategories: true);

        Assert.Equal(4, provider.TranslatedIds.Count);
        Assert.All(dialogueUnits.Concat(uiUnits), u => Assert.Equal("translated", store.FindUnit(u.Id).Status));
        Assert.Equal((0, 0), runner.Estimate());
        Assert.Equal((0, 0), runner.Estimate(includeExcludedCategories: true));
    }

    [Fact]
    public async Task RunWithExplicitJobHonorsJobRowsEvenWhenCategoryExcluded()
    {
        using var ws = new TempWorkspace();
        var (store, dialogueUnits, uiUnits) = CreateMixedCategoryProject(ws);
        using var _ = store;

        new ProjectSettings(store).SelectedContentCategories = ContentCategory.DialogueAndSubtitles;

        var runner = new TranslationRunner(store);
        var options = TestHelpers.ScopedOptions with { BatchSize = 10, MaxRequests = 10 };
        var uiJob = runner.Capture("UI Only", uiUnits, options);

        var provider = new RecordingProvider();
        await runner.Run(options, provider: provider, job: uiJob);

        Assert.Equal(2, provider.TranslatedIds.Count);
        Assert.All(uiUnits, u => Assert.Equal("translated", store.FindUnit(u.Id).Status));
        Assert.All(dialogueUnits, u => Assert.Equal("pending", store.FindUnit(u.Id).Status));
    }

    [Fact]
    public async Task SelectedContentCategoriesAllCountsAndTranslatesAllPendingUnits()
    {
        using var ws = new TempWorkspace();
        var (store, dialogueUnits, uiUnits) = CreateMixedCategoryProject(ws);
        using var _ = store;

        new ProjectSettings(store).SelectedContentCategories = ContentCategory.All;

        var runner = new TranslationRunner(store);
        int expectedAllChars = dialogueUnits.Sum(u => u.Source.Length) + uiUnits.Sum(u => u.Source.Length);

        Assert.Equal((4, expectedAllChars), runner.Estimate());
        Assert.Equal((4, expectedAllChars), runner.Estimate(includeExcludedCategories: true));
        Assert.Equal(4, runner.ResolveProjectPendingUnits().Count);

        var provider = new RecordingProvider();
        await runner.Run(new("fixture", "fixture", "", BatchSize: 10), provider: provider);

        Assert.Equal(4, provider.TranslatedIds.Count);
        Assert.All(dialogueUnits.Concat(uiUnits), u => Assert.Equal("translated", store.FindUnit(u.Id).Status));
        Assert.Equal((0, 0), runner.Estimate());
    }
}
