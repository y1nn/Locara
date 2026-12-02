using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Locara.Core;

public static partial class StarTruckerDisplay
{
    private const string LanguageHash = "4B5BC03AE070DEA72119D57536CB32680FAE6C80CB4A1A3C01BB22A587E2C82F";
    private const string FontName = "Noto Sans Arabic";
    private sealed record AssetFile(string Path, string Hash, int ObjectTable, int ObjectCount);
    private static readonly AssetFile Shared = new("Star Trucker_Data/sharedassets0.assets",
        "716B7CB70B4B59C6BF5BD19191CFAE1951257C6C7579C7339BBB4BB15BCAD458", 492, 453);
    private static readonly AssetFile Settings = new("Star Trucker_Data/resources.assets",
        "6CA3CD7945B3A84AF28996AF89C4746CC0D0539C38C9648DFF3FDB676162F36C", 3468, 2243);
    internal static readonly IReadOnlyList<string> AssetPaths = [Shared.Path, Settings.Path];

    internal static void ValidateTrialChanges(IReadOnlyList<PackageChange> changes)
    {
        if (changes.Count != 3
            || !changes.Any(change => change.Path == StarTruckerCatalog.LanguageArchive && change.OriginalHash == LanguageHash)
            || !changes.Any(change => change.Path == Shared.Path && change.OriginalHash == Shared.Hash)
            || !changes.Any(change => change.Path == Settings.Path && change.OriginalHash == Settings.Hash))
            throw new InvalidDataException("حزمة التجربة لا تطابق ملفات إصدار Star Trucker المعتمد.");
    }

    internal static string? UnsupportedReason(string root, string archive, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
            return "تجهيز العرض العربي يحتاج إلى Windows 10 إصدار 1903 أو أحدث.";
        if (PackageInstaller.FileHash(archive, cancellation) != LanguageHash)
            return "ملف اللغة يختلف عن الإصدار المختبر 1.75.2.0.";
        foreach (var asset in new[] { Shared, Settings })
        {
            string path = Path.Combine(root, asset.Path);
            Identity.RequireNoLinks(path);
            if (!File.Exists(path) || PackageInstaller.FileHash(path, cancellation) != asset.Hash)
                return "ملف الخط أو العرض غائب أو مختلف عن الإصدار المختبر — " + asset.Path;
        }
        return null;
    }

    public const int AutoWrap = ArabicTextEngine.AutoWrap;

    public static bool HasArabic(string text) => ArabicTextEngine.HasArabic(text);

    public static bool Supports(Unit unit) => !string.IsNullOrWhiteSpace(unit.Target);

    public static string Shape(string text) => ArabicTextEngine.Shape(text, maxVisibleCharsPerLine: 0);

    public static string Shape(string text, int maxLineChars) => ArabicTextEngine.Shape(text, maxLineChars);

    internal static List<string> WrapArabicParagraph(string paragraph, int maxLineChars) =>
        ArabicTextEngine.WrapArabicParagraph(paragraph, maxLineChars);

    internal static IReadOnlyList<PackageChange> WriteAssets(string root, string payload, CancellationToken cancellation,
        ArabicFontChoice? fontChoice = null)
    {
        var chosen = fontChoice ?? ArabicFontCatalog.BuiltInFonts[0];
        byte[] fontBytes = ArabicFontCatalog.LoadBytes(chosen);
        string fontName = string.IsNullOrWhiteSpace(chosen.FontFamilyName) ? FontName : chosen.FontFamilyName;
        var changes = new List<PackageChange>();
        foreach (var layout in new[] { Shared, Settings })
        {
            cancellation.ThrowIfCancellationRequested();
            string path = Path.Combine(root, layout.Path);
            Identity.RequireNoLinks(path);
            byte[] original = File.ReadAllBytes(path);
            if (Identity.Hash(original) != layout.Hash)
                throw new InvalidDataException("تغيّر ملف العرض منذ المعاينة — " + layout.Path);
            byte[] updated = RewriteAssets(original, layout, fontBytes, fontName, cancellation);
            string destination = Path.Combine(payload, layout.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.WriteAllBytes(destination, updated);
            string hash = PackageInstaller.FileHash(destination, cancellation);
            if (hash != Identity.Hash(updated))
                throw new IOException("ملف العرض الناتج لا يطابق البناء — " + layout.Path);
            changes.Add(new(layout.Path, layout.Hash, hash));
        }
        return changes;
    }

    internal static void WriteLicense(string staging, ArabicFontChoice? choice = null) =>
        ArabicFontCatalog.WriteLicense(staging, choice);

    private record struct ObjectEntry(long Id, int Offset, int Size);
    private const int ObjectRecordSize = 24;
    private const int HeaderFileSize = 24;
    private const int HeaderDataOffset = 32;

    // Unity serialized files v22. The layout and modifications apply only to the hashes above.
    private static byte[] RewriteAssets(byte[] original, AssetFile layout, byte[] fontBytes, string fontName, CancellationToken cancellation)
    {
        int start = checked((int)BinaryPrimitives.ReadInt64BigEndian(original.AsSpan(HeaderDataOffset)));
        if (BinaryPrimitives.ReadInt32BigEndian(original.AsSpan(8)) != 22 || original[16] != 0
            || BinaryPrimitives.ReadInt64BigEndian(original.AsSpan(HeaderFileSize)) != original.Length
            || layout.ObjectTable + layout.ObjectCount * ObjectRecordSize > start)
            throw new InvalidDataException("جدول موارد عرض Star Trucker غير مطابق.");

        byte[] header = original[..start];
        using var output = new MemoryStream(original.Length);
        output.Write(header);
        var edits = new Dictionary<long, byte[]>();
        int expectedOffset = 0;
        for (int index = 0; index < layout.ObjectCount; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            int recordOffset = layout.ObjectTable + index * ObjectRecordSize;
            var entry = ReadObject(original.AsSpan(recordOffset));
            if (entry.Offset != expectedOffset || entry.Size < 0 || entry.Size > original.Length - start - entry.Offset)
                throw new InvalidDataException("موضع مورد Unity خارج ملف العرض.");
            var data = original.AsSpan(start + entry.Offset, entry.Size);
            byte[]? replacement = layout == Shared ? entry.Id switch
            {
                21 => ExpandFallbackMaterial(data),
                78 => ReplaceFont(data, fontBytes, fontName),
                439 => ExpandFallbackAtlas(data),
                441 => AddFallback(data, 21760, fileId: 0, expectedCount: 3),
                445 => AddFallback(data, 21460, fileId: 0, expectedCount: 3),
                _ => null
            } : entry.Id == 1602 ? AddFallback(data, 0x98, fileId: 2, expectedCount: 0) : null;
            if (replacement != null) edits.Add(entry.Id, replacement);

            var record = header.AsSpan(recordOffset);
            BinaryPrimitives.WriteInt64LittleEndian(record[8..], output.Position - start);
            BinaryPrimitives.WriteInt32LittleEndian(record[16..], replacement?.Length ?? entry.Size);
            output.Write(replacement is null ? data : replacement);
            output.Write(new byte[(int)((8 - output.Position % 8) % 8)]);
            expectedOffset = checked((entry.Offset + entry.Size + 7) & ~7);
        }
        if (edits.Count != (layout == Shared ? 5 : 1))
            throw new InvalidDataException("لم يُعثر على جميع موارد الخط المطلوبة.");

        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(HeaderFileSize), output.Length);
        output.Position = 0;
        output.Write(header);
        byte[] result = output.ToArray();
        for (int index = 0; index < layout.ObjectCount; index++)
        {
            int recordOffset = layout.ObjectTable + index * ObjectRecordSize;
            var before = ReadObject(original.AsSpan(recordOffset));
            var after = ReadObject(result.AsSpan(recordOffset));
            ReadOnlySpan<byte> expected = edits.TryGetValue(before.Id, out var patched)
                ? patched : original.AsSpan(start + before.Offset, before.Size);
            if (after.Id != before.Id || !result.AsSpan(start + after.Offset, after.Size).SequenceEqual(expected))
                throw new InvalidDataException("تعذّر التحقق من كائنات ملف العرض بعد الكتابة.");
        }
        return result;
    }

    private static ObjectEntry ReadObject(ReadOnlySpan<byte> record) => new(
        BinaryPrimitives.ReadInt64LittleEndian(record),
        checked((int)BinaryPrimitives.ReadInt64LittleEndian(record[8..])),
        BinaryPrimitives.ReadInt32LittleEndian(record[16..]));

    internal static byte[] ExpandFallbackAtlas(ReadOnlySpan<byte> data)
    {
        // Use a compact, fast 1024x1024 dynamic SDFAA atlas at 48pt / 5px padding:
        // - ~3.2x faster CPU FreeType SDFAA rasterization per new glyph (58x58 vs 104x104 px)
        // - 4x smaller GPU Texture2D.Apply() upload per new glyph (1 MB vs 4 MB)
        // - Still holds ~310+ glyphs in ONE atlas (>2x all 141 Arabic forms + punctuation), with multi-atlas safety net.
        const int targetAtlas = 1024;
        const int targetPointSize = 48;
        const int targetPadding = 5;
        const float metricScale = targetPointSize / 86f;

        if (data.Length < 528
            || data[284] != 0
            || BinaryPrimitives.ReadInt32LittleEndian(data[184..]) != 86
            || BinaryPrimitives.ReadInt32LittleEndian(data[308..]) != 511
            || BinaryPrimitives.ReadInt32LittleEndian(data[312..]) != 511
            || BinaryPrimitives.ReadSingleLittleEndian(data[336..]) != 86f
            || BinaryPrimitives.ReadSingleLittleEndian(data[404..]) != 9f
            || BinaryPrimitives.ReadInt32LittleEndian(data[428..]) != 512
            || BinaryPrimitives.ReadInt32LittleEndian(data[432..]) != 512
            || BinaryPrimitives.ReadInt32LittleEndian(data[436..]) != 9
            || BinaryPrimitives.ReadInt32LittleEndian(data[508..]) != 86
            || BinaryPrimitives.ReadInt32LittleEndian(data[512..]) != 9
            || BinaryPrimitives.ReadInt32LittleEndian(data[520..]) != 512
            || BinaryPrimitives.ReadInt32LittleEndian(data[524..]) != 512)
            throw new InvalidDataException("إعدادات أطلس الخط الاحتياطي غير مطابقة.");

        var updated = data.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(184), targetPointSize);
        // Scale m_FaceInfo vertical/horizontal metrics proportionally (keep m_Scale=1f and 0.5f sub/sup size ratios intact).
        ReadOnlySpan<int> faceMetricOffsets = [196, 200, 204, 208, 212, 216, 220, 228, 236, 240, 244, 248, 252];
        foreach (int offset in faceMetricOffsets)
            ScaleFloat(updated, offset, metricScale);

        updated[284] = 1; // Enable m_IsMultiAtlasTexturesEnabled as a safety net so TMP never runs out of glyph space.
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(308), targetAtlas - 1);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(312), targetAtlas - 1);

        // Scale legacy m_fontInfo fields proportionally (keep Scale=1f and SubSize=0.5f intact).
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(336), targetPointSize);
        ReadOnlySpan<int> legacyMetricOffsets = [348, 356, 360, 364, 372, 376, 384, 388, 392, 400];
        foreach (int offset in legacyMetricOffsets)
            ScaleFloat(updated, offset, metricScale);
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(404), targetPadding);
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(408), targetAtlas);
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(412), targetAtlas);

        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(428), targetAtlas);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(432), targetAtlas);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(436), targetPadding);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(508), targetPointSize);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(512), targetPadding);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(520), targetAtlas);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(524), targetAtlas);
        return updated;
    }

    private static void ScaleFloat(byte[] buffer, int offset, float scale)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(buffer.AsSpan(offset));
        BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(offset), value * scale);
    }

    internal static byte[] ExpandFallbackMaterial(ReadOnlySpan<byte> data)
    {
        const float targetAtlas = 1024f;
        const float targetGradientScale = 6f; // padding (5) + 1
        if (data.Length < 1364
            || BinaryPrimitives.ReadSingleLittleEndian(data[664..]) != 10f
            || BinaryPrimitives.ReadSingleLittleEndian(data[1336..]) != 512f
            || BinaryPrimitives.ReadSingleLittleEndian(data[1360..]) != 512f)
            throw new InvalidDataException("إعدادات خامة الخط الاحتياطي غير مطابقة.");

        var updated = data.ToArray();
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(664), targetGradientScale);
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(1336), targetAtlas);
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(1360), targetAtlas);
        return updated;
    }

    internal static byte[] AddFallback(ReadOnlySpan<byte> data, int listOffset, int fileId, int expectedCount)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[listOffset..]);
        if (count != expectedCount) throw new InvalidDataException("قائمة الخطوط الاحتياطية غير مطابقة.");
        // Prepend Arabic fallback (439) at index 0 so TMP hits Arabic immediately instead of probing Cyrillic + 2 CJK fonts first.
        int firstEntry = listOffset + 4;
        var updated = new byte[data.Length + 12];
        data[..firstEntry].CopyTo(updated);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(listOffset), count + 1);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(firstEntry), fileId);
        BinaryPrimitives.WriteInt64LittleEndian(updated.AsSpan(firstEntry + 4), 439);
        data[firstEntry..].CopyTo(updated.AsSpan(firstEntry + 12));
        return updated;
    }

    internal static byte[] ReplaceFont(ReadOnlySpan<byte> data, byte[] fontBytes, string fontName)
    {
        const int fontStart = 2216;
        int oldFontSize = BinaryPrimitives.ReadInt32LittleEndian(data[(fontStart - 4)..]);
        int oldFontAlignedEnd = (fontStart + oldFontSize + 3) & ~3;
        const int middleSize = 16; // m_Ascent + m_Descent + PPtr + m_FontNames.Array.size
        int oldNameSizeOffset = oldFontAlignedEnd + middleSize;
        int oldNameStart = oldNameSizeOffset + 4;
        int oldNameSize = BinaryPrimitives.ReadInt32LittleEndian(data[oldNameSizeOffset..]);
        if (!data.Slice(oldNameStart, oldNameSize).SequenceEqual("Liberation Sans"u8))
            throw new InvalidDataException("اسم الخط الأصلي غير مطابق.");
        int oldNameAlignedEnd = oldNameStart + ((oldNameSize + 3) & ~3);

        if (!ArabicFontCatalog.HasValidFontHeader(fontBytes))
            throw new InvalidDataException("ملف الخط المختار ليس ملف TrueType/OpenType (.ttf / .otf) صالحاً.");

        byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(string.IsNullOrWhiteSpace(fontName) ? FontName : fontName.Trim());
        int newFontPad = (4 - fontBytes.Length % 4) % 4;
        int newNamePad = (4 - nameBytes.Length % 4) % 4;
        int suffixLen = data.Length - oldNameAlignedEnd;

        using var ms = new MemoryStream(fontStart + fontBytes.Length + newFontPad + middleSize + 4 + nameBytes.Length + newNamePad + suffixLen);
        ms.Write(data[..(fontStart - 4)]);
        Span<byte> intBuf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(intBuf, fontBytes.Length);
        ms.Write(intBuf);
        ms.Write(fontBytes);
        if (newFontPad > 0) ms.Write(new byte[newFontPad]);
        ms.Write(data.Slice(oldFontAlignedEnd, middleSize));
        BinaryPrimitives.WriteInt32LittleEndian(intBuf, nameBytes.Length);
        ms.Write(intBuf);
        ms.Write(nameBytes);
        if (newNamePad > 0) ms.Write(new byte[newNamePad]);
        ms.Write(data[oldNameAlignedEnd..]);
        return ms.ToArray();
    }

    private static byte[] ReadResource(string name)
    {
        using var resource = typeof(StarTruckerDisplay).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("ملفات الخط العربي مفقودة من إصدار Locara.");
        var bytes = new byte[checked((int)resource.Length)];
        resource.ReadExactly(bytes);
        return bytes;
    }

}
