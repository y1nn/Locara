using System.Buffers.Binary;
using System.Text;

namespace Locara.Core;

public sealed record UnityArabicDisplayOptions(string WrapMode = "auto", float FontScale = 0.80f, bool ShapeArabic = true, bool ContrastBoost = false)
{
    public static UnityArabicDisplayOptions Default { get; } = new("auto", 0.80f, true, false);

    public int MaxLineChars => ParseWrapMode(WrapMode);

    public static UnityArabicDisplayOptions Parse(string? wrapSetting, string? scaleSetting, string? shapingSetting = null, string? contrastSetting = null) =>
        new(NormalizeWrapMode(wrapSetting), ParseFontScale(scaleSetting), ParseShapeArabic(shapingSetting), ParseContrastBoost(contrastSetting));

    public static bool ParseShapeArabic(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        if (v is "0" or "false" or "off" or "no") return false;
        return true;
    }

    public static bool ParseContrastBoost(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        return v is "1" or "true" or "on" or "yes";
    }

    public string TransformArabic(string text) =>
        ShapeArabic && ArabicTextEngine.HasArabic(text)
            ? ArabicTextEngine.WrapAndShape(text, MaxLineChars)
            : text;

    public static string NormalizeWrapMode(string? value)
    {
        string v = (value ?? "").Trim().ToLowerInvariant();
        if (v.Length == 0 || v == "auto") return "auto";
        if (v is "0" or "off" or "none") return "0";
        if (int.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out int n))
            return n <= 0 ? "0" : Math.Clamp(n, 10, 120).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return "auto";
    }

    public static int ParseWrapMode(string? value)
    {
        string norm = NormalizeWrapMode(value);
        if (norm == "auto") return ArabicTextEngine.AutoWrap;
        if (norm == "0") return 0;
        return int.TryParse(norm, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : ArabicTextEngine.AutoWrap;
    }

    public static float ParseFontScale(string? value)
    {
        string v = (value ?? "").Trim().TrimEnd('%');
        if (v.Length == 0) return 0.80f;
        if (float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float parsed))
        {
            if (parsed > 5f) parsed /= 100f;
            return MathF.Round(Math.Clamp(parsed, 0.50f, 1.50f), 2);
        }
        return 0.80f;
    }

    public string WrapLabel => !ShapeArabic ? "أصلي (RTL)" : NormalizeWrapMode(WrapMode) switch
    {
        "auto" => "تلقائي",
        "0" => "متوقف",
        var n => $"{n} حرف"
    };

    public string ScaleLabel => $"{Math.Round(FontScale * 100f):0}%";
}

internal static class UnityTmpArabicPatcher
{
    public static bool TryPatch(UnitySerializedFile sf, ArabicFontChoice? fontChoice, Dictionary<long, byte[]> replacements,
        float fallbackFontScale = 0.80f, bool contrastBoost = false) =>
        TryPatchSplit(sf, sf, fallbackFileId: 0, fontChoice, replacements, replacements, fallbackFontScale, contrastBoost);

    public static bool TryPatchSplit(
        UnitySerializedFile settingsFile,
        UnitySerializedFile fontFile,
        int fallbackFileId,
        ArabicFontChoice? fontChoice,
        Dictionary<long, byte[]> settingsReplacements,
        Dictionary<long, byte[]> fontReplacements,
        float fallbackFontScale = 0.80f,
        bool contrastBoost = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return false;

        UnitySerializedFile.ObjectEntry? tmpSettings = null;
        foreach (var obj in settingsFile.Objects)
        {
            if (settingsFile.Types[obj.TypeIndex].ClassId == 114 && obj.ByteSize > 36)
            {
                var data = settingsFile.Slice(obj);
                if (TryReadName(data, 28, out string name) && name == "TMP Settings")
                {
                    tmpSettings = obj;
                    break;
                }
            }
        }
        if (tmpSettings == null) return false;

        UnitySerializedFile.ObjectEntry? libFont = null;
        UnitySerializedFile.ObjectEntry? fallbackAsset = null;
        UnitySerializedFile.ObjectEntry? namedFallbackMaterial = null;
        var materialsByPathId = new Dictionary<long, UnitySerializedFile.ObjectEntry>();

        foreach (var obj in fontFile.Objects)
        {
            int cid = fontFile.Types[obj.TypeIndex].ClassId;
            if (cid == 128 && libFont == null)
            {
                var data = fontFile.Slice(obj);
                if (TryReadName(data, 0, out string name) && name == "LiberationSans")
                    libFont = obj;
            }
            else if (cid == 21)
            {
                materialsByPathId[obj.PathId] = obj;
                if (namedFallbackMaterial == null)
                {
                    var data = fontFile.Slice(obj);
                    if (TryReadName(data, 0, out string matName) && matName == "LiberationSans SDF - Fallback Material")
                        namedFallbackMaterial = obj;
                }
            }
            else if (cid == 114 && obj.ByteSize > 36 && fallbackAsset == null)
            {
                var data = fontFile.Slice(obj);
                if (TryReadName(data, 28, out string name) && name == "LiberationSans SDF - Fallback")
                    fallbackAsset = obj;
            }
        }

        if (libFont == null || fallbackAsset == null)
            return false;

        UnitySerializedFile.ObjectEntry? fallbackMaterial = namedFallbackMaterial;
        if (TryReadFallbackMaterialPathId(fontFile.Slice(fallbackAsset), out long linkedMatPathId)
            && materialsByPathId.TryGetValue(linkedMatPathId, out var linkedMat))
        {
            fallbackMaterial = linkedMat;
        }

        try
        {
            var chosen = fontChoice ?? ArabicFontCatalog.BuiltInFonts[0];
            if (contrastBoost)
                chosen = ArabicFontCatalog.ResolveContrastVariant(chosen);
            byte[] fontBytes = ArabicFontCatalog.LoadBytes(chosen);
            string fontName = string.IsNullOrWhiteSpace(chosen.FontFamilyName) ? "Noto Sans Arabic" : chosen.FontFamilyName;

            byte[] patchedFont = StarTruckerDisplay.ReplaceFont(fontFile.Slice(libFont), fontBytes, fontName);
            byte[]? patchedSettings = TryPatchTmpSettings(settingsFile.Slice(tmpSettings), fallbackAsset.PathId, fallbackFileId);
            if (patchedSettings == null) return false;

            fontReplacements[libFont.PathId] = patchedFont;
            settingsReplacements[tmpSettings.PathId] = patchedSettings;

            float clampedScale = MathF.Round(Math.Clamp(fallbackFontScale, 0.50f, 1.50f), 2);
            byte[]? preparedFallback = TryPrepareFallbackFontAsset(fontFile.Slice(fallbackAsset), targetScale: clampedScale);
            if (preparedFallback != null)
                fontReplacements[fallbackAsset.PathId] = preparedFallback;

            if (contrastBoost && fallbackMaterial != null)
            {
                byte[]? boostedMat = TryBoostFallbackMaterial(
                    fontFile.Slice(fallbackMaterial),
                    requireFallbackName: ReferenceEquals(fallbackMaterial, namedFallbackMaterial) && linkedMatPathId == 0);
                if (boostedMat != null)
                    fontReplacements[fallbackMaterial.PathId] = boostedMat;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryFindSplitSibling(string settingsFilePath, out string? siblingFileName, out int externalFileId)
    {
        siblingFileName = null;
        externalFileId = 0;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return false;
        try
        {
            var info = new FileInfo(settingsFilePath);
            if (!info.Exists || info.Length < 256 || info.Length > 128L * 1024 * 1024) return false;
            string? dir = Path.GetDirectoryName(settingsFilePath);
            if (string.IsNullOrEmpty(dir)) return false;

            var settingsSf = UnitySerializedFile.TryRead(File.ReadAllBytes(settingsFilePath));
            if (settingsSf == null || settingsSf.Externals.Count == 0) return false;

            for (int i = 0; i < settingsSf.Externals.Count; i++)
            {
                string extName = Path.GetFileName(settingsSf.Externals[i].Replace('\\', '/'));
                if (!extName.EndsWith(".assets", StringComparison.OrdinalIgnoreCase)) continue;
                string siblingPath = Path.Combine(dir, extName);
                var sibInfo = new FileInfo(siblingPath);
                if (!sibInfo.Exists || sibInfo.Length < 256 || sibInfo.Length > 128L * 1024 * 1024) continue;
                var fontSf = UnitySerializedFile.TryRead(File.ReadAllBytes(siblingPath));
                if (fontSf == null) continue;
                int fileId = i + 1;
                if (TryPatchSplit(settingsSf, fontSf, fileId, fontChoice: null, new Dictionary<long, byte[]>(), new Dictionary<long, byte[]>()))
                {
                    siblingFileName = extName;
                    externalFileId = fileId;
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool PatchSplitFiles(
        string settingsSourcePath,
        string settingsDestPath,
        string fontSourcePath,
        string fontDestPath,
        int fallbackFileId,
        ArabicFontChoice? fontChoice,
        UnityArabicDisplayOptions? displayOptions,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var opts = displayOptions ?? UnityArabicDisplayOptions.Default;
        var settingsSf = UnitySerializedFile.TryRead(File.ReadAllBytes(settingsSourcePath));
        var fontSf = UnitySerializedFile.TryRead(File.ReadAllBytes(fontSourcePath));
        if (settingsSf == null || fontSf == null) return false;

        var settingsReplacements = new Dictionary<long, byte[]>();
        var fontReplacements = new Dictionary<long, byte[]>();
        if (!TryPatchSplit(settingsSf, fontSf, fallbackFileId, fontChoice, settingsReplacements, fontReplacements, opts.FontScale, opts.ContrastBoost)
            || settingsReplacements.Count == 0 || fontReplacements.Count == 0)
            return false;

        cancellation.ThrowIfCancellationRequested();
        byte[] rewrittenSettings = settingsSf.Rewrite(settingsReplacements);
        byte[] rewrittenFont = fontSf.Rewrite(fontReplacements);

        Directory.CreateDirectory(Path.GetDirectoryName(settingsDestPath)!);
        File.WriteAllBytes(settingsDestPath, rewrittenSettings);
        Directory.CreateDirectory(Path.GetDirectoryName(fontDestPath)!);
        File.WriteAllBytes(fontDestPath, rewrittenFont);
        return true;
    }

    public static bool CanPatchFile(string filePath)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return false;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists || info.Length < 256) return false;
            string name = Path.GetFileName(filePath);
            byte[]? resBytes = name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase)
                ? UnityFsStream.TryReadNode(filePath, "resources.assets")
                : (info.Length <= 128L * 1024 * 1024 ? File.ReadAllBytes(filePath) : null);
            if (resBytes == null) return false;
            var sf = UnitySerializedFile.TryRead(resBytes);
            if (sf == null) return false;
            if (TryPatch(sf, fontChoice: null, new Dictionary<long, byte[]>()))
                return true;

            if (name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase) && sf.Externals.Count > 0)
            {
                var nodeNames = UnityFsStream.ListSerializedNodeNames(filePath);
                for (int i = 0; i < sf.Externals.Count; i++)
                {
                    string extName = Path.GetFileName(sf.Externals[i].Replace('\\', '/'));
                    string? matchedNode = nodeNames.FirstOrDefault(n => n.Equals(extName, StringComparison.OrdinalIgnoreCase));
                    if (matchedNode == null) continue;
                    byte[]? fontBytes = UnityFsStream.TryReadNode(filePath, matchedNode);
                    var fontSf = fontBytes == null ? null : UnitySerializedFile.TryRead(fontBytes);
                    if (fontSf != null && TryPatchSplit(sf, fontSf, i + 1, fontChoice: null, new Dictionary<long, byte[]>(), new Dictionary<long, byte[]>()))
                        return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool PatchFile(string sourceFilePath, string destinationFilePath,
        ArabicFontChoice? fontChoice, UnityArabicDisplayOptions? displayOptions, CancellationToken cancellation)
    {
        var opts = displayOptions ?? UnityArabicDisplayOptions.Default;
        string name = Path.GetFileName(sourceFilePath);
        if (name.Equals("data.unity3d", StringComparison.OrdinalIgnoreCase))
        {
            byte[]? resBytes = UnityFsStream.TryReadNode(sourceFilePath, "resources.assets");
            if (resBytes == null) return false;
            var sf = UnitySerializedFile.TryRead(resBytes);
            if (sf == null) return false;
            var replacements = new Dictionary<long, byte[]>();
            if (TryPatch(sf, fontChoice, replacements, opts.FontScale, opts.ContrastBoost) && replacements.Count > 0)
            {
                byte[] rewrittenRes = sf.Rewrite(replacements);
                UnityFsStream.PatchNode(sourceFilePath, destinationFilePath, "resources.assets", rewrittenRes, cancellation);
                return true;
            }

            if (sf.Externals.Count > 0)
            {
                var nodeNames = UnityFsStream.ListSerializedNodeNames(sourceFilePath);
                for (int i = 0; i < sf.Externals.Count; i++)
                {
                    string extName = Path.GetFileName(sf.Externals[i].Replace('\\', '/'));
                    string? matchedNode = nodeNames.FirstOrDefault(n => n.Equals(extName, StringComparison.OrdinalIgnoreCase));
                    if (matchedNode == null) continue;
                    byte[]? fontNodeBytes = UnityFsStream.TryReadNode(sourceFilePath, matchedNode);
                    var fontSf = fontNodeBytes == null ? null : UnitySerializedFile.TryRead(fontNodeBytes);
                    if (fontSf == null) continue;
                    var settingsRep = new Dictionary<long, byte[]>();
                    var fontRep = new Dictionary<long, byte[]>();
                    if (!TryPatchSplit(sf, fontSf, i + 1, fontChoice, settingsRep, fontRep, opts.FontScale, opts.ContrastBoost)
                        || settingsRep.Count == 0 || fontRep.Count == 0)
                        continue;

                    byte[] rewrittenRes = sf.Rewrite(settingsRep);
                    byte[] rewrittenFont = fontSf.Rewrite(fontRep);
                    string intermediate = destinationFilePath + ".split-" + Guid.NewGuid().ToString("N");
                    try
                    {
                        UnityFsStream.PatchNode(sourceFilePath, intermediate, "resources.assets", rewrittenRes, cancellation);
                        UnityFsStream.PatchNode(intermediate, destinationFilePath, matchedNode, rewrittenFont, cancellation);
                        return true;
                    }
                    finally
                    {
                        if (File.Exists(intermediate)) File.Delete(intermediate);
                    }
                }
            }
            return false;
        }
        else
        {
            byte[] orig = File.ReadAllBytes(sourceFilePath);
            var sf = UnitySerializedFile.TryRead(orig);
            if (sf == null) return false;
            var replacements = new Dictionary<long, byte[]>();
            if (!TryPatch(sf, fontChoice, replacements, opts.FontScale, opts.ContrastBoost) || replacements.Count == 0)
                return false;
            byte[] rewritten = sf.Rewrite(replacements);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFilePath)!);
            File.WriteAllBytes(destinationFilePath, rewritten);
            return true;
        }
    }

    private readonly record struct DynamicFallbackLayout(
        int GlyphTableOffset,
        int GlyphCount,
        int CharacterCount,
        int AtlasTexturesOffset,
        int AtlasTexturesEnd,
        int MultiAtlasFlagOffset,
        int ClearDynamicFlagOffset,
        int UsedRectsCount,
        int LegacyFontInfoOffset,
        int AtlasWidth,
        int AtlasHeight,
        int PairAdjustOffset,
        int PairAdjustCount,
        int AfterPairAdjustOffset);

    internal static byte[]? TryPrepareFallbackFontAsset(ReadOnlySpan<byte> fallbackData, float targetScale)
    {
        byte[]? scaled = TryScaleFallbackFontAsset(fallbackData, targetScale);
        ReadOnlySpan<byte> current = scaled != null ? scaled : fallbackData;
        if (!TryAnalyzeDynamicFallbackLayout(current, out var layout))
            return scaled;

        bool needsTableReset = layout.GlyphCount > 0 || layout.CharacterCount > 0 || layout.UsedRectsCount > 0 || layout.PairAdjustCount > 0;
        bool needsMultiAtlas = current[layout.MultiAtlasFlagOffset] == 0;
        if (!needsTableReset && !needsMultiAtlas)
            return scaled;

        if (!needsTableReset)
        {
            byte[] updated = scaled ?? fallbackData.ToArray();
            updated[layout.MultiAtlasFlagOffset] = 1;
            return updated;
        }

        // Rebuild the dynamic TMP_FontAsset with empty stale glyph/character/kerning tables so
        // pre-baked LiberationSans glyph indices (e.g. 'M'=g48, 'c'=g70) never collide with
        // Arabic glyph indices in the replaced TrueType font, and enable multi-atlas expansion.
        int atlasW = layout.AtlasWidth > 0 ? layout.AtlasWidth : 512;
        int atlasH = layout.AtlasHeight > 0 ? layout.AtlasHeight : 512;
        using var ms = new MemoryStream(current.Length);
        byte[] i32 = new byte[4];
        void WriteI32(int v) { BinaryPrimitives.WriteInt32LittleEndian(i32, v); ms.Write(i32); }

        // 1. Header + m_FaceInfo (with updated m_Scale) up to m_GlyphTable
        ms.Write(current[..layout.GlyphTableOffset]);
        // 2. Empty m_GlyphTable & m_CharacterTable
        WriteI32(0);
        WriteI32(0);
        // 3. Preserve m_AtlasTextures verbatim
        ms.Write(current.Slice(layout.AtlasTexturesOffset, layout.AtlasTexturesEnd - layout.AtlasTexturesOffset));
        // 4. m_AtlasTextureIndex = 0, m_IsMultiAtlasTexturesEnabled = 1, m_ClearDynamicDataOnBuild = 1
        WriteI32(0);
        WriteI32(1);
        WriteI32(1);
        // 5. Empty m_UsedGlyphRects + 1 full free rect [0, 0, atlasW-1, atlasH-1]
        WriteI32(0);
        WriteI32(1);
        WriteI32(0);
        WriteI32(0);
        WriteI32(atlasW - 1);
        WriteI32(atlasH - 1);
        // 6. Legacy m_fontInfo .. end (clearing stale m_GlyphPairAdjustmentRecords if dual-anchor verified)
        if (layout.PairAdjustCount > 0 && layout.PairAdjustOffset >= layout.LegacyFontInfoOffset && layout.AfterPairAdjustOffset <= current.Length)
        {
            ms.Write(current.Slice(layout.LegacyFontInfoOffset, layout.PairAdjustOffset - layout.LegacyFontInfoOffset));
            WriteI32(0);
            ms.Write(current[layout.AfterPairAdjustOffset..]);
        }
        else
        {
            ms.Write(current[layout.LegacyFontInfoOffset..]);
        }
        return ms.ToArray();
    }

    internal static byte[]? TryScaleFallbackFontAsset(ReadOnlySpan<byte> fallbackData, float targetScale)
    {
        // Locate m_FaceInfo inside standard LiberationSans SDF - Fallback:
        // "Liberation Sans" (aligned) + "Regular" (aligned) + m_PointSize (float 86f in TMP 3.2+ or int 86 in TMP 3.0) + m_Scale (1.0f) + m_UnitsPerEM (0/1000/2048)
        ReadOnlySpan<byte> familyMarker = "Liberation Sans"u8;
        int famPos = fallbackData.IndexOf(familyMarker);
        if (famPos < 4) return null;
        if (BinaryPrimitives.ReadInt32LittleEndian(fallbackData[(famPos - 4)..]) != familyMarker.Length) return null;
        int pos = famPos + ((familyMarker.Length + 3) & ~3);

        if (pos + 4 > fallbackData.Length) return null;
        int styleLen = BinaryPrimitives.ReadInt32LittleEndian(fallbackData[pos..]);
        pos += 4;
        if (styleLen < 0 || styleLen > 64 || pos + ((styleLen + 3) & ~3) + 16 > fallbackData.Length) return null;
        pos += (styleLen + 3) & ~3;

        float pointSizeFloat = BinaryPrimitives.ReadSingleLittleEndian(fallbackData[pos..]);
        int pointSizeInt = BinaryPrimitives.ReadInt32LittleEndian(fallbackData[pos..]);
        float currentScale = BinaryPrimitives.ReadSingleLittleEndian(fallbackData[(pos + 4)..]);
        int upem = BinaryPrimitives.ReadInt32LittleEndian(fallbackData[(pos + 8)..]);
        float lineHeight = BinaryPrimitives.ReadSingleLittleEndian(fallbackData[(pos + 12)..]);

        bool validFloatLayout = pointSizeFloat is >= 16f and <= 256f && upem is 1000 or 2048;
        bool validIntLayout = pointSizeInt is >= 16 and <= 256 && upem is 0 or 1000 or 2048 && lineHeight is >= 16f and <= 300f;
        if ((!validFloatLayout && !validIntLayout) || currentScale is < 0.25f or > 2.0f)
            return null;
        if (Math.Abs(currentScale - targetScale) < 0.001f)
            return null;

        byte[] updated = fallbackData.ToArray();
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(pos + 4), targetScale);
        return updated;
    }

    internal static bool TryFindDynamicMultiAtlasFlagOffset(ReadOnlySpan<byte> data, out int multiAtlasOffset)
    {
        if (TryAnalyzeDynamicFallbackLayout(data, out var layout))
        {
            multiAtlasOffset = layout.MultiAtlasFlagOffset;
            return true;
        }
        multiAtlasOffset = -1;
        return false;
    }

    private static bool TryAnalyzeDynamicFallbackLayout(ReadOnlySpan<byte> data, out DynamicFallbackLayout layout)
    {
        layout = default;
        if (data.Length < 320) return false;
        int p = 28; // m_Name
        if (!TrySkipAlignedString(data, ref p, 128)) return false;
        if (p + 20 > data.Length) return false;
        p += 20; // m_hashCode (4) + m_material (12) + m_materialHashCode (4)
        if (!TrySkipAlignedString(data, ref p, 64)) return false; // m_Version
        if (!TrySkipAlignedString(data, ref p, 64)) return false; // m_SourceFontFileGUID
        if (p + 16 > data.Length) return false;
        p += 12; // m_SourceFontFile (PPtr<Font>)
        int popMode = BinaryPrimitives.ReadInt32LittleEndian(data[p..]); p += 4;
        if (popMode != 1) return false; // Dynamic only

        // m_FaceInfo: m_FaceIndex (4) + m_FamilyName (str) + m_StyleName (str) + 18 numeric fields (72 bytes)
        if (p + 8 > data.Length) return false;
        p += 4; // m_FaceIndex
        if (!TryReadName(data, p, out string family) || family != "Liberation Sans") return false;
        if (!TrySkipAlignedString(data, ref p, 64)) return false;
        if (!TrySkipAlignedString(data, ref p, 64)) return false;
        if (p + 76 > data.Length) return false;
        p += 72;

        int glyphTableOffset = p;
        int glyphCount = BinaryPrimitives.ReadInt32LittleEndian(data[p..]); p += 4;
        if (glyphCount < 0 || glyphCount > 10_000) return false;

        foreach (int glyphSize in new[] { 52, 48, 44 })
        {
            long afterGlyphsLong = (long)p + (long)glyphCount * glyphSize;
            if (afterGlyphsLong + 4 > data.Length) continue;
            int afterGlyphs = (int)afterGlyphsLong;
            int charCount = BinaryPrimitives.ReadInt32LittleEndian(data[afterGlyphs..]);
            if (charCount < 0 || charCount > 10_000) continue;

            foreach (int charSize in new[] { 16, 20, 24 })
            {
                long afterCharsLong = (long)afterGlyphs + 4 + (long)charCount * charSize;
                if (afterCharsLong + 28 > data.Length) continue;
                int afterChars = (int)afterCharsLong;
                int atlasTexCount = BinaryPrimitives.ReadInt32LittleEndian(data[afterChars..]);
                if (atlasTexCount is < 1 or > 8) continue;

                int afterTex = afterChars + 4 + atlasTexCount * 12;
                if (afterTex + 16 > data.Length) continue;
                int atlasIdx = BinaryPrimitives.ReadInt32LittleEndian(data[afterTex..]);
                if (atlasIdx != 0) continue;

                int flagOffset = afterTex + 4;
                if (data[flagOffset] > 1 || data[flagOffset + 1] != 0 || data[flagOffset + 2] != 0 || data[flagOffset + 3] != 0)
                    continue;
                int clearOffset = afterTex + 8;
                if (data[clearOffset] > 1 || data[clearOffset + 1] != 0 || data[clearOffset + 2] != 0 || data[clearOffset + 3] != 0)
                    continue;

                int usedStart = afterTex + 12;
                int usedCount = BinaryPrimitives.ReadInt32LittleEndian(data[usedStart..]);
                if (usedCount < 0 || usedCount > 10_000) continue;
                long freeStartLong = (long)usedStart + 4 + (long)usedCount * 16;
                if (freeStartLong + 4 > data.Length) continue;
                int freeStart = (int)freeStartLong;
                int freeCount = BinaryPrimitives.ReadInt32LittleEndian(data[freeStart..]);
                if (freeCount < 0 || freeCount > 2_000) continue;
                long afterFreeLong = (long)freeStart + 4 + (long)freeCount * 16;
                if (afterFreeLong + 4 > data.Length) continue;
                int afterFree = (int)afterFreeLong;

                // Dual-anchor verification: legacy m_fontInfo.Name ("Liberation Sans") sits immediately after m_FreeGlyphRects
                if (!TryReadName(data, afterFree, out string legacyName) || legacyName != "Liberation Sans")
                    continue;

                // Optional atlas dimensions + stale m_GlyphPairAdjustmentRecords verification
                int atlasW = 512, atlasH = 512;
                int pairOffset = -1, pairCount = 0, afterPairs = -1;
                int atlasDimOff = afterFree + 112; // 20B aligned "Liberation Sans" + 92B legacy FaceInfo numeric fields
                if (atlasDimOff + 16 <= data.Length)
                {
                    int w = BinaryPrimitives.ReadInt32LittleEndian(data[atlasDimOff..]);
                    int h = BinaryPrimitives.ReadInt32LittleEndian(data[(atlasDimOff + 4)..]);
                    int pad = BinaryPrimitives.ReadInt32LittleEndian(data[(atlasDimOff + 8)..]);
                    if (w is 256 or 512 or 1024 or 2048 or 4096 && h == w && pad is >= 1 and <= 32)
                    {
                        atlasW = w;
                        atlasH = h;
                        int candPairOff = atlasDimOff + 24; // W(4)+H(4)+pad(4)+renderMode(4)+2*4B headers
                        if (candPairOff + 4 <= data.Length)
                        {
                            int candCount = BinaryPrimitives.ReadInt32LittleEndian(data[candPairOff..]);
                            long candAfter = (long)candPairOff + 4 + (long)candCount * 44;
                            if (candCount > 0 && candCount <= 50_000 && candAfter + 16 <= data.Length
                                && BinaryPrimitives.ReadInt32LittleEndian(data[((int)candAfter + 12)..]) == 32)
                            {
                                pairOffset = candPairOff;
                                pairCount = candCount;
                                afterPairs = (int)candAfter;
                            }
                        }
                    }
                }

                layout = new DynamicFallbackLayout(
                    glyphTableOffset, glyphCount, charCount,
                    afterChars, afterTex, flagOffset, clearOffset,
                    usedCount, afterFree, atlasW, atlasH,
                    pairOffset, pairCount, afterPairs);
                return true;
            }
        }
        return false;
    }

    private static bool TryReadFallbackMaterialPathId(ReadOnlySpan<byte> fallbackData, out long materialPathId)
    {
        materialPathId = 0;
        int p = 28;
        if (!TrySkipAlignedString(fallbackData, ref p, 128)) return false;
        if (p + 16 > fallbackData.Length) return false;
        p += 4; // m_hashCode
        int matFileId = BinaryPrimitives.ReadInt32LittleEndian(fallbackData[p..]);
        long matPid = BinaryPrimitives.ReadInt64LittleEndian(fallbackData[(p + 4)..]);
        if (matFileId != 0 || matPid == 0) return false;
        materialPathId = matPid;
        return true;
    }

    private static bool TrySkipAlignedString(ReadOnlySpan<byte> data, ref int offset, int maxLen)
    {
        if (offset + 4 > data.Length) return false;
        int len = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        if (len < 0 || len > maxLen) return false;
        int next = offset + 4 + ((len + 3) & ~3);
        if (next > data.Length) return false;
        offset = next;
        return true;
    }

    internal static byte[]? TryBoostFallbackMaterial(ReadOnlySpan<byte> materialData, float targetFaceDilate = 0.16f, bool requireFallbackName = true)
    {
        if (requireFallbackName && (!TryReadName(materialData, 0, out string matName) || matName != "LiberationSans SDF - Fallback Material"))
            return null;

        // Locate aligned "_FaceDilate" (len 11 + "_FaceDilate\0") inside m_SavedProperties.m_Floats
        ReadOnlySpan<byte> propName = "_FaceDilate"u8;
        int idx = materialData.IndexOf(propName);
        if (idx < 4) return null;
        if (BinaryPrimitives.ReadInt32LittleEndian(materialData[(idx - 4)..]) != propName.Length)
            return null;

        int floatOffset = idx + ((propName.Length + 3) & ~3);
        if (floatOffset + 4 > materialData.Length) return null;
        float current = BinaryPrimitives.ReadSingleLittleEndian(materialData[floatOffset..]);
        if (float.IsNaN(current) || current is < -1.0f or > 1.0f) return null;
        if (current >= targetFaceDilate - 0.001f) return null;

        byte[] updated = materialData.ToArray();
        BinaryPrimitives.WriteSingleLittleEndian(updated.AsSpan(floatOffset), targetFaceDilate);
        return updated;
    }

    internal static byte[]? TryPatchTmpSettings(ReadOnlySpan<byte> settingsData, long fallbackPathId, int fallbackFileId = 0)
    {
        byte[]? updated = TryAddTmpFallback(settingsData, fallbackPathId, fallbackFileId);
        if (updated == null) return null;

        // Disable runtime OpenType GPOS 'kern' loading in Unity 6 / TMP 3.2+:
        // OpenType GPOS kerning pairs in Arabic fonts are authored for logical RTL order,
        // so applying them to visually-reordered LTR Arabic shifts descending letters (like ر / ز) over adjacent glyphs!
        ReadOnlySpan<byte> kernTag = "nrek"u8; // 'kern' 0x6B65726E stored little-endian
        int kernPos = updated.AsSpan().IndexOf(kernTag);
        if (kernPos >= 8 && kernPos + 24 <= updated.Length
            && BinaryPrimitives.ReadInt32LittleEndian(updated.AsSpan(kernPos - 4)) == 1  // m_ActiveFontFeatures.size == 1
            && BinaryPrimitives.ReadInt32LittleEndian(updated.AsSpan(kernPos - 8)) <= 1  // m_enableKerning (bool)
            && BinaryPrimitives.ReadInt32LittleEndian(updated.AsSpan(kernPos + 20)) <= 1) // m_GetFontFeaturesAtRuntime (bool)
        {
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(kernPos - 8), 0); // m_enableKerning = false
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(kernPos), 0);     // neutralize 'kern' tag
            BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(kernPos + 20), 0); // m_GetFontFeaturesAtRuntime = false
        }
        return updated;
    }

    internal static byte[]? TryAddTmpFallback(ReadOnlySpan<byte> settingsData, long fallbackPathId, int fallbackFileId = 0)
    {
        ReadOnlySpan<byte> marker = "Fonts & Materials/"u8;
        int markerPos = settingsData.IndexOf(marker);
        if (markerPos < 4) return null;

        int len = BinaryPrimitives.ReadInt32LittleEndian(settingsData[(markerPos - 4)..]);
        if (len != marker.Length) return null;
        int afterFolder = markerPos + ((len + 3) & ~3);

        // Verify the 7 standard TMP_Settings floats: 36, 0.5, 2, 20, 5, 200, 50
        if (afterFolder + 44 > settingsData.Length) return null;
        if (BinaryPrimitives.ReadSingleLittleEndian(settingsData[afterFolder..]) != 36f
            || BinaryPrimitives.ReadSingleLittleEndian(settingsData[(afterFolder + 4)..]) != 0.5f
            || BinaryPrimitives.ReadSingleLittleEndian(settingsData[(afterFolder + 8)..]) != 2f
            || BinaryPrimitives.ReadSingleLittleEndian(settingsData[(afterFolder + 12)..]) != 20f
            || BinaryPrimitives.ReadSingleLittleEndian(settingsData[(afterFolder + 16)..]) != 5f
            || BinaryPrimitives.ReadSingleLittleEndian(settingsData[(afterFolder + 20)..]) != 200f
            || BinaryPrimitives.ReadSingleLittleEndian(settingsData[(afterFolder + 24)..]) != 50f)
            return null;

        // Dual-anchor verification using "Sprite Assets/" so we never misalign across TMP 3.0 / TMP 3.2 / Unity 6!
        // Between the 7 floats and m_defaultSpriteAsset (12 bytes before "Sprite Assets/"):
        //   m_autoSizeTextContainer (4B aligned bool)
        //   [optional m_IsTextObjectScaleStatic (4B aligned bool)]
        //   m_fallbackFontAssets (int count + count * 12 bytes)
        //   m_matchMaterialPreset (4B aligned bool)
        //   [optional m_HideSubTextObjects (4B aligned bool)]
        ReadOnlySpan<byte> spriteMarker = "Sprite Assets/"u8;
        int spritePos = settingsData.IndexOf(spriteMarker);
        if (spritePos < afterFolder + 40) return null;
        if (BinaryPrimitives.ReadInt32LittleEndian(settingsData[(spritePos - 4)..]) != spriteMarker.Length) return null;
        int defaultSpriteAssetStart = spritePos - 16; // 4B len + 12B PPtr<TMP_SpriteAsset>

        int afterFloats = afterFolder + 28;
        int listOffset = -1;
        int count = -1;
        // Prefer TMP 3.0+/Unity 6 layout (2 bools = +8), fall back to older TMP layout (1 bool = +4)
        foreach (int preBoolBytes in new[] { 8, 4 })
        {
            int candOffset = afterFloats + preBoolBytes;
            if (candOffset + 4 > defaultSpriteAssetStart) continue;
            bool preBoolsValid = true;
            for (int b = afterFloats; b < candOffset; b += 4)
            {
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(settingsData[b..]);
                if (v > 1) { preBoolsValid = false; break; }
            }
            if (!preBoolsValid) continue;

            int candCount = BinaryPrimitives.ReadInt32LittleEndian(settingsData[candOffset..]);
            if (candCount < 0 || candCount > 64) continue;
            int afterList = candOffset + 4 + candCount * 12;
            int postBytes = defaultSpriteAssetStart - afterList;
            if (postBytes is not (4 or 8)) continue;
            bool postBoolsValid = true;
            for (int b = afterList; b < defaultSpriteAssetStart; b += 4)
            {
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(settingsData[b..]);
                if (v > 1) { postBoolsValid = false; break; }
            }
            if (!postBoolsValid) continue;

            listOffset = candOffset;
            count = candCount;
            break;
        }
        if (listOffset < 0) return null;

        // If (fallbackFileId, fallbackPathId) is already in the list, return unmodified copy
        for (int i = 0; i < count; i++)
        {
            int entryOff = listOffset + 4 + i * 12;
            int fid = BinaryPrimitives.ReadInt32LittleEndian(settingsData[entryOff..]);
            long pid = BinaryPrimitives.ReadInt64LittleEndian(settingsData[(entryOff + 4)..]);
            if (fid == fallbackFileId && pid == fallbackPathId)
                return settingsData.ToArray();
        }

        // Prepend (fileId=fallbackFileId, pathId=fallbackPathId) at index 0
        int firstEntry = listOffset + 4;
        byte[] updated = new byte[settingsData.Length + 12];
        settingsData[..firstEntry].CopyTo(updated);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(listOffset), count + 1);
        BinaryPrimitives.WriteInt32LittleEndian(updated.AsSpan(firstEntry), fallbackFileId);
        BinaryPrimitives.WriteInt64LittleEndian(updated.AsSpan(firstEntry + 4), fallbackPathId);
        settingsData[firstEntry..].CopyTo(updated.AsSpan(firstEntry + 12));
        return updated;
    }

    private static bool TryReadName(ReadOnlySpan<byte> data, int offset, out string name)
    {
        name = "";
        if (offset + 4 > data.Length) return false;
        int len = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
        if (len <= 0 || len > 120 || offset + 4 + len > data.Length) return false;
        name = Encoding.UTF8.GetString(data.Slice(offset + 4, len));
        return true;
    }
}
