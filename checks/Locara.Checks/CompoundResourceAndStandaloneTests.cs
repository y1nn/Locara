using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

/// <summary>
/// Wave 1-C regressions: complete output pair for standalone split Unreal UStringTable (H2), composite
/// .uasset + .uexp freshness fingerprint (H3), unified physical disk path for standalone single-file sources (M1),
/// and the explicit unextracted marker for lazily skipped files (M2).
/// </summary>
public sealed class CompoundResourceAndStandaloneTests
{
    private const string ArabicPlay = "ابدأ البعثة";
    private const string ArabicSettings = "الإعدادات";

    [Fact]
    public void ResolveDiskPathUsesCombinedPathForFoldersAndTheSourceItselfForStandaloneFiles()
    {
        using var ws = new TempWorkspace();
        string folder = Directory.CreateDirectory(ws.PathOf("folder")).FullName;
        string file = ws.PathOf("single.bin");
        File.WriteAllBytes(file, [1]);

        Assert.Equal(Path.Combine(folder, "a", "b.txt"), ProjectService.ResolveDiskPath(folder, Path.Combine("a", "b.txt")));
        Assert.Equal(file, ProjectService.ResolveDiskPath(file, "single.bin"));
    }

    [Fact]
    public void SplitProbeRejectsMismatchedCompanionBeforeAllocatingItsContents()
    {
        using var ws = new TempWorkspace();
        var (header, _) = BuildSplitStringTable("Menu", [("Play", "Start Expedition")]);
        string path = ws.PathOf("Menu.uasset");
        File.WriteAllBytes(path, header);
        using (var stream = File.Create(Path.ChangeExtension(path, ".uexp")))
            stream.SetLength(8 * 1024 * 1024);
        long start = GC.GetAllocatedBytesForCurrentThread();
        Assert.False(UnrealStringTableFormat.HasStringTable(path));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - start < 1024 * 1024);
    }

    [Fact]
    public void StandaloneSplitUassetSourceBuildsCompleteUassetUexpPairWithManifestAndMatchingSerialSize()
    {
        using var ws = new TempWorkspace();
        var (uasset, uexp) = BuildSplitStringTable("UI_MainMenu",
            [("Btn_Play", "Start Expedition"), ("Btn_Settings", "Settings")]);
        string dir = Directory.CreateDirectory(ws.PathOf("ue-single")).FullName;
        string uassetPath = Path.Combine(dir, "ST_Menu.uasset");
        File.WriteAllBytes(uassetPath, uasset);
        File.WriteAllBytes(Path.ChangeExtension(uassetPath, ".uexp"), uexp);

        using var store = ProjectStore.Create(ws.PathOf("ue-single-proj"), "UESingle", uassetPath);
        var service = new ProjectService(store);
        var scan = service.Scan();
        Assert.Equal(1, scan.Files);
        Assert.Equal(2, scan.Units);

        TranslateAll(store);

        var plan = service.Preview(final: true);
        BuildResult build = service.Build(ws.PathOf("ue-single-out"), final: true, reviewed: plan);

        string resources = Path.Combine(build.Directory, "resources");
        string outUasset = Path.Combine(resources, "ST_Menu.uasset");
        string outUexp = Path.Combine(resources, "ST_Menu.uexp");
        Assert.True(File.Exists(outUasset), "rebuilt .uasset missing");
        Assert.True(File.Exists(outUexp), "rebuilt .uexp missing (incomplete output pair)");
        Assert.Equal(2, Directory.GetFiles(resources).Length);

        byte[] newUasset = File.ReadAllBytes(outUasset);
        byte[] newUexp = File.ReadAllBytes(outUexp);
        Assert.NotEqual(uexp, newUexp);
        Assert.Equal(uasset, File.ReadAllBytes(uassetPath)); // source untouched

        // SerialSize in the rebuilt .uasset must equal the rebuilt export payload (uexp minus the 4-byte package tag).
        long expectedSerialSize = newUexp.Length - 4;
        Assert.True(ContainsInt64(newUasset, expectedSerialSize), "SerialSize does not match rebuilt .uexp payload");
        long originalSerialSize = uexp.Length - 4;
        if (originalSerialSize != expectedSerialSize)
            Assert.False(ContainsInt64(newUasset, originalSerialSize), "stale SerialSize left in rebuilt .uasset");

        var reExtracted = UnrealStringTableFormat.ExtractFromFiles(outUasset, outUexp);
        Assert.Equal(ArabicPlay, reExtracted.Single(s => s.Locator.EndsWith(":Btn_Play")).Source);
        Assert.Equal(ArabicSettings, reExtracted.Single(s => s.Locator.EndsWith(":Btn_Settings")).Source);

        // install.json (InstallManifest) and manifest.json both list the matched pair.
        var install = JsonSerializer.Deserialize<InstallManifest>(File.ReadAllText(Path.Combine(build.Directory, "install.json")))!;
        Assert.Equal("resources", install.Payload);
        var change = install.Changes.ToDictionary(c => c.Path, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ST_Menu.uasset", change.Keys);
        Assert.Contains("ST_Menu.uexp", change.Keys);
        Assert.Equal(PackageInstaller.FileHash(outUasset), change["ST_Menu.uasset"].LocalizedHash);
        Assert.Equal(PackageInstaller.FileHash(outUexp), change["ST_Menu.uexp"].LocalizedHash);
        Assert.Equal(PackageInstaller.FileHash(uassetPath), change["ST_Menu.uasset"].OriginalHash);
        Assert.Equal(PackageInstaller.FileHash(Path.ChangeExtension(uassetPath, ".uexp")), change["ST_Menu.uexp"].OriginalHash);

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(build.Directory, "manifest.json")));
        var listed = manifest.RootElement.GetProperty("files").EnumerateArray()
            .Select(f => f.GetProperty("path").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("ST_Menu.uasset", listed);
        Assert.Contains("ST_Menu.uexp", listed);
    }

    [Fact]
    public void ChangingOnlyUexpInvalidatesFreshnessAndRescanPicksUpTheNewEnglishText()
    {
        using var ws = new TempWorkspace();
        var (uasset, uexp) = BuildSplitStringTable("UI_MainMenu",
            [("Btn_Play", "Start Expedition"), ("Btn_Settings", "Settings")]);
        string game = Directory.CreateDirectory(ws.PathOf("ue-h3")).FullName;
        string contentDir = Directory.CreateDirectory(Path.Combine(game, "MyGame", "Content", "Localization")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "MyGame", "Content", "Paks"));
        File.WriteAllBytes(Path.Combine(game, "MyGame", "Content", "Paks", "dummy.pak"), new byte[16]);
        string uassetPath = Path.Combine(contentDir, "ST_Menu.uasset");
        string uexpPath = Path.Combine(contentDir, "ST_Menu.uexp");
        File.WriteAllBytes(uassetPath, uasset);
        File.WriteAllBytes(uexpPath, uexp);

        using var store = ProjectStore.Create(ws.PathOf("ue-h3-proj"), "UEH3", game);
        var service = new ProjectService(store);
        Assert.Equal(2, service.Scan().Units);
        TranslateAll(store);
        var changedBefore = NormalizedChanged(service.Preview(final: true));
        Assert.Contains("MyGame/Content/Localization/ST_Menu.uasset", changedBefore);
        Assert.Contains("MyGame/Content/Localization/ST_Menu.uexp", changedBefore);

        // Equal-length English edit under an existing key, only in the .uexp.
        byte[] oldText = Encoding.ASCII.GetBytes("Start Expedition");
        byte[] newText = Encoding.ASCII.GetBytes("Begin Expedition");
        Assert.Equal(oldText.Length, newText.Length);
        byte[] edited = (byte[])uexp.Clone();
        int at = edited.AsSpan().IndexOf(oldText);
        Assert.True(at >= 0);
        newText.CopyTo(edited.AsSpan(at));
        Assert.Equal(uexp.Length, edited.Length);
        File.WriteAllBytes(uexpPath, edited);
        Assert.Equal(uasset, File.ReadAllBytes(uassetPath)); // .uasset byte-identical

        Assert.Throws<InvalidOperationException>(() => service.Preview(final: true));
        Assert.Throws<InvalidOperationException>(() => service.Build(ws.PathOf("ue-h3-out"), final: true));

        service.Scan();
        var play = store.Units().Single(u => u.Locator.EndsWith(":Btn_Play", StringComparison.Ordinal));
        Assert.Equal("Begin Expedition", play.Source);
    }

    [Fact]
    public void StandaloneGameMakerDiagnosticPreservesInput()
    {
        using var ws = new TempWorkspace();
        string path = ws.PathOf("data.win");
        byte[] original = BuildMinimalDataWin();
        File.WriteAllBytes(path, original);
        using var store = ProjectStore.Create(ws.PathOf("project"), "Demo", path);
        var service = new ProjectService(store);
        service.Scan();
        var sample = service.DiagnosticSamples().First();
        var test = service.BuildDiagnostic(ws.PathOf("probe"), [sample.Id]);
        var rows = GameMakerDataWinFormat.ExtractFromFile(Path.Combine(test.Package.Directory, "resources", "data.win"));
        Assert.Contains(rows, r => r.Source == sample.Probe);
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void StandaloneDataWinSourceScansPreviewsAndBuildsWithoutDoubledPath()
    {
        using var ws = new TempWorkspace();
        string dir = Directory.CreateDirectory(ws.PathOf("gm-single")).FullName;
        string dataWin = Path.Combine(dir, "data.win");
        File.WriteAllBytes(dataWin, BuildMinimalDataWin());

        using var store = ProjectStore.Create(ws.PathOf("gm-single-proj"), "GMSingle", dataWin);
        var service = new ProjectService(store);
        var scan = service.Scan();
        Assert.Equal(1, scan.Files);
        Assert.True(scan.Units >= 2, "expected the human STRG strings to be extracted");

        const string arabicStart = "ابدأ اللعبة";
        var start = store.Units("Start Game").Single();
        start.Target = arabicStart;
        store.Save(start, approve: true);

        var plan = service.Preview(final: true);
        Assert.Equal(["data.win"], plan.ChangedFiles);
        BuildResult build = service.Build(ws.PathOf("gm-single-out"), final: true, reviewed: plan);
        Assert.Equal(1, build.Translations);

        string built = Path.Combine(build.Directory, "resources", "data.win");
        Assert.True(File.Exists(built));
        var slots = GameMakerDataWinFormat.ExtractFromFile(built);
        Assert.Equal(arabicStart, slots.Single(s => s.Locator == start.Locator).Source);
        Assert.DoesNotContain(slots, s => s.Source == "Start Game");
    }

    [Fact]
    public void LazySkippedSecondaryLocaleIsExtractedOnNextScanOnceItBecomesEligibleWithoutByteChanges()
    {
        using var ws = new TempWorkspace();
        string en = "{\"menu.play\":\"Play Game\",\"menu.quit\":\"Quit Game\",\"menu.options\":\"Game Options\"}";
        string fr = "{\"menu.play\":\"Jouer au jeu\",\"menu.quit\":\"Quitter le jeu\",\"menu.options\":\"Options du jeu\"}";
        string game = Directory.CreateDirectory(ws.PathOf("m2-game")).FullName;
        File.WriteAllText(Path.Combine(game, "en.json"), en);
        File.WriteAllText(Path.Combine(game, "fr.json"), fr);

        using var store = ProjectStore.Create(ws.PathOf("m2-proj"), "M2", game);
        var service = new ProjectService(store);
        service.Scan();
        var first = store.Units().Select(u => u.Source).ToList();
        Assert.Contains("Play Game", first);
        Assert.DoesNotContain(first, s => s.Contains("Jouer", StringComparison.Ordinal)); // fr.json lazy-skipped: 0 active units

        File.Delete(Path.Combine(game, "en.json"));
        service.Scan();
        var afterRemoval = store.Units().ToList();
        Assert.NotEmpty(afterRemoval);

        string fresh = Directory.CreateDirectory(ws.PathOf("m2-fresh")).FullName;
        File.WriteAllText(Path.Combine(fresh, "fr.json"), fr);
        using var freshStore = ProjectStore.Create(ws.PathOf("m2-fresh-proj"), "M2Fresh", fresh);
        new ProjectService(freshStore).Scan();
        var expected = freshStore.Units().Select(u => (u.Locator, u.Source)).Order().ToList();

        Assert.Equal(expected, afterRemoval.Select(u => (u.Locator, u.Source)).Order().ToList());
        Assert.Contains(afterRemoval, u => u.Source == "Jouer au jeu");
    }

    private static void TranslateAll(ProjectStore store)
    {
        foreach (var u in store.Units())
        {
            u.Target = u.Source == "Start Expedition" ? ArabicPlay : ArabicSettings;
            store.Save(u, approve: true);
        }
    }

    private static string[] NormalizedChanged(PackagePreview plan) =>
        plan.ChangedFiles.Select(p => p.Replace('\\', '/')).ToArray();

    private static bool ContainsInt64(byte[] bytes, long value)
    {
        Span<byte> needle = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(needle, value);
        return bytes.AsSpan().IndexOf(needle) >= 0;
    }

    // ---- minimal GameMaker data.win: FORM + GEN8 (108 bytes) + STRG ----
    private static byte[] BuildMinimalDataWin()
    {
        string[] strings =
        [
            "chronicles", "Default", "ChroniclesGame", "Chronicles of Dawn",
            "Press Enter to begin your journey.", "Start Game", "Welcome to the ancient village, traveler!", "Inventory Full"
        ];
        const int Gen8Size = 108;
        int strgHeader = 8 + 8 + Gen8Size;
        int tableStart = strgHeader + 8 + 4;
        int cursor = tableStart + strings.Length * 4;
        var offsets = new uint[strings.Length];
        var entries = new List<byte[]>();
        for (int i = 0; i < strings.Length; i++)
        {
            offsets[i] = (uint)cursor;
            byte[] utf8 = Encoding.UTF8.GetBytes(strings[i]);
            using var entry = new MemoryStream();
            entry.Write(BitConverter.GetBytes((uint)utf8.Length));
            entry.Write(utf8);
            entry.WriteByte(0);
            while (entry.Length % 4 != 0) entry.WriteByte(0);
            entries.Add(entry.ToArray());
            cursor += (int)entry.Length;
        }

        using var ms = new MemoryStream();
        ms.Write("FORM"u8);
        ms.Write(new byte[4]);
        ms.Write("GEN8"u8);
        ms.Write(BitConverter.GetBytes((uint)Gen8Size));
        byte[] gen8 = new byte[Gen8Size];
        gen8[1] = 17;
        BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(4), offsets[0] + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(8), offsets[1] + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(40), offsets[2] + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(60), 1280);
        BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(64), 720);
        BinaryPrimitives.WriteUInt32LittleEndian(gen8.AsSpan(100), offsets[3] + 4);
        ms.Write(gen8);
        Assert.Equal(strgHeader, (int)ms.Position);

        ms.Write("STRG"u8);
        ms.Write(BitConverter.GetBytes((uint)(cursor - (strgHeader + 8))));
        ms.Write(BitConverter.GetBytes((uint)strings.Length));
        foreach (uint offset in offsets) ms.Write(BitConverter.GetBytes(offset));
        foreach (byte[] entry in entries) ms.Write(entry);

        byte[] bytes = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    // ---- synthetic cooked split UStringTable (.uasset + .uexp), same layout as ExpandedFormatsAndEnginesTests ----
    private static (byte[] Uasset, byte[] Uexp) BuildSplitStringTable(string tableNamespace, (string Key, string Value)[] entries)
    {
        var names = new List<string> { "None", "StringTable", "ST_Menu" };

        byte[] payload;
        using (var pms = new MemoryStream())
        {
            WriteI32(pms, 0);
            WriteI32(pms, 0);
            WriteI32(pms, 0);
            UnrealLocresFormat.WriteFString(pms, tableNamespace);
            WriteI32(pms, entries.Length);
            foreach (var (k, v) in entries)
            {
                UnrealLocresFormat.WriteFString(pms, k);
                UnrealLocresFormat.WriteFString(pms, v);
            }
            WriteI32(pms, 0); // no meta groups
            payload = pms.ToArray();
        }

        byte[] uexp = new byte[payload.Length + 4];
        Buffer.BlockCopy(payload, 0, uexp, 0, payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(uexp.AsSpan(payload.Length), 0x9E2A83C1u);

        using var hms = new MemoryStream();
        WriteU32(hms, 0x9E2A83C1u);
        WriteI32(hms, -7);
        WriteI32(hms, 864);
        WriteI32(hms, 522);
        WriteI32(hms, 0);
        WriteI32(hms, 0);

        long totalHeaderSizePos = hms.Position;
        WriteI32(hms, 0);
        UnrealLocresFormat.WriteFString(hms, "None");
        WriteU32(hms, 0x80000000u);

        long nameCountPos = hms.Position;
        WriteI32(hms, names.Count);
        WriteI32(hms, 0);

        WriteI32(hms, 0);
        WriteI32(hms, 0);

        long exportCountPos = hms.Position;
        WriteI32(hms, 1);
        WriteI32(hms, 0);
        WriteI32(hms, 1);
        WriteI32(hms, 0);
        WriteI32(hms, 0);
        hms.Write(new byte[64]);

        int nameOffset = (int)hms.Position;
        foreach (string n in names)
        {
            UnrealLocresFormat.WriteFString(hms, n);
            WriteU32(hms, 0);
        }

        int importOffset = (int)hms.Position;
        WriteI32(hms, 0); WriteI32(hms, 0);
        WriteI32(hms, 0); WriteI32(hms, 0);
        WriteI32(hms, 0);
        WriteI32(hms, 1); WriteI32(hms, 0);

        int exportOffset = (int)hms.Position;
        WriteI32(hms, -1);
        WriteI32(hms, 0);
        WriteI32(hms, 0);
        WriteI32(hms, 0);
        WriteI32(hms, 2); WriteI32(hms, 0);
        WriteU32(hms, 0);
        WriteI64(hms, payload.LongLength);
        long serialOffsetPos = hms.Position;
        WriteI64(hms, 0);
        hms.Write(new byte[60]);

        int totalHeaderSize = (int)hms.Position;
        hms.Position = totalHeaderSizePos; WriteI32(hms, totalHeaderSize);
        hms.Position = nameCountPos + 4; WriteI32(hms, nameOffset);
        hms.Position = exportCountPos + 4; WriteI32(hms, exportOffset);
        hms.Position = exportCountPos + 12; WriteI32(hms, importOffset);
        hms.Position = serialOffsetPos; WriteI64(hms, totalHeaderSize);
        return (hms.ToArray(), uexp);

        static void WriteI32(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); s.Write(b); }
        static void WriteU32(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); s.Write(b); }
        static void WriteI64(Stream s, long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, v); s.Write(b); }
    }
}
