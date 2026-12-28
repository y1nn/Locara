using System.Buffers.Binary;
using System.Text;

namespace Locara.Core;

public sealed record I2LanguageColumn(int Index, string Name, string Code);

public sealed class UnityI2Format : IFormatHandler
{
    public static UnityI2Format Instance { get; } = new();
    public string Name => "unity-i2";

    public bool Supports(string path)
    {
        string file = Path.GetFileName(path);
        return file.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase)
            || file.Equals("resources.assets", StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<TextSlot> Extract(byte[] bytes)
    {
        byte[]? resAssets = ResolveResourcesBytes(bytes);
        return resAssets == null ? [] : ExtractFromResources(resAssets);
    }

    public byte[] Apply(byte[] bytes, IReadOnlyDictionary<string, string> translations) =>
        ApplyWithFont(bytes, translations, fontChoice: null, out _);

    internal static IReadOnlyList<I2LanguageColumn> ListAvailableLanguages(string filePath)
    {
        try
        {
            byte[]? resAssets = ReadResourcesBytesFromFile(filePath);
            return resAssets == null ? [] : ListAvailableLanguagesFromBytes(resAssets);
        }
        catch
        {
            return [];
        }
    }

    internal static IReadOnlyList<I2LanguageColumn> ListAvailableLanguagesFromBytes(byte[] bytes)
    {
        try
        {
            byte[]? resAssets = ResolveResourcesBytes(bytes);
            if (resAssets == null) return [];
            var sf = UnitySerializedFile.TryRead(resAssets);
            if (sf == null) return [];

            var result = new List<I2LanguageColumn>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, parsed) in FindI2Objects(sf))
            {
                foreach (var lang in parsed.Languages)
                {
                    string key = !string.IsNullOrWhiteSpace(lang.Code) ? lang.Code.Trim() : lang.Name.Trim();
                    if (key.Length > 0 && seen.Add(key))
                        result.Add(lang);
                }
            }
            return result;
        }
        catch
        {
            return [];
        }
    }

    internal static byte[] ApplyWithFont(byte[] bytes, IReadOnlyDictionary<string, string> translations,
        ArabicFontChoice? fontChoice, out bool arabicFontPatched, UnityArabicDisplayOptions? displayOptions = null,
        string? targetLocaleCode = null)
    {
        arabicFontPatched = false;
        if (translations.Count == 0) return bytes;
        if (UnityFsBundle.IsUnityFs(bytes))
        {
            var bundle = UnityFsBundle.Read(bytes);
            var updatedNodes = new List<UnityFsNode>(bundle.Nodes.Count);
            bool anyChanged = false;
            foreach (var node in bundle.Nodes)
            {
                if (node.Name.Equals("resources.assets", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] rewritten = ApplyToResources(node.Bytes, translations, fontChoice, out arabicFontPatched, displayOptions, targetLocaleCode);
                    if (!ReferenceEquals(rewritten, node.Bytes)) anyChanged = true;
                    updatedNodes.Add(node with { Bytes = rewritten });
                }
                else updatedNodes.Add(node);
            }
            return anyChanged ? bundle.Write(updatedNodes, out _) : bytes;
        }
        return ApplyToResources(bytes, translations, fontChoice, out arabicFontPatched, displayOptions, targetLocaleCode);
    }

    internal static bool HasI2Languages(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 256) return false;
            byte[]? resAssets = ReadResourcesBytesFromFile(filePath);
            if (resAssets == null) return false;
            var sf = UnitySerializedFile.TryRead(resAssets);
            return sf != null && FindI2Objects(sf).Count > 0;
        }
        catch
        {
            return false;
        }
    }

    internal static IReadOnlyList<TextSlot> ExtractFromFile(string filePath)
    {
        byte[]? resAssets = ReadResourcesBytesFromFile(filePath);
        return resAssets == null ? [] : ExtractFromResources(resAssets);
    }

    internal static void ApplyToFile(string sourceFilePath, string destinationFilePath,
        IReadOnlyDictionary<string, string> translations, ArabicFontChoice? fontChoice,
        CancellationToken cancellation, out bool arabicFontPatched, UnityArabicDisplayOptions? displayOptions = null,
        string? targetLocaleCode = null, ISet<string>? diagnosticMatches = null)
    {
        arabicFontPatched = false;
        string file = Path.GetFileName(sourceFilePath);
        if (file.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase))
        {
            byte[] resAssets = UnityFsStream.TryReadNode(sourceFilePath, "resources.assets")
                ?? throw new InvalidDataException("لم يُعثر على resources.assets داخل data.unity3d.");
            byte[] patchedRes = ApplyToResources(resAssets, translations, fontChoice, out arabicFontPatched, displayOptions, targetLocaleCode, diagnosticMatches);
            UnityFsStream.PatchNode(sourceFilePath, destinationFilePath, "resources.assets", patchedRes, cancellation);
            return;
        }

        byte[] orig = File.ReadAllBytes(sourceFilePath);
        byte[] updated = ApplyToResources(orig, translations, fontChoice, out arabicFontPatched, displayOptions, targetLocaleCode, diagnosticMatches);
        Directory.CreateDirectory(Path.GetDirectoryName(destinationFilePath)!);
        File.WriteAllBytes(destinationFilePath, updated);
    }

    private static byte[]? ReadResourcesBytesFromFile(string filePath)
    {
        string file = Path.GetFileName(filePath);
        if (file.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase))
            return UnityFsStream.TryReadNode(filePath, "resources.assets");
        var info = new FileInfo(filePath);
        return info.Length <= 128L * 1024 * 1024 ? File.ReadAllBytes(filePath) : null;
    }

    private static byte[]? ResolveResourcesBytes(byte[] bytes)
    {
        if (UnityFsBundle.IsUnityFs(bytes))
        {
            var bundle = UnityFsBundle.Read(bytes);
            return bundle.Nodes.FirstOrDefault(n => n.Name.Equals("resources.assets", StringComparison.OrdinalIgnoreCase))?.Bytes;
        }
        return bytes;
    }

    internal static IReadOnlyList<TextSlot> ExtractFromResources(byte[] resAssets)
    {
        var sf = UnitySerializedFile.TryRead(resAssets);
        if (sf == null) return [];
        var slots = new List<TextSlot>();

        foreach (var (obj, parsed) in FindI2Objects(sf))
        {
            int langIdx = parsed.PrimaryLanguageIndex;
            for (int i = 0; i < parsed.Terms.Count; i++)
            {
                var term = parsed.Terms[i];
                if (term.TermType != 0) continue; // Text terms only (0 = Text, skip Sprites/Fonts/Audio)
                if (langIdx >= term.Languages.Count) continue;
                string source = term.Languages[langIdx];
                if (string.IsNullOrWhiteSpace(source)) continue;
                slots.Add(new TextSlot($"i2:{obj.PathId}:{i}:{term.Key}", source, term.Key));
            }
        }
        return slots;
    }

    internal static byte[] ApplyToResources(byte[] resAssets, IReadOnlyDictionary<string, string> translations,
        ArabicFontChoice? fontChoice, out bool arabicFontPatched, UnityArabicDisplayOptions? displayOptions = null,
        string? targetLocaleCode = null, ISet<string>? diagnosticMatches = null)
    {
        arabicFontPatched = false;
        if (translations.Count == 0) return resAssets;
        var sf = UnitySerializedFile.TryRead(resAssets)
            ?? throw new InvalidDataException("تعذّرت قراءة resources.assets.");

        var opts = displayOptions ?? UnityArabicDisplayOptions.Default;
        var replacements = new Dictionary<long, byte[]>();
        bool hasArabic = translations.Values.Any(ArabicTextEngine.HasArabic);
        if (hasArabic)
            arabicFontPatched = UnityTmpArabicPatcher.TryPatch(sf, fontChoice, replacements, opts.FontScale, opts.ContrastBoost);

        bool anyI2Changed = false;
        foreach (var (obj, parsed) in FindI2Objects(sf))
        {
            int primaryIdx = parsed.PrimaryLanguageIndex;
            int targetIdx = string.IsNullOrWhiteSpace(targetLocaleCode)
                ? primaryIdx
                : ResolveTargetLanguageIndex(parsed.Languages, targetLocaleCode);
            bool isAlternateSlot = targetIdx != primaryIdx;

            bool objChanged = false;
            var updatedTerms = new List<I2Term>(parsed.Terms.Count);
            for (int i = 0; i < parsed.Terms.Count; i++)
            {
                var term = parsed.Terms[i];
                string locator = $"i2:{obj.PathId}:{i}:{term.Key}";
                if (term.TermType == 0 && targetIdx < term.Languages.Count
                    && translations.TryGetValue(locator, out string? translated))
                {
                    diagnosticMatches?.Add(locator);
                    if (translated != term.Languages[targetIdx])
                    {
                        bool shouldShapeI2 = (arabicFontPatched || displayOptions != null) && opts.ShapeArabic;
                        string finalValue = shouldShapeI2 && ArabicTextEngine.HasArabic(translated)
                            ? ArabicTextEngine.WrapAndShape(translated, opts.MaxLineChars)
                            : translated;
                        var langs = term.Languages.ToArray();
                        langs[targetIdx] = finalValue;
                        updatedTerms.Add(term with { Languages = langs });
                        objChanged = true;
                    }
                    else
                    {
                        updatedTerms.Add(term);
                    }
                }
                else if (diagnosticMatches == null && isAlternateSlot && term.TermType == 0
                    && primaryIdx < term.Languages.Count && targetIdx < term.Languages.Count
                    && term.Languages[targetIdx] != term.Languages[primaryIdx])
                {
                    var langs = term.Languages.ToArray();
                    langs[targetIdx] = langs[primaryIdx];
                    updatedTerms.Add(term with { Languages = langs });
                    objChanged = true;
                }
                else
                {
                    updatedTerms.Add(term);
                }
            }

            if (objChanged)
            {
                replacements[obj.PathId] = RewriteI2(parsed, updatedTerms);
                anyI2Changed = true;
            }
        }

        if (!anyI2Changed)
        {
            arabicFontPatched = false;
            return resAssets;
        }
        return sf.Rewrite(replacements);
    }

    private static readonly Dictionary<string, string> I2BaseSubtagToLanguageName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "English",
        ["de"] = "German",
        ["fr"] = "French",
        ["ru"] = "Russian",
        ["es"] = "Spanish",
        ["it"] = "Italian",
        ["pt"] = "Portuguese",
        ["ja"] = "Japanese",
        ["ko"] = "Korean",
        ["zh"] = "Chinese",
        ["pl"] = "Polish",
        ["tr"] = "Turkish",
        ["nl"] = "Dutch",
        ["sv"] = "Swedish",
        ["da"] = "Danish",
        ["fi"] = "Finnish",
        ["no"] = "Norwegian",
        ["cs"] = "Czech",
        ["hu"] = "Hungarian",
        ["ro"] = "Romanian",
        ["uk"] = "Ukrainian",
        ["vi"] = "Vietnamese",
        ["th"] = "Thai",
        ["id"] = "Indonesian",
        ["ar"] = "Arabic"
    };

    private static int ResolveTargetLanguageIndex(IReadOnlyList<I2LanguageColumn> languages, string targetLocaleCode)
    {
        string wanted = targetLocaleCode.Trim();
        string wantedNorm = wanted.Replace('_', '-');
        string wantedBase = ExtractBaseSubtag(wantedNorm);

        // 1. Exact match on Code or Name (case-insensitive)
        foreach (var lang in languages)
        {
            string codeNorm = lang.Code.Trim().Replace('_', '-');
            if (codeNorm.Equals(wantedNorm, StringComparison.OrdinalIgnoreCase)
                || lang.Name.Trim().Equals(wanted, StringComparison.OrdinalIgnoreCase))
                return lang.Index;
        }

        // 2. Base subtag match on Code (e.g. "de" matches "de-DE" or "de-DE" matches "de")
        foreach (var lang in languages)
        {
            string codeNorm = lang.Code.Trim().Replace('_', '-');
            if (codeNorm.Length > 0 && ExtractBaseSubtag(codeNorm).Equals(wantedBase, StringComparison.OrdinalIgnoreCase))
                return lang.Index;
        }

        // 3. Language name match via base subtag (e.g. "de" matching Name="German" or "German" matching Code="de")
        if (I2BaseSubtagToLanguageName.TryGetValue(wantedBase, out string? mappedName))
        {
            foreach (var lang in languages)
            {
                if (lang.Name.Trim().Equals(mappedName, StringComparison.OrdinalIgnoreCase)
                    || lang.Name.Trim().StartsWith(mappedName + " ", StringComparison.OrdinalIgnoreCase)
                    || lang.Name.Trim().StartsWith(mappedName + "(", StringComparison.OrdinalIgnoreCase))
                    return lang.Index;
            }
        }

        foreach (var (code, name) in I2BaseSubtagToLanguageName)
        {
            if (name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var lang in languages)
                {
                    string codeNorm = lang.Code.Trim().Replace('_', '-');
                    if (codeNorm.Length > 0 && ExtractBaseSubtag(codeNorm).Equals(code, StringComparison.OrdinalIgnoreCase))
                        return lang.Index;
                }
            }
        }

        throw new InvalidOperationException($"لم يُعثر على عمود اللغة المستهدفة «{targetLocaleCode}» داخل جدول I2Languages.");
    }

    private static string ExtractBaseSubtag(string normalizedCode)
    {
        int dash = normalizedCode.IndexOf('-');
        return dash > 0 ? normalizedCode[..dash] : normalizedCode;
    }

    private sealed record I2Term(string Key, int TermType, IReadOnlyList<string> Languages, byte[] TrailingRaw);
    private sealed record ParsedI2(byte[] PrefixBeforeTerms, IReadOnlyList<I2Term> Terms, byte[] TailAfterTerms,
        int PrimaryLanguageIndex, IReadOnlyList<I2LanguageColumn> Languages);

    private static List<(UnitySerializedFile.ObjectEntry Obj, ParsedI2 Data)> FindI2Objects(UnitySerializedFile sf)
    {
        var result = new List<(UnitySerializedFile.ObjectEntry, ParsedI2)>();
        foreach (var obj in sf.Objects)
        {
            if (sf.Types[obj.TypeIndex].ClassId != 114 || obj.ByteSize < 128) continue;
            var data = sf.Slice(obj);
            if (!TryReadAlignedString(data, 28, out string name, out int afterName)) continue;
            if (!name.Contains("I2Languages", StringComparison.OrdinalIgnoreCase)) continue;
            var parsed = TryParseI2(data, afterName);
            if (parsed != null) result.Add((obj, parsed));
        }
        return result;
    }

    private static ParsedI2? TryParseI2(ReadOnlySpan<byte> data, int afterName)
    {
        // Standard I2.Loc.LanguageSourceAsset layout after m_Name:
        // UserAgreesToHaveItOnTheScene(4) + UserAgreesToHaveItInsideTheResourcesFolder(4) + Assets(PPtr[] array: int count + count*12)
        // OR compact 12-byte header (when Assets.Count==0) followed by mTerms(int count + TermData[])
        // Let's parse Assets properly: int flags/agrees (4 or 8 bytes), Assets count, then mTerms!
        // Try both standard I2 v2.8.x header offsets (afterName + 8, +12, +16) so it works across I2 versions.
        int[] candidateTermListOffsets = [afterName + 12, afterName + 8, afterName + 16];
        foreach (int termsStart in candidateTermListOffsets)
        {
            if (TryParseTermsAt(data, termsStart, out var parsed))
                return parsed;
        }
        return null;
    }

    private static bool TryParseTermsAt(ReadOnlySpan<byte> data, int termsStart, out ParsedI2? parsed)
    {
        parsed = null;
        if (termsStart < 0 || termsStart + 4 > data.Length) return false;
        int pos = termsStart;
        int termCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
        if (termCount <= 0 || termCount > 250_000) return false;

        var terms = new List<I2Term>(Math.Min(termCount, 4096));
        int expectedLangCount = -1;

        for (int t = 0; t < termCount; t++)
        {
            if (!TryReadAlignedString(data, pos, out string key, out pos) || key.Length == 0 || key.Length > 512)
                return false;
            if (pos + 8 > data.Length) return false;
            int termType = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            if (termType < 0 || termType > 32) return false;
            int langCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            if (langCount <= 0 || langCount > 128) return false;
            if (expectedLangCount < 0) expectedLangCount = langCount;

            var langs = new string[langCount];
            for (int l = 0; l < langCount; l++)
            {
                if (!TryReadAlignedString(data, pos, out string val, out pos)) return false;
                langs[l] = val;
            }

            int trailingStart = pos;
            if (pos + 4 > data.Length) return false;
            int flagsCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            if (flagsCount < 0 || flagsCount > 256) return false;
            int flagsAligned = (flagsCount + 3) & ~3;
            if (pos + flagsAligned + 4 > data.Length) return false;
            pos += flagsAligned;

            int touchCount = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]); pos += 4;
            if (touchCount < 0 || touchCount > 128) return false;
            for (int l = 0; l < touchCount; l++)
            {
                if (!TryReadAlignedString(data, pos, out _, out pos)) return false;
            }

            terms.Add(new I2Term(key, termType, langs, data.Slice(trailingStart, pos - trailingStart).ToArray()));
        }

        // Parse mLanguages in the tail to find English index and collect all language columns!
        int tailStart = pos;
        int primaryIdx = 0;
        var languages = new List<I2LanguageColumn>();
        if (pos + 12 <= data.Length)
        {
            int p = pos + 8; // CaseInsensitiveTerms(4) + OnMissingTranslation(4)
            if (TryReadAlignedString(data, p, out _, out p) && p + 4 <= data.Length)
            {
                int mLangCount = BinaryPrimitives.ReadInt32LittleEndian(data[p..]); p += 4;
                if (mLangCount == expectedLangCount)
                {
                    bool foundPrimary = false;
                    for (int i = 0; i < mLangCount; i++)
                    {
                        if (!TryReadAlignedString(data, p, out string lname, out p)) break;
                        if (!TryReadAlignedString(data, p, out string lcode, out p)) break;
                        if (p + 4 > data.Length) break;
                        p += 4; // Flags
                        languages.Add(new I2LanguageColumn(i, lname, lcode));
                        if (!foundPrimary && (lcode.Equals("en", StringComparison.OrdinalIgnoreCase)
                            || lcode.StartsWith("en-", StringComparison.OrdinalIgnoreCase)
                            || lcode.StartsWith("en_", StringComparison.OrdinalIgnoreCase)
                            || lname.Equals("English", StringComparison.OrdinalIgnoreCase)))
                        {
                            primaryIdx = i;
                            foundPrimary = true;
                        }
                    }
                }
            }
        }

        parsed = new ParsedI2(
            data[..termsStart].ToArray(),
            terms,
            data[tailStart..].ToArray(),
            primaryIdx,
            languages);
        return true;
    }

    private static byte[] RewriteI2(ParsedI2 original, IReadOnlyList<I2Term> terms)
    {
        using var ms = new MemoryStream(original.PrefixBeforeTerms.Length + original.TailAfterTerms.Length + terms.Count * 128);
        ms.Write(original.PrefixBeforeTerms);
        WriteI32LE(ms, terms.Count);
        foreach (var term in terms)
        {
            WriteAlignedString(ms, term.Key);
            WriteI32LE(ms, term.TermType);
            WriteI32LE(ms, term.Languages.Count);
            foreach (string lang in term.Languages)
                WriteAlignedString(ms, lang);
            ms.Write(term.TrailingRaw);
        }
        ms.Write(original.TailAfterTerms);
        return ms.ToArray();
    }

    private static bool TryReadAlignedString(ReadOnlySpan<byte> data, int pos, out string value, out int nextPos)
    {
        value = "";
        nextPos = pos;
        if (pos + 4 > data.Length) return false;
        int len = BinaryPrimitives.ReadInt32LittleEndian(data[pos..]);
        pos += 4;
        if (len < 0 || pos + len > data.Length) return false;
        value = Encoding.UTF8.GetString(data.Slice(pos, len));
        int aligned = (len + 3) & ~3;
        if (pos + aligned > data.Length) return false;
        nextPos = pos + aligned;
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
}
