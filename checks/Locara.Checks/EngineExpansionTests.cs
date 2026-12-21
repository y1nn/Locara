using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class EngineExpansionTests
{
    private const string SourcePath = "resource/interface_english.txt";
    private const string CreationPath = "Data/Strings/Fixture_en.strings";
    private const string ValveOriginal = "Welcome, %s1!\\nScore: %d2";
    private const string ValveTarget = "أهلاً، %s1!\nالنتيجة: %d2 مع \"اقتباس\" و \\.";
    private const string ValveTargetInFile = "أهلاً، %s1!\\nالنتيجة: %d2 مع \\\"اقتباس\\\" و \\\\.";
    private const string CreationOriginal = "Welcome, <Alias=Player>!";
    private const string CreationTarget = "أهلاً بك، <Alias=Player>!";

    private const string ValveCatalog = "// Synthetic catalog\r\n"
        + "#base \"strings_base.txt\"\n"
        + "\"lang\"\r\n{\r\n  \"Language\" \"English\"\r\n"
        + "  \"Metadata\" { \"Test\" \"Untouched metadata\" }\r\n"
        + "  \"Tokens\"\n  {\r\n"
        + "    \"Menu_Greeting\"\t\"" + ValveOriginal + "\" [$WIN32] // keep condition\r\n"
        + "    Menu_Exit \"Exit \\\"safely\\\"\" // keep this comment\n"
        + "    \"Game_Empty\" \"\"\r\n  }\r\n}";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SourceCatalogRewritesOnlyOneTokenAndPreservesEncodingAndTrivia(int encodingKind)
    {
        Encoding encoding = encodingKind switch
        {
            0 => new UTF8Encoding(false, true),
            1 => new UTF8Encoding(true, true),
            2 => new UnicodeEncoding(false, true, true),
            _ => new UnicodeEncoding(true, true, true)
        };
        var original = WireText(ValveCatalog, encoding);
        var format = Assert.IsType<SourceKeyValuesFormat>(Formats.For(SourcePath));
        Assert.Collection(format.Extract(original),
            entry =>
            {
                Assert.Equal("key:Menu_Greeting", entry.Locator);
                Assert.Equal("Welcome, %s1!\nScore: %d2", entry.Source);
            },
            entry => Assert.Equal("Exit \"safely\"", entry.Source));

        var rewritten = format.Apply(original, new Dictionary<string, string> { ["key:Menu_Greeting"] = ValveTarget });
        string expected = ValveCatalog.Replace(ValveOriginal, ValveTargetInFile, StringComparison.Ordinal);
        // Compare independently authored wire bytes, including BOM, mixed EOLs, conditions and untouched values.
        Assert.Equal(WireText(expected, encoding), rewritten);
        Assert.Same(original, format.Apply(original, new Dictionary<string, string>()));
        Assert.Throws<InvalidDataException>(() => format.Apply(original,
            new Dictionary<string, string> { ["key:Menu_Greeting"] = "غياب أحد الرموز %d2" }));
    }

    [Theory]
    [InlineData("\"lang\" { \"Tokens\" { \"A\" \"start\" \"a\" \"duplicate\" } }")]
    [InlineData("\"lang\" { \"Tokens\" { \"A\" \"unclosed\" }")]
    [InlineData("\"lang\" { \"Tokens\" { \"A\" \"unterminated } }")]
    [InlineData("\"lang\" { \"Language\" \"English\" }")]
    [InlineData("\"lang\" { \"Tokens\" { \"A\" \"broken condition\" [WIN32 } }")]
    public void SourceCatalogRejectsInvalidOrAmbiguousLayouts(string input)
        => Assert.Throws<InvalidDataException>(() => SourceKeyValuesFormat.Instance.Extract(Encoding.UTF8.GetBytes(input)));

    [Fact]
    public void SourceTokensPreserveFullSubstitutionNamesAndExistingEngineRules()
    {
        const string input = "%s1 %d2 %player_name% %d {count} \\V[12] \\!";
        var masked = Tokens.Mask(input, "source");
        Assert.Equal(new[] { "%s1", "%d2", "%player_name%", "%d", "{count}", "\\V[12]" }, masked.Map.Values);
        Assert.Equal(input, Tokens.Restore(masked.Text, masked.Map));
        Assert.NotEmpty(Tokens.Validate("Player %s1", "لاعب %s2", "source"));

        Assert.Equal(new[] { "%d", "%d", "%s", "\\V[12]", "{count}" }, Tokens.Find(input, "generic"));
        Assert.Equal(new[] { "%d", "%d", "%s", "\\!", "\\V[12]", "{count}" }, Tokens.Find(input, "rpgmaker"));
    }

    [Theory]
    [InlineData(".strings")]
    [InlineData(".dlstrings")]
    [InlineData(".ilstrings")]
    public void CreationTableRoundTripsThroughIndependentReaderAndPreservesOtherBytes(string extension)
    {
        bool prefixed = extension != ".strings";
        byte[] original = CreationFixture(prefixed);
        var format = Assert.IsType<CreationStringTableFormat>(Formats.For("Strings/Fixture_english" + extension));
        Assert.Collection(format.Extract(original),
            entry => Assert.Equal(("id:00000007", "Keep café."), (entry.Locator, entry.Source)),
            entry => Assert.Equal(("id:00000002", CreationOriginal), (entry.Locator, entry.Source)),
            entry => Assert.Equal(("id:00000003", CreationOriginal), (entry.Locator, entry.Source)));
        Assert.Same(original, format.Apply(original, new Dictionary<string, string>()));
        byte[] rewritten = format.Apply(original, new Dictionary<string, string> { ["id:00000002"] = CreationTarget });

        var baseline = ReadCreationFixture(original, prefixed);
        var result = ReadCreationFixture(rewritten, prefixed);
        Assert.Equal(new uint[] { 7, 2, 3, 9 }, result.Select(row => row.Id));
        Assert.Equal(new[] { "Keep café.", CreationTarget, CreationOriginal, "" }, result.Select(row => row.Text));
        Assert.Equal(baseline[0].WireRecord, result[0].WireRecord);
        Assert.Equal(baseline[2].WireRecord, result[2].WireRecord);
        Assert.Equal(baseline[3].WireRecord, result[3].WireRecord);
        Assert.Equal(rewritten.Length - original.Length, result[0].Offset - baseline[0].Offset);
        Assert.Equal(new byte[] { 0xA1, 0xA2 }, rewritten.AsSpan(40, 2).ToArray());
        Assert.Equal(new byte[] { 0xF1, 0xF2, 0xF3 },
            rewritten.AsSpan(40 + result[0].Offset - 3, 3).ToArray());
        Assert.Equal(original[^2..], rewritten[^2..]);
        Assert.Throws<InvalidDataException>(() => format.Apply(original,
            new Dictionary<string, string> { ["id:00000002"] = "أهلاً بك" }));
        Assert.Throws<InvalidDataException>(() => format.Apply(original,
            new Dictionary<string, string> { ["id:00000002"] = CreationTarget + "\0" }));
    }

    [Fact]
    public void CreationRejectsInvalidSizesOffsetsDuplicateIdsEncodingsAndTerminators()
    {
        var strings = CreationStringTableFormat.ForPath("Strings/Fixture_english.strings")!;
        var lengthPrefixed = CreationStringTableFormat.ForPath("Strings/Fixture_english.dlstrings")!;
        Assert.Throws<InvalidDataException>(() => strings.Extract(CreationFixture(false)[..^1]));
        Assert.Throws<InvalidDataException>(() => strings.Extract(CreationFixture(false, (bytes, dataStart) =>
            bytes[16] = 7))); // Duplicate ID.
        Assert.Throws<InvalidDataException>(() => strings.Extract(CreationFixture(false, (bytes, dataStart) =>
            bytes[20] = 3))); // Offset overlaps another string.
        Assert.Throws<InvalidDataException>(() => strings.Extract(CreationFixture(false, (bytes, dataStart) =>
            bytes[dataStart + 2] = 0xFF))); // Invalid UTF-8.
        Assert.Throws<InvalidDataException>(() => lengthPrefixed.Extract(CreationFixture(true, (bytes, dataStart) =>
            bytes[dataStart + 2] = 0xFF))); // Invalid length.
        Assert.Throws<InvalidDataException>(() => lengthPrefixed.Extract(CreationFixture(true, (bytes, dataStart) =>
            bytes[dataStart + 2 + 4 + Encoding.UTF8.GetByteCount(CreationOriginal)] = 1))); // Missing NUL.
    }

    [Theory]
    [InlineData(SourcePath, "gameinfo.txt", "source")]
    [InlineData("mods/fixture/resource/interface_english.txt", "mods/fixture/gameinfo.txt", "source")]
    [InlineData(CreationPath, "Data/Fixture.esm", "creation")]
    [InlineData("Strings/Fixture_en.ILSTRINGS", "Fixture.ESP", "creation")]
    public void EngineDetectionRequiresMatchingScopedMarkers(string catalog, string marker, string expected)
    {
        Assert.Equal(expected, Engines.Resolve("auto", [catalog, marker]).Name);
        Assert.Equal("generic", Engines.Resolve("auto", [catalog]).Name);
        Assert.Equal("generic", Engines.Resolve("auto", [marker]).Name);
        Assert.Equal("generic", Engines.Resolve("auto", [catalog, "Other/" + marker]).Name);
        Assert.Equal("unity", Engines.Resolve("auto", [catalog, marker, "Fixture_Data/globalgamemanagers"]).Name);
        Assert.Equal("unreal", Engines.Resolve("auto", [catalog, marker, "Fixture/Content/Paks/fixture.pak"]).Name);
        Assert.Equal("gamemaker", Engines.Resolve("auto", [catalog, marker, "data.win"]).Name);
        Assert.Equal("godot", Engines.Resolve("auto", [catalog, marker, "project.godot"]).Name);
        Assert.Equal("rpgmaker", Engines.Resolve("auto", [catalog, marker, "data/System.json"]).Name);
        Assert.Equal("renpy", Engines.Resolve("auto", [catalog, marker, "game/script.rpyc"]).Name);
    }

    [Fact]
    public void ExistingStringsAndLooseTextKeepTheirFormatEvenOnOverlappingPaths()
    {
        Assert.IsType<StringsFormat>(Formats.For("locales/Fixture_english.strings"));
        Assert.IsType<LocalizationTextFormat>(Formats.For("Languages/Fixture_english.txt"));
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        Write(game, "Strings/Fixture_english.strings",
            WireText("\"Greeting\" = \"Welcome to our test menu!\";\n", Encoding.Unicode));
        Write(game, "Languages/resource/Fixture_english.txt",
            Encoding.UTF8.GetBytes("Caption=Open a new adventure!\r\n"));
        using var store = ProjectStore.Create(ws.PathOf("project"), "Generic fixture", game);
        var service = new ProjectService(store);
        var result = service.Scan();
        Assert.Equal(2, result.Units);
        Assert.Equal("generic", store.Get("scanned_engine"));
        var coverage = service.InspectScanCoverage(ScanCoverageMode.Deep).Resources;
        Assert.Contains(coverage, row => row.Format == "strings" && row.Keys.Count == 1);
        Assert.Contains(coverage, row => row.Format == "loc-txt" && row.Keys.Count == 1);
        foreach (var row in store.Units())
        {
            row.Target = "ابدأ اللعبة";
            store.Save(row, approve: true);
        }
        var build = service.Build(ws.PathOf("output"), overlayOnly: true);
        Assert.Equal(2, service.VerifyOutput(build.Directory).Matched);
    }

    [Theory]
    [InlineData("source", SourcePath, "gameinfo.txt", "key:Menu_Greeting", ValveTarget)]
    [InlineData("creation", CreationPath, "Data/Fixture.esm", "id:00000002", CreationTarget)]
    [InlineData("creation", "Data/Strings/Fixture_en.dlstrings", "Data/Fixture.esp", "id:00000002", CreationTarget)]
    [InlineData("creation", "Data/Strings/Fixture_en.ilstrings", "Data/Fixture.esl", "id:00000002", CreationTarget)]
    public void NormalScanAndOutputBuildRoundTripUsingOnlyLooseSyntheticFiles(
        string engine, string catalog, string marker, string locator, string target)
    {
        using var ws = new TempWorkspace();
        string game = Directory.CreateDirectory(ws.PathOf("game")).FullName;
        var encoding = new UnicodeEncoding(false, true, true);
        bool prefixed = !catalog.EndsWith(".strings", StringComparison.Ordinal);
        byte[] original = engine == "source" ? WireText(ValveCatalog, encoding) : CreationFixture(prefixed);
        Write(game, marker, []);
        Write(game, catalog, original);
        using var store = ProjectStore.Create(ws.PathOf("project"), "Engine fixture", game);
        var service = new ProjectService(store);
        var scan = service.Scan();
        Assert.Equal(1, scan.Files);
        Assert.Equal(engine, store.Get("scanned_engine"));
        var unit = Assert.Single(store.Units(), unit => unit.Locator == locator);
        unit.Target = target;
        store.Save(unit, approve: true);

        var build = service.Build(ws.PathOf("output"), overlayOnly: true);
        var verified = service.VerifyOutput(build.Directory);
        Assert.Equal(OutputCheck.Passed, verified.ApprovedIds);
        Assert.Equal(OutputCheck.Passed, verified.Encoding);
        Assert.Equal(1, verified.Matched);
        var rewritten = File.ReadAllBytes(Path.Combine(build.Directory, "resources", catalog));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(game, catalog)));
        if (engine == "source")
        {
            Assert.Equal(WireText(ValveCatalog.Replace(ValveOriginal, ValveTargetInFile, StringComparison.Ordinal), encoding), rewritten);
        }
        else
        {
            var independentlyRead = ReadCreationFixture(rewritten, prefixed);
            Assert.Equal(target, independentlyRead.Single(row => row.Id == 2).Text);
            Assert.Equal(CreationOriginal, independentlyRead.Single(row => row.Id == 3).Text);
        }
    }

    private static byte[] WireText(string text, Encoding encoding) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    private static void Write(string root, string relative, byte[] bytes)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static byte[] CreationFixture(bool prefixed, Action<byte[], int>? mutate = null)
    {
        using var data = new MemoryStream();
        using var stream = new MemoryStream();
        using var values = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true);
        values.Write(new byte[] { 0xA1, 0xA2 });
        uint first = Record(CreationOriginal);
        values.Write(new byte[] { 0xF1, 0xF2, 0xF3 });
        uint second = Record("Keep café.");
        uint empty = Record("");
        values.Write(new byte[] { 0xA9, 0xAA });

        using var directory = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        directory.Write(4u);
        directory.Write((uint)data.Length);
        directory.Write(7u);
        directory.Write(second);
        directory.Write(2u);
        directory.Write(first);
        directory.Write(3u);
        directory.Write(first);
        directory.Write(9u);
        directory.Write(empty);
        int dataStart = (int)stream.Position;
        directory.Write(data.ToArray());
        byte[] bytes = stream.ToArray();
        mutate?.Invoke(bytes, dataStart);
        return bytes;

        uint Record(string text)
        {
            uint offset = (uint)data.Position;
            var raw = Encoding.UTF8.GetBytes(text);
            if (prefixed) values.Write((uint)raw.Length + 1);
            values.Write(raw);
            values.Write((byte)0);
            return offset;
        }
    }

    private static IReadOnlyList<(uint Id, int Offset, string Text, byte[] WireRecord)> ReadCreationFixture(
        byte[] bytes, bool prefixed)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var reader = new BinaryReader(input, new UTF8Encoding(false, true));
        int count = reader.ReadInt32();
        int dataLength = reader.ReadInt32();
        Assert.Equal(4, count);
        int dataStart = bytes.Length - dataLength;
        Assert.Equal(40, dataStart);
        var directory = Enumerable.Range(0, count).Select(_ => (Id: reader.ReadUInt32(), Offset: reader.ReadInt32())).ToArray();
        Assert.Equal(dataStart, input.Position);
        return directory.Select(row =>
        {
            Assert.InRange(row.Offset, 0, dataLength - 1);
            int start = dataStart + row.Offset;
            input.Position = start;
            int declaredLength = prefixed ? reader.ReadInt32() : -1;
            var text = new List<byte>();
            byte b;
            while ((b = reader.ReadByte()) != 0) text.Add(b);
            if (prefixed) Assert.Equal(text.Count + 1, declaredLength);
            string decoded = new UTF8Encoding(false, true).GetString(text.ToArray());
            return (row.Id, row.Offset, decoded, bytes[start..(int)input.Position]);
        }).ToArray();
    }
}
