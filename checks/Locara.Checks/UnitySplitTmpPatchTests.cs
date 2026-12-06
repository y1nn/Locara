using System.Buffers.Binary;
using System.Text;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class UnitySplitTmpPatchTests
{
    [Fact]
    public void UnitySerializedFileParsesExternalFileReferences()
    {
        byte[] sfBytes = BuildSyntheticSerializedFileV22(
            [(114, 197, BuildSyntheticTmp30Settings())],
            ["globalgamemanagers.assets", "sharedassets0.assets", "Library/unity default resources"]);

        var sf = UnitySerializedFile.TryRead(sfBytes);
        Assert.NotNull(sf);
        Assert.Equal(3, sf!.Externals.Count);
        Assert.Equal("globalgamemanagers.assets", sf.Externals[0]);
        Assert.Equal("sharedassets0.assets", sf.Externals[1]);
        Assert.Equal("Library/unity default resources", sf.Externals[2]);
    }

    [Fact]
    public void UnityTmpArabicPatcherHandlesSplitResourcesAndSharedAssetsWithTmp30Layout()
    {
        using var ws = new TempWorkspace();
        string dataDir = ws.PathOf("Game_Data");
        Directory.CreateDirectory(dataDir);

        const long fontPid = 769;
        const long matPid = 124;
        const long fallbackPid = 1365;
        const long settingsPid = 197;

        string resPath = Path.Combine(dataDir, "resources.assets");
        string sh0Path = Path.Combine(dataDir, "sharedassets0.assets");

        File.WriteAllBytes(resPath, BuildSyntheticSerializedFileV22(
            [(114, settingsPid, BuildSyntheticTmp30Settings(existingFallbacks: [(2, 1363)]))],
            ["globalgamemanagers.assets", "sharedassets0.assets"]));

        File.WriteAllBytes(sh0Path, BuildSyntheticSerializedFileV22(
            [
                (21, matPid, BuildSyntheticMaterial("LiberationSans SDF Material", faceDilate: 0f)),
                (128, fontPid, BuildSyntheticLiberationSansFont()),
                (114, fallbackPid, BuildSyntheticTmp30DynamicFallback(matPid, fontPid, multiAtlasEnabled: false, glyphCount: 3))
            ],
            ["globalgamemanagers.assets"]));

        Assert.False(UnityTmpArabicPatcher.CanPatchFile(resPath));
        Assert.True(UnityTmpArabicPatcher.TryFindSplitSibling(resPath, out string? sibling, out int extFileId));
        Assert.Equal("sharedassets0.assets", sibling);
        Assert.Equal(2, extFileId);

        string outRes = ws.PathOf("out/resources.assets");
        string outSh0 = ws.PathOf("out/sharedassets0.assets");
        var opts = new UnityArabicDisplayOptions("auto", 0.80f, ShapeArabic: true, ContrastBoost: true);
        Assert.True(UnityTmpArabicPatcher.PatchSplitFiles(
            resPath, outRes, sh0Path, outSh0, extFileId, fontChoice: null, opts, CancellationToken.None));

        var patchedRes = UnitySerializedFile.TryRead(File.ReadAllBytes(outRes))!;
        var settingsBytes = patchedRes.Slice(patchedRes.Objects.Single(o => o.PathId == settingsPid));
        int fmPos = settingsBytes.IndexOf("Fonts & Materials/"u8);
        int listOff = fmPos + 20 + 28 + 8;
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(settingsBytes[listOff..]));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(settingsBytes[(listOff + 4)..]));
        Assert.Equal(fallbackPid, BinaryPrimitives.ReadInt64LittleEndian(settingsBytes[(listOff + 8)..]));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(settingsBytes[(listOff + 16)..]));
        Assert.Equal(1363L, BinaryPrimitives.ReadInt64LittleEndian(settingsBytes[(listOff + 20)..]));

        var patchedSh0 = UnitySerializedFile.TryRead(File.ReadAllBytes(outSh0))!;
        var fontBytes = patchedSh0.Slice(patchedSh0.Objects.Single(o => o.PathId == fontPid));
        Assert.True(fontBytes.IndexOf("Noto Sans Arabic"u8) >= 0);

        var fbBytes = patchedSh0.Slice(patchedSh0.Objects.Single(o => o.PathId == fallbackPid));
        Assert.True(UnityTmpArabicPatcher.TryFindDynamicMultiAtlasFlagOffset(fbBytes, out int multiAtlasOffset));
        Assert.Equal(1, fbBytes[multiAtlasOffset]);
        Assert.Equal(1, fbBytes[multiAtlasOffset + 4]); // m_ClearDynamicDataOnBuild = 1
        int famPos = fbBytes.IndexOf("Liberation Sans"u8);
        int faceMetricsPos = famPos + 16 + 4 + 8;
        Assert.Equal(86, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[faceMetricsPos..]));
        Assert.Equal(0.80f, BinaryPrimitives.ReadSingleLittleEndian(fbBytes[(faceMetricsPos + 4)..]), 3);
        int glyphTablePos = faceMetricsPos + 72;
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[glyphTablePos..])); // stale m_GlyphTable wiped!
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[(glyphTablePos + 4)..])); // stale m_CharacterTable wiped!
        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[(multiAtlasOffset + 8)..])); // m_UsedGlyphRects = 0
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[(multiAtlasOffset + 12)..])); // m_FreeGlyphRects = 1 full rect
        Assert.Equal(511, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[(multiAtlasOffset + 24)..])); // W-1
        Assert.Equal(511, BinaryPrimitives.ReadInt32LittleEndian(fbBytes[(multiAtlasOffset + 28)..])); // H-1

        var matBytes = patchedSh0.Slice(patchedSh0.Objects.Single(o => o.PathId == matPid));
        int fdIdx = matBytes.IndexOf("_FaceDilate"u8);
        Assert.Equal(0.16f, BinaryPrimitives.ReadSingleLittleEndian(matBytes[(fdIdx + 12)..]), 3);
    }

    [Fact]
    public void ProjectServiceBuildAutoPatchesSplitUnityTmpHostForLooseLanguageFiles()
    {
        using var ws = new TempWorkspace();
        string gameDir = ws.PathOf("split-unity-game");
        string dataDir = Path.Combine(gameDir, "SplitGame_Data");
        string langDir = Path.Combine(dataDir, "Languages");
        Directory.CreateDirectory(langDir);
        File.WriteAllBytes(Path.Combine(dataDir, "globalgamemanagers"), new byte[64]);
        File.WriteAllText(Path.Combine(langDir, "sample.txt"), "English\nContinue\nSettings\nExit\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(langDir, "ger.txt"), "Deutsch\nWeiter\nEinstellungen\nBeenden\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(langDir, "rus.txt"), "русский\nПродолжить\nНастройки\nВыход\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(langDir, "turkish.txt"), "Türkçe\nDevam et\nAyarlar\nÇıkış\n", Encoding.UTF8);
        File.WriteAllText(Path.Combine(langDir, "custom_hu.txt"), "Magyar\nFolytatódik\nBeállítások\nKijárat\n", Encoding.UTF8);

        const long fontPid = 769;
        const long matPid = 124;
        const long fallbackPid = 1365;
        const long settingsPid = 197;

        File.WriteAllBytes(Path.Combine(dataDir, "resources.assets"), BuildSyntheticSerializedFileV22(
            [(114, settingsPid, BuildSyntheticTmp30Settings())],
            ["globalgamemanagers.assets", "sharedassets0.assets"]));

        File.WriteAllBytes(Path.Combine(dataDir, "sharedassets0.assets"), BuildSyntheticSerializedFileV22(
            [
                (21, matPid, BuildSyntheticMaterial("LiberationSans SDF Material", faceDilate: 0f)),
                (128, fontPid, BuildSyntheticLiberationSansFont()),
                (114, fallbackPid, BuildSyntheticTmp30DynamicFallback(matPid, fontPid, multiAtlasEnabled: false, glyphCount: 2))
            ],
            ["globalgamemanagers.assets"]));

        using var store = ProjectStore.Create(ws.PathOf("split-unity-proj"), "Split Unity", gameDir);
        var service = new ProjectService(store);

        var scan = service.Scan();
        Assert.Equal("unity", store.Get("scanned_engine"));
        Assert.Equal(4, scan.Units); // Only sample.txt active; ger/rus/turkish AND non-English neutral custom_hu auto-excluded!
        var scannedFiles = service.ScannedFiles();
        Assert.True(scannedFiles.Single(f => f.Path.EndsWith("sample.txt", StringComparison.OrdinalIgnoreCase)).Included);
        Assert.False(scannedFiles.Single(f => f.Path.EndsWith("ger.txt", StringComparison.OrdinalIgnoreCase)).Included);
        Assert.Equal(FileQualityVerdict.SecondaryLanguage, scannedFiles.Single(f => f.Path.EndsWith("ger.txt", StringComparison.OrdinalIgnoreCase)).Verdict);
        Assert.False(scannedFiles.Single(f => f.Path.EndsWith("rus.txt", StringComparison.OrdinalIgnoreCase)).Included);
        Assert.False(scannedFiles.Single(f => f.Path.EndsWith("turkish.txt", StringComparison.OrdinalIgnoreCase)).Included);
        Assert.False(scannedFiles.Single(f => f.Path.EndsWith("custom_hu.txt", StringComparison.OrdinalIgnoreCase)).Included);
        Assert.Equal(FileQualityVerdict.SecondaryLanguage, scannedFiles.Single(f => f.Path.EndsWith("custom_hu.txt", StringComparison.OrdinalIgnoreCase)).Verdict);

        // Target language slot discovery must expose bare-locale-stem siblings for neutral English template sample.txt
        var slots = service.DiscoverTargetLanguageSlots();
        Assert.Contains(slots, s => TargetLanguageSlotService.LocalesMatch(s.LocaleCode, "de") && s.MatchedResourceCount == 1);
        Assert.Contains(slots, s => TargetLanguageSlotService.LocalesMatch(s.LocaleCode, "ru") && s.MatchedResourceCount == 1);
        Assert.Contains(slots, s => TargetLanguageSlotService.LocalesMatch(s.LocaleCode, "tr") && s.MatchedResourceCount == 1);

        // Non-localization directories must NOT trigger bare-locale-stem routing
        var nonLocPaths = new[] { "Data/config.txt", "Data/ger.txt", "Data/rus.txt", "Data/turkish.txt" };
        Assert.Empty(TargetLanguageSlotService.DiscoverFromPaths(["Data/config.txt"], nonLocPaths, "unity"));
        Assert.Null(TargetLanguageSlotService.ResolveSiblingTargetPath("Data/config.txt", "tr", nonLocPaths, out bool nonLocExists));
        Assert.False(nonLocExists);

        var cont = store.Units("Continue").Single();
        cont.Target = "متابعة";
        store.Save(cont, approve: true);

        // Default build (OriginalSource): writes sample.txt + patches split TMP host
        var preview = service.Preview(final: true);
        Assert.Equal(3, preview.ChangedFiles.Count);
        Assert.Contains("SplitGame_Data/Languages/sample.txt", preview.ChangedFiles);
        Assert.Contains("SplitGame_Data/resources.assets", preview.ChangedFiles);
        Assert.Contains("SplitGame_Data/sharedassets0.assets", preview.ChangedFiles);
        Assert.Contains("TextMeshPro", preview.Notice);

        var built = service.Build(ws.PathOf("split-unity-out"), final: true, reviewed: preview);
        Assert.Equal(3, built.Files);

        string rebuiltRes = Path.Combine(built.Directory, "resources", "SplitGame_Data", "resources.assets");
        string rebuiltSh0 = Path.Combine(built.Directory, "resources", "SplitGame_Data", "sharedassets0.assets");
        string rebuiltLang = Path.Combine(built.Directory, "resources", "SplitGame_Data", "Languages", "sample.txt");

        Assert.True(File.Exists(rebuiltRes));
        Assert.True(File.Exists(rebuiltSh0));
        Assert.Contains(ArabicTextEngine.Shape("متابعة"), File.ReadAllText(rebuiltLang, Encoding.UTF8));

        var sh0Sf = UnitySerializedFile.TryRead(File.ReadAllBytes(rebuiltSh0))!;
        Assert.True(sh0Sf.Slice(sh0Sf.Objects.Single(o => o.PathId == fontPid)).IndexOf("Noto Sans Arabic"u8) >= 0);
        var fb = sh0Sf.Slice(sh0Sf.Objects.Single(o => o.PathId == fallbackPid));
        Assert.True(UnityTmpArabicPatcher.TryFindDynamicMultiAtlasFlagOffset(fb, out int multiOff));
        Assert.Equal(1, fb[multiOff]);

        // Target language slot build (tr -> turkish.txt): routes English sample.txt into turkish.txt ONLY + still patches split TMP host
        store.Set("target_language_slot", "tr");
        var slotPreview = service.Preview(final: true);
        Assert.Equal(3, slotPreview.ChangedFiles.Count);
        Assert.Contains("SplitGame_Data/Languages/turkish.txt", slotPreview.ChangedFiles);
        Assert.DoesNotContain("SplitGame_Data/Languages/sample.txt", slotPreview.ChangedFiles);
        Assert.Contains("SplitGame_Data/resources.assets", slotPreview.ChangedFiles);
        Assert.Contains("SplitGame_Data/sharedassets0.assets", slotPreview.ChangedFiles);

        var slotBuilt = service.Build(ws.PathOf("split-unity-slot-out"), final: true, reviewed: slotPreview);
        Assert.Equal(3, slotBuilt.Files);
        string routedTurkish = Path.Combine(slotBuilt.Directory, "resources", "SplitGame_Data", "Languages", "turkish.txt");
        Assert.True(File.Exists(routedTurkish));
        Assert.False(File.Exists(Path.Combine(slotBuilt.Directory, "resources", "SplitGame_Data", "Languages", "sample.txt")));
        Assert.Contains(ArabicTextEngine.Shape("متابعة"), File.ReadAllText(routedTurkish, Encoding.UTF8));
        Assert.True(File.Exists(Path.Combine(slotBuilt.Directory, "resources", "SplitGame_Data", "resources.assets")));
        Assert.True(File.Exists(Path.Combine(slotBuilt.Directory, "resources", "SplitGame_Data", "sharedassets0.assets")));
    }

    private static byte[] BuildSyntheticSerializedFileV22(
        IReadOnlyList<(int ClassId, long PathId, byte[] Data)> entries,
        IReadOnlyList<string> externals)
    {
        var distinctClasses = entries.Select(e => e.ClassId).Distinct().ToList();
        using var meta = new MemoryStream();
        using (var w = new BinaryWriter(meta, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Encoding.UTF8.GetBytes("2021.3.18f1\0"));
            w.Write(19); // targetPlatform
            w.Write((byte)0); // hasTypeTree = false
            w.Write(distinctClasses.Count);
            foreach (int cid in distinctClasses)
            {
                w.Write(cid);
                w.Write((byte)0);
                w.Write((short)-1);
                if (cid == 114) w.Write(new byte[16]);
                w.Write(new byte[16]);
            }

            w.Write(entries.Count);
            long dataPos = 0;
            foreach (var (cid, pid, data) in entries)
            {
                while (meta.Position % 4 != 0) w.Write((byte)0);
                w.Write(pid);
                w.Write(dataPos);
                w.Write((uint)data.Length);
                w.Write(distinctClasses.IndexOf(cid));
                dataPos = (dataPos + data.Length + 7) & ~7L;
            }

            w.Write(0); // scriptTypes count
            w.Write(externals.Count);
            foreach (string ext in externals)
            {
                w.Write((byte)0); // tempEmpty
                w.Write(new byte[16]); // guid
                w.Write(0); // type
                w.Write(Encoding.UTF8.GetBytes(ext));
                w.Write((byte)0);
            }
        }

        byte[] metaBytes = meta.ToArray();
        int dataOffset = (48 + metaBytes.Length + 15) & ~15;
        using var body = new MemoryStream();
        foreach (var (_, _, data) in entries)
        {
            int pad = (int)((8 - (body.Position % 8)) % 8);
            if (pad > 0) body.Write(new byte[pad]);
            body.Write(data);
        }
        byte[] bodyBytes = body.ToArray();
        long totalSize = dataOffset + bodyBytes.Length;

        byte[] result = new byte[totalSize];
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(8), 22);
        result[16] = 0; // little-endian
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(20), metaBytes.Length);
        BinaryPrimitives.WriteInt64BigEndian(result.AsSpan(24), totalSize);
        BinaryPrimitives.WriteInt64BigEndian(result.AsSpan(32), dataOffset);
        Buffer.BlockCopy(metaBytes, 0, result, 48, metaBytes.Length);
        Buffer.BlockCopy(bodyBytes, 0, result, dataOffset, bodyBytes.Length);
        return result;
    }

    private static byte[] BuildSyntheticLiberationSansFont()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        WriteAlignedString(w, "LiberationSans");
        while (ms.Position < 2212) w.Write((byte)0);
        byte[] fakeTtf = new byte[64];
        fakeTtf[1] = 1; // 00 01 00 00
        w.Write(fakeTtf.Length);
        w.Write(fakeTtf);
        w.Write(new byte[16]); // m_Ascent, m_Descent, PPtr, m_FontNames count
        WriteAlignedString(w, "Liberation Sans");
        w.Write(new byte[12]);
        return ms.ToArray();
    }

    private static byte[] BuildSyntheticMaterial(string name, float faceDilate)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        WriteAlignedString(w, name);
        w.Write(new byte[32]);
        WriteAlignedString(w, "_FaceDilate");
        w.Write(faceDilate);
        w.Write(new byte[16]);
        return ms.ToArray();
    }

    private static byte[] BuildSyntheticTmp30Settings((int FileId, long PathId)[]? existingFallbacks = null)
    {
        existingFallbacks ??= [];
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write(new byte[28]);
        WriteAlignedString(w, "TMP Settings");
        w.Write(new byte[16]);
        WriteAlignedString(w, "Fonts & Materials/");
        foreach (float f in new[] { 36f, 0.5f, 2f, 20f, 5f, 200f, 50f }) w.Write(f);
        w.Write(0); // m_autoSizeTextContainer
        w.Write(0); // m_IsTextObjectScaleStatic
        w.Write(existingFallbacks.Length);
        foreach (var (fid, pid) in existingFallbacks)
        {
            w.Write(fid);
            w.Write(pid);
        }
        w.Write(1); // m_matchMaterialPreset
        w.Write(0); // m_defaultSpriteAsset fileId
        w.Write(0L); // m_defaultSpriteAsset pathId
        WriteAlignedString(w, "Sprite Assets/");
        return ms.ToArray();
    }

    private static byte[] BuildSyntheticTmp30DynamicFallback(long matPathId, long fontPathId, bool multiAtlasEnabled, int glyphCount)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write(new byte[28]);
        WriteAlignedString(w, "LiberationSans SDF - Fallback");
        w.Write(0); // m_hashCode
        w.Write(0); // m_material fileId
        w.Write(matPathId);
        w.Write(0); // m_materialHashCode
        WriteAlignedString(w, "1.1.0");
        WriteAlignedString(w, "e3265ab4bf004d28a9537516768c1c75");
        w.Write(0); // m_SourceFontFile fileId
        w.Write(fontPathId);
        w.Write(1); // m_AtlasPopulationMode = Dynamic
        w.Write(0); // m_FaceIndex
        WriteAlignedString(w, "Liberation Sans");
        WriteAlignedString(w, "Regular");
        w.Write(86); // TMP 3.0 int pointSize
        w.Write(1.0f); // m_Scale
        w.Write(0); // m_UnitsPerEM
        w.Write(98.89f); // m_LineHeight
        w.Write(new byte[72 - 16]); // remaining FaceInfo numeric fields
        w.Write(glyphCount);
        w.Write(new byte[glyphCount * 52]);
        w.Write(glyphCount);
        w.Write(new byte[glyphCount * 16]);
        w.Write(1); // m_AtlasTextures.size
        w.Write(0); w.Write(125L); // PPtr<Texture2D>
        w.Write(0); // m_AtlasTextureIndex
        w.Write((byte)(multiAtlasEnabled ? 1 : 0)); w.Write(new byte[3]); // m_IsMultiAtlasTexturesEnabled
        w.Write(0); // m_ClearDynamicDataOnBuild
        w.Write(1); w.Write(new byte[16]); // m_UsedGlyphRects
        w.Write(1); w.Write(new byte[16]); // m_FreeGlyphRects
        WriteAlignedString(w, "Liberation Sans"); // legacy m_fontInfo.Name anchor
        w.Write(new byte[64]);
        return ms.ToArray();
    }

    private static void WriteAlignedString(BinaryWriter w, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        w.Write(bytes.Length);
        w.Write(bytes);
        int pad = (4 - (bytes.Length % 4)) % 4;
        if (pad > 0) w.Write(new byte[pad]);
    }
}
