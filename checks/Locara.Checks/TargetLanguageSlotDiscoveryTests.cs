using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class TargetLanguageSlotDiscoveryTests
{
    [Fact]
    public void TryBuildSiblingLocalePathRewritesDirectoryFilenameAndContainerPathsWithoutCorruptingNonLocaleWords()
    {
        // Directory locale segments
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("locales/translations/en-US/ui.json", "de-DE", out string dirRewritten));
        Assert.Equal("locales/translations/de-DE/ui.json", dirRewritten);

        // Unreal .locres directory locale
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("Content/Localization/Game/en/Game.locres", "de", out string locresRewritten));
        Assert.Equal("Content/Localization/Game/de/Game.locres", locresRewritten);

        // Underscored filename locale
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("strings_en.json", "ru", out string underscoreRewritten));
        Assert.Equal("strings_ru.json", underscoreRewritten);

        // Dotted filename locale (must NOT touch "menu")
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("menu.en.translation", "fr", out string dottedRewritten));
        Assert.Equal("menu.fr.translation", dottedRewritten);

        // Exact locale filename
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("locales/en.po", "de", out string exactPo));
        Assert.Equal("locales/de.po", exactPo);

        // Container prefix preserved intact
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("pkg.pck | res://translations/menu.en.translation", "fr", out string containerRewritten));
        Assert.Equal("pkg.pck | res://translations/menu.fr.translation", containerRewritten);

        // Unity Addressables parenthesized bundle locale
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath(
            "StreamingAssets/aa/StandaloneWindows64/localization-string-tables-english(en)_assets_all.bundle",
            "de",
            out string bundleRewritten));
        Assert.Equal(
            "StreamingAssets/aa/StandaloneWindows64/localization-string-tables-german(de)_assets_all.bundle",
            bundleRewritten);

        // Non-locale words containing "en" MUST NEVER be corrupted!
        Assert.True(LocaleClassifier.TryBuildSiblingLocalePath("engine/content/locales/en-US/menu_screen.json", "de-DE", out string safeRewritten));
        Assert.Equal("engine/content/locales/de-DE/menu_screen.json", safeRewritten);

        Assert.False(LocaleClassifier.TryBuildSiblingLocalePath("engine/content/menu/screen.json", "de-DE", out string noMatch1));
        Assert.Equal("", noMatch1);

        Assert.False(LocaleClassifier.TryBuildSiblingLocalePath("assets/menu_engine_content_screen.json", "fr", out string noMatch2));
        Assert.Equal("", noMatch2);
    }

    [Fact]
    public void NormalizeLocaleKeyAndLocalesMatchHandleAliasesScriptsAndRegionsAccurately()
    {
        Assert.Equal("en-us", LocaleClassifier.NormalizeLocaleKey("en-US"));
        Assert.Equal("en-us", LocaleClassifier.NormalizeLocaleKey("en_US"));
        Assert.Equal("de", LocaleClassifier.NormalizeLocaleKey("German"));
        Assert.Equal("de", LocaleClassifier.NormalizeLocaleKey("deu"));
        Assert.Equal("de", LocaleClassifier.NormalizeLocaleKey("ger"));
        Assert.Equal("de-de", LocaleClassifier.NormalizeLocaleKey("de-DE"));
        Assert.Equal("de-de", LocaleClassifier.NormalizeLocaleKey("de_DE"));
        Assert.Equal("ru", LocaleClassifier.NormalizeLocaleKey("Russian"));
        Assert.Equal("ru-ru", LocaleClassifier.NormalizeLocaleKey("ru-RU"));
        Assert.Equal("fr", LocaleClassifier.NormalizeLocaleKey("French"));
        Assert.Equal("es-419", LocaleClassifier.NormalizeLocaleKey("SpanishLatam"));
        Assert.Equal("es-419", LocaleClassifier.NormalizeLocaleKey("es-419"));
        Assert.Equal("ja", LocaleClassifier.NormalizeLocaleKey("jp"));
        Assert.Equal("ko", LocaleClassifier.NormalizeLocaleKey("kr"));
        Assert.Equal("pt-br", LocaleClassifier.NormalizeLocaleKey("BrazilianPortuguese"));
        Assert.Equal("pt-br", LocaleClassifier.NormalizeLocaleKey("ptb"));
        Assert.Equal("pt-br", LocaleClassifier.NormalizeLocaleKey("pt-BR"));
        Assert.Equal("zh-hans", LocaleClassifier.NormalizeLocaleKey("ChineseSimplified"));
        Assert.Equal("zh-hans", LocaleClassifier.NormalizeLocaleKey("chs"));
        Assert.Equal("zh-hans", LocaleClassifier.NormalizeLocaleKey("zh-CN"));
        Assert.Equal("zh-hans", LocaleClassifier.NormalizeLocaleKey("zh-Hans"));
        Assert.Equal("zh-hant", LocaleClassifier.NormalizeLocaleKey("ChineseTraditional"));
        Assert.Equal("zh-hant", LocaleClassifier.NormalizeLocaleKey("cht"));
        Assert.Equal("zh-hant", LocaleClassifier.NormalizeLocaleKey("zh-TW"));
        Assert.Equal("zh-hant", LocaleClassifier.NormalizeLocaleKey("zh-Hant"));

        // Primary subtag & base language code
        Assert.Equal("de", LocaleClassifier.GetPrimaryLanguageSubtag("de-DE"));
        Assert.Equal("de", LocaleClassifier.GetPrimaryLanguageSubtag("German"));
        Assert.Equal("zh-hans", LocaleClassifier.GetPrimaryLanguageSubtag("zh-Hans"));
        Assert.Equal("zh-hant", LocaleClassifier.GetPrimaryLanguageSubtag("zh-Hant"));
        Assert.Equal("pt-br", LocaleClassifier.GetPrimaryLanguageSubtag("pt-BR"));
        Assert.Equal("zh", LocaleClassifier.GetBaseLanguageCode("zh-Hans"));
        Assert.Equal("pt", LocaleClassifier.GetBaseLanguageCode("pt-BR"));

        // LocalesMatch semantics
        Assert.True(TargetLanguageSlotService.LocalesMatch("de", "de-DE"));
        Assert.True(TargetLanguageSlotService.LocalesMatch("de-DE", "de"));
        Assert.True(TargetLanguageSlotService.LocalesMatch("German", "de"));
        Assert.True(TargetLanguageSlotService.LocalesMatch("German", "de-DE"));
        Assert.True(TargetLanguageSlotService.LocalesMatch("zh-CN", "zh-Hans"));
        Assert.True(TargetLanguageSlotService.LocalesMatch("zh-TW", "zh-Hant"));
        Assert.True(TargetLanguageSlotService.LocalesMatch("BrazilianPortuguese", "pt-BR"));

        Assert.False(TargetLanguageSlotService.LocalesMatch("zh-Hans", "zh-Hant"));
        Assert.False(TargetLanguageSlotService.LocalesMatch("zh-CN", "zh-TW"));
        Assert.False(TargetLanguageSlotService.LocalesMatch("pt-BR", "pt-PT"));
        Assert.False(TargetLanguageSlotService.LocalesMatch("es-ES", "es-419"));
        Assert.False(TargetLanguageSlotService.LocalesMatch("de", "fr"));
        Assert.False(TargetLanguageSlotService.LocalesMatch(null, "de"));
    }

    [Fact]
    public void GetArabicAndNativeDisplayNameFormatsExpectedLabels()
    {
        Assert.Equal("الألمانية (Deutsch — de-DE)", TargetLanguageSlotService.FormatSlotDisplayLabel("de-DE"));
        Assert.Equal("الروسية (Русский — ru-RU)", TargetLanguageSlotService.FormatSlotDisplayLabel("ru-RU"));
        Assert.Equal("الفرنسية (Français — fr-FR)", TargetLanguageSlotService.FormatSlotDisplayLabel("fr-FR"));
        Assert.Equal("الإسبانية (Español — es-ES)", TargetLanguageSlotService.FormatSlotDisplayLabel("es-ES"));
        Assert.Equal("الإيطالية (Italiano — it-IT)", TargetLanguageSlotService.FormatSlotDisplayLabel("it-IT"));
        Assert.Equal("البولندية (Polski — pl)", TargetLanguageSlotService.FormatSlotDisplayLabel("pl"));
        Assert.Equal("التركية (Türkçe — tr)", TargetLanguageSlotService.FormatSlotDisplayLabel("tr"));
        Assert.Equal("اليابانية (日本語 — ja)", TargetLanguageSlotService.FormatSlotDisplayLabel("ja"));
        Assert.Equal("الكورية (한국어 — ko)", TargetLanguageSlotService.FormatSlotDisplayLabel("ko"));
        Assert.Equal("الصينية المبسطة (简体中文 — zh-Hans)", TargetLanguageSlotService.FormatSlotDisplayLabel("zh-Hans"));
        Assert.Equal("الصينية التقليدية (繁體中文 — zh-Hant)", TargetLanguageSlotService.FormatSlotDisplayLabel("zh-Hant"));
        Assert.Equal("البرتغالية البرازيلية (Português — pt-BR)", TargetLanguageSlotService.FormatSlotDisplayLabel("pt-BR"));
        Assert.Equal("البرتغالية (Português — pt-PT)", TargetLanguageSlotService.FormatSlotDisplayLabel("pt-PT"));
        Assert.Equal("الهولندية (Nederlands — nl)", TargetLanguageSlotService.FormatSlotDisplayLabel("nl"));
        Assert.Equal("الأوكرانية (Українська — uk)", TargetLanguageSlotService.FormatSlotDisplayLabel("uk"));
        Assert.Equal("التشيكية (Čeština — cs)", TargetLanguageSlotService.FormatSlotDisplayLabel("cs"));
    }

    [Fact]
    public void DiscoverFromPathsHandlesMultiLanguageFolderGodotUnrealAddressablesAndSingleLanguageFolder()
    {
        // 1. Multi-language folder (including an existing Arabic slot, excluding English)
        string[] multiActive = ["locales/en-US/ui.json", "locales/en-US/story.json"];
        string[] multiAll =
        [
            "locales/en-US/ui.json",
            "locales/en-US/story.json",
            "locales/de-DE/ui.json",
            "locales/de-DE/story.json",
            "locales/ru-RU/ui.json",
            "locales/ar/ui.json",
            "locales/ar/story.json",
            "config/engine.json"
        ];
        var multiSlots = TargetLanguageSlotService.DiscoverFromPaths(multiActive, multiAll);
        Assert.Equal(3, multiSlots.Count);
        Assert.DoesNotContain(multiSlots, s => LocaleClassifier.IsEnglishLocaleCode(s.LocaleCode));
        Assert.Contains(multiSlots, s => s.LocaleCode == "de-DE" && s.MatchedResourceCount == 2 && s.TotalActiveResourceCount == 2 && s.Kind == LanguageSlotDeliveryKind.SiblingFiles);
        Assert.Contains(multiSlots, s => s.LocaleCode == "ar" && s.MatchedResourceCount == 2 && s.TotalActiveResourceCount == 2);
        // Russian matched 1 of 2, so it sorts after 2-of-2 slots
        Assert.Equal("ru-RU", multiSlots[^1].LocaleCode);
        Assert.Equal(1, multiSlots[^1].MatchedResourceCount);

        var withDefault = TargetLanguageSlotService.WithDefaultSlot(multiSlots);
        Assert.Equal(4, withDefault.Count);
        Assert.True(withDefault[0].IsDefault);
        Assert.Equal(LanguageSlotDeliveryKind.OriginalSource, withDefault[0].Kind);

        // 2. Godot .translation set inside container
        string[] godotActive = ["game.pck | translations/menu.en.translation", "game.pck | translations/dialogue.en.translation"];
        string[] godotAll =
        [
            "game.pck | translations/menu.en.translation",
            "game.pck | translations/dialogue.en.translation",
            "game.pck | translations/menu.fr.translation",
            "game.pck | translations/dialogue.fr.translation",
            "game.pck | translations/menu.es.translation"
        ];
        var godotSlots = TargetLanguageSlotService.DiscoverFromPaths(godotActive, godotAll, engine: "godot");
        Assert.Equal(2, godotSlots.Count);
        Assert.Equal("fr", godotSlots[0].LocaleCode);
        Assert.Equal(2, godotSlots[0].MatchedResourceCount);
        Assert.Equal(LanguageSlotDeliveryKind.GodotTranslation, godotSlots[0].Kind);
        Assert.Equal("es", godotSlots[1].LocaleCode);
        Assert.Equal(1, godotSlots[1].MatchedResourceCount);

        // 3. Loose Unreal .locres set
        string[] unrealActive = ["Content/Localization/Game/en/Game.locres"];
        string[] unrealAll =
        [
            "Content/Localization/Game/en/Game.locres",
            "Content/Localization/Game/de/Game.locres",
            "Content/Localization/Game/zh-Hans/Game.locres",
            "Content/Localization/Game/zh-Hant/Game.locres",
            "Engine/Content/Localization/Engine/ja/Engine.locres"
        ];
        var unrealSlots = TargetLanguageSlotService.DiscoverFromPaths(unrealActive, unrealAll, engine: "unreal");
        Assert.Equal(3, unrealSlots.Count);
        Assert.All(unrealSlots, s => Assert.Equal(LanguageSlotDeliveryKind.UnrealLocres, s.Kind));
        Assert.Contains(unrealSlots, s => s.LocaleCode == "de");
        Assert.Contains(unrealSlots, s => s.LocaleCode == "zh-Hans");
        Assert.Contains(unrealSlots, s => s.LocaleCode == "zh-Hant");
        // Engine/ ja .locres must NOT match Game.locres!
        Assert.DoesNotContain(unrealSlots, s => s.LocaleCode == "ja");

        // 4. Unity Addressables .bundle set (even with distinct Addressables hash suffixes)
        string[] unityActive = ["aa/localization-string-tables-english(en)_assets_all_1111aaaa.bundle"];
        string[] unityAll =
        [
            "aa/localization-string-tables-english(en)_assets_all_1111aaaa.bundle",
            "aa/localization-string-tables-german(de)_assets_all_2222bbbb.bundle",
            "aa/localization-string-tables-chinese(simplified)(zh-hans)_assets_all_3333cccc.bundle"
        ];
        var unitySlots = TargetLanguageSlotService.DiscoverFromPaths(unityActive, unityAll, engine: "unity");
        Assert.Equal(2, unitySlots.Count);
        Assert.All(unitySlots, s => Assert.Equal(LanguageSlotDeliveryKind.UnityAddressables, s.Kind));
        Assert.Contains(unitySlots, s => s.LocaleCode == "de");
        Assert.Contains(unitySlots, s => s.LocaleCode == "zh-hans");

        // 5. Single-language folder returns empty discovered list
        string[] singleActive = ["data/dialogues.json", "data/ui.json"];
        string[] singleAll = ["data/dialogues.json", "data/ui.json", "data/engine_config.json"];
        var singleSlots = TargetLanguageSlotService.DiscoverFromPaths(singleActive, singleAll);
        Assert.Empty(singleSlots);
    }

    [Fact]
    public void ResolveSiblingTargetPathFindsExactRegionalEquivalentAndSynthesizesPartialDropInPaths()
    {
        string[] indexPaths =
        [
            "locales/en-US/ui.json",
            "locales/en-US/story.json",
            "locales/de-DE/ui.json",
            "strings/strings_en.json",
            "strings/strings_de.json",
            "aa/localization-string-tables-english(en)_assets_all_aaaa1111.bundle",
            "aa/localization-string-tables-german(de)_assets_all_bbbb2222.bundle"
        ];

        // 1. Exact match in index
        string? exact = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/ui.json", "de-DE", indexPaths, out bool exactExists);
        Assert.True(exactExists);
        Assert.Equal("locales/de-DE/ui.json", exact);

        // 2. Equivalent base -> regional match ("de" resolves to existing "de-DE" folder)
        string? baseToRegion = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/ui.json", "de", indexPaths, out bool b2rExists);
        Assert.True(b2rExists);
        Assert.Equal("locales/de-DE/ui.json", baseToRegion);

        // 3. Equivalent regional -> base match ("de-DE" resolves to existing "strings_de.json")
        string? regionToBase = TargetLanguageSlotService.ResolveSiblingTargetPath("strings/strings_en.json", "de-DE", indexPaths, out bool r2bExists);
        Assert.True(r2bExists);
        Assert.Equal("strings/strings_de.json", regionToBase);

        // 4. Unity Addressables bundle match with different hash suffix
        string? bundleTarget = TargetLanguageSlotService.ResolveSiblingTargetPath(
            "aa/localization-string-tables-english(en)_assets_all_aaaa1111.bundle",
            "de-DE",
            indexPaths,
            out bool bundleExists);
        Assert.True(bundleExists);
        Assert.Equal("aa/localization-string-tables-german(de)_assets_all_bbbb2222.bundle", bundleTarget);

        // 5. Partial sibling folder: story.json missing from locales/de-DE/ -> synthesizes drop-in adopting existing "de-DE" folder
        string? dropIn = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/story.json", "de", indexPaths, out bool dropInExists);
        Assert.False(dropInExists);
        Assert.Equal("locales/de-DE/story.json", dropIn);

        // 6. Synthesized drop-in for a brand-new locale not yet in index
        string? brandNew = TargetLanguageSlotService.ResolveSiblingTargetPath("locales/en-US/story.json", "fr-FR", indexPaths, out bool newExists);
        Assert.False(newExists);
        Assert.Equal("locales/fr-FR/story.json", brandNew);

        // 7. Non-locale path returns null
        string? nonLocale = TargetLanguageSlotService.ResolveSiblingTargetPath("engine/content/menu.json", "de-DE", indexPaths, out bool nonLocaleExists);
        Assert.False(nonLocaleExists);
        Assert.Null(nonLocale);
    }
}
