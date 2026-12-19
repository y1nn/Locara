using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class UnrealArabicDisplayTests
{
    private static Unit MakeLocresUnit(string ns, string key, string source, string path = "MyGame/Content/Paks/MyGame-Windows.pak", bool inPak = true)
    {
        string inner = UnrealLocresFormat.MakeLocator(ns, key);
        string locator = inPak
            ? UnrealPakFormat.MakePakLocator("MyGame/Content/Localization/Game/en/Game.locres", inner)
            : inner;
        return new Unit
        {
            Id = Identity.Hash(System.Text.Encoding.UTF8.GetBytes(path + "|" + locator)),
            Path = path,
            Locator = locator,
            Source = source,
            Context = $"{ns} / {key}",
            Status = "approved"
        };
    }

    [Fact]
    public void DefaultLogicalModeLeavesAllUnrealStringsUnchanged()
    {
        var opts = UnrealArabicDisplayOptions.Default;
        Assert.True(opts.IsDefault);
        Assert.False(opts.UsesPreShaping);

        var lineUnit = MakeLocresUnit("Line", "L001", "We need to leave before sunrise.");
        var richUnit = MakeLocresUnit("Line", "L002", "<text style=\"Default_Outline\">Stay quiet.</>");
        var speakerUnit = MakeLocresUnit("Characters", "C001", "Elena");
        var uiUnit = MakeLocresUnit("Settings", "SubtitlesEnabled", "Subtitles");

        const string arabicLine = "علينا المغادرة قبل شروق الشمس.";
        const string arabicRich = "<text style=\"Default_Outline\">ابقَ هادئاً.</>";
        const string arabicSpeaker = "إيلينا";
        const string arabicUi = "الترجمة المصاحبة";

        Assert.Equal(arabicLine, opts.TransformUnit(lineUnit, arabicLine));
        Assert.Equal(arabicRich, opts.TransformUnit(richUnit, arabicRich));
        Assert.Equal(arabicSpeaker, opts.TransformUnit(speakerUnit, arabicSpeaker));
        Assert.Equal(arabicUi, opts.TransformUnit(uiUnit, arabicUi));
    }

    [Fact]
    public void RichTextOuterInlineAndMultiSpanPreserveVerbatimTagsAndTrueVisualRtlOrderWithoutLineInjection()
    {
        var opts = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles);
        var lineUnit = MakeLocresUnit("Line", "RT01", "<text style=\"Default_Outline\">Watch out behind you!</>");

        // 1. Outer-wrapped Unreal bare closing tag </>
        const string singleRich = "<text style=\"Default_Outline\">انتبه خلفك الآن!</>";
        string shaped = opts.TransformUnit(lineUnit, singleRich);
        Assert.StartsWith("<text style=\"Default_Outline\">", shaped, StringComparison.Ordinal);
        Assert.EndsWith("</>", shaped, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', shaped);
        Assert.DoesNotContain('\u200F', shaped);
        string inner = shaped["<text style=\"Default_Outline\">".Length..^"</>".Length];
        Assert.Equal(ArabicTextEngine.Shape("انتبه خلفك الآن!", 0), inner);
        Assert.DoesNotContain("</>", inner, StringComparison.Ordinal);

        // 2. Inline mid-sentence RichText tag: true visual-RTL reading order ("مرحبا" on visual-right, "اليوم" on visual-left)
        const string inlineRich = "مرحبا <text style=\"Highlight\">بالعالم</> اليوم";
        string shapedInline = opts.TransformUnit(lineUnit, inlineRich);
        Assert.Equal(
            $"{ArabicTextEngine.Shape("اليوم", 0)} <text style=\"Highlight\">{ArabicTextEngine.Shape("بالعالم", 0)}</> {ArabicTextEngine.Shape("مرحبا", 0)}",
            shapedInline);
        Assert.DoesNotContain('\u200F', shapedInline);
        Assert.Equal(shapedInline, UnrealArabicDisplayOptions.ShapeUnrealText(shapedInline));

        // 3. Multi-span RichText line with bare </>, self-closing <img/>, and named </text>: true visual-RTL order
        const string multiRich = "<text style=\"Speaker\">نادية:</> <img id=\"Icon_A\"/> <text style=\"Default_Outline\">اضغط للاستمرار</text>";
        string shapedMulti = opts.TransformUnit(lineUnit, multiRich);
        Assert.Equal(
            $"<text style=\"Default_Outline\">{ArabicTextEngine.Shape("اضغط للاستمرار", 0)}</text> <img id=\"Icon_A\"/> <text style=\"Speaker\">{ArabicTextEngine.Shape("نادية:", 0)}</>",
            shapedMulti);
        Assert.DoesNotContain('\u200F', shapedMulti);
        Assert.Equal(shapedMulti, UnrealArabicDisplayOptions.ShapeUnrealText(shapedMulti));

        // 4. Inline English span inside Arabic sentence keeps LTR English and valid tag nesting
        const string inlineEnglish = "اذهب إلى <text style=\"Bold\">Sector 40</> الآن";
        string shapedInlineEn = opts.TransformUnit(lineUnit, inlineEnglish);
        Assert.Equal(
            $"{ArabicTextEngine.Shape("الآن", 0)} <text style=\"Bold\">Sector 40</> {ArabicTextEngine.Shape("اذهب إلى", 0)}",
            shapedInlineEn);

        // 5. Long dialogue inside RichText NEVER injects automatic '\n'
        const string longRich = "<text style=\"Default_Outline\">مرحباً بك في هذه المدينة القديمة حيث تنتظرك العديد من الأسرار والمغامرات الشيقة في كل زاوية.</>";
        string shapedLong = opts.TransformUnit(lineUnit, longRich);
        Assert.StartsWith("<text style=\"Default_Outline\">", shapedLong, StringComparison.Ordinal);
        Assert.EndsWith("</>", shapedLong, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', shapedLong);
        Assert.NotEqual(longRich, shapedLong);

        // 6. Existing source line breaks (\r\n and \n) inside outer wrapper stay intact without adding extra breaks
        const string explicitBreak = "<text style=\"Default_Outline\">السطر الأول\r\nالسطر الثاني</>";
        string shapedBreak = opts.TransformUnit(lineUnit, explicitBreak);
        Assert.StartsWith("<text style=\"Default_Outline\">", shapedBreak, StringComparison.Ordinal);
        Assert.EndsWith("</>", shapedBreak, StringComparison.Ordinal);
        Assert.Contains("\r\n", shapedBreak, StringComparison.Ordinal);
        Assert.Equal(1, shapedBreak.Count(c => c == '\n'));
    }

    [Fact]
    public void MixedArabicEnglishNumbersPlaceholdersArabicCaretTokensAndPipeCuesPreserveExactIntegrity()
    {
        var opts = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles);
        var lineUnit = MakeLocresUnit("Dialogue", "D01", "Press {0} to reach Sector 40 at 100% power.");

        // 1. Mixed Arabic + English + numbers (40, 100%, 8/8) + placeholders ({0}, {PlayerName}, %s)
        const string mixedSample = "اضغط {0} يا {PlayerName} للوصول إلى Sector 40 بطاقة 100% وتقدم 8/8 (%s)؟";
        string shapedMixed = opts.TransformUnit(lineUnit, mixedSample);
        Assert.NotEqual(mixedSample, shapedMixed);
        Assert.DoesNotContain('\n', shapedMixed);
        Assert.Contains("{0}", shapedMixed, StringComparison.Ordinal);
        Assert.Contains("{PlayerName}", shapedMixed, StringComparison.Ordinal);
        Assert.Contains("Sector 40", shapedMixed, StringComparison.Ordinal);
        // Under UAX #9 RTL base direction, visual-LTR order renders the percent terminator to the left of digits ("%100").
        Assert.Contains("%100", shapedMixed, StringComparison.Ordinal);
        Assert.Contains("8/8", shapedMixed, StringComparison.Ordinal);
        Assert.Contains("%s", shapedMixed, StringComparison.Ordinal);
        Assert.Contains("؟", shapedMixed, StringComparison.Ordinal);
        foreach (string tok in Tokens.Find(mixedSample, "unreal"))
            Assert.Contains(tok, shapedMixed, StringComparison.Ordinal);

        // 2. Non-Arabic caret tokens (^Jump^, ^+1^) stay verbatim while Arabic caret tokens (^أنقذ^, ^أعلى إحصائية^) shape cleanly
        const string englishCaret = "اضغط ^Jump^ للقفز فوق الحاجز";
        string shapedEnCaret = opts.TransformUnit(lineUnit, englishCaret);
        Assert.Contains("^Jump^", shapedEnCaret, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', shapedEnCaret);
        Assert.DoesNotContain('\u200F', shapedEnCaret);

        const string arabicCaretBullet = "• ^أنقذ^ المدنيين";
        string shapedArBullet = opts.TransformUnit(lineUnit, arabicCaretBullet);
        Assert.Equal(
            $"{ArabicTextEngine.Shape("المدنيين", 0)} ^{ArabicTextEngine.Shape("أنقذ", 0)}^ •",
            shapedArBullet);
        Assert.Equal(shapedArBullet, UnrealArabicDisplayOptions.ShapeUnrealText(shapedArBullet));

        const string mixedCaret = "^+1^ في ^أعلى إحصائية^";
        string shapedMixedCaret = opts.TransformUnit(lineUnit, mixedCaret);
        Assert.Equal(
            $"^{ArabicTextEngine.Shape("أعلى إحصائية", 0)}^ {ArabicTextEngine.Shape("في", 0)} ^+1^",
            shapedMixedCaret);
        Assert.Equal(shapedMixedCaret, UnrealArabicDisplayOptions.ShapeUnrealText(shapedMixedCaret));

        // 3. Pipe cue separators preserve exact spacing around '|'
        const string cueSample = "مرحباً يا صديقي | كيف حالك اليوم؟";
        string shapedCue = opts.TransformUnit(lineUnit, cueSample);
        string[] parts = shapedCue.Split('|');
        Assert.Equal(2, parts.Length);
        Assert.EndsWith(" ", parts[0], StringComparison.Ordinal);
        Assert.StartsWith(" ", parts[1], StringComparison.Ordinal);
        Assert.Equal(ArabicTextEngine.Shape("مرحباً يا صديقي", 0), parts[0].Trim());
        Assert.Equal(ArabicTextEngine.Shape("كيف حالك اليوم؟", 0), parts[1].Trim());
    }

    [Fact]
    public void SubtitlesModeShapesDialoguesSpeakersAndPreviewWhileKeepingMenusSettingsAndButtonsLogical()
    {
        var opts = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles);

        // 1. Dialogues, speakers, and subtitle previews ARE shaped
        var shortDialogue = MakeLocresUnit("Line", "S01", "Wait here.");
        var longDialogue = MakeLocresUnit("Dialogue", "D02", "Did you hear that sound outside the gate?");
        var character = MakeLocresUnit("Characters", "C01", "Marcus");
        var speaker = MakeLocresUnit("Story.Speakers", "SP01", "Doctor");
        var preview = MakeLocresUnit("SettingsSubtitlePreview", "P01", "Sample subtitle line.");

        Assert.Equal(ArabicTextEngine.Shape("انتظر هنا.", 0), opts.TransformUnit(shortDialogue, "انتظر هنا."));
        Assert.Equal(ArabicTextEngine.Shape("هل سمعت ذلك الصوت خارج البوابة؟", 0), opts.TransformUnit(longDialogue, "هل سمعت ذلك الصوت خارج البوابة؟"));
        Assert.Equal(ArabicTextEngine.Shape("ماركوس", 0), opts.TransformUnit(character, "ماركوس"));
        Assert.Equal(ArabicTextEngine.Shape("الطبيب", 0), opts.TransformUnit(speaker, "الطبيب"));
        Assert.Equal(ArabicTextEngine.Shape("عينة لسطر الترجمة.", 0), opts.TransformUnit(preview, "عينة لسطر الترجمة."));

        // 2. Menus, settings, and buttons (even inside Subtitles/Characters namespaces!) remain 100% logical untouched
        var subEnabled = MakeLocresUnit("Settings", "SubtitlesEnabled", "Subtitles Enabled");
        var subCategory = MakeLocresUnit("UI", "SettingSubCategorySubtitles", "Subtitle Settings");
        var subButtonInSubNs = MakeLocresUnit("Subtitles", "EnableSubtitlesButton", "Enable Subtitles");
        var charMenuTitleInCharNs = MakeLocresUnit("Characters", "CharacterMenuTitle", "Characters");
        var playBtn = MakeLocresUnit("MainMenu", "PlayButton", "Play Game");
        var audioVol = MakeLocresUnit("Settings", "MasterVolume", "Master Volume");
        var toggleLabel = MakeLocresUnit("Settings", "AnimationToggle", "On");

        Assert.Equal("تفعيل الترجمة", opts.TransformUnit(subEnabled, "تفعيل الترجمة"));
        Assert.Equal("إعدادات الترجمة", opts.TransformUnit(subCategory, "إعدادات الترجمة"));
        Assert.Equal("تفعيل الترجمة", opts.TransformUnit(subButtonInSubNs, "تفعيل الترجمة"));
        Assert.Equal("الشخصيات", opts.TransformUnit(charMenuTitleInCharNs, "الشخصيات"));
        Assert.Equal("ابدأ اللعب", opts.TransformUnit(playBtn, "ابدأ اللعب"));
        Assert.Equal("مستوى الصوت الرئيسي", opts.TransformUnit(audioVol, "مستوى الصوت الرئيسي"));
        Assert.Equal("تشغيل", opts.TransformUnit(toggleLabel, "تشغيل"));
    }

    [Theory]
    [InlineData("locres:0::Entry1")]
    [InlineData("locres:11:StoryBlurbs:Entry1")]
    [InlineData("locres:12:TutorialText:Entry1")]
    [InlineData("ust:0::Entry1")]
    [InlineData("ust:11:StoryBlurbs:Entry1")]
    [InlineData("ust:12:SettingsMenu:Entry1")]
    [InlineData("ust:9:Subtitles:EnableSubtitlesButton")]
    public void StructuredProseNeverUsesTheDialogueFallbackEvenInsidePaks(string locator)
    {
        const string text = "تغيّر كل شيء في المدينة.\r\nما الذي سيحدث بعد ذلك؟";
        var options = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles);
        string packed = locator.StartsWith("ust:", StringComparison.Ordinal)
            ? UnrealPakFormat.MakePakStringTableLocator("Content/Text|01.uasset", locator)
            : UnrealPakFormat.MakePakLocator("Content/Text|01.locres", locator);
        foreach (string id in new[] { locator, packed })
        {
            var unit = new Unit { Locator = id, Context = "Dialogue", Source = "What will happen when the city wakes up tomorrow?" };
            Assert.Equal(ContentCategory.DialogueAndSubtitles, ContentCategoryClassifier.ClassifyUnit(unit, "unreal"));
            Assert.False(UnrealArabicDisplayOptions.IsAutomaticSubtitle(unit));
            Assert.Equal(text, options.TransformUnit(unit, text));
        }
    }

    [Theory]
    [InlineData("Line", "L01")]
    [InlineData("Subtitles", "Intro01")]
    [InlineData("Characters", "C01")]
    [InlineData("SettingsSubtitlePreview", "PreviewLabel")]
    public void ExplicitSubtitleNamespacesStillShapeWithoutUiAnchors(string ns, string key)
    {
        var options = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles, AnchorUiLeft: true);
        const string text = "انتظر هنا.";
        string table = UnrealStringTableFormat.MakeLocator(ns, key);
        var unit = MakeLocresUnit(ns, key, "Wait.");
        foreach (string locator in new[] { unit.Locator, UnrealLocresFormat.MakeLocator(ns, key), table,
            UnrealPakFormat.MakePakStringTableLocator("Content/Lines.uasset", table) })
        {
            unit.Locator = locator;
            Assert.Equal(ArabicTextEngine.Shape(text, 0), options.TransformUnit(unit, text));
        }
    }

    [Fact]
    public void OnlyUnstructuredTextFallsBackToTheDialogueCategory()
    {
        var unit = new Unit { Locator = "text:17", Context = "Dialogue", Source = "Are you ready to travel across the river?" };
        var options = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles, AnchorUiLeft: true);
        const string text = "هل أنت مستعد؟";
        Assert.Equal(ArabicTextEngine.Shape(text, 0), options.TransformUnit(unit, text));
        Assert.True(UnrealArabicDisplayOptions.IsAutomaticSubtitle(unit));
        Assert.False(UnrealArabicDisplayOptions.IsAutomaticSubtitle(new Unit { Locator = "text:18", Context = "Settings", Source = "Volume" }));
        foreach (string invalid in new[] { "locres:2147483647:Line:A", "pakst:2147483647:A|ust:4:Line:A", "ust:4:Line" })
        {
            unit.Locator = invalid;
            Assert.False(UnrealArabicDisplayOptions.IsAutomaticSubtitle(unit));
        }
    }

    [Theory]
    [InlineData(UnrealArabicDisplayOptions.ModeLogical)]
    [InlineData(UnrealArabicDisplayOptions.ModeSubtitles)]
    public void UiAnchorIsInsideRichTextAndIdempotentPerExplicitLine(string mode)
    {
        var options = UnrealArabicDisplayOptions.Parse(mode, anchorUiLeft: true);
        Assert.False(options.IsDefault);
        var unit = MakeLocresUnit("SettingsMenu", "Volume", "Volume");
        const string label = "الصوت العام (Stereo): 90%";
        const string marked = "\u200E\u2067" + label + "\u2069";
        const string open = "<text style=\"Default_Outline\">";
        string shaped = ArabicTextEngine.Shape("مستوى الصوت", 0);
        string[] unchanged = ["English only", "\u200E" + label, shaped, "<text style=\"نمط\">English</>", marked];
        foreach (string value in unchanged)
            Assert.Equal(value, options.TransformUnit(unit, value));

        (string Input, string Expected)[] samples =
        [
            (label, marked),
            (open + label + "</>", open + marked + "</>"),
            (open + label + "\r\n\nEnglish\n" + label + "</>", open + marked + "\r\n\nEnglish\n" + marked + "</>"),
            (shaped + "\n" + open + label + "</>\r\n", shaped + "\n" + open + marked + "</>\r\n"),
            ("<b>" + open + label + "</></b>", "<b>" + open + marked + "</></b>"),
            ("الصوت <text style=\"Accent\">100%</>", "\u200E\u2067الصوت <text style=\"Accent\">100%</>\u2069")
        ];
        foreach (var (input, expected) in samples)
        {
            string once = options.TransformUnit(unit, input);
            Assert.Equal(expected, once);
            Assert.Equal(once, options.TransformUnit(unit, once));
        }
    }

    [Fact]
    public void AnchorOnlyAppliesWhenTheChosenModeLeavesTheUnitLogical()
    {
        var line = MakeLocresUnit("Line", "L01", "Ready.");
        var menu = MakeLocresUnit("SettingsMenu", "Audio", "Audio");
        const string text = "الصوت";
        var logical = new UnrealArabicDisplayOptions(AnchorUiLeft: true);
        Assert.Equal("\u200E\u2067الصوت\u2069", logical.TransformUnit(line, text));
        var all = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll, AnchorUiLeft: true);
        Assert.Equal(ArabicTextEngine.Shape(text, 0), all.TransformUnit(menu, text));
        Assert.Equal(ArabicTextEngine.Shape(text, 0), all.TransformUnit(line, text));
    }

    [Fact]
    public void DoubleShapingIsStrictlyIdempotentAcrossLigaturesTashkeelHamzaMixedLinesAndEnglishNoOp()
    {
        var allOpts = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll);
        var lineUnit = MakeLocresUnit("Line", "ID01", "Sample");

        string[] arabicSamples =
        [
            "مرحباً بالعالم.",
            "لا سلام بلا أمل في المكان الآمن.",
            "مَرْحَباً بِكُمْ فِي المَدِينَةِ",
            "ماء وسوء وهدوء في السماء",
            "هل أنت مستعد للانطلاق إلى Sector 40 بطاقة 100% وتقدم 8/8؟",
            "<text style=\"Default_Outline\">لا تقلق يا {PlayerName}، سننجح بالتأكيد!</>",
            "مرحبا <text style=\"Highlight\">بالعالم</> اليوم",
            "• ^أنقذ^ المدنيين | ^+1^ في ^أعلى إحصائية^",
            "«تحذير»: مستوى الخطر 40 — حافظ على الهدوء",
            "نادية"
        ];

        foreach (string sample in arabicSamples)
        {
            string once = UnrealArabicDisplayOptions.ShapeUnrealText(sample);
            string twice = UnrealArabicDisplayOptions.ShapeUnrealText(once);
            Assert.NotEqual(sample, once);
            Assert.Equal(once, twice);
            Assert.Equal(once, allOpts.TransformUnit(lineUnit, once));
        }

        // Per-line idempotency: Line 1 already shaped + Line 2 unshaped -> Line 1 MUST NOT be double-reversed!
        string preShapedLine1 = ArabicTextEngine.Shape("السطر الأول جاهز", 0);
        string mixedMultiLine = preShapedLine1 + "\nالسطر الثاني منطقي";
        string shapedMixedLines = UnrealArabicDisplayOptions.ShapeUnrealText(mixedMultiLine);
        string expectedMixedLines = preShapedLine1 + "\n" + ArabicTextEngine.Shape("السطر الثاني منطقي", 0);
        Assert.Equal(expectedMixedLines, shapedMixedLines);
        Assert.Equal(expectedMixedLines, UnrealArabicDisplayOptions.ShapeUnrealText(shapedMixedLines));

        // English-only, numeric, RichText-wrapped English, and symbol-only strings remain byte-for-byte untouched
        string[] nonArabicSamples =
        [
            "Press Start to continue",
            "<text style=\"Default_Outline\">System Ready (100%)</>",
            "8/8 · 40 FPS · {0} · ^Jump^",
            "< > | : ..."
        ];

        foreach (string sample in nonArabicSamples)
        {
            Assert.Equal(sample, UnrealArabicDisplayOptions.ShapeUnrealText(sample));
            Assert.Equal(sample, allOpts.TransformUnit(lineUnit, sample));
        }
    }

    [Fact]
    public void AllModeShapesMenusAndSettingsAsWellAsSubtitles()
    {
        var opts = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll);
        var uiUnit = MakeLocresUnit("Settings", "AudioVolume", "Audio Volume");
        var lineUnit = MakeLocresUnit("Line", "L01", "Ready to move.");

        Assert.Equal(ArabicTextEngine.Shape("مستوى الصوت", 0), opts.TransformUnit(uiUnit, "مستوى الصوت"));
        Assert.Equal(ArabicTextEngine.Shape("مستعد للانطلاق.", 0), opts.TransformUnit(lineUnit, "مستعد للانطلاق."));
    }

    [Fact]
    public void ProjectSettingsRoundTripFingerprintReversibilityAndSyntheticUnrealPakBuild()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("SyntheticUeGame");
        string paksDir = Path.Combine(gameDir, "MyGame", "Content", "Paks");
        Directory.CreateDirectory(paksDir);

        byte[] englishLocres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3, [
            new UnrealLocresFormat.LocresNamespace(10u, "Line", [
                new UnrealLocresFormat.LocresEntry(100u, "Intro01", 101u, "<text style=\"Default_Outline\">We must reach the tower before dark.</>")
            ]),
            new UnrealLocresFormat.LocresNamespace(20u, "Characters", [
                new UnrealLocresFormat.LocresEntry(200u, "Hero", 201u, "Nadia")
            ]),
            new UnrealLocresFormat.LocresNamespace(30u, "Settings", [
                new UnrealLocresFormat.LocresEntry(300u, "SubtitlesEnabled", 301u, "Subtitles")
            ]),
            new UnrealLocresFormat.LocresNamespace(40u, "", [
                new UnrealLocresFormat.LocresEntry(400u, "Entry1", 401u, "Can you find the hidden passage before the next storm?"),
                new UnrealLocresFormat.LocresEntry(402u, "Entry2", 403u, "\"We must reach the tower before dark.\"")
            ])
        ]));
        byte[] dummyFont = [0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        string basePakPath = Path.Combine(paksDir, "MyGame-Windows.pak");
        UnrealPakCodec.WritePatchPak(basePakPath, "../../../", [
            new UnrealPakPatchFile("MyGame/Content/Localization/Game/en/Game.locres", englishLocres),
            new UnrealPakPatchFile("MyGame/Content/Fonts/MainFont.ufont", UnrealPakFormat.WrapUe5Ufont(dummyFont))
        ], targetVersion: 11);

        using var store = ProjectStore.Create(ws.PathOf("ue-proj"), "SyntheticUE", gameDir);
        var settings = new ProjectSettings(store);
        var service = new ProjectService(store);
        Assert.Equal("unreal", service.Capabilities().Engine);
        Assert.Equal(5, service.Scan().Units);

        var proseUnit = store.Units("passage").Single();
        Assert.Equal(ContentCategory.DialogueAndSubtitles, ContentCategoryClassifier.ClassifyUnit(proseUnit, "unreal"));
        const string prose = "هل يمكنك العثور على الممر الخفي قبل العاصفة التالية؟";
        proseUnit.Target = prose;
        store.Save(proseUnit, approve: true);

        var cardUnit = store.Units("tower").Single(u => u.Source.StartsWith('"'));
        cardUnit.Target = "\"يجب أن نصل إلى البرج قبل حلول الظلام.\"";
        store.Save(cardUnit, approve: true);

        var lineUnit = store.Units("tower").Single(u => u.Source.StartsWith('<'));
        const string logicalLine = "<text style=\"Default_Outline\">يجب أن نصل إلى البرج قبل حلول الظلام.</>";
        lineUnit.Target = logicalLine;
        store.Save(lineUnit, approve: true);

        var heroUnit = store.Units("Nadia").Single();
        heroUnit.Target = "نادية";
        store.Save(heroUnit, approve: true);

        var uiUnit = store.Units("Subtitles").Single();
        uiUnit.Target = "الترجمة المصاحبة";
        store.Save(uiUnit, approve: true);

        // 1. Default logical settings round-trip + baseline preview fingerprint
        Assert.Equal(UnrealArabicDisplayOptions.Default, settings.ResolveUnrealDisplayOptions());
        var defaultPreview = service.Preview(final: true);

        // 2. Switch to subtitles mode -> persists cleanly and changes Preview().Fingerprint
        var subOpts = new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeSubtitles);
        settings.SaveUnrealDisplayOptions(subOpts);
        Assert.Equal(subOpts, settings.ResolveUnrealDisplayOptions());

        var subPreview = service.Preview(final: true);
        Assert.NotEqual(defaultPreview.Fingerprint, subPreview.Fingerprint);
        Assert.Contains("تشكيل الحوارات والمتحدثين فقط", subPreview.Notice);

        // 3. Build synthetic Unreal patch .pak and verify RichText-safe shaped Line/Characters + untouched logical UI
        string outDir = ws.PathOf("ue-build-sub");
        service.Build(outDir, final: true);

        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "manifest.json"))))
        {
            var display = manifest.RootElement.GetProperty("display");
            Assert.Equal("subtitles", display.GetProperty("unrealArabicMode").GetString());
            Assert.False(display.GetProperty("unrealArabicAnchorUiLeft").GetBoolean());
        }

        static IReadOnlyList<TextSlot> ReadBuiltSlots(string directory)
        {
            string pak = Path.Combine(directory, "resources", "MyGame", "Content", "Paks", "MyGame-Windows_Locara_P.pak");
            Assert.True(File.Exists(pak));
            var info = UnrealPakCodec.ReadIndex(pak);
            var entry = info.Entries.Single(e => e.Path.EndsWith("Game.locres", StringComparison.OrdinalIgnoreCase));
            return UnrealLocresFormat.Instance.Extract(
                UnrealPakCodec.ReadEntryBytes(pak, entry, info.Version, info.CompressionMethods));
        }

        var builtSlots = ReadBuiltSlots(outDir);
        Assert.Equal(prose, builtSlots.Single(s => s.Locator == "locres:0::Entry1").Source);

        string builtLine = builtSlots.Single(s => s.Context == "Line / Intro01").Source;
        string builtHero = builtSlots.Single(s => s.Context == "Characters / Hero").Source;
        string builtUi = builtSlots.Single(s => s.Context == "Settings / SubtitlesEnabled").Source;

        Assert.Equal($"<text style=\"Default_Outline\">{ArabicTextEngine.Shape("يجب أن نصل إلى البرج قبل حلول الظلام.", 0)}</>", builtLine);
        Assert.Equal(ArabicTextEngine.Shape("نادية", 0), builtHero);
        Assert.Equal("الترجمة المصاحبة", builtUi);

        // Changing only the anchor invalidates a reviewed plan and affects the emitted UI, not the stored translation.
        var anchored = subOpts with { AnchorUiLeft = true };
        settings.SaveUnrealDisplayOptions(anchored);
        Assert.Equal("1", store.Get("unreal_arabic_ltr_ui_anchor"));
        Assert.Equal(anchored, new ProjectSettings(store).ResolveUnrealDisplayOptions());
        var anchoredPreview = service.Preview(final: true);
        Assert.NotEqual(subPreview.Fingerprint, anchoredPreview.Fingerprint);
        Assert.Contains("تثبيت محاذاة", anchoredPreview.Notice);
        Assert.Throws<InvalidOperationException>(() => service.Build(ws.PathOf("ue-stale"), final: true, reviewed: subPreview));

        string anchorOut = ws.PathOf("ue-build-anchor");
        service.Build(anchorOut, final: true, reviewed: anchoredPreview);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(anchorOut, "manifest.json"))))
            Assert.True(manifest.RootElement.GetProperty("display").GetProperty("unrealArabicAnchorUiLeft").GetBoolean());
        var anchoredSlots = ReadBuiltSlots(anchorOut);
        Assert.Equal("\u200E\u2067" + prose + "\u2069", anchoredSlots.Single(s => s.Locator == "locres:0::Entry1").Source);
        Assert.Equal(builtLine, anchoredSlots.Single(s => s.Context == "Line / Intro01").Source);
        Assert.Equal(builtHero, anchoredSlots.Single(s => s.Context == "Characters / Hero").Source);
        Assert.Equal("\u200E\u2067الترجمة المصاحبة\u2069", anchoredSlots.Single(s => s.Context == "Settings / SubtitlesEnabled").Source);
        Assert.Equal(builtUi, store.Units("Subtitles").Single().Target);

        // Auto-detection changes the matching card only. A reviewed plan cannot cross the switch.
        settings.SaveUnrealDisplayOptions(anchored with { AutoDetect = true });
        var autoPreview = service.Preview(final: true);
        Assert.NotEqual(anchoredPreview.Fingerprint, autoPreview.Fingerprint);
        Assert.Throws<InvalidOperationException>(() => service.Build(ws.PathOf("auto-stale"), final: true, reviewed: anchoredPreview));
        string autoOut = ws.PathOf("auto-build");
        service.Build(autoOut, final: true, reviewed: autoPreview);
        var autoSlots = ReadBuiltSlots(autoOut);
        foreach (var slot in anchoredSlots)
            Assert.Equal(slot.Locator == "locres:0::Entry2" ? UnrealArabicDisplayOptions.ShapeUnrealText(cardUnit.Target) : slot.Source,
                autoSlots.Single(s => s.Locator == slot.Locator).Source);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(autoOut, "manifest.json"))))
        {
            var detection = manifest.RootElement.GetProperty("display").GetProperty("unrealArabicDetection");
            Assert.Equal(1, detection.GetProperty("calls").GetInt32());
            Assert.Equal(0, detection.GetProperty("speakers").GetInt32());
            Assert.Equal(64, detection.GetProperty("digest").GetString()!.Length);
            Assert.DoesNotContain(cardUnit.Id, detection.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        settings.SetUnrealDisplayModes([cardUnit.Id], UnrealDisplayMode.Logical);
        Assert.NotEqual(autoPreview.Fingerprint, service.Preview(final: true).Fingerprint);
        settings.SetUnrealDisplayModes([cardUnit.Id], UnrealDisplayMode.Inherit);
        settings.SaveUnrealDisplayOptions(anchored);
        Assert.Equal(anchoredPreview.Fingerprint, service.Preview(final: true).Fingerprint);

        // The group treatment affects just one resource slot, without changing subtitle or speaker bytes.
        var catalog = UnrealDisplayCatalog.Read(store);
        catalog.Apply(store, [proseUnit.Id], UnrealDisplayMode.Shape);
        var customizedPreview = service.Preview(final: true);
        Assert.NotEqual(anchoredPreview.Fingerprint, customizedPreview.Fingerprint);
        Assert.Throws<InvalidOperationException>(() => service.Build(ws.PathOf("group-stale"), final: true, reviewed: anchoredPreview));
        string customOut = ws.PathOf("group-build");
        service.Build(customOut, final: true, reviewed: customizedPreview);
        var customizedSlots = ReadBuiltSlots(customOut);
        Assert.Equal(ArabicTextEngine.Shape(prose, 0), customizedSlots.Single(s => s.Locator == "locres:0::Entry1").Source);
        foreach (var slot in anchoredSlots.Where(s => s.Locator != "locres:0::Entry1"))
            Assert.Equal(slot.Source, customizedSlots.Single(s => s.Locator == slot.Locator).Source);
        using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(customOut, "manifest.json"))))
        {
            var display = manifest.RootElement.GetProperty("display");
            Assert.True(display.GetProperty("unrealArabicAnchorUiLeft").GetBoolean());
            var metadata = display.GetProperty("unrealArabicOverrides");
            Assert.Equal(1, metadata.GetProperty("count").GetInt32());
            Assert.Equal(64, metadata.GetProperty("digest").GetString()!.Length);
            Assert.DoesNotContain(proseUnit.Id, metadata.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        catalog.Apply(store, [proseUnit.Id], UnrealDisplayMode.Logical);
        Assert.NotEqual(customizedPreview.Fingerprint, service.Preview(final: true).Fingerprint);
        catalog.Apply(store, [proseUnit.Id], UnrealDisplayMode.Inherit);
        Assert.Equal(anchoredPreview.Fingerprint, service.Preview(final: true).Fingerprint);

        settings.SaveUnrealDisplayOptions(subOpts);
        Assert.Equal("0", store.Get("unreal_arabic_ltr_ui_anchor"));
        Assert.Equal(subPreview.Fingerprint, service.Preview(final: true).Fingerprint);

        // Switching back to logical mode restores the baseline fingerprint and pure logical UTF-16LE.
        settings.SaveUnrealDisplayOptions(UnrealArabicDisplayOptions.Default);
        Assert.Equal(defaultPreview.Fingerprint, service.Preview(final: true).Fingerprint);

        string logicalOut = ws.PathOf("ue-build-logical");
        service.Build(logicalOut, final: true);
        var logicalSlots = ReadBuiltSlots(logicalOut);
        Assert.Equal(prose, logicalSlots.Single(s => s.Locator == "locres:0::Entry1").Source);
        Assert.Equal(logicalLine, logicalSlots.Single(s => s.Context == "Line / Intro01").Source);
        Assert.Equal("نادية", logicalSlots.Single(s => s.Context == "Characters / Hero").Source);
        Assert.Equal("الترجمة المصاحبة", logicalSlots.Single(s => s.Context == "Settings / SubtitlesEnabled").Source);
    }
}
