using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ContentCategoryTests
{
    [Theory]
    [InlineData("locales/en/dialogue/chapter1.json", "/lines/001", "", "We should move before nightfall.")]
    [InlineData("assets/subtitles/intro.srt", "cue:1", "subtitle", "Long ago, the sky fell silent.")]
    [InlineData("data/cutscenes/opening.json", "/captions/0", "", "The gates are closing!")]
    [InlineData("strings/npc_banter.json", "/guard/bark_03", "voice", "Keep moving, traveler.")]
    [InlineData("story/narrator.yaml", "/monologue/1", "", "Nothing remained of the harbor.")]
    public void ClassifiesDialogueAndSubtitlesFromMetadata(string path, string locator, string context, string source)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source);
        Assert.Equal(ContentCategory.DialogueAndSubtitles, category);
    }

    [Theory]
    [InlineData("locales/en-US/mainMenu.json", "/mainMenu/buttons/newGame", "", "New Game")]
    [InlineData("ui/settings/graphics.json", "/video/resolution", "", "Resolution")]
    [InlineData("data/options.ini", "[Audio]master_volume", "", "Master Volume")]
    [InlineData("hud/pause_screen.json", "/controls/keybinds/jump", "", "Jump")]
    [InlineData("locales/en/system.json", "/saveslot/confirm_delete", "", "Delete Save")]
    [InlineData("ui/confirm_dialog/btn_ok.json", "/modal/confirm/btn_ok", "", "OK")]
    [InlineData("settings/audio.json", "/settings/audio/voice_volume", "", "Voice Volume")]
    public void ClassifiesUiAndSettingsFromMetadataAndCamelCase(string path, string locator, string context, string source)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source);
        Assert.Equal(ContentCategory.UiAndSettings, category);
    }

    [Theory]
    [InlineData("data/quests/main_quests.json", "/quests/q01/objective", "", "Reach the northern watchtower.")]
    [InlineData("data/items/weapons.json", "/sword_01/description", "", "Forged from pale iron.")]
    [InlineData("locales/en/codex.json", "/lore/bestiary/drake", "", "A winged reptile nesting near volcanic ridges.")]
    [InlineData("data/skills/abilities.json", "/talents/fireball/desc", "", "Launches a blazing sphere at enemies.")]
    [InlineData("locales/en/achievements.json", "/trophies/first_win", "", "Complete the opening stage.")]
    [InlineData("locales/en-US/careerTutorial.json", "/ui.career.tutorial.popup.tooFar", "", "You are too far from the garage. Drive closer to continue.")]
    [InlineData("ui/quest_log/title.json", "/ui/quest_log/title", "", "Quest Log")]
    public void ClassifiesLoreQuestsItemsAndTutorialsWithSmartTieBreaking(string path, string locator, string context, string source)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source);
        Assert.Equal(ContentCategory.LoreQuestsAndItems, category);
    }

    [Theory]
    [InlineData("ui/quest_log.json", "/ui/quest_log/btn_accept", "", "Accept")]
    [InlineData("ui/inventory.json", "/ui/inventory/tab_weapons", "", "Weapons")]
    [InlineData("ui/codex.json", "/ui/codex/header", "", "Codex")]
    [InlineData("ui/tutorials.json", "/ui/tutorials/confirm", "", "Continue")]
    public void ShortUiWidgetLeafOverridesLoreParentCategory(string path, string locator, string context, string source)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source);
        Assert.Equal(ContentCategory.UiAndSettings, category);
    }

    [Theory]
    [InlineData("data/Map001.json", "/events/1/pages/0/list/0/parameters/0", "Event /events/1/pages/0/list/0", "Welcome to the harbor, stranger.", "rpgmaker")]
    [InlineData("data/Map001.json", "/events/1/pages/0/list/2/parameters/0/0", "Event /events/1/pages/0/list/2", "Head north", "rpgmaker")]
    [InlineData("data/Map001.json", "/events/1/pages/0/list/3/parameters/1", "Event /events/1/pages/0/list/3", "Stay at the inn", "rpgmaker")]
    [InlineData("data/CommonEvents.json", "/1/list/0/parameters/0", "Event /1/list/0", "The door is locked.", "")]
    public void ClassifiesRpgMakerEventCommandsAsDialogue(string path, string locator, string context, string source, string engine)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source, engine);
        Assert.Equal(ContentCategory.DialogueAndSubtitles, category);
    }

    [Fact]
    public void ClassifiesRenpyDialogueVsMenuUiStrings()
    {
        ContentCategory dialogue = ContentCategoryClassifier.Classify(
            "game/tl/arabic/script.rpy", "start_a1b2c3/0", "e", "Good morning!", "renpy");
        ContentCategory menuUi = ContentCategoryClassifier.Classify(
            "game/tl/arabic/screens.rpy", "string:Preferences", "menu/UI", "Preferences", "renpy");

        Assert.Equal(ContentCategory.DialogueAndSubtitles, dialogue);
        Assert.Equal(ContentCategory.UiAndSettings, menuUi);
    }

    [Theory]
    [InlineData("data.win", "strg:142", "Guard: Halt! Who goes there?", "gamemaker", ContentCategory.DialogueAndSubtitles)]
    [InlineData("data.win", "strg:143", "\"I never thought we would make it back.\"", "gamemaker", ContentCategory.DialogueAndSubtitles)]
    [InlineData("data.win", "strg:144", "«We must hurry before dawn breaks.»", "gamemaker", ContentCategory.DialogueAndSubtitles)]
    [InlineData("data.win", "strg:145", "Wait, did you hear that strange sound outside the cabin?", "gamemaker", ContentCategory.DialogueAndSubtitles)]
    [InlineData("strings.json", "ID_001", "I believe we should inspect the eastern ruins tonight.", "", ContentCategory.DialogueAndSubtitles)]
    [InlineData("data.win", "strg:201", "Master Volume", "gamemaker", ContentCategory.UiAndSettings)]
    [InlineData("data.win", "strg:202", "New Game", "gamemaker", ContentCategory.UiAndSettings)]
    [InlineData("data.win", "strg:203", "Fullscreen", "gamemaker", ContentCategory.UiAndSettings)]
    [InlineData("data.win", "strg:204", "VSync", "gamemaker", ContentCategory.UiAndSettings)]
    [InlineData("strings.json", "ID_002", "<color=#ffffff>Apply</color>", "unity", ContentCategory.UiAndSettings)]
    [InlineData("data.win", "strg:301", "A weathered bronze compass forged in the northern mountains during the third era.", "gamemaker", ContentCategory.GeneralOther)]
    [InlineData("strings.json", "ID_003", "Press the stone lever near the bridge to open the outer gate.", "", ContentCategory.GeneralOther)]
    [InlineData("data.win", "strg:302", "100%", "gamemaker", ContentCategory.GeneralOther)]
    public void OpaqueIdTextShapeFallbackClassifiesAccurately(
        string path,
        string locator,
        string source,
        string engine,
        ContentCategory expected)
    {
        ContentCategory actual = ContentCategoryClassifier.Classify(path, locator, "", source, engine);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CountAndFilterOperateConsistentlyAcrossCategories()
    {
        Unit[] units =
        [
            new() { Id = "1", Path = "dialogue/ch1.json", Locator = "/line1", Source = "Hello there!" },
            new() { Id = "2", Path = "locales/mainMenu.json", Locator = "/newGame", Source = "New Game" },
            new() { Id = "3", Path = "data/quests.json", Locator = "/q1/desc", Source = "Find the lost relic." },
            new() { Id = "4", Path = "data.win", Locator = "strg:400", Source = "Ancient stone pillars line the silent valley." },
            new() { Id = "5", Path = "ui/settings.json", Locator = "/graphics/vsync", Source = "VSync" }
        ];

        ContentCategoryCounts counts = ContentCategoryClassifier.Count(units);
        Assert.Equal(5, counts.Total);
        Assert.Equal(1, counts.DialogueAndSubtitles);
        Assert.Equal(2, counts.UiAndSettings);
        Assert.Equal(1, counts.LoreQuestsAndItems);
        Assert.Equal(1, counts.GeneralOther);

        Assert.Equal(5, ContentCategoryClassifier.Filter(units, ContentCategory.All).Count);
        Assert.Empty(ContentCategoryClassifier.Filter(units, ContentCategory.None));

        List<Unit> dialogueAndLore = ContentCategoryClassifier.Filter(
            units,
            ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems);
        Assert.Equal(["1", "3"], dialogueAndLore.Select(u => u.Id).ToArray());

        List<Unit> uiOnly = ContentCategoryClassifier.Filter(units, ContentCategory.UiAndSettings);
        Assert.Equal(["2", "5"], uiOnly.Select(u => u.Id).ToArray());
    }

    [Fact]
    public void SerializeAndParseMaskRoundTripAndFallbackGracefully()
    {
        Assert.Equal("all", ContentCategoryClassifier.SerializeMask(ContentCategory.All));
        Assert.Equal(ContentCategory.All, ContentCategoryClassifier.ParseMask("all"));
        Assert.Equal(ContentCategory.All, ContentCategoryClassifier.ParseMask("ALL"));
        Assert.Equal(ContentCategory.All, ContentCategoryClassifier.ParseMask(null));
        Assert.Equal(ContentCategory.All, ContentCategoryClassifier.ParseMask(""));
        Assert.Equal(ContentCategory.All, ContentCategoryClassifier.ParseMask("   "));
        Assert.Equal(ContentCategory.All, ContentCategoryClassifier.ParseMask("corrupt,unknown,123"));

        ContentCategory subset = ContentCategory.DialogueAndSubtitles | ContentCategory.LoreQuestsAndItems;
        string serialized = ContentCategoryClassifier.SerializeMask(subset);
        Assert.Equal("dialogue,lore", serialized);
        Assert.Equal(subset, ContentCategoryClassifier.ParseMask(serialized));
        Assert.Equal(subset, ContentCategoryClassifier.ParseMask(" DIALOGUE , Lore "));

        ContentCategory allExplicit = ContentCategoryClassifier.ParseMask("dialogue,ui,lore,general");
        Assert.Equal(ContentCategory.All, allExplicit);
        Assert.Equal("all", ContentCategoryClassifier.SerializeMask(allExplicit));

        Assert.Equal("", ContentCategoryClassifier.SerializeMask(ContentCategory.None));
    }

    [Fact]
    public void ArabicLabelsMatchExpectedDefinitions()
    {
        Assert.Equal("القصة والحوارات والترجمة السفلية", ContentCategoryClassifier.GetArabicLabel(ContentCategory.DialogueAndSubtitles));
        Assert.Equal("القصة والحوارات", ContentCategoryClassifier.GetShortArabicLabel(ContentCategory.DialogueAndSubtitles));

        Assert.Equal("القوائم والإعدادات والواجهة", ContentCategoryClassifier.GetArabicLabel(ContentCategory.UiAndSettings));
        Assert.Equal("الواجهة والإعدادات", ContentCategoryClassifier.GetShortArabicLabel(ContentCategory.UiAndSettings));

        Assert.Equal("المهام والعناصر والموسوعة والتلميحات", ContentCategoryClassifier.GetArabicLabel(ContentCategory.LoreQuestsAndItems));
        Assert.Equal("المهام والعناصر", ContentCategoryClassifier.GetShortArabicLabel(ContentCategory.LoreQuestsAndItems));

        Assert.Equal("نصوص عامة أخرى", ContentCategoryClassifier.GetArabicLabel(ContentCategory.GeneralOther));
        Assert.Equal("عام", ContentCategoryClassifier.GetShortArabicLabel(ContentCategory.GeneralOther));
    }

    [Theory]
    [InlineData("locales/en.json", "options/subtitle_size", "", "Subtitle Size")]
    [InlineData("locales/en.json", "ui/show_subtitles", "", "Show Subtitles")]
    [InlineData("locales/en.json", "settings/dialogue_speed", "", "Dialogue Speed")]
    [InlineData("locales/en.json", "ui/skip_cutscene", "", "Skip Cutscene")]
    [InlineData("locales/en.json", "menu/story_mode", "", "Story Mode")]
    [InlineData("locales/en.json", "settings/narrator_toggle", "", "Screen Reader")]
    [InlineData("locales/en.json", "hud/prompt_talk", "", "Press {0} to Talk")]
    [InlineData("ui/subtitles.json", "/subtitles/opacity", "", "Subtitle Opacity")]
    [InlineData("ui/subtitles.json", "/subtitles/background_color", "", "Background Color")]
    [InlineData("hud/prompts.json", "/interact_npc", "", "Press E to Talk")]
    public void UiAndSettingsControlsReferencingDialogueClassifyAsUiAndSettings(
        string path,
        string locator,
        string context,
        string source)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source);
        Assert.Equal(ContentCategory.UiAndSettings, category);
    }

    [Theory]
    [InlineData("data.win", "strg:501", "Who's there?", "gamemaker")]
    [InlineData("data.win", "strg:502", "Watch out!", "gamemaker")]
    [InlineData("strings.json", "ID_503", "Wait... what?", "")]
    [InlineData("Game.locres", "NS_001/K_004", "I'm sorry.", "unreal")]
    [InlineData("strings.json", "ID_505", "Come with me.", "")]
    [InlineData("data.win", "strg:506", "Save me!", "gamemaker")]
    [InlineData("strings.json", "ID_507", "من هناك؟", "")]
    [InlineData("data.win", "strg:508", "\"Are you sure?\"", "gamemaker")]
    [InlineData("data.win", "strg:509", "Elena: Are you sure?", "gamemaker")]
    public void ShortSpokenDialogueInOpaqueFlatFilesClassifiesAsDialogue(
        string path,
        string locator,
        string source,
        string engine)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, "", source, engine);
        Assert.Equal(ContentCategory.DialogueAndSubtitles, category);
    }

    [Theory]
    [InlineData("data.win", "strg:601", "Quit game?", "gamemaker")]
    [InlineData("data.win", "strg:602", "Exit to desktop?", "gamemaker")]
    [InlineData("strings.json", "ID_603", "Delete save?", "")]
    [InlineData("strings.json", "ID_604", "Overwrite file?", "")]
    [InlineData("Game.locres", "NS_001/K_605", "Are you sure?", "unreal")]
    [InlineData("Game.locres", "NS_001/K_606", "Are you sure you want to quit?", "unreal")]
    [InlineData("strings.json", "ID_607", "Reset settings?", "")]
    [InlineData("strings.json", "ID_608", "Apply changes?", "")]
    [InlineData("strings.json", "ID_609", "Discard changes?", "")]
    [InlineData("strings.json", "ID_610", "Save changes?", "")]
    [InlineData("data.win", "strg:611", "Restart required!", "gamemaker")]
    [InlineData("data.win", "strg:612", "Please wait...", "gamemaker")]
    public void UiConfirmationQuestionsAndShortAlertsAreNeverClassifiedAsDialogue(
        string path,
        string locator,
        string source,
        string engine)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, "", source, engine);
        Assert.NotEqual(ContentCategory.DialogueAndSubtitles, category);
        Assert.Equal(ContentCategory.UiAndSettings, category);
    }

    [Theory]
    [InlineData("strings.json", "dlg_01", "", "Keep your voice down.", ContentCategory.DialogueAndSubtitles)]
    [InlineData("strings.json", "convo_guard_02", "", "Move along, traveler.", ContentCategory.DialogueAndSubtitles)]
    [InlineData("ui/confirm_dlg/btn_ok.json", "/modal/confirm_dlg/btn_ok", "", "OK", ContentCategory.UiAndSettings)]
    [InlineData("strings.json", "qst_01", "", "Retrieve the rusted key from the cellar.", ContentCategory.LoreQuestsAndItems)]
    [InlineData("strings.json", "itm_sword", "", "Forged from pale iron.", ContentCategory.LoreQuestsAndItems)]
    [InlineData("strings.json", "wpn_longbow", "", "Yew Longbow", ContentCategory.LoreQuestsAndItems)]
    [InlineData("strings.json", "ach_first_win", "", "Complete the opening stage.", ContentCategory.LoreQuestsAndItems)]
    [InlineData("strings.json", "tut_dodge", "", "Press Shift to dodge incoming attacks.", ContentCategory.LoreQuestsAndItems)]
    [InlineData("strings.json", "inv_slot_01", "", "Empty Slot", ContentCategory.LoreQuestsAndItems)]
    [InlineData("strings.json", "cfg_graphics", "", "Graphics Quality", ContentCategory.UiAndSettings)]
    [InlineData("strings.json", "opt_audio", "", "Audio", ContentCategory.UiAndSettings)]
    [InlineData("strings.json", "lbl_score", "", "Score", ContentCategory.UiAndSettings)]
    [InlineData("strings.json", "chk_subtitles", "", "Show Subtitles", ContentCategory.UiAndSettings)]
    [InlineData("strings.json", "sld_voice", "", "Voice Volume", ContentCategory.UiAndSettings)]
    public void CommonGameKeyAbbreviationsClassifyAccurately(
        string path,
        string locator,
        string context,
        string source,
        ContentCategory expected)
    {
        ContentCategory category = ContentCategoryClassifier.Classify(path, locator, context, source);
        Assert.Equal(expected, category);
    }
}
