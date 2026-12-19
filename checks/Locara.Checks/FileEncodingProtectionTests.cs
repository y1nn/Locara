using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class FileEncodingProtectionTests
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly byte[] Utf16LeBom = [0xFF, 0xFE];
    private static readonly byte[] Utf16BeBom = [0xFE, 0xFF];
    private static readonly byte[] Utf32LeBom = [0xFF, 0xFE, 0x00, 0x00];
    private static readonly byte[] Utf32BeBom = [0x00, 0x00, 0xFE, 0xFF];
    private static readonly byte[] ReplacementCharUtf8 = [0xEF, 0xBF, 0xBD];

    private static byte[] EncodeWithBom(string text, Encoding encoding) =>
        [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

    private static byte[] Concat(params byte[][] parts)
    {
        int total = parts.Sum(p => p.Length);
        byte[] result = new byte[total];
        int offset = 0;
        foreach (byte[] part in parts)
        {
            Buffer.BlockCopy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }
        return result;
    }

    private static bool ContainsSequence(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle) =>
        haystack.IndexOf(needle) >= 0;

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    // -------------------------------------------------------------------------
    // (a) Silent U+FFFD prevention across all text formats & user importers
    // -------------------------------------------------------------------------

    [Fact]
    public void InvalidUtf8AndLegacyEightBitBytesAreRejectedOnExtractAndApplyAcrossAllTextFormats()
    {
        // Legacy Windows-1252 (0xA3 = '£', 0xE9 = 'é') and Windows-1256 (0xC7 0xE3 = Arabic bytes)
        byte[] cp1252Pound = [0xA3];
        byte[] cp1252EAcute = [0xE9];
        byte[] cp1256Sample = [0xC7, 0xE3, 0xE1];

        (IFormatHandler Format, byte[] InvalidBytes, IReadOnlyDictionary<string, string> Edits)[] cases =
        [
            (
                new DelimitedFormat(','),
                Concat("id,en,notes\n1,Start Game,Caf"u8.ToArray(), cp1252EAcute, " "u8.ToArray(), cp1252Pound, "10\n"u8.ToArray()),
                new Dictionary<string, string> { ["key:1"] = "ابدأ اللعبة" }
            ),
            (
                new DelimitedFormat('\t'),
                Concat("id\ten\tnotes\n1\tStart Game\t"u8.ToArray(), cp1256Sample, "\n"u8.ToArray()),
                new Dictionary<string, string> { ["key:1"] = "ابدأ اللعبة" }
            ),
            (
                new IniFormat(),
                Concat("[Menu]\n; Caf"u8.ToArray(), cp1252EAcute, "\nstart=Start Game\n"u8.ToArray()),
                new Dictionary<string, string> { ["[Menu]/start"] = "ابدأ اللعبة" }
            ),
            (
                new YamlFormat(),
                Concat("ui:\n  play: Start Game\n  note: Price "u8.ToArray(), cp1252Pound, "10\n"u8.ToArray()),
                new Dictionary<string, string> { ["0/ui/play"] = "ابدأ اللعبة" }
            ),
            (
                new PoFormat(),
                Concat("msgid \"\"\nmsgstr \"Content-Type: text/plain; charset=UTF-8\\n\"\n\n# Caf"u8.ToArray(), cp1252EAcute, "\nmsgid \"Start\"\nmsgstr \"\"\n"u8.ToArray()),
                new Dictionary<string, string> { ["\u001fStart"] = "ابدأ" }
            ),
            (
                new RenpyFormat(),
                Concat("translate arabic strings:\n    # "u8.ToArray(), cp1256Sample, "\n    old \"Start\"\n    new \"\"\n"u8.ToArray()),
                new Dictionary<string, string> { ["string:Start"] = "ابدأ" }
            ),
            (
                new TomlFormat(),
                Concat("# Caf"u8.ToArray(), cp1252EAcute, "\n[ui]\nplay = \"Start Game\"\n"u8.ToArray()),
                new Dictionary<string, string> { ["/ui/play"] = "ابدأ اللعبة" }
            ),
            (
                new StringsFormat(),
                Concat("/* Price "u8.ToArray(), cp1252Pound, "10 */\n\"START\" = \"Start Game\";\n"u8.ToArray()),
                new Dictionary<string, string> { ["key:START"] = "ابدأ اللعبة" }
            ),
            (
                new LuaFormat(),
                Concat("-- Caf"u8.ToArray(), cp1252EAcute, "\nlocal Strings = { play = \"Start Game\" }\nreturn Strings\n"u8.ToArray()),
                new Dictionary<string, string> { ["/Strings/play"] = "ابدأ اللعبة" }
            ),
            (
                LocalizationTextFormat.Instance,
                Concat("// Price "u8.ToArray(), cp1252Pound, "10\n1 = \"Start Game\"\n"u8.ToArray()),
                new Dictionary<string, string> { ["key:1"] = "ابدأ اللعبة" }
            ),
            (
                XUnityTranslationFormat.Instance,
                Concat("// "u8.ToArray(), cp1256Sample, "\nStart Game=Start Game\n"u8.ToArray()),
                new Dictionary<string, string> { ["line:1"] = "ابدأ اللعبة" }
            )
        ];

        foreach (var (format, invalidBytes, edits) in cases)
        {
            Assert.Throws<InvalidDataException>(() => format.Extract(invalidBytes));
            Assert.Throws<InvalidDataException>(() => format.Apply(invalidBytes, edits));
        }
    }

    [Fact]
    public void UnityAddressablesPatchJsonCatalogRejectsInvalidUtf8AndPreservesBom()
    {
        var update = new UnityAddressablesCatalog.BundleUpdate("loc.bundle", OldCabCrc: 100u, OldBundleSize: 50u, NewCabCrc: 200u, NewBundleSize: 60u);

        byte[] invalidCatalog = Concat(
            "{\"m_InternalIds\":[\"caf"u8.ToArray(),
            [0xE9],
            "\"],\"m_Crc\":100,\"m_BundleSize\":50}"u8.ToArray());

        Assert.Throws<InvalidDataException>(() =>
            UnityAddressablesCatalog.PatchJsonCatalog(invalidCatalog, [update], out _));

        byte[] bomCatalog = Concat(Utf8Bom, "{\"m_Crc\":100,\"m_BundleSize\":50}"u8.ToArray());
        byte[] patched = UnityAddressablesCatalog.PatchJsonCatalog(bomCatalog, [update], out int count);
        Assert.Equal(1, count);
        Assert.Equal(Utf8Bom, patched[..3]);
        Assert.Equal("{\"m_Crc\":200,\"m_BundleSize\":60}", Encoding.UTF8.GetString(patched[3..]));
        Assert.False(ContainsSequence(patched, ReplacementCharUtf8));

        // No-op update returns exact original bytes
        var noop = new UnityAddressablesCatalog.BundleUpdate("loc.bundle", OldCabCrc: 100u, OldBundleSize: 50u, NewCabCrc: 100u, NewBundleSize: 50u);
        byte[] untouched = UnityAddressablesCatalog.PatchJsonCatalog(bomCatalog, [noop], out int noopCount);
        Assert.Equal(0, noopCount);
        Assert.Equal(bomCatalog, untouched);
    }

    [Fact]
    public void ExternalImportersRejectInvalidUtf8BytesInsteadOfImportingReplacementCharacter()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("imp-game")).FullName;
        File.WriteAllText(Path.Combine(gameDir, "ui.json"), "{\"start\":\"Start Game\"}");
        using var store = ProjectStore.Create(ws.PathOf("imp-proj"), "ImportEncoding", gameDir);
        new ProjectService(store).Scan();
        var unit = store.Units().Single();

        // 1. ReviewExchange.Preview with ANSI/CP1256 bytes inside a structurally valid target cell
        var reviewExchange = new ReviewExchange(store);
        string exportedCsv = ws.PathOf("review.csv");
        reviewExchange.Export(exportedCsv, [unit]);
        string validReviewText = File.ReadAllText(exportedCsv, Encoding.UTF8);
        int lastEmptyTarget = validReviewText.LastIndexOf(",\"\"", StringComparison.Ordinal);
        Assert.True(lastEmptyTarget > 0);
        byte[] badReviewBytes = Concat(
            Utf8Bom,
            Encoding.UTF8.GetBytes(validReviewText[..(lastEmptyTarget + 2)]),
            [0xC7, 0xE3, 0xE1],
            Encoding.UTF8.GetBytes(validReviewText[(lastEmptyTarget + 2)..]));
        string badReviewPath = ws.PathOf("review-bad.csv");
        File.WriteAllBytes(badReviewPath, badReviewBytes);
        Assert.Throws<InvalidDataException>(() => reviewExchange.Preview(badReviewPath));

        // 2. GlossaryExchange.PreviewImport with ANSI/CP1252 bytes in CSV
        string badGlossaryCsv = ws.PathOf("glossary-bad.csv");
        File.WriteAllBytes(badGlossaryCsv, Concat("source,target\nGuild,Caf"u8.ToArray(), [0xE9], "\n"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => GlossaryExchange.PreviewImport(store, badGlossaryCsv));

        // 3. ChatBridge.PreviewAgentPackImport with invalid UTF-8 bytes in translated reply file
        string packDir = ws.PathOf("agent-pack");
        var exportedPack = ChatBridge.ExportAgentPack(store, packDir, batchSize: 10);
        string replyPath = Path.Combine(exportedPack.OutputDirectory, "translated", "batch-001.json");
        Directory.CreateDirectory(Path.GetDirectoryName(replyPath)!);
        File.WriteAllBytes(replyPath, Concat("{\"1\":\"Caf"u8.ToArray(), [0xE9], "\"}"u8.ToArray()));
        var packPreview = ChatBridge.PreviewAgentPackImport(store, exportedPack.OutputDirectory);
        Assert.Equal(0, packPreview.ReadyCount);
        Assert.False(packPreview.CanApply);
        Assert.Equal(0, packPreview.TranslatedBatchesFound);
        Assert.Empty(packPreview.Items);
        Assert.Single(packPreview.ParseErrors);
        Assert.Contains("batch-001.json", packPreview.ParseErrors[0], StringComparison.OrdinalIgnoreCase);
    }

    // -------------------------------------------------------------------------
    // (b) CSV/TSV round-trip encoding, BOM, newline & untouched-cell preservation
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(',', "utf8-nobom", "\n", true)]
    [InlineData(',', "utf8-nobom", "\n", false)]
    [InlineData(',', "utf8-bom", "\n", true)]
    [InlineData(',', "utf8-bom", "\r\n", true)]
    [InlineData(',', "utf8-bom", "\r\n", false)]
    [InlineData(',', "utf16le-bom", "\r\n", true)]
    [InlineData(',', "utf16be-bom", "\n", false)]
    [InlineData('\t', "utf8-bom", "\n", true)]
    [InlineData('\t', "utf16le-bom", "\r\n", false)]
    public void DelimitedFormatPreservesEncodingBomNewlinesTrailingNewlineUntouchedCellsAndNoOp(
        char delimiter, string encodingKind, string eol, bool trailingNewLine)
    {
        Encoding encoding = encodingKind switch
        {
            "utf8-nobom" => new UTF8Encoding(false, true),
            "utf8-bom" => new UTF8Encoding(true, true),
            "utf16le-bom" => new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
            "utf16be-bom" => new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
            _ => throw new ArgumentOutOfRangeException(nameof(encodingKind))
        };

        string d = delimiter.ToString();
        string inputText =
            $"id{d}en{d}notes{eol}" +
            $"k1{d}Start Game{d}Untouched Café £10 日本語{eol}" +
            $"k2{d}Exit{d}Keep exact" +
            (trailingNewLine ? eol : "");

        byte[] raw = EncodeWithBom(inputText, encoding);
        var format = new DelimitedFormat(delimiter);

        var slots = format.Extract(raw);
        Assert.Equal(2, slots.Count);
        Assert.Equal("Start Game", slots.Single(s => s.Locator == "key:k1").Source);

        // Unmodified no-op must return exact original bytes
        byte[] noop = format.Apply(raw, new Dictionary<string, string>());
        Assert.Equal(raw, noop);

        // Translate only k1; k2 and notes column must remain intact
        byte[] updated = format.Apply(raw, new Dictionary<string, string> { ["key:k1"] = "ابدأ اللعبة" });

        string expectedText =
            $"id{d}en{d}notes{d}target{eol}" +
            $"k1{d}Start Game{d}Untouched Café £10 日本語{d}ابدأ اللعبة{eol}" +
            $"k2{d}Exit{d}Keep exact" +
            (trailingNewLine ? eol : "");
        byte[] expectedBytes = EncodeWithBom(expectedText, encoding);

        Assert.Equal(expectedBytes, updated);
        Assert.False(ContainsSequence(updated, ReplacementCharUtf8));
        Assert.Equal("ابدأ اللعبة", format.Extract(updated).Single(s => s.Locator == "key:k1").ExistingTarget);
    }

    // -------------------------------------------------------------------------
    // (c) XML encoding / declaration / BOM / newline consistency
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("utf8-nobom", "UTF-8", "\n", false)]
    [InlineData("utf8-bom", "UTF-8", "\r\n", true)]
    [InlineData("utf16le-bom", "utf-16", "\r\n", true)]
    [InlineData("utf16be-bom", "utf-16", "\n", false)]
    public void XmlFormatPreservesEncodingDeclarationBomAndNewlinesByteForByte(
        string encodingKind, string declaredEncoding, string eol, bool trailingNewLine)
    {
        Encoding encoding = encodingKind switch
        {
            "utf8-nobom" => new UTF8Encoding(false, true),
            "utf8-bom" => new UTF8Encoding(true, true),
            "utf16le-bom" => new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
            "utf16be-bom" => new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
            _ => throw new ArgumentOutOfRangeException(nameof(encodingKind))
        };

        string xmlInput =
            $"<?xml version=\"1.0\" encoding=\"{declaredEncoding}\"?>{eol}" +
            $"<resources>{eol}" +
            $"  <string name=\"start\">Start Game</string>{eol}" +
            $"  <string name=\"keep\">Café £10</string>{eol}" +
            "</resources>" +
            (trailingNewLine ? eol : "");

        byte[] raw = EncodeWithBom(xmlInput, encoding);
        var xml = new XmlFormat();

        var slots = xml.Extract(raw);
        Assert.Equal(2, slots.Count);
        var start = slots.Single(s => s.Source == "Start Game");

        // No-op returns exact original bytes
        Assert.Equal(raw, xml.Apply(raw, new Dictionary<string, string> { [start.Locator] = "Start Game" }));

        // Rewrite produces exact matching BOM, wire encoding, XML declaration, and newline convention
        byte[] updated = xml.Apply(raw, new Dictionary<string, string> { [start.Locator] = "ابدأ اللعبة" });

        string expectedXml =
            $"<?xml version=\"1.0\" encoding=\"{declaredEncoding}\"?>{eol}" +
            $"<resources>{eol}" +
            $"  <string name=\"start\">ابدأ اللعبة</string>{eol}" +
            $"  <string name=\"keep\">Café £10</string>{eol}" +
            "</resources>" +
            (trailingNewLine ? eol : "");
        byte[] expectedBytes = EncodeWithBom(expectedXml, encoding);

        Assert.Equal(expectedBytes, updated);
        Assert.Equal("ابدأ اللعبة", xml.Extract(updated).Single(s => s.Locator == start.Locator).Source);
    }

    [Fact]
    public void XmlFormatRejectsLegacyNonUnicodeDeclaredEncodingOnRewrite()
    {
        byte[] isoXml = Encoding.Latin1.GetBytes(
            "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>\n<resources><string name=\"start\">Café</string></resources>");
        var xml = new XmlFormat();
        var slot = xml.Extract(isoXml).Single();
        Assert.Equal("Café", slot.Source);

        // Must refuse to emit UTF-8 Arabic bytes under an ISO-8859-1 header
        Assert.Throws<InvalidDataException>(() =>
            xml.Apply(isoXml, new Dictionary<string, string> { [slot.Locator] = "مقهى" }));
    }

    // -------------------------------------------------------------------------
    // (d) UTF-16LE/BE, UTF-32, empty files, binary files & unpaired surrogates
    // -------------------------------------------------------------------------

    [Fact]
    public void Utf32BomsOddUtf16AndUnpairedSurrogatesAreRejectedStrictly()
    {
        byte[] utf32Le = Concat(Utf32LeBom, Encoding.UTF32.GetBytes("a=Start\n"));
        byte[] utf32Be = Concat(Utf32BeBom, new UTF32Encoding(bigEndian: true, byteOrderMark: false).GetBytes("a=Start\n"));
        // Odd byte payload after UTF-16LE BOM (3 bytes payload)
        byte[] oddUtf16Le = Concat(Utf16LeBom, [0x41, 0x00, 0x42]);
        // Odd byte payload after UTF-16BE BOM (3 bytes payload)
        byte[] oddUtf16Be = Concat(Utf16BeBom, [0x00, 0x41, 0x00]);
        // Unpaired high surrogate U+D800 in UTF-16LE (0x00 0xD8) followed by 'A' (0x41 0x00)
        byte[] unpairedSurrogateLe = Concat(Utf16LeBom, [0x00, 0xD8, 0x41, 0x00]);
        // Unpaired high surrogate U+D800 in UTF-16BE (0xD8 0x00) followed by 'A' (0x00 0x41)
        byte[] unpairedSurrogateBe = Concat(Utf16BeBom, [0xD8, 0x00, 0x00, 0x41]);

        IFormatHandler[] textFormats =
        [
            new DelimitedFormat(','),
            new IniFormat(),
            new YamlFormat(),
            new PoFormat(),
            new RenpyFormat(),
            new TomlFormat(),
            new StringsFormat(),
            new LuaFormat(),
            XUnityTranslationFormat.Instance
        ];

        foreach (var fmt in textFormats)
        {
            Assert.Throws<InvalidDataException>(() => fmt.Extract(utf32Le));
            Assert.Throws<InvalidDataException>(() => fmt.Extract(utf32Be));
            Assert.Throws<InvalidDataException>(() => fmt.Extract(oddUtf16Le));
            Assert.Throws<InvalidDataException>(() => fmt.Extract(oddUtf16Be));
            Assert.Throws<InvalidDataException>(() => fmt.Extract(unpairedSurrogateLe));
            Assert.Throws<InvalidDataException>(() => fmt.Extract(unpairedSurrogateBe));
        }

        // XML must also reject UTF-32 instead of mis-rewriting it
        byte[] xmlUtf32Le = Concat(Utf32LeBom, Encoding.UTF32.GetBytes("<resources><string name=\"a\">Start</string></resources>"));
        byte[] xmlUtf32Be = Concat(Utf32BeBom, new UTF32Encoding(true, false).GetBytes("<resources><string name=\"a\">Start</string></resources>"));
        var xml = new XmlFormat();
        Assert.Throws<InvalidDataException>(() => xml.Extract(xmlUtf32Le));
        Assert.Throws<InvalidDataException>(() => xml.Extract(xmlUtf32Be));

        // LocalizationTextFormat must never misclassify UTF-32LE as UTF-16LE
        Assert.Empty(LocalizationTextFormat.Instance.Extract(utf32Le));
        Assert.Empty(LocalizationTextFormat.Instance.Extract(utf32Be));
        Assert.Throws<InvalidDataException>(() => LocalizationTextFormat.Instance.Extract(oddUtf16Le));
        Assert.Throws<InvalidDataException>(() => LocalizationTextFormat.Instance.Extract(unpairedSurrogateLe));
    }

    [Fact]
    public void EmptyAndBinaryFilesAreHandledSafely()
    {
        byte[] empty = [];
        IFormatHandler[] emptySafeFormats =
        [
            new DelimitedFormat(','),
            new IniFormat(),
            new YamlFormat(),
            new PoFormat(),
            new RenpyFormat(),
            new TomlFormat(),
            new StringsFormat(),
            new LuaFormat(),
            LocalizationTextFormat.Instance,
            XUnityTranslationFormat.Instance
        ];

        foreach (var fmt in emptySafeFormats)
        {
            Assert.Empty(fmt.Extract(empty));
            Assert.Equal(empty, fmt.Apply(empty, new Dictionary<string, string>()));
        }

        // Binary payload with early NUL byte and binary payload with NUL byte after 4096 bytes
        byte[] earlyNulBinary = [0x41, 0x00, 0x42, 0x00, 0x43, 0x00];
        byte[] lateNulBinary = Concat(Encoding.ASCII.GetBytes(new string('A', 4200) + "\n1 = \"Start\"\n"), [0x00, 0x01]);

        Assert.Empty(LocalizationTextFormat.Instance.Extract(earlyNulBinary));
        Assert.Equal(earlyNulBinary, LocalizationTextFormat.Instance.Apply(earlyNulBinary, new Dictionary<string, string> { ["line:0"] = "اختبار" }));
        Assert.Throws<InvalidDataException>(() => LocalizationTextFormat.Instance.Extract(lateNulBinary));

        Assert.Throws<InvalidDataException>(() => new IniFormat().Extract(earlyNulBinary));
        Assert.Throws<InvalidDataException>(() => new DelimitedFormat(',').Extract(earlyNulBinary));
        Assert.Throws<InvalidDataException>(() => new IniFormat().Extract(lateNulBinary));
    }

    // -------------------------------------------------------------------------
    // (e) Mixed newlines, PO CRLF + charset, no-op preservation, Json/Yaml LF, RPG Maker BOM
    // -------------------------------------------------------------------------

    [Fact]
    public void IniAndXUnityPreserveMixedNewlinesPerLine()
    {
        // INI with mixed \r\n and \n
        const string mixedIniText = "[Menu]\r\nstart=Start\nquit=Quit\r\n";
        byte[] mixedIni = EncodeWithBom(mixedIniText, new UTF8Encoding(true, true));
        var ini = new IniFormat();
        byte[] iniOut = ini.Apply(mixedIni, new Dictionary<string, string> { ["[Menu]/start"] = "ابدأ" });
        byte[] expectedIni = EncodeWithBom("[Menu]\r\nstart=ابدأ\nquit=Quit\r\n", new UTF8Encoding(true, true));
        Assert.Equal(expectedIni, iniOut);

        // XUnity with mixed \r\n and \n
        const string mixedXUnityText = "// Header\r\nStart=Start\nQuit=Quit\r\n";
        byte[] mixedXUnity = EncodeWithBom(mixedXUnityText, new UTF8Encoding(true, true));
        byte[] xunityOut = XUnityTranslationFormat.Instance.Apply(mixedXUnity, new Dictionary<string, string> { ["line:1"] = "ابدأ" });
        byte[] expectedXUnity = EncodeWithBom("// Header\r\nStart=ابدأ\nQuit=Quit\r\n", new UTF8Encoding(true, true));
        Assert.Equal(expectedXUnity, xunityOut);
    }

    [Fact]
    public void PoFormatPreservesCrlfAndRejectsUnsafeLegacyCharsetsWhileAcceptingStandardOnes()
    {
        var po = new PoFormat();

        // 1. CRLF + UTF-8 BOM preservation
        const string crlfPoText =
            "msgid \"\"\r\n" +
            "msgstr \"\"\r\n" +
            "\"Language: ar\\n\"\r\n" +
            "\"Content-Type: text/plain; charset=UTF-8\\n\"\r\n" +
            "\r\n" +
            "msgid \"Start\"\r\n" +
            "msgstr \"\"\r\n";
        byte[] crlfPo = EncodeWithBom(crlfPoText, new UTF8Encoding(true, true));
        var slot = po.Extract(crlfPo).Single();
        byte[] rewritten = po.Apply(crlfPo, new Dictionary<string, string> { [slot.Locator] = "ابدأ" });

        Assert.Equal(Utf8Bom, rewritten[..3]);
        string rewrittenText = Encoding.UTF8.GetString(rewritten[3..]);
        Assert.Contains("\r\n", rewrittenText);
        // Zero bare LF (every \n must be preceded by \r)
        for (int i = 0; i < rewrittenText.Length; i++)
        {
            if (rewrittenText[i] == '\n')
                Assert.True(i > 0 && rewrittenText[i - 1] == '\r', $"Bare LF found at index {i}");
        }
        Assert.Equal("ابدأ", po.Extract(rewritten).Single().ExistingTarget);

        // 2. Reject unsafe legacy non-UTF-8 charsets
        byte[] isoPo = Encoding.ASCII.GetBytes(
            "msgid \"\"\nmsgstr \"Content-Type: text/plain; charset=ISO-8859-1\\n\"\n\nmsgid \"Start\"\nmsgstr \"\"\n");
        byte[] cp1252Po = Encoding.ASCII.GetBytes(
            "msgid \"\"\nmsgstr \"Content-Type: text/plain; charset=windows-1252\\n\"\n\nmsgid \"Start\"\nmsgstr \"\"\n");
        Assert.Throws<InvalidDataException>(() => po.Extract(isoPo));
        Assert.Throws<InvalidDataException>(() => po.Apply(isoPo, new Dictionary<string, string> { ["\u001fStart"] = "ابدأ" }));
        Assert.Throws<InvalidDataException>(() => po.Extract(cp1252Po));

        // 3. Standard POT/PO charsets (CHARSET, ASCII, UTF-8) remain accepted
        foreach (string charset in new[] { "CHARSET", "ASCII", "US-ASCII", "UTF-8" })
        {
            byte[] validPo = Encoding.UTF8.GetBytes(
                $"msgid \"\"\nmsgstr \"Content-Type: text/plain; charset={charset}\\n\"\n\nmsgid \"Start\"\nmsgstr \"\"\n");
            Assert.Single(po.Extract(validPo));
        }
    }

    [Fact]
    public void RenpyAndStarTruckerCatalogPreserveExactOriginalBytesOnNoOp()
    {
        // Ren'Py no-op (with UTF-8 BOM and CRLF)
        var renpy = new RenpyFormat();
        byte[] renpyInput = EncodeWithBom(
            "translate arabic strings:\r\n    old \"Start\"\r\n    new \"ابدأ\"\r\n",
            new UTF8Encoding(true, true));
        Assert.Equal(renpyInput, renpy.Apply(renpyInput, new Dictionary<string, string>()));
        Assert.Equal(renpyInput, renpy.Apply(renpyInput, new Dictionary<string, string> { ["string:Start"] = "ابدأ" }));

        // StarTruckerCatalog no-op AND BOM + CRLF preservation on edit
        byte[] truckInput = EncodeWithBom(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<data>\r\n  <string id=\"STR_NEWGAME\">New Game</string>\r\n</data>\r\n",
            new UTF8Encoding(true, true));
        Assert.Equal(truckInput, StarTruckerCatalog.Instance.Apply(truckInput, new Dictionary<string, string>()));
        Assert.Equal(truckInput, StarTruckerCatalog.Instance.Apply(truckInput, new Dictionary<string, string> { ["id:STR_NEWGAME"] = "New Game" }));

        byte[] truckEdited = StarTruckerCatalog.Instance.Apply(truckInput, new Dictionary<string, string> { ["id:STR_NEWGAME"] = "لعبة جديدة" });
        byte[] truckExpected = EncodeWithBom(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n<data>\r\n  <string id=\"STR_NEWGAME\">لعبة جديدة</string>\r\n</data>\r\n",
            new UTF8Encoding(true, true));
        Assert.Equal(truckExpected, truckEdited);
    }

    [Fact]
    public void JsonAndYamlPreserveLfNewlinesAndRpgMakerHandlesUtf8BomJson()
    {
        // JSON LF preservation
        var json = new JsonFormat();
        byte[] lfJson = Encoding.UTF8.GetBytes("{\n  \"play\": \"Start Game\"\n}");
        byte[] jsonOut = json.Apply(lfJson, new Dictionary<string, string> { ["/play"] = "ابدأ اللعبة" });
        Assert.DoesNotContain((byte)'\r', jsonOut);
        Assert.Contains((byte)'\n', jsonOut);

        // YAML LF preservation
        var yaml = new YamlFormat();
        byte[] lfYaml = Encoding.UTF8.GetBytes("ui:\n  play: Start Game\n");
        byte[] yamlOut = yaml.Apply(lfYaml, new Dictionary<string, string> { ["0/ui/play"] = "ابدأ اللعبة" });
        Assert.DoesNotContain((byte)'\r', yamlOut);
        Assert.Contains((byte)'\n', yamlOut);

        // RPG Maker UTF-8-BOM JSON extraction
        var rpgProfile = Engines.All.Single(e => e.Name == "rpgmaker");
        byte[] bomMapJson = EncodeWithBom(
            """{"events":[null,{"pages":[{"list":[{"code":401,"parameters":["Welcome, hero!"]}]}]}]}""",
            new UTF8Encoding(true, true));
        var rpgSlots = Engines.Extract(rpgProfile, new Resource("data/Map001.json", bomMapJson), new JsonFormat());
        Assert.Single(rpgSlots);
        Assert.Equal("Welcome, hero!", rpgSlots[0].Source);
    }

    // -------------------------------------------------------------------------
    // (f) End-to-end Scan -> Build -> DeployInPlace -> RestoreInPlace
    // -------------------------------------------------------------------------

    [Fact]
    public void EndToEndScanBuildDeployAndRestoreRejectInvalidUtf8PreserveValidEncodingsAndProtectOriginals()
    {
        using var ws = new TempWorkspace();
        string gameDir = Directory.CreateDirectory(ws.PathOf("e2e-game")).FullName;
        string locDir = Directory.CreateDirectory(Path.Combine(gameDir, "localization")).FullName;

        // Invalid UTF-8 files (CSV, INI, PO) that MUST record scan diagnostics and never get U+FFFD written
        byte[] badCsv = Concat("id,en\n1,Price "u8.ToArray(), [0xA3], "10\n"u8.ToArray());
        byte[] badIni = Concat("[Menu]\nstart=Caf"u8.ToArray(), [0xE9], "\n"u8.ToArray());
        byte[] badPo = Concat("msgid \"\"\nmsgstr \"\"\n\n# "u8.ToArray(), [0xC7, 0xE3], "\nmsgid \"Play\"\nmsgstr \"\"\n"u8.ToArray());
        string badCsvPath = Path.Combine(locDir, "broken.csv");
        string badIniPath = Path.Combine(locDir, "broken.ini");
        string badPoPath = Path.Combine(locDir, "broken.po");
        File.WriteAllBytes(badCsvPath, badCsv);
        File.WriteAllBytes(badIniPath, badIni);
        File.WriteAllBytes(badPoPath, badPo);

        // Valid files with distinct encodings, BOMs, and newline styles
        byte[] validCsv = EncodeWithBom("id,en,notes\nstart,Start Game,Keep Café\n", new UTF8Encoding(true, true));
        byte[] validIni = Encoding.UTF8.GetBytes("[Menu]\r\nplay=Play Now\r\n");
        byte[] validPo = EncodeWithBom(
            "msgid \"\"\r\nmsgstr \"\"\r\n\"Language: ar\\n\"\r\n\"Content-Type: text/plain; charset=UTF-8\\n\"\r\n\r\nmsgid \"Continue\"\r\nmsgstr \"\"\r\n",
            new UTF8Encoding(true, true));
        byte[] validStrings = EncodeWithBom(
            "\"QUIT\" = \"Exit Game\";\r\n",
            new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true));

        string validCsvPath = Path.Combine(locDir, "ui.csv");
        string validIniPath = Path.Combine(locDir, "menu.ini");
        string validPoPath = Path.Combine(locDir, "messages.po");
        string validStringsPath = Path.Combine(locDir, "Localizable.strings");
        File.WriteAllBytes(validCsvPath, validCsv);
        File.WriteAllBytes(validIniPath, validIni);
        File.WriteAllBytes(validPoPath, validPo);
        File.WriteAllBytes(validStringsPath, validStrings);

        string origCsvHash = Sha256Hex(validCsv);
        string origIniHash = Sha256Hex(validIni);
        string origPoHash = Sha256Hex(validPo);
        string origStringsHash = Sha256Hex(validStrings);

        using var store = ProjectStore.Create(ws.PathOf("e2e-proj"), "EncodingE2E", gameDir);
        var svc = new ProjectService(store);
        var scan = svc.Scan();

        // All 3 invalid UTF-8 files recorded as diagnostics, none extracted
        Assert.Contains(scan.Diagnostics, d => d.Path.EndsWith("broken.csv", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(scan.Diagnostics, d => d.Path.EndsWith("broken.ini", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(scan.Diagnostics, d => d.Path.EndsWith("broken.po", StringComparison.OrdinalIgnoreCase));

        // All 4 valid files extracted cleanly
        var units = store.Units();
        Assert.Equal(4, units.Count);
        foreach (var u in units)
        {
            u.Target = u.Source switch
            {
                "Start Game" => "ابدأ اللعبة",
                "Play Now" => "العب الآن",
                "Continue" => "متابعة",
                "Exit Game" => "خروج من اللعبة",
                _ => throw new InvalidOperationException("Unexpected unit: " + u.Source)
            };
            store.Save(u, approve: true);
        }

        // Deploy atomically in-place
        var deployed = PackageInstaller.DeployInPlace(store, ws.PathOf("e2e-out"), final: true);
        Assert.Equal(4, deployed.Install.Files);

        // Broken files were NEVER modified and contain zero U+FFFD
        Assert.Equal(badCsv, File.ReadAllBytes(badCsvPath));
        Assert.Equal(badIni, File.ReadAllBytes(badIniPath));
        Assert.Equal(badPo, File.ReadAllBytes(badPoPath));

        // Deployed valid files preserve exact encoding, BOM, and newline conventions
        byte[] deployedCsv = File.ReadAllBytes(validCsvPath);
        Assert.Equal(
            EncodeWithBom("id,en,notes,target\nstart,Start Game,Keep Café,ابدأ اللعبة\n", new UTF8Encoding(true, true)),
            deployedCsv);

        byte[] deployedIni = File.ReadAllBytes(validIniPath);
        Assert.Equal(Encoding.UTF8.GetBytes("[Menu]\r\nplay=العب الآن\r\n"), deployedIni);

        byte[] deployedPo = File.ReadAllBytes(validPoPath);
        Assert.Equal(Utf8Bom, deployedPo[..3]);
        Assert.Contains("\r\n", Encoding.UTF8.GetString(deployedPo[3..]));
        Assert.False(ContainsSequence(deployedPo, ReplacementCharUtf8));

        byte[] deployedStrings = File.ReadAllBytes(validStringsPath);
        Assert.Equal(
            EncodeWithBom("\"QUIT\" = \"خروج من اللعبة\";\r\n", new UnicodeEncoding(false, true, true)),
            deployedStrings);

        // Restore must return exact original SHA-256 bytes for every file
        Assert.Equal(4, PackageInstaller.RestoreInPlace(store));
        Assert.Equal(origCsvHash, Sha256Hex(File.ReadAllBytes(validCsvPath)));
        Assert.Equal(origIniHash, Sha256Hex(File.ReadAllBytes(validIniPath)));
        Assert.Equal(origPoHash, Sha256Hex(File.ReadAllBytes(validPoPath)));
        Assert.Equal(origStringsHash, Sha256Hex(File.ReadAllBytes(validStringsPath)));

        // Failed build/write:
        // (1) If an on-disk file is later replaced with invalid UTF-8, Build fails cleanly without touching disk
        byte[] corruptedIniOnDisk = Concat("[Menu]\r\nplay=Caf"u8.ToArray(), [0xE9], "\r\n"u8.ToArray());
        File.WriteAllBytes(validIniPath, corruptedIniOnDisk);
        Assert.Throws<InvalidOperationException>(() => svc.Build(ws.PathOf("e2e-fail-out"), final: true));
        Assert.Equal(corruptedIniOnDisk, File.ReadAllBytes(validIniPath));
        Assert.False(ContainsSequence(File.ReadAllBytes(validIniPath), ReplacementCharUtf8));

        // (2) If a scanned XML file declares legacy ISO-8859-1, Build fails on unsafe rewrite without corrupting the source file
        string isoGameDir = Directory.CreateDirectory(ws.PathOf("e2e-iso-game")).FullName;
        string isoXmlPath = Path.Combine(isoGameDir, "strings.xml");
        byte[] isoXmlBytes = Encoding.Latin1.GetBytes(
            "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?>\n<resources><string name=\"cafe\">Café</string></resources>");
        File.WriteAllBytes(isoXmlPath, isoXmlBytes);
        using var isoStore = ProjectStore.Create(ws.PathOf("e2e-iso-proj"), "IsoXml", isoGameDir);
        var isoSvc = new ProjectService(isoStore);
        isoSvc.Scan();
        var isoUnit = isoStore.Units().Single();
        isoUnit.Target = "مقهى";
        isoStore.Save(isoUnit, approve: true);
        Assert.Throws<InvalidDataException>(() => isoSvc.Build(ws.PathOf("e2e-iso-out"), final: true));
        Assert.Equal(isoXmlBytes, File.ReadAllBytes(isoXmlPath));
    }

    // -------------------------------------------------------------------------
    // (g) Verifier-requested edge-case regression tests
    // -------------------------------------------------------------------------

    [Fact]
    public void CrOnlyJsonAndXmlPreserveCarriageReturnNewlinesWithoutCrashing()
    {
        var json = new JsonFormat();
        byte[] crJson = Encoding.UTF8.GetBytes("{\r  \"play\": \"Start Game\"\r}");
        byte[] jsonOut = json.Apply(crJson, new Dictionary<string, string> { ["/play"] = "ابدأ اللعبة" });
        Assert.DoesNotContain((byte)'\n', jsonOut);
        Assert.Contains((byte)'\r', jsonOut);
        Assert.Equal("ابدأ اللعبة", json.Extract(jsonOut).Single().Source);

        var xml = new XmlFormat();
        byte[] crXml = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r<resources>\r  <string name=\"a\">Start</string>\r</resources>\r");
        var slot = xml.Extract(crXml).Single();
        byte[] xmlOut = xml.Apply(crXml, new Dictionary<string, string> { [slot.Locator] = "ابدأ" });
        Assert.DoesNotContain((byte)'\n', xmlOut);
        Assert.Contains((byte)'\r', xmlOut);
        Assert.Equal("ابدأ", xml.Extract(xmlOut).Single().Source);
    }

    [Fact]
    public void DelimitedFormatDetectsRowNewlinesIndependentlyOfQuotedMultilineCells()
    {
        var csv = new DelimitedFormat(',');

        // Quoted cell contains LF (\n), while row separator is CRLF (\r\n)
        const string crlfRowsWithLfCell = "id,en,\"multi\nheader\"\r\n1,\"Line1\nLine2\",Keep\r\n";
        byte[] crlfBytes = Encoding.UTF8.GetBytes(crlfRowsWithLfCell);
        byte[] crlfOut = csv.Apply(crlfBytes, new Dictionary<string, string> { ["key:1"] = "سطر1\nسطر2" });
        string expectedCrlf = "id,en,\"multi\nheader\",target\r\n1,\"Line1\nLine2\",Keep,\"سطر1\nسطر2\"\r\n";
        Assert.Equal(Encoding.UTF8.GetBytes(expectedCrlf), crlfOut);

        // Quoted cell contains CRLF (\r\n), while row separator is LF (\n)
        const string lfRowsWithCrlfCell = "id,en,\"multi\r\nheader\"\n1,\"Line1\r\nLine2\",Keep\n";
        byte[] lfBytes = Encoding.UTF8.GetBytes(lfRowsWithCrlfCell);
        byte[] lfOut = csv.Apply(lfBytes, new Dictionary<string, string> { ["key:1"] = "سطر1" });
        string expectedLf = "id,en,\"multi\r\nheader\",target\n1,\"Line1\r\nLine2\",Keep,سطر1\n";
        Assert.Equal(Encoding.UTF8.GetBytes(expectedLf), lfOut);
    }

    [Fact]
    public void BomOnlyEmptyFilesAreHandledSafelyAcrossTextFormats()
    {
        byte[][] bomOnlyFiles = [Utf8Bom, Utf16LeBom, Utf16BeBom];
        IFormatHandler[] formats =
        [
            new DelimitedFormat(','),
            new IniFormat(),
            new YamlFormat(),
            new PoFormat(),
            new RenpyFormat(),
            new TomlFormat(),
            new StringsFormat(),
            new LuaFormat(),
            LocalizationTextFormat.Instance,
            XUnityTranslationFormat.Instance
        ];

        foreach (byte[] bomOnly in bomOnlyFiles)
        {
            foreach (var fmt in formats)
            {
                Assert.Empty(fmt.Extract(bomOnly));
                Assert.Equal(bomOnly, fmt.Apply(bomOnly, new Dictionary<string, string>()));
            }
        }
    }

    [Fact]
    public void XmlFormatHandlesUtf16VariantsOmittedEncodingAndRejectsInvalidUtf8()
    {
        var xml = new XmlFormat();

        // 1. UTF-16LE BOM + encoding="utf-16le"
        var utf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true);
        byte[] leExplicit = EncodeWithBom(
            "<?xml version=\"1.0\" encoding=\"utf-16le\"?>\r\n<resources><string name=\"a\">Start</string></resources>",
            utf16Le);
        var leSlot = xml.Extract(leExplicit).Single();
        byte[] leOut = xml.Apply(leExplicit, new Dictionary<string, string> { [leSlot.Locator] = "ابدأ" });
        Assert.Equal(
            EncodeWithBom("<?xml version=\"1.0\" encoding=\"utf-16le\"?>\r\n<resources><string name=\"a\">ابدأ</string></resources>", utf16Le),
            leOut);

        // 2. UTF-16BE BOM + encoding="utf-16be"
        var utf16Be = new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true);
        byte[] beExplicit = EncodeWithBom(
            "<?xml version=\"1.0\" encoding=\"utf-16be\"?>\n<resources><string name=\"a\">Start</string></resources>",
            utf16Be);
        var beSlot = xml.Extract(beExplicit).Single();
        byte[] beOut = xml.Apply(beExplicit, new Dictionary<string, string> { [beSlot.Locator] = "ابدأ" });
        Assert.Equal(
            EncodeWithBom("<?xml version=\"1.0\" encoding=\"utf-16be\"?>\n<resources><string name=\"a\">ابدأ</string></resources>", utf16Be),
            beOut);

        // 3. UTF-16LE BOM + XML declaration with omitted encoding attribute
        byte[] leOmitted = EncodeWithBom(
            "<?xml version=\"1.0\"?>\n<resources><string name=\"a\">Start</string></resources>",
            utf16Le);
        var omittedSlot = xml.Extract(leOmitted).Single();
        byte[] omittedOut = xml.Apply(leOmitted, new Dictionary<string, string> { [omittedSlot.Locator] = "ابدأ" });
        Assert.Equal(Utf16LeBom, omittedOut[..2]);
        Assert.Equal("ابدأ", xml.Extract(omittedOut).Single().Source);

        // 4. Invalid UTF-8 bytes in XML rejected (never silently replaced with U+FFFD)
        byte[] invalidUtf8Xml = Concat("<resources><string name=\"a\">Caf"u8.ToArray(), [0xE9], "</string></resources>"u8.ToArray());
        Assert.ThrowsAny<Exception>(() => xml.Extract(invalidUtf8Xml));
    }

    [Fact]
    public void DecodeStreamStrictEnforcesMaxBytesWithoutUnboundedReads()
    {
        // Seekable stream exceeding limit fails immediately before reading
        using var seekable = new MemoryStream(new byte[1024]);
        Assert.Throws<InvalidDataException>(() =>
            TextEncodingHelper.DecodeStreamStrict(seekable, maxBytes: 512, "too large", out _));

        // Non-seekable stream exceeding limit stops reading as soon as limit is crossed
        using var nonSeekable = new NonSeekableCountingStream(totalBytes: 1024 * 1024);
        var err = Assert.Throws<InvalidDataException>(() =>
            TextEncodingHelper.DecodeStreamStrict(nonSeekable, maxBytes: 100_000, "stream limit exceeded", out _));
        Assert.Equal("stream limit exceeded", err.Message);
        Assert.True(nonSeekable.BytesRead < 256 * 1024,
            $"Expected bounded read stop near 100 KiB, but read {nonSeekable.BytesRead} bytes.");
    }

    [Fact]
    public void PoFormatHandlesSecondarySlotPreserveLanguageCrlfBomAndSpacedCharsetRejection()
    {
        var po = new PoFormat();

        // 1. Secondary-slot rewrite (preserveLanguage: true) preserves Language, UTF-8 BOM, and CRLF
        const string frPoText =
            "msgid \"\"\r\n" +
            "msgstr \"\"\r\n" +
            "\"Language: fr\\n\"\r\n" +
            "\"Content-Type: text/plain; charset=UTF-8\\n\"\r\n" +
            "\r\n" +
            "msgid \"Start\"\r\n" +
            "msgstr \"Commencer\"\r\n" +
            "\r\n" +
            "msgid \"Quit\"\r\n" +
            "msgstr \"Quitter\"\r\n";
        byte[] frPo = EncodeWithBom(frPoText, new UTF8Encoding(true, true));
        byte[] rewritten = po.Apply(
            frPo,
            new Dictionary<string, string> { ["\u001fStart"] = "ابدأ" },
            preserveLanguage: true);

        Assert.Equal(Utf8Bom, rewritten[..3]);
        string text = Encoding.UTF8.GetString(rewritten[3..]);
        Assert.Contains("\"Language: fr\\n\"", text);
        Assert.Contains("msgstr \"ابدأ\"\r\n", text);
        Assert.Contains("msgstr \"Quitter\"\r\n", text);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
                Assert.True(i > 0 && text[i - 1] == '\r', $"Bare LF found at index {i}");
        }

        // 2. Spaced charset = windows-1252 rejected on both Extract and Apply
        byte[] spacedCharsetPo = Encoding.ASCII.GetBytes(
            "msgid \"\"\nmsgstr \"Content-Type: text/plain; charset = windows-1252\\n\"\n\nmsgid \"Start\"\nmsgstr \"\"\n");
        Assert.Throws<InvalidDataException>(() => po.Extract(spacedCharsetPo));
        Assert.Throws<InvalidDataException>(() => po.Apply(spacedCharsetPo, new Dictionary<string, string> { ["\u001fStart"] = "ابدأ" }));
    }

    private sealed class NonSeekableCountingStream(long totalBytes) : Stream
    {
        private long _remaining = totalBytes;
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_remaining <= 0) return 0;
            int toRead = (int)Math.Min(count, _remaining);
            buffer.AsSpan(offset, toRead).Fill((byte)'A');
            _remaining -= toRead;
            BytesRead += toRead;
            return toRead;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
