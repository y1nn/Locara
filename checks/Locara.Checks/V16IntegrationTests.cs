using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class V16IntegrationTests
{
    [Fact]
    public void SelectiveDialogueAndTargetLanguageSlotEndToEndInstallAndRestore()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        string enDialoguePath = Path.Combine(gameDir, "locales", "en-US", "dialogue.json");
        string enSettingsPath = Path.Combine(gameDir, "locales", "en-US", "settings.json");
        string deDialoguePath = Path.Combine(gameDir, "locales", "de-DE", "dialogue.json");
        string deSettingsPath = Path.Combine(gameDir, "locales", "de-DE", "settings.json");

        Directory.CreateDirectory(Path.GetDirectoryName(enDialoguePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(deDialoguePath)!);

        const string enDialogueJson = """
            {
              "hero_intro": "I can't believe we made it out alive!",
              "elder_reply": "You must hurry before night falls."
            }
            """;
        const string enSettingsJson = """
            {
              "audio_volume": "Master Volume",
              "video_fullscreen": "Fullscreen"
            }
            """;
        const string deDialogueJson = """
            {
              "hero_intro": "Ich kann nicht glauben, dass wir es lebend geschafft haben!",
              "elder_reply": "Du musst dich beeilen, bevor die Nacht hereinbricht."
            }
            """;
        const string deSettingsJson = """
            {
              "audio_volume": "Gesamtlautstärke",
              "video_fullscreen": "Vollbild"
            }
            """;

        File.WriteAllText(enDialoguePath, enDialogueJson, new UTF8Encoding(false));
        File.WriteAllText(enSettingsPath, enSettingsJson, new UTF8Encoding(false));
        File.WriteAllText(deDialoguePath, deDialogueJson, new UTF8Encoding(false));
        File.WriteAllText(deSettingsPath, deSettingsJson, new UTF8Encoding(false));

        byte[] origEnDialogueBytes = File.ReadAllBytes(enDialoguePath);
        byte[] origEnSettingsBytes = File.ReadAllBytes(enSettingsPath);
        byte[] origDeDialogueBytes = File.ReadAllBytes(deDialoguePath);
        byte[] origDeSettingsBytes = File.ReadAllBytes(deSettingsPath);
        string origDeDialogueSha = PackageInstaller.FileHash(deDialoguePath);
        string origDeSettingsSha = PackageInstaller.FileHash(deSettingsPath);

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "V16E2E", gameDir);
        var service = new ProjectService(store);
        var scan = service.Scan();
        Assert.Equal(4, scan.Units);
        Assert.All(store.Units(limit: -1), u => Assert.Contains("en-US", u.Path, StringComparison.OrdinalIgnoreCase));

        // 1. DiscoverTargetLanguageSlots finds de-DE alongside the default original slot
        var slots = service.DiscoverTargetLanguageSlots();
        Assert.Equal(2, slots.Count);
        Assert.True(slots[0].IsDefault);
        Assert.Equal("de-DE", slots[1].LocaleCode);
        Assert.Equal(2, slots[1].MatchedResourceCount);

        // 2. Restrict categories to DialogueAndSubtitles -> QA Gate counts only dialogue as untranslated
        var settings = new ProjectSettings(store);
        settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles;

        var qaBefore = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.WarningsOnly, qaBefore.Level);
        Assert.Equal(2, qaBefore.UntranslatedUnits.Count);
        Assert.Equal(2, qaBefore.ExcludedCategoryUnits);
        Assert.Contains("استثناء", qaBefore.UntranslatedUnits.Summary, StringComparison.Ordinal);

        // 3. Translate & approve ONLY the dialogue units
        var allUnits = store.Units(limit: -1);
        var dialogueUnits = ContentCategoryClassifier.Filter(allUnits, ContentCategory.DialogueAndSubtitles);
        Assert.Equal(2, dialogueUnits.Count);
        foreach (var unit in dialogueUnits)
        {
            unit.Target = unit.Source.Contains("alive", StringComparison.OrdinalIgnoreCase)
                ? "لا أصدق أننا نجونا!"
                : "عليك الإسراع قبل حلول الظلام.";
        }
        store.SavePage(dialogueUnits.Select(u => (u, Approve: true)).ToList());

        var qaAfter = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.Ready, qaAfter.Level);
        Assert.Equal(0, qaAfter.UntranslatedUnits.Count);
        Assert.Equal(2, qaAfter.ExcludedCategoryUnits);
        Assert.Contains("استثناء", qaAfter.UntranslatedUnits.Summary, StringComparison.Ordinal);

        // 4. Select de-DE target language slot, build, and install in-place
        settings.TargetLanguageSlot = "de-DE";
        var plan = service.Preview(final: true);
        Assert.Equal(2, plan.ChangedFiles.Count);
        Assert.Contains("locales/de-DE/dialogue.json", plan.ChangedFiles);
        Assert.Contains("locales/de-DE/settings.json", plan.ChangedFiles);
        Assert.DoesNotContain(plan.ChangedFiles, p => p.Contains("en-US", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("الألمانية", plan.Notice, StringComparison.Ordinal);

        string buildDir = ws.PathOf("build-out");
        var build = service.Build(buildDir, final: true, reviewed: plan);
        Assert.Equal(2, build.Translations);

        var install = PackageInstaller.InstallInPlace(store, build.Directory);
        Assert.Equal(2, install.Files);

        // 5. Verify English source files are 100% byte-for-byte untouched
        Assert.Equal(origEnDialogueBytes, File.ReadAllBytes(enDialoguePath));
        Assert.Equal(origEnSettingsBytes, File.ReadAllBytes(enSettingsPath));

        // 6. Verify German dialogue has Arabic translations
        string installedDeDialogue = File.ReadAllText(deDialoguePath, Encoding.UTF8);
        Assert.Contains("لا أصدق أننا نجونا!", installedDeDialogue, StringComparison.Ordinal);
        Assert.Contains("عليك الإسراع قبل حلول الظلام.", installedDeDialogue, StringComparison.Ordinal);
        Assert.DoesNotContain("Ich kann nicht glauben", installedDeDialogue, StringComparison.Ordinal);

        // 7. Verify German settings has clean English fallback (zero German text remaining!)
        string installedDeSettings = File.ReadAllText(deSettingsPath, Encoding.UTF8);
        Assert.Contains("Master Volume", installedDeSettings, StringComparison.Ordinal);
        Assert.Contains("Fullscreen", installedDeSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("Gesamtlautstärke", installedDeSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("Vollbild", installedDeSettings, StringComparison.Ordinal);

        // 8. Restore in-place and verify original German files restored byte-for-byte with SHA-256
        int restored = PackageInstaller.RestoreInPlace(store);
        Assert.Equal(2, restored);
        Assert.Equal(origDeDialogueBytes, File.ReadAllBytes(deDialoguePath));
        Assert.Equal(origDeSettingsBytes, File.ReadAllBytes(deSettingsPath));
        Assert.Equal(origDeDialogueSha, PackageInstaller.FileHash(deDialoguePath));
        Assert.Equal(origDeSettingsSha, PackageInstaller.FileHash(deSettingsPath));
        Assert.Equal(origEnDialogueBytes, File.ReadAllBytes(enDialoguePath));
        Assert.Equal(origEnSettingsBytes, File.ReadAllBytes(enSettingsPath));
    }

    [Fact]
    public void PreBuildQaGateRespectsAllVsSelectiveContentCategories()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en"));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "dialogue.json"), """
            { "dlg_1": "Are you ready for the journey ahead?" }
            """);
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "menu.json"), """
            { "menu_play_label": "Play Game", "menu_volume_label": "Master Volume" }
            """);
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "quests.json"), """
            { "quest_01_desc": "Defeat the guardian of the northern tower." }
            """);

        using var store = ProjectStore.Create(ws.PathOf("proj.locara"), "QaCats", gameDir);
        new ProjectService(store).Scan();
        var settings = new ProjectSettings(store);

        // Default = ContentCategory.All
        var qaAll = PreBuildQaGate.Evaluate(store);
        Assert.Equal(4, qaAll.TotalActiveUnits);
        Assert.Equal(4, qaAll.UntranslatedUnits.Count);
        Assert.Equal(0, qaAll.ExcludedCategoryUnits);

        // Selective: Dialogue + Lore only (excludes the 2 UI menu items)
        settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems;
        var qaSelective = PreBuildQaGate.Evaluate(store);
        Assert.Equal(2, qaSelective.UntranslatedUnits.Count);
        Assert.Equal(2, qaSelective.ExcludedCategoryUnits);

        // Approve only the selected categories -> Ready
        var selectedUnits = ContentCategoryClassifier.Filter(store.Units(limit: -1), settings.SelectedContentCategories);
        Assert.Equal(2, selectedUnits.Count);
        foreach (var u in selectedUnits)
            u.Target = "ترجمة عربية معتمدة";
        store.SavePage(selectedUnits.Select(u => (u, Approve: true)).ToList());

        var qaSelectiveReady = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.Ready, qaSelectiveReady.Level);
        Assert.Equal(0, qaSelectiveReady.UntranslatedUnits.Count);
        Assert.Equal(2, qaSelectiveReady.ExcludedCategoryUnits);

        // Switching back to All surfaces the 2 untranslated UI units
        settings.SelectedContentCategories = ContentCategory.All;
        var qaAllAgain = PreBuildQaGate.Evaluate(store);
        Assert.Equal(QaReadinessLevel.WarningsOnly, qaAllAgain.Level);
        Assert.Equal(2, qaAllAgain.UntranslatedUnits.Count);
        Assert.Equal(0, qaAllAgain.ExcludedCategoryUnits);
    }

    [Fact]
    public void ProjectSettingsPersistsV16SettingsWithoutSchemaBumpAndUpdatesFingerprint()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("game");
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "en"));
        Directory.CreateDirectory(Path.Combine(gameDir, "locales", "fr"));
        File.WriteAllText(Path.Combine(gameDir, "locales", "en", "strings.json"), """{ "greet": "Hello there, traveler!" }""");
        File.WriteAllText(Path.Combine(gameDir, "locales", "fr", "strings.json"), """{ "greet": "Bonjour, voyageur !" }""");

        string projDir = ws.PathOf("proj.locara");
        using (var store = ProjectStore.Create(projDir, "SettingsTest", gameDir))
        {
            int schemaVersion = store.Query("PRAGMA user_version", r => r.GetInt32(0)).Single();
            Assert.Equal(6, schemaVersion);

            var settings = new ProjectSettings(store);
            Assert.Equal(ContentCategory.All, settings.SelectedContentCategories);
            Assert.Equal("", settings.TargetLanguageSlot);

            settings.SelectedContentCategories = ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems;
            settings.TargetLanguageSlot = "fr";
        }

        using (var reopened = new ProjectStore(projDir))
        {
            var settings = new ProjectSettings(reopened);
            Assert.Equal(ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems, settings.SelectedContentCategories);
            Assert.Equal("fr", settings.TargetLanguageSlot);

            var service = new ProjectService(reopened);
            service.Scan();
            var unit = reopened.Units(limit: -1).Single();
            unit.Target = "مرحباً بك أيها المسافر!";
            reopened.SavePage([(unit, true)]);

            settings.TargetLanguageSlot = "";
            var previewDefault = service.Preview(final: true);

            settings.TargetLanguageSlot = "fr";
            var previewFrench = service.Preview(final: true);

            Assert.NotEqual(previewDefault.Fingerprint, previewFrench.Fingerprint);
            Assert.Contains("locales/en/strings.json", previewDefault.ChangedFiles);
            Assert.Contains("locales/fr/strings.json", previewFrench.ChangedFiles);
            Assert.DoesNotContain("locales/en/strings.json", previewFrench.ChangedFiles);
        }
    }
}
