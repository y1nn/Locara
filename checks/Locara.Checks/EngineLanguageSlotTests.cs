using System.Buffers.Binary;
using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class EngineLanguageSlotTests
{
    [Fact]
    public void UnityI2TargetLocaleSlotWritesArabicWithEnglishFallbackAndPreservesEnglishColumn()
    {
        using var ws = new TempWorkspace();
        byte[] i2Obj = BuildSyntheticI2ThreeColumnAsset(
        [
            ("Menu_Start", "Start Game", "Spiel starten", "Начать игру"),
            ("Menu_Quit", "Quit Game", "Spiel beenden", "Выйти из игры")
        ]);
        byte[] resourcesBytes = BuildSerializedFileV22Simple(classId: 114, pathId: 5001, objectData: i2Obj);
        string resPath = ws.PathOf("resources.assets");
        File.WriteAllBytes(resPath, resourcesBytes);

        // 1. Discover all 3 language columns from both bytes and file path
        var fromBytes = UnityI2Format.ListAvailableLanguagesFromBytes(resourcesBytes);
        var fromFile = UnityI2Format.ListAvailableLanguages(resPath);
        Assert.Equal(3, fromBytes.Count);
        Assert.Equal(fromBytes, fromFile);
        Assert.Equal((0, "English", "en"), (fromBytes[0].Index, fromBytes[0].Name, fromBytes[0].Code));
        Assert.Equal((1, "German", "de"), (fromBytes[1].Index, fromBytes[1].Name, fromBytes[1].Code));
        Assert.Equal((2, "Russian", "ru"), (fromBytes[2].Index, fromBytes[2].Name, fromBytes[2].Code));

        // 2. Extract English slots and translate ONLY term 1 into Arabic targeting "de"
        var slots = UnityI2Format.ExtractFromResources(resourcesBytes);
        Assert.Equal(2, slots.Count);
        var startSlot = slots.Single(s => s.Context == "Menu_Start");

        var translations = new Dictionary<string, string>
        {
            [startSlot.Locator] = "ابدأ اللعبة"
        };

        byte[] patched = UnityI2Format.ApplyToResources(
            resourcesBytes,
            translations,
            fontChoice: null,
            out _,
            displayOptions: new UnityArabicDisplayOptions(ShapeArabic: false),
            targetLocaleCode: "de");

        var matches = new HashSet<string>();
        var diagnostics = UnityI2Format.ApplyToResources(resourcesBytes, new Dictionary<string, string>(translations)
            { ["missing"] = "غير موجود" }, null, out _, targetLocaleCode: "de", diagnosticMatches: matches);
        Assert.Equal(startSlot.Locator, Assert.Single(matches));
        Assert.Equal("Spiel beenden", ReadI2ColumnsByKey(diagnostics)["Menu_Quit"][1]);

        // 3. Verify English column (index 0) is 100% untouched via standard extraction
        var reExtractedEnglish = UnityI2Format.ExtractFromResources(patched);
        Assert.Equal(2, reExtractedEnglish.Count);
        Assert.Equal("Start Game", reExtractedEnglish.Single(s => s.Context == "Menu_Start").Source);
        Assert.Equal("Quit Game", reExtractedEnglish.Single(s => s.Context == "Menu_Quit").Source);

        // 4. Inspect all 3 columns directly from the rewritten I2Languages MonoBehaviour payload
        var columnsByKey = ReadI2ColumnsByKey(patched);
        Assert.Equal(["Start Game", "ابدأ اللعبة", "Начать игру"], columnsByKey["Menu_Start"]);
        Assert.Equal(["Quit Game", "Quit Game", "Выйти из игры"], columnsByKey["Menu_Quit"]);

        // 5. Unknown target locale throws InvalidOperationException with Arabic message
        var ex = Assert.Throws<InvalidOperationException>(() =>
            UnityI2Format.ApplyToResources(resourcesBytes, translations, null, out _, targetLocaleCode: "ja"));
        Assert.True(ArabicTextEngine.HasArabic(ex.Message));

        // 6. Verify ApplyToFile on data.unity3d preserves 128 KiB block invariant while targeting "de"
        byte[] trailingResS = new byte[180_000];
        new Random(7).NextBytes(trailingResS);
        var bundleTpl = new UnityFsBundle
        {
            Version = 8,
            UnityVersion = "5.x.x",
            UnityRevision = "6000.3.8f1",
            Flags = 0x243u,
            DataHash = new byte[16]
        };
        string srcBundlePath = ws.PathOf("src", "data.unity3d");
        Directory.CreateDirectory(Path.GetDirectoryName(srcBundlePath)!);
        File.WriteAllBytes(srcBundlePath, bundleTpl.Write(
        [
            new UnityFsNode("resources.assets", 4u, resourcesBytes),
            new UnityFsNode("resources.assets.resS", 0u, trailingResS)
        ], out _));

        string dstBundlePath = ws.PathOf("dst", "data.unity3d");
        UnityI2Format.ApplyToFile(
            srcBundlePath,
            dstBundlePath,
            translations,
            fontChoice: null,
            CancellationToken.None,
            out _,
            displayOptions: new UnityArabicDisplayOptions(ShapeArabic: false),
            targetLocaleCode: "German");

        byte[] rebuiltRes = UnityFsStream.TryReadNode(dstBundlePath, "resources.assets")!;
        byte[] rebuiltResS = UnityFsStream.TryReadNode(dstBundlePath, "resources.assets.resS")!;
        Assert.Equal(trailingResS, rebuiltResS);
        var rebuiltColumns = ReadI2ColumnsByKey(rebuiltRes);
        Assert.Equal(["Start Game", "ابدأ اللعبة", "Начать игру"], rebuiltColumns["Menu_Start"]);
        Assert.Equal(["Quit Game", "Quit Game", "Выйти из игры"], rebuiltColumns["Menu_Quit"]);
    }

    [Fact]
    public void UnityBundleApplyToSiblingLocaleWritesArabicWithEnglishFallbackAndLeavesEnglishUntouched()
    {
        byte[] enBundle = BuildSyntheticStringTableBundle("UI_en", "en",
        [
            (101L, "Play Campaign"),
            (102L, "Options")
        ]);
        byte[] deBundle = BuildSyntheticStringTableBundle("UI_de", "de",
        [
            (101L, "Kampagne spielen"),
            (102L, "Optionen")
        ]);
        byte[] enSnapshot = (byte[])enBundle.Clone();

        var fmt = new UnityBundleFormat();
        var enSlots = fmt.Extract(enBundle);
        Assert.Equal(2, enSlots.Count);
        var playSlot = enSlots.Single(s => s.Source == "Play Campaign");

        var translations = new Dictionary<string, string>
        {
            [playSlot.Locator] = "العب الحملة"
        };

        byte[] rebuiltDe = fmt.ApplyToSiblingLocaleBundle(
            enBundle,
            deBundle,
            translations,
            displayOptions: new UnityArabicDisplayOptions(ShapeArabic: false));

        var matches = new HashSet<string>();
        var diagnostic = fmt.ApplyToSiblingLocaleBundle(enBundle, deBundle, new Dictionary<string, string>(translations)
            { ["missing"] = "غير موجود" }, diagnosticMatches: matches);
        Assert.Equal(playSlot.Locator, Assert.Single(matches));
        Assert.Contains(fmt.Extract(diagnostic), s => s.Source == "Optionen");

        // English bundle bytes must be 100% untouched
        Assert.Equal(enSnapshot, enBundle);

        // Rebuilt German bundle reads back cleanly with Arabic for translated entry + English fallback for untranslated
        Assert.Equal("de", UnityBundleFormat.DetectStringTableLocale(rebuiltDe));
        var deSlots = fmt.Extract(rebuiltDe);
        Assert.Equal(2, deSlots.Count);
        Assert.Contains(deSlots, s => s.Locator.EndsWith(":101", StringComparison.Ordinal) && s.Source == "العب الحملة");
        Assert.Contains(deSlots, s => s.Locator.EndsWith(":102", StringComparison.Ordinal) && s.Source == "Options");

        // Also verify shaped display mode transforms Arabic while keeping English fallback unshaped
        byte[] rebuiltDeShaped = fmt.ApplyToSiblingLocaleBundle(
            enBundle,
            deBundle,
            translations,
            displayOptions: new UnityArabicDisplayOptions(WrapMode: "auto", FontScale: 0.80f, ShapeArabic: true));
        var deShapedSlots = fmt.Extract(rebuiltDeShaped);
        Assert.Contains(deShapedSlots, s => s.Locator.EndsWith(":101", StringComparison.Ordinal) && s.Source == StarTruckerDisplay.Shape("العب الحملة"));
        Assert.Contains(deShapedSlots, s => s.Locator.EndsWith(":102", StringComparison.Ordinal) && s.Source == "Options");
    }

    [Fact]
    public void UnrealPakListLocalesAndBuildPatchedLocresTargetsAlternateLocaleOnly()
    {
        using var ws = new TempWorkspace();
        string pakPath = ws.PathOf("Game-Windows.pak");

        byte[] enLocres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3,
        [
            new UnrealLocresFormat.LocresNamespace(10u, "GameUI",
            [
                new UnrealLocresFormat.LocresEntry(20u, "StartKey", 30u, "Start Adventure"),
                new UnrealLocresFormat.LocresEntry(21u, "ExitKey", 31u, "Exit Game")
            ])
        ]));
        byte[] deLocres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3,
        [
            new UnrealLocresFormat.LocresNamespace(10u, "GameUI",
            [
                new UnrealLocresFormat.LocresEntry(20u, "StartKey", 30u, "Abenteuer starten"),
                new UnrealLocresFormat.LocresEntry(21u, "ExitKey", 31u, "Spiel beenden")
            ])
        ]));
        byte[] engineFrLocres = UnrealLocresFormat.Write(new UnrealLocresFormat.LocresDocument(3,
        [
            new UnrealLocresFormat.LocresNamespace(1u, "Engine",
            [
                new UnrealLocresFormat.LocresEntry(2u, "Ok", 3u, "D'accord")
            ])
        ]));

        UnrealPakCodec.WritePatchPak(pakPath, "../../../",
        [
            new UnrealPakPatchFile("Content/Localization/Game/en/Game.locres", enLocres),
            new UnrealPakPatchFile("Content/Localization/Game/de/Game.locres", deLocres),
            new UnrealPakPatchFile("Engine/Content/Localization/Engine/fr/Engine.locres", engineFrLocres)
        ], targetVersion: 11);

        // 1. ListAvailableLocresLocales discovers non-English non-Engine locales only
        var locales = UnrealPakFormat.ListAvailableLocresLocales(pakPath);
        Assert.Equal(["de"], locales);

        // 2. Translate 1 of 2 English keys targeting "de"
        var extracted = UnrealPakFormat.ExtractFromFile(pakPath);
        Assert.Equal(2, extracted.Count);
        var startSlot = extracted.Single(s => s.Source == "Start Adventure");

        var translations = new Dictionary<string, string>
        {
            [startSlot.Locator] = "ابدأ المغامرة"
        };

        var result = UnrealPakFormat.BuildPatchedLocresEntries(pakPath, translations, targetLocaleCode: "de");
        var locresPatches = result.PatchedFiles
            .Where(f => f.RelativePath.EndsWith(".locres", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Single(locresPatches);
        Assert.Equal("Content/Localization/Game/de/Game.locres", locresPatches[0].RelativePath);
        Assert.DoesNotContain(locresPatches, f => f.RelativePath.Contains("/en/", StringComparison.OrdinalIgnoreCase));

        // 3. Verify patched "de" .locres has Arabic for translated key + English fallback for untranslated key
        var patchedSlots = UnrealLocresFormat.Instance.Extract(locresPatches[0].Bytes);
        Assert.Equal(2, patchedSlots.Count);
        Assert.Contains(patchedSlots, s => s.Source == "ابدأ المغامرة");
        Assert.Contains(patchedSlots, s => s.Source == "Exit Game");
        Assert.DoesNotContain(patchedSlots, s => s.Source == "Spiel beenden");

        // 4. Verify fallback path rewrite when target locale ("ru") is not listed in the same pak
        var ruResult = UnrealPakFormat.BuildPatchedLocresEntries(pakPath, translations, targetLocaleCode: "ru");
        var ruPatch = Assert.Single(ruResult.PatchedFiles, f => f.RelativePath.EndsWith(".locres", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Content/Localization/Game/ru/Game.locres", ruPatch.RelativePath);
    }

    [Fact]
    public void GodotTranslationApplyWithLocaleOverrideUpdatesLocalePreservesHashTableAndKeepsEnglishFallback()
    {
        // SMAZ codes: 72="The", 0=" ", 65="w", 6="o", 12="r", 22="l", 24="d" -> "The world"
        byte[] smazWorld = [72, 0, 65, 6, 12, 22, 24];
        byte[] rawHello = Encoding.UTF8.GetBytes("Hello Hero!");
        byte[] stringsPool = [.. smazWorld, .. rawHello];

        int[] expectedHashTable = [-1, 0, -1];
        int[] bucketTable =
        [
            2, unchecked((int)0x01000193u),
            unchecked((int)0x11223344u), 0, smazWorld.Length, 9,
            unchecked((int)0x55667788u), smazWorld.Length, rawHello.Length, rawHello.Length
        ];

        byte[] englishOpt = BuildSyntheticGodotOptimizedTranslation("en", expectedHashTable, bucketTable, stringsPool);
        byte[] englishSnapshot = (byte[])englishOpt.Clone();

        Assert.Equal("en", GodotTranslationFormat.ReadLocale(englishOpt));

        var fmt = GodotTranslationFormat.Instance;
        var slots = fmt.Extract(englishOpt);
        Assert.Equal(2, slots.Count);
        Assert.Equal("The world", slots[0].Source);
        Assert.Equal("Hello Hero!", slots[1].Source);

        byte[] russianSlotArabic = fmt.ApplyWithLocaleOverride(
            englishOpt,
            new Dictionary<string, string> { [slots[0].Locator] = "العالم الجميل" },
            targetLocaleCode: "ru");

        // Original English buffer is untouched
        Assert.Equal(englishSnapshot, englishOpt);
        Assert.Equal("en", GodotTranslationFormat.ReadLocale(englishOpt));

        // Rebuilt translation has locale="ru", preserved hash_table/bucket invariants, Arabic + English fallback
        Assert.Equal("ru", GodotTranslationFormat.ReadLocale(russianSlotArabic));
        var reExtracted = fmt.Extract(russianSlotArabic);
        Assert.Equal(2, reExtracted.Count);
        Assert.Equal("العالم الجميل", reExtracted[0].Source);
        Assert.Equal(slots[0].Locator, reExtracted[0].Locator);
        Assert.Equal("Hello Hero!", reExtracted[1].Source);
        Assert.Equal(slots[1].Locator, reExtracted[1].Locator);

        // Verify binary hash_table, bucket.size, bucket.func, elem.key, and comp_size == uncomp_size directly
        var (parsedHashTable, parsedBucketTable) = ReadGodotOptimizedTables(russianSlotArabic);
        Assert.Equal(expectedHashTable, parsedHashTable);
        Assert.Equal(2, parsedBucketTable[0]);                           // bucket.size untouched
        Assert.Equal(unchecked((int)0x01000193u), parsedBucketTable[1]); // bucket.func untouched
        Assert.Equal(unchecked((int)0x11223344u), parsedBucketTable[2]); // elem[0].key untouched
        Assert.Equal(parsedBucketTable[4], parsedBucketTable[5]);        // comp_size == uncomp_size for Arabic UTF-8
        Assert.Equal(unchecked((int)0x55667788u), parsedBucketTable[6]); // elem[1].key untouched
    }

    private static byte[] BuildSyntheticI2ThreeColumnAsset(IReadOnlyList<(string Key, string English, string German, string Russian)> terms)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[28]); // MonoBehaviour header
        WriteAlignedString(ms, "I2Languages");
        ms.Write(new byte[12]); // UserAgrees x2 + Assets.size = 0

        WriteI32LE(ms, terms.Count);
        foreach (var (key, en, de, ru) in terms)
        {
            WriteAlignedString(ms, key);
            WriteI32LE(ms, 0); // TermType = Text
            WriteI32LE(ms, 3); // 3 languages
            WriteAlignedString(ms, en);
            WriteAlignedString(ms, de);
            WriteAlignedString(ms, ru);
            WriteI32LE(ms, 0); // Flags.size
            WriteI32LE(ms, 0); // Languages_Touch.size
        }

        WriteI32LE(ms, 0); // CaseInsensitiveTerms
        WriteI32LE(ms, 1); // OnMissingTranslation
        WriteAlignedString(ms, ""); // mTerm_AppName
        WriteI32LE(ms, 3); // mLanguages.size
        WriteAlignedString(ms, "English"); WriteAlignedString(ms, "en"); WriteI32LE(ms, 0);
        WriteAlignedString(ms, "German"); WriteAlignedString(ms, "de"); WriteI32LE(ms, 0);
        WriteAlignedString(ms, "Russian"); WriteAlignedString(ms, "ru"); WriteI32LE(ms, 0);
        return ms.ToArray();
    }

    private static Dictionary<string, string[]> ReadI2ColumnsByKey(byte[] resourcesBytes)
    {
        var sf = UnitySerializedFile.TryRead(resourcesBytes)!;
        var obj = sf.Objects.Single();
        ReadOnlySpan<byte> data = sf.Slice(obj);
        int pos = 28;
        _ = ReadAlignedString(data, ref pos); // "I2Languages"
        pos += 12; // header before mTerms
        int termCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
        var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (int t = 0; t < termCount; t++)
        {
            string key = ReadAlignedString(data, ref pos);
            pos += 4; // termType
            int langCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            string[] langs = new string[langCount];
            for (int l = 0; l < langCount; l++)
                langs[l] = ReadAlignedString(data, ref pos);
            int flagsCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            pos += (flagsCount + 3) & ~3;
            int touchCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            for (int l = 0; l < touchCount; l++)
                _ = ReadAlignedString(data, ref pos);
            result[key] = langs;
        }
        return result;
    }

    private static byte[] BuildSyntheticStringTableBundle(string tableName, string localeCode, IReadOnlyList<(long Id, string Text)> entries)
    {
        using var objMs = new MemoryStream();
        objMs.Write(new byte[28]); // m_GameObject(12) + m_Enabled(4) + m_Script(12)
        WriteAlignedString(objMs, tableName);
        WriteAlignedString(objMs, localeCode);
        objMs.Write(new byte[12]); // m_SharedData
        WriteI32LE(objMs, 0); // m_Metadata.m_Items.size
        WriteI32LE(objMs, entries.Count);
        foreach (var (id, text) in entries)
        {
            WriteI64LE(objMs, id);
            WriteAlignedString(objMs, text);
            WriteI32LE(objMs, 0); // entry m_Metadata.m_Items.size
        }
        WriteI32LE(objMs, 0); // references tail
        byte[] tableObj = objMs.ToArray();

        byte[] cab = BuildSerializedFileV22WithStringTableTypeTree(pathId: 1001, objectData: tableObj);
        var bundle = new UnityFsBundle
        {
            Version = 8,
            UnityVersion = "5.x.x",
            UnityRevision = "6000.3.8f1",
            Flags = 0x243u,
            DataHash = new byte[16]
        };
        return bundle.Write([new UnityFsNode("CAB-stringtable", 4u, cab)], out _);
    }

    private static byte[] BuildSerializedFileV22WithStringTableTypeTree(long pathId, byte[] objectData)
    {
        (string TypeName, string FieldName)[] treeNodes =
        [
            ("LocaleIdentifier", "m_LocaleId"),
            ("TableEntryData", "m_TableData"),
            ("string", "m_Localized"),
            ("SInt64", "m_Id"),
            ("SInt64", "rid")
        ];

        using var strBufMs = new MemoryStream();
        var offsets = new (uint TypeOff, uint NameOff)[treeNodes.Length];
        for (int i = 0; i < treeNodes.Length; i++)
        {
            uint tOff = (uint)strBufMs.Position;
            strBufMs.Write(Encoding.UTF8.GetBytes(treeNodes[i].TypeName));
            strBufMs.WriteByte(0);
            uint nOff = (uint)strBufMs.Position;
            strBufMs.Write(Encoding.UTF8.GetBytes(treeNodes[i].FieldName));
            strBufMs.WriteByte(0);
            offsets[i] = (tOff, nOff);
        }
        byte[] strBuf = strBufMs.ToArray();

        using var meta = new MemoryStream();
        meta.Write(Encoding.UTF8.GetBytes("6000.3.8f1\0"));
        WriteI32LE(meta, 19); // targetPlatform
        meta.WriteByte(1);    // enableTypeTree = true
        WriteI32LE(meta, 1);  // typeCount = 1

        WriteI32LE(meta, 114); // classId = MonoBehaviour
        meta.WriteByte(0);     // stripped
        meta.Write([0xFF, 0xFF]); // scriptTypeIndex
        meta.Write(new byte[16]); // m_ScriptID
        meta.Write(new byte[16]); // m_OldTypeHash

        WriteI32LE(meta, treeNodes.Length);
        WriteI32LE(meta, strBuf.Length);
        for (int i = 0; i < treeNodes.Length; i++)
        {
            byte[] node = new byte[32];
            node[2] = 1; // level
            BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(4), offsets[i].TypeOff);
            BinaryPrimitives.WriteUInt32LittleEndian(node.AsSpan(8), offsets[i].NameOff);
            BinaryPrimitives.WriteInt32LittleEndian(node.AsSpan(12), -1);
            meta.Write(node);
        }
        meta.Write(strBuf);
        WriteI32LE(meta, 0); // typeDependencies count (format >= 21)

        WriteI32LE(meta, 1); // objectCount = 1
        while (meta.Position % 4 != 0) meta.WriteByte(0);
        WriteI64LE(meta, pathId);
        WriteI64LE(meta, 0); // byteStart
        WriteU32LE(meta, (uint)objectData.Length);
        WriteI32LE(meta, 0); // typeIndex = 0
        byte[] metaBytes = meta.ToArray();

        int dataOffset = (48 + metaBytes.Length + 15) & ~15;
        int totalSize = dataOffset + objectData.Length;
        byte[] file = new byte[totalSize];
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8), 22);
        file[16] = 0;
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(20), metaBytes.Length);
        BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(24), totalSize);
        BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(32), dataOffset);
        Buffer.BlockCopy(metaBytes, 0, file, 48, metaBytes.Length);
        Buffer.BlockCopy(objectData, 0, file, dataOffset, objectData.Length);
        return file;
    }

    private static byte[] BuildSerializedFileV22Simple(int classId, long pathId, byte[] objectData)
    {
        using var meta = new MemoryStream();
        meta.Write(Encoding.UTF8.GetBytes("6000.3.8f1\0"));
        WriteI32LE(meta, 19);
        meta.WriteByte(0); // enableTypeTree = false
        WriteI32LE(meta, 1);
        WriteI32LE(meta, classId);
        meta.WriteByte(0);
        meta.Write([0xFF, 0xFF]);
        if (classId == 114) meta.Write(new byte[16]);
        meta.Write(new byte[16]);
        WriteI32LE(meta, 1);
        while (meta.Position % 4 != 0) meta.WriteByte(0);
        WriteI64LE(meta, pathId);
        WriteI64LE(meta, 0);
        WriteU32LE(meta, (uint)objectData.Length);
        WriteI32LE(meta, 0);
        byte[] metaBytes = meta.ToArray();

        int dataOffset = (48 + metaBytes.Length + 15) & ~15;
        int totalSize = dataOffset + objectData.Length;
        byte[] file = new byte[totalSize];
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(8), 22);
        file[16] = 0;
        BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(20), metaBytes.Length);
        BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(24), totalSize);
        BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(32), dataOffset);
        Buffer.BlockCopy(metaBytes, 0, file, 48, metaBytes.Length);
        Buffer.BlockCopy(objectData, 0, file, dataOffset, objectData.Length);
        return file;
    }

    private static byte[] BuildSyntheticGodotOptimizedTranslation(string locale, int[] hashTable, int[] bucketTable, byte[] stringsPool)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        w.Write("RSRC"u8);
        w.Write(0u);
        w.Write(0u);
        w.Write(4u); w.Write(5u); w.Write(5u);
        WriteGodotUString(w, "OptimizedTranslation");
        w.Write(0ul);
        w.Write(2u);
        w.Write(123456789L);
        w.Write(new byte[11 * 4]);

        string[] strTable = ["locale", "hash_table", "bucket_table", "strings"];
        w.Write((uint)strTable.Length);
        foreach (string s in strTable) WriteGodotUString(w, s);

        w.Write(0u);
        w.Write(1u);
        WriteGodotUString(w, "local://0");
        long ofsPos = ms.Position;
        w.Write(0ul);

        long bodyStart = ms.Position;
        WriteGodotUString(w, "OptimizedTranslation");
        w.Write(4u);

        w.Write(0u); w.Write(5u); WriteGodotAligned(w, locale);

        w.Write(1u); w.Write(32u);
        w.Write((uint)hashTable.Length);
        foreach (int h in hashTable) w.Write(h);

        w.Write(2u); w.Write(32u);
        w.Write((uint)bucketTable.Length);
        foreach (int b in bucketTable) w.Write(b);

        w.Write(3u); w.Write(31u);
        w.Write((uint)stringsPool.Length);
        w.Write(stringsPool);
        int spPad = (4 - (stringsPool.Length % 4)) % 4;
        if (spPad > 0) w.Write(new byte[spPad]);

        w.Write("RSRC"u8);
        w.Flush();
        ms.Position = ofsPos;
        w.Write((ulong)bodyStart);
        w.Flush();
        return ms.ToArray();
    }

    private static (int[] HashTable, int[] BucketTable) ReadGodotOptimizedTables(byte[] rsrcBytes)
    {
        using var ms = new MemoryStream(rsrcBytes, writable: false);
        using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
        ms.Position = 4; // RSRC
        ms.Position += 20; // bigEndian, real64, major, minor, formatVersion
        _ = ReadGodotUString(r); // resType
        _ = r.ReadUInt64(); // importmd_ofs
        _ = r.ReadUInt32(); // flags
        _ = r.ReadInt64();  // uid
        ms.Position += 11 * 4;

        uint strCount = r.ReadUInt32();
        string[] strTable = new string[strCount];
        for (uint i = 0; i < strCount; i++) strTable[i] = ReadGodotUString(r);

        uint extCount = r.ReadUInt32();
        Assert.Equal(0u, extCount);
        uint intCount = r.ReadUInt32();
        Assert.Equal(1u, intCount);
        _ = ReadGodotUString(r);
        ulong objOff = r.ReadUInt64();

        ms.Position = (long)objOff;
        _ = ReadGodotUString(r); // objectType
        uint propCount = r.ReadUInt32();
        int[]? hashTable = null;
        int[]? bucketTable = null;
        for (uint i = 0; i < propCount; i++)
        {
            uint nameIdx = r.ReadUInt32();
            string propName = strTable[nameIdx];
            uint variantType = r.ReadUInt32();
            if (variantType == 5u)
            {
                int len = checked((int)r.ReadUInt32());
                r.ReadBytes(len);
                int pad = (4 - (len % 4)) % 4;
                if (pad > 0) r.ReadBytes(pad);
            }
            else if (variantType == 32u)
            {
                int count = checked((int)r.ReadUInt32());
                int[] arr = new int[count];
                for (int k = 0; k < count; k++) arr[k] = r.ReadInt32();
                if (propName == "hash_table") hashTable = arr;
                else if (propName == "bucket_table") bucketTable = arr;
            }
            else if (variantType == 31u)
            {
                int len = checked((int)r.ReadUInt32());
                r.ReadBytes(len);
                int pad = (4 - (len % 4)) % 4;
                if (pad > 0) r.ReadBytes(pad);
            }
        }
        return (hashTable!, bucketTable!);
    }

    private static void WriteGodotUString(BinaryWriter bw, string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        bw.Write((uint)(b.Length + 1));
        bw.Write(b);
        bw.Write((byte)0);
    }

    private static string ReadGodotUString(BinaryReader br)
    {
        int len = checked((int)br.ReadUInt32());
        byte[] data = br.ReadBytes(len);
        return Encoding.UTF8.GetString(data, 0, len > 0 && data[^1] == 0 ? len - 1 : len);
    }

    private static void WriteGodotAligned(BinaryWriter bw, string s)
    {
        byte[] b = Encoding.UTF8.GetBytes(s);
        bw.Write((uint)b.Length);
        bw.Write(b);
        int pad = (4 - (b.Length % 4)) % 4;
        if (pad > 0) bw.Write(new byte[pad]);
    }

    private static string ReadAlignedString(ReadOnlySpan<byte> data, ref int pos)
    {
        int len = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]);
        pos += 4;
        string s = Encoding.UTF8.GetString(data.Slice(pos, len));
        pos += (len + 3) & ~3;
        return s;
    }

    private static void WriteAlignedString(Stream s, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        WriteI32LE(s, utf8.Length);
        s.Write(utf8);
        int pad = (4 - (utf8.Length % 4)) % 4;
        if (pad > 0) s.Write(new byte[pad]);
    }

    private static void WriteI32LE(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); s.Write(b); }
    private static void WriteU32LE(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); s.Write(b); }
    private static void WriteI64LE(Stream s, long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, v); s.Write(b); }
}
