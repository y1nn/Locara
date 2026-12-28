using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Locara.Core;

public sealed partial class UnityBundleFormat : IFormatHandler
{
    public string Name => "unity-bundle";

    public bool Supports(string path) =>
        path.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<TextSlot> Extract(byte[] bytes)
    {
        if (!UnityFsBundle.IsUnityFs(bytes)) return [];
        var bundle = UnityFsBundle.Read(bytes);
        var slots = new List<TextSlot>();

        for (int nodeIndex = 0; nodeIndex < bundle.Nodes.Count; nodeIndex++)
        {
            var node = bundle.Nodes[nodeIndex];
            if ((node.Flags & 4) == 0) continue; // SerializedFile nodes have flag 0x4
            var sf = UnitySerializedFile.TryRead(node.Bytes);
            if (sf == null) continue;

            foreach (var obj in sf.Objects)
            {
                if (sf.IsStringTableType(obj.TypeIndex))
                {
                    var table = ParseStringTable(sf.Slice(obj));
                    if (table == null) continue;
                    string context = string.IsNullOrWhiteSpace(table.LocaleCode)
                        ? table.Name
                        : $"{table.Name} ({table.LocaleCode})";
                    foreach (var entry in table.Entries)
                    {
                        if (string.IsNullOrWhiteSpace(entry.Localized)) continue;
                        slots.Add(new TextSlot($"st:{nodeIndex}:{obj.PathId}:{entry.Id}", entry.Localized, context));
                    }
                }
                else if (sf.IsTextAssetType(obj.TypeIndex))
                {
                    var ta = ParseTextAsset(sf.Slice(obj));
                    if (ta == null || !IsTranslatableTextAsset(ta.Name, ta.Text)) continue;
                    slots.Add(new TextSlot($"ta:{nodeIndex}:{obj.PathId}", ta.Text, $"TextAsset: {ta.Name}"));
                }
            }
        }
        return slots;
    }

    public byte[] Apply(byte[] bytes, IReadOnlyDictionary<string, string> translations) =>
        ApplyWithDisplay(bytes, translations, displayOptions: null);

    internal byte[] ApplyWithDisplay(byte[] bytes, IReadOnlyDictionary<string, string> translations,
        UnityArabicDisplayOptions? displayOptions)
    {
        if (translations.Count == 0 || !UnityFsBundle.IsUnityFs(bytes)) return bytes;
        var bundle = UnityFsBundle.Read(bytes);
        var updatedNodes = new List<UnityFsNode>(bundle.Nodes.Count);
        bool anyChanged = false;

        for (int nodeIndex = 0; nodeIndex < bundle.Nodes.Count; nodeIndex++)
        {
            var node = bundle.Nodes[nodeIndex];
            if ((node.Flags & 4) == 0)
            {
                updatedNodes.Add(node);
                continue;
            }
            var sf = UnitySerializedFile.TryRead(node.Bytes);
            if (sf == null)
            {
                updatedNodes.Add(node);
                continue;
            }

            var replacements = new Dictionary<long, byte[]>();
            foreach (var obj in sf.Objects)
            {
                if (sf.IsStringTableType(obj.TypeIndex))
                {
                    var table = ParseStringTable(sf.Slice(obj));
                    if (table == null) continue;
                    string prefix = $"st:{nodeIndex}:{obj.PathId}:";
                    bool changed = false;
                    var newEntries = new List<StringTableEntry>(table.Entries.Count);
                    foreach (var entry in table.Entries)
                    {
                        string locator = prefix + entry.Id;
                        if (translations.TryGetValue(locator, out string? translated) && translated != entry.Localized)
                        {
                            string finalText = displayOptions != null ? displayOptions.TransformArabic(translated) : translated;
                            newEntries.Add(entry with { Localized = finalText });
                            changed = true;
                        }
                        else
                        {
                            newEntries.Add(entry);
                        }
                    }
                    if (changed)
                        replacements[obj.PathId] = RewriteStringTable(table, newEntries);
                }
                else if (sf.IsTextAssetType(obj.TypeIndex))
                {
                    string locator = $"ta:{nodeIndex}:{obj.PathId}";
                    if (!translations.TryGetValue(locator, out string? translated)) continue;
                    var ta = ParseTextAsset(sf.Slice(obj));
                    if (ta == null || translated == ta.Text) continue;
                    string finalText = displayOptions != null ? displayOptions.TransformArabic(translated) : translated;
                    replacements[obj.PathId] = RewriteTextAsset(ta, finalText);
                }
            }

            if (replacements.Count > 0)
            {
                byte[] rebuiltCab = sf.Rewrite(replacements);
                updatedNodes.Add(node with { Bytes = rebuiltCab });
                anyChanged = true;
            }
            else
            {
                updatedNodes.Add(node);
            }
        }

        if (!anyChanged) return bytes;
        byte[] rebuilt = bundle.Write(updatedNodes, out _);

        // Verify read-back of the entire rebuilt UnityFS bundle
        _ = UnityFsBundle.Read(rebuilt);
        return rebuilt;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Companion instance API alongside Apply and ApplyWithDisplay.")]
    internal byte[] ApplyToSiblingLocaleBundle(byte[] englishBundleBytes, byte[] targetLocaleBundleBytes,
        IReadOnlyDictionary<string, string> translations, UnityArabicDisplayOptions? displayOptions = null,
        ISet<string>? diagnosticMatches = null)
    {
        if (translations.Count == 0
            || !UnityFsBundle.IsUnityFs(englishBundleBytes)
            || !UnityFsBundle.IsUnityFs(targetLocaleBundleBytes))
            return targetLocaleBundleBytes;

        var englishBundle = UnityFsBundle.Read(englishBundleBytes);
        var byTableAndId = new Dictionary<(string TableBaseName, long EntryId), (string English, string? Translated, string Locator)>();
        var byId = new Dictionary<long, (string English, string? Translated, string Locator)>();
        var ambiguousIds = new HashSet<long>();

        for (int nodeIndex = 0; nodeIndex < englishBundle.Nodes.Count; nodeIndex++)
        {
            var node = englishBundle.Nodes[nodeIndex];
            if ((node.Flags & 4) == 0) continue;
            var sf = UnitySerializedFile.TryRead(node.Bytes);
            if (sf == null) continue;

            foreach (var obj in sf.Objects)
            {
                if (!sf.IsStringTableType(obj.TypeIndex)) continue;
                var table = ParseStringTable(sf.Slice(obj));
                if (table == null) continue;

                string normTable = NormalizeStringTableBaseName(table.Name, table.LocaleCode);
                string prefix = $"st:{nodeIndex}:{obj.PathId}:";
                foreach (var entry in table.Entries)
                {
                    string locator = prefix + entry.Id;
                    string? translated = translations.TryGetValue(locator, out string? t) ? t : null;
                    var mapped = (entry.Localized, translated, locator);
                    byTableAndId[(normTable, entry.Id)] = mapped;
                    if (!byId.TryAdd(entry.Id, mapped))
                        ambiguousIds.Add(entry.Id);
                }
            }
        }

        if (byTableAndId.Count == 0)
            return targetLocaleBundleBytes;

        var targetBundle = UnityFsBundle.Read(targetLocaleBundleBytes);
        var updatedNodes = new List<UnityFsNode>(targetBundle.Nodes.Count);
        bool anyChanged = false;

        foreach (var node in targetBundle.Nodes)
        {
            if ((node.Flags & 4) == 0)
            {
                updatedNodes.Add(node);
                continue;
            }
            var sf = UnitySerializedFile.TryRead(node.Bytes);
            if (sf == null)
            {
                updatedNodes.Add(node);
                continue;
            }

            var replacements = new Dictionary<long, byte[]>();
            foreach (var obj in sf.Objects)
            {
                if (!sf.IsStringTableType(obj.TypeIndex)) continue;
                var table = ParseStringTable(sf.Slice(obj));
                if (table == null) continue;

                string normTable = NormalizeStringTableBaseName(table.Name, table.LocaleCode);
                bool changed = false;
                var newEntries = new List<StringTableEntry>(table.Entries.Count);
                foreach (var entry in table.Entries)
                {
                    bool found = byTableAndId.TryGetValue((normTable, entry.Id), out var mapped)
                        || (!ambiguousIds.Contains(entry.Id) && byId.TryGetValue(entry.Id, out mapped));

                    if (found)
                    {
                        if (mapped.Translated != null)
                        {
                            diagnosticMatches?.Add(mapped.Locator);
                            string finalText = displayOptions != null
                                ? displayOptions.TransformArabic(mapped.Translated)
                                : mapped.Translated;
                            if (finalText != entry.Localized)
                            {
                                newEntries.Add(entry with { Localized = finalText });
                                changed = true;
                                continue;
                            }
                        }
                        else if (diagnosticMatches == null && !string.IsNullOrWhiteSpace(mapped.English) && mapped.English != entry.Localized)
                        {
                            newEntries.Add(entry with { Localized = mapped.English });
                            changed = true;
                            continue;
                        }
                    }

                    newEntries.Add(entry);
                }

                if (changed)
                    replacements[obj.PathId] = RewriteStringTable(table, newEntries);
            }

            if (replacements.Count > 0)
            {
                byte[] rebuiltCab = sf.Rewrite(replacements);
                updatedNodes.Add(node with { Bytes = rebuiltCab });
                anyChanged = true;
            }
            else
            {
                updatedNodes.Add(node);
            }
        }

        if (!anyChanged) return targetLocaleBundleBytes;
        byte[] rebuilt = targetBundle.Write(updatedNodes, out _);

        // Verify read-back of the entire rebuilt UnityFS bundle
        _ = UnityFsBundle.Read(rebuilt);
        return rebuilt;
    }

    private static string NormalizeStringTableBaseName(string tableName, string localeCode)
    {
        string result = tableName.Trim();
        if (result.Length == 0) return "";

        string trimmedLocale = localeCode.Trim();
        if (trimmedLocale.Length > 0)
        {
            string altLocale = trimmedLocale.Contains('_')
                ? trimmedLocale.Replace('_', '-')
                : trimmedLocale.Replace('-', '_');
            foreach (string loc in new[] { trimmedLocale, altLocale })
            {
                result = StripExplicitLocaleSuffix(result, loc);
            }
        }

        // Strip trailing parenthesized or delimited locale tokens (e.g. "UI_en-US", "UI (en)", "UI_English").
        for (int pass = 0; pass < 2; pass++)
        {
            var parenMatch = TrailingParenLocalePattern().Match(result);
            if (parenMatch.Success && LocaleClassifier.IsKnownLocaleToken(parenMatch.Groups[1].Value))
            {
                result = result[..parenMatch.Index].TrimEnd('_', '-', ' ');
                continue;
            }

            var sepMatch = TrailingDelimitedLocalePattern().Match(result);
            if (sepMatch.Success && LocaleClassifier.IsKnownLocaleToken(sepMatch.Groups[1].Value))
            {
                result = result[..sepMatch.Index].TrimEnd('_', '-', ' ');
                continue;
            }

            break;
        }

        return result.ToLowerInvariant();
    }

    private static string StripExplicitLocaleSuffix(string name, string locale)
    {
        string[] patterns = [$" ({locale})", $"({locale})", $"_{locale}", $"-{locale}", $" {locale}"];
        foreach (string suffix in patterns)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^suffix.Length].TrimEnd('_', '-', ' ');
        }
        return name;
    }

    [GeneratedRegex(@"\s*\(([A-Za-z]{2,15}(?:[-_][A-Za-z0-9]{2,4})?)\)$")]
    private static partial Regex TrailingParenLocalePattern();

    [GeneratedRegex(@"[-_\s]+([A-Za-z]{2,15}(?:[-_][A-Za-z0-9]{2,4})?)$")]
    private static partial Regex TrailingDelimitedLocalePattern();

    internal static string? DetectStringTableLocale(byte[] bytes)
    {
        if (!UnityFsBundle.IsUnityFs(bytes)) return null;
        try
        {
            var bundle = UnityFsBundle.Read(bytes);
            foreach (var node in bundle.Nodes)
            {
                if ((node.Flags & 4) == 0) continue;
                var sf = UnitySerializedFile.TryRead(node.Bytes);
                if (sf == null) continue;
                foreach (var obj in sf.Objects)
                {
                    if (!sf.IsStringTableType(obj.TypeIndex)) continue;
                    var table = ParseStringTable(sf.Slice(obj));
                    if (table != null && !string.IsNullOrWhiteSpace(table.LocaleCode))
                        return table.LocaleCode.Trim();
                }
            }
        }
        catch { }
        return null;
    }

    internal static uint ComputeUncompressedCrc32(byte[] bytes) =>
        UnityFsBundle.Read(bytes).UncompressedStreamCrc32;

    internal static bool HasTranslatableContent(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 32 || info.Length > 32L * 1024 * 1024) return false;
            Span<byte> magic = stackalloc byte[8];
            using (var fs = File.OpenRead(filePath))
            {
                if (fs.Read(magic) < 8 || !magic.SequenceEqual("UnityFS\0"u8)) return false;
            }
            byte[] bytes = File.ReadAllBytes(filePath);
            return new UnityBundleFormat().Extract(bytes).Count > 0;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsCandidateBundlePath(string relativePath)
    {
        string p = relativePath.Replace('\\', '/');
        if (p.Contains("/StreamingAssets/aa/", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("StreamingAssets/aa/", StringComparison.OrdinalIgnoreCase))
            return true;
        string name = Path.GetFileName(p);
        return CandidateBundleNamePattern().IsMatch(name);
    }

    [GeneratedRegex(@"(?:loc|lang|string|table|text|dialog|i18n|l10n)", RegexOptions.IgnoreCase)]
    private static partial Regex CandidateBundleNamePattern();

    private sealed record StringTableEntry(long Id, string Localized, byte[] MetadataRaw);
    private sealed record ParsedStringTable(string Name, string LocaleCode, byte[] PrefixBeforeTableData,
        IReadOnlyList<StringTableEntry> Entries, byte[] TailAfterTableData);

    private static ParsedStringTable? ParseStringTable(ReadOnlySpan<byte> data)
    {
        // Standard Unity.Localization.Tables.StringTable layout (verified on Unity 2020–Unity 6):
        // m_GameObject (12) + m_Enabled (4 aligned) + m_Script (12) + m_Name (aligned str)
        // + m_LocaleId.m_Code (aligned str) + m_SharedData (12)
        // + m_Metadata.m_Items (int count + count*8 rid)
        // + m_TableData (int count + entries: { Int64 m_Id, aligned str m_Localized, m_Metadata.m_Items (int + count*8) })
        // + references tail (verbatim)
        int pos = 0;
        if (data.Length < 48) return null;
        pos += 12; // m_GameObject
        pos += 4;  // m_Enabled + 3B align
        pos += 12; // m_Script
        if (!TryReadAlignedString(data, ref pos, out string name)) return null;
        if (!TryReadAlignedString(data, ref pos, out string localeCode)) return null;
        if (pos + 16 > data.Length) return null;
        pos += 12; // m_SharedData

        int tableMetaCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
        if (tableMetaCount < 0 || tableMetaCount > 10_000 || pos + tableMetaCount * 8 > data.Length) return null;
        pos += tableMetaCount * 8;

        int tableDataStart = pos;
        if (pos + 4 > data.Length) return null;
        int entryCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
        if (entryCount < 0 || entryCount > 200_000) return null;

        var entries = new List<StringTableEntry>(entryCount);
        for (int i = 0; i < entryCount; i++)
        {
            if (pos + 12 > data.Length) return null;
            long id = BinaryPrimitives.ReadInt64LittleEndian(data[pos..]); pos += 8;
            if (!TryReadAlignedString(data, ref pos, out string localized)) return null;
            if (pos + 4 > data.Length) return null;
            int metaStart = pos;
            int metaCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            if (metaCount < 0 || metaCount > 10_000 || pos + metaCount * 8 > data.Length) return null;
            pos += metaCount * 8;
            entries.Add(new StringTableEntry(id, localized, data.Slice(metaStart, pos - metaStart).ToArray()));
        }

        return new ParsedStringTable(
            name,
            localeCode,
            data[..tableDataStart].ToArray(),
            entries,
            data[pos..].ToArray());
    }

    private static byte[] RewriteStringTable(ParsedStringTable table, IReadOnlyList<StringTableEntry> entries)
    {
        using var ms = new MemoryStream(table.PrefixBeforeTableData.Length + table.TailAfterTableData.Length + entries.Count * 32);
        ms.Write(table.PrefixBeforeTableData);
        WriteI32LE(ms, entries.Count);
        foreach (var entry in entries)
        {
            WriteI64LE(ms, entry.Id);
            WriteAlignedString(ms, entry.Localized);
            ms.Write(entry.MetadataRaw);
        }
        ms.Write(table.TailAfterTableData);
        return ms.ToArray();
    }

    internal sealed record ParsedTextAsset(string Name, string Text, byte[] Tail);

    internal static ParsedTextAsset? ParseTextAsset(ReadOnlySpan<byte> data)
    {
        int pos = 0;
        if (!TryReadAlignedString(data, ref pos, out string name)) return null;
        if (!TryReadAlignedString(data, ref pos, out string text)) return null;
        return new ParsedTextAsset(name, text, data[pos..].ToArray());
    }

    internal static byte[] RewriteTextAsset(ParsedTextAsset ta, string newText)
    {
        using var ms = new MemoryStream();
        WriteAlignedString(ms, ta.Name);
        WriteAlignedString(ms, newText);
        ms.Write(ta.Tail);
        return ms.ToArray();
    }

    private static bool IsTranslatableTextAsset(string name, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 256_000 || text.Contains('\0')) return false;
        if (IgnoredTextAssetNamePattern().IsMatch(name)) return false;
        // Skip binary/control blobs
        int controlCount = 0;
        foreach (char c in text)
        {
            if (char.IsControl(c) && c is not ('\r' or '\n' or '\t')) controlCount++;
        }
        if (controlCount > 0) return false;
        return TextQualityClassifier.ClassifyString(text) == StringQuality.Human;
    }

    private static bool TryReadAlignedString(ReadOnlySpan<byte> data, ref int pos, out string value)
    {
        value = "";
        if (pos + 4 > data.Length) return false;
        int len = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]);
        pos += 4;
        if (len < 0 || pos + len > data.Length) return false;
        value = Encoding.UTF8.GetString(data.Slice(pos, len));
        int aligned = (len + 3) & ~3;
        if (pos + aligned > data.Length) return false;
        pos += aligned;
        return true;
    }

    private static void WriteAlignedString(Stream ms, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        WriteI32LE(ms, utf8.Length);
        ms.Write(utf8);
        int pad = (4 - (utf8.Length % 4)) % 4;
        if (pad > 0) ms.Write(new byte[pad]);
    }

    private static void WriteI32LE(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); s.Write(b); }
    private static void WriteI64LE(Stream s, long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(b, v); s.Write(b); }

    [GeneratedRegex(@"(?:^link$|shader|license|notice|thirdparty|readme|changelog|manifest|version)", RegexOptions.IgnoreCase)]
    private static partial Regex IgnoredTextAssetNamePattern();
}

internal static partial class UnityAddressablesCatalog
{
    internal sealed record BundleUpdate(string RelativePath, uint OldCabCrc, uint OldBundleSize, uint NewCabCrc, uint NewBundleSize);
    internal sealed record CatalogPatch(string RelativePath, string OriginalHash, byte[] RewrittenBytes, int UpdatedBundles);

    public static IReadOnlyList<CatalogPatch> PreparePatches(string gameRoot, IReadOnlyList<BundleUpdate> updates, CancellationToken cancellation)
    {
        if (updates.Count == 0 || !Directory.Exists(gameRoot)) return [];

        var byCatalogDir = new Dictionary<string, List<BundleUpdate>>(StringComparer.OrdinalIgnoreCase);
        foreach (var update in updates)
        {
            string? catalogDir = FindAddressablesDir(gameRoot, update.RelativePath);
            if (catalogDir == null) continue;
            if (!byCatalogDir.TryGetValue(catalogDir, out var list))
            {
                list = [];
                byCatalogDir[catalogDir] = list;
            }
            list.Add(update);
        }

        var patches = new List<CatalogPatch>();
        foreach (var (catalogDir, list) in byCatalogDir)
        {
            cancellation.ThrowIfCancellationRequested();
            string binPath = Path.Combine(catalogDir, "catalog.bin");
            if (File.Exists(binPath))
            {
                Identity.RequireNoLinks(binPath);
                byte[] original = File.ReadAllBytes(binPath);
                byte[] patched = PatchBinaryCatalog(original, list, out int count);
                if (count > 0)
                {
                    string rel = Identity.SafePath(Path.GetRelativePath(gameRoot, binPath));
                    patches.Add(new CatalogPatch(rel, Identity.Hash(original), patched, count));
                }
            }

            string jsonPath = Path.Combine(catalogDir, "catalog.json");
            if (File.Exists(jsonPath))
            {
                Identity.RequireNoLinks(jsonPath);
                byte[] original = File.ReadAllBytes(jsonPath);
                byte[] patched = PatchJsonCatalog(original, list, out int count);
                if (count > 0)
                {
                    string rel = Identity.SafePath(Path.GetRelativePath(gameRoot, jsonPath));
                    patches.Add(new CatalogPatch(rel, Identity.Hash(original), patched, count));
                }
            }
        }
        return patches;
    }

    internal static byte[] PatchBinaryCatalog(byte[] original, IReadOnlyList<BundleUpdate> updates, out int updatedCount)
    {
        byte[] copy = (byte[])original.Clone();
        updatedCount = 0;
        foreach (var u in updates)
        {
            if (u.OldCabCrc == u.NewCabCrc && u.OldBundleSize == u.NewBundleSize) continue;
            var offsets = new List<int>();
            for (int i = 0; i <= copy.Length - 8; i++)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(i)) == u.OldCabCrc
                    && BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(i + 4)) == u.OldBundleSize)
                {
                    offsets.Add(i);
                }
            }
            if (offsets.Count == 1)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offsets[0]), u.NewCabCrc);
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offsets[0] + 4), u.NewBundleSize);
                updatedCount++;
            }
        }
        return copy;
    }

    internal static byte[] PatchJsonCatalog(byte[] original, IReadOnlyList<BundleUpdate> updates, out int updatedCount)
    {
        var decoded = TextEncodingHelper.DecodeTextWithMetadata(original);
        string text = decoded.Text;
        updatedCount = 0;
        foreach (var u in updates)
        {
            if (u.OldCabCrc == u.NewCabCrc && u.OldBundleSize == u.NewBundleSize) continue;
            string oldCrcToken = $"\"m_Crc\":{u.OldCabCrc}";
            string oldSizeToken = $"\"m_BundleSize\":{u.OldBundleSize}";
            int crcIdx = text.IndexOf(oldCrcToken, StringComparison.Ordinal);
            if (crcIdx < 0) continue;
            int searchEnd = Math.Min(text.Length, crcIdx + 512);
            int sizeIdx = text.IndexOf(oldSizeToken, crcIdx, searchEnd - crcIdx, StringComparison.Ordinal);
            if (sizeIdx < 0) continue;

            text = text[..crcIdx]
                + $"\"m_Crc\":{u.NewCabCrc}"
                + text[(crcIdx + oldCrcToken.Length)..sizeIdx]
                + $"\"m_BundleSize\":{u.NewBundleSize}"
                + text[(sizeIdx + oldSizeToken.Length)..];
            updatedCount++;
        }
        return updatedCount == 0
            ? original
            : TextEncodingHelper.EncodeText(text, decoded.Encoding, decoded.Preamble);
    }

    private static string? FindAddressablesDir(string gameRoot, string bundleRelativePath)
    {
        string full = Path.GetFullPath(Path.Combine(gameRoot, bundleRelativePath));
        string root = Path.GetFullPath(gameRoot);
        for (string? dir = Path.GetDirectoryName(full);
             dir != null && Identity.Within(dir, root);
             dir = Path.GetDirectoryName(dir))
        {
            if (File.Exists(Path.Combine(dir, "catalog.bin")) || File.Exists(Path.Combine(dir, "catalog.json")))
                return dir;
            if (StringComparer.OrdinalIgnoreCase.Equals(dir, root)) break;
        }
        return null;
    }
}
