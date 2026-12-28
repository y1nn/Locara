using System.Buffers.Binary;
using System.Text;

namespace Locara.Core;

internal sealed class UnitySerializedFile
{
    public sealed record TypeNode(byte Level, string TypeName, string Name, int ByteSize, int MetaFlag);
    public sealed record SerializedType(int ClassId, IReadOnlyList<TypeNode> Nodes);
    public sealed record ObjectEntry(long PathId, long ByteStart, int ByteSize, int TypeIndex, int RecordOffset);

    public int Format { get; init; }
    public long DataOffset { get; init; }
    public IReadOnlyList<SerializedType> Types { get; init; } = [];
    public IReadOnlyList<ObjectEntry> Objects { get; init; } = [];
    public IReadOnlyList<string> Externals { get; init; } = [];
    public byte[] RawBytes { get; init; } = [];

    private static readonly Dictionary<int, string> CommonStrings = new()
    {
        [0] = "AABB", [5] = "AnimationClip", [19] = "AnimationCurve", [34] = "AnimationState", [49] = "Array",
        [55] = "Base", [60] = "BitField", [69] = "bitset", [76] = "bool", [81] = "char", [86] = "ColorRGBA",
        [96] = "Component", [106] = "data", [111] = "deque", [117] = "double", [124] = "dynamic_array",
        [138] = "FastPropertyName", [155] = "first", [161] = "float", [167] = "Font", [172] = "GameObject",
        [183] = "Generic Mono", [196] = "GradientNEW", [208] = "GUID", [213] = "GUIStyle", [222] = "int",
        [226] = "list", [231] = "long long", [241] = "map", [245] = "Matrix4x4f", [256] = "MdFour",
        [263] = "MonoBehaviour", [277] = "MonoScript", [288] = "m_ByteSize", [299] = "m_Curve",
        [307] = "m_EditorClassIdentifier", [331] = "m_EditorHideFlags", [349] = "m_Enabled",
        [359] = "m_ExtensionPtr", [374] = "m_GameObject", [387] = "m_Index", [395] = "m_IsArray",
        [405] = "m_IsStatic", [416] = "m_MetaFlag", [427] = "m_Name", [434] = "m_ObjectHideFlags",
        [452] = "m_PrefabInternal", [469] = "m_PrefabParentObject", [490] = "m_Script",
        [499] = "m_StaticEditorFlags", [519] = "m_Type", [526] = "m_Version", [536] = "Object", [543] = "pair",
        [548] = "PPtr<Component>", [564] = "PPtr<GameObject>", [581] = "PPtr<Material>",
        [596] = "PPtr<MonoBehaviour>", [616] = "PPtr<MonoScript>", [633] = "PPtr<Object>",
        [646] = "PPtr<Prefab>", [659] = "PPtr<Sprite>", [672] = "PPtr<TextAsset>", [688] = "PPtr<Texture>",
        [702] = "PPtr<Texture2D>", [718] = "PPtr<Transform>", [734] = "Prefab", [741] = "Quaternionf",
        [753] = "Rectf", [759] = "RectInt", [767] = "RectOffset", [778] = "second", [785] = "set",
        [789] = "short", [795] = "size", [800] = "SInt16", [807] = "SInt32", [814] = "SInt64",
        [821] = "SInt8", [827] = "staticvector", [840] = "string", [847] = "TextAsset", [857] = "TextMesh",
        [866] = "Texture", [874] = "Texture2D", [884] = "Transform", [894] = "TypelessData",
        [907] = "UInt16", [914] = "UInt32", [921] = "UInt64", [928] = "UInt8", [934] = "unsigned int",
        [947] = "unsigned long long", [966] = "unsigned short", [981] = "vector", [988] = "Vector2f",
        [997] = "Vector3f", [1006] = "Vector4f", [1015] = "m_ScriptingClassIdentifier", [1042] = "Gradient",
        [1051] = "Type*", [1057] = "int2_storage", [1070] = "int3_storage", [1083] = "BoundsInt",
        [1093] = "m_CorrespondingSourceObject", [1121] = "m_PrefabInstance", [1138] = "m_PrefabAsset",
        [1152] = "FileSize", [1161] = "Hash128"
    };

    public static UnitySerializedFile? TryRead(byte[] cab)
    {
        if (cab.Length < 48) return null;
        int meta32 = BinaryPrimitives.ReadInt32BigEndian(cab.AsSpan(0));
        int file32 = BinaryPrimitives.ReadInt32BigEndian(cab.AsSpan(4));
        int format = BinaryPrimitives.ReadInt32BigEndian(cab.AsSpan(8));
        int data32 = BinaryPrimitives.ReadInt32BigEndian(cab.AsSpan(12));
        if (format is < 17 or > 26) return null;

        int pos = 16;
        byte endian = cab[pos++];
        if (endian != 0) return null; // Little-endian object payloads only (PC/Windows)
        pos += 3;

        long fileSize = file32;
        long dataOff = data32;
        if (format >= 22)
        {
            if (cab.Length < 48) return null;
            _ = BinaryPrimitives.ReadInt32BigEndian(cab.AsSpan(pos)); pos += 4; // big metadata size
            fileSize = BinaryPrimitives.ReadInt64BigEndian(cab.AsSpan(pos)); pos += 8;
            dataOff = BinaryPrimitives.ReadInt64BigEndian(cab.AsSpan(pos)); pos += 8;
            pos += 8; // unknown
        }
        else if (meta32 <= 0)
        {
            return null;
        }

        if (fileSize != cab.Length || dataOff <= pos || dataOff > cab.Length)
            return null;

        // Unity version string
        int verEnd = Array.IndexOf<byte>(cab, 0, pos);
        if (verEnd < 0 || verEnd - pos > 64) return null;
        pos = verEnd + 1;

        if (pos + 9 > dataOff) return null;
        pos += 4; // targetPlatform
        bool hasTypeTree = cab[pos++] != 0;
        int typeCount = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;
        if (typeCount < 0 || typeCount > 4096) return null;

        var types = new List<SerializedType>(typeCount);
        for (int t = 0; t < typeCount; t++)
        {
            if (pos + 23 > dataOff) return null;
            int classId = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;
            pos++; // stripped
            pos += 2; // scriptTypeIndex
            if (classId == 114) pos += 16; // scriptId
            pos += 16; // oldTypeHash

            var nodes = new List<TypeNode>();
            if (hasTypeTree)
            {
                if (pos + 8 > dataOff) return null;
                int nodeCount = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;
                int strBufLen = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;
                int nodeSize = format >= 19 ? 32 : 24;
                if (nodeCount < 0 || strBufLen < 0 || pos + (long)nodeCount * nodeSize + strBufLen > dataOff)
                    return null;
                int nodesStart = pos;
                int strStart = nodesStart + nodeCount * nodeSize;
                for (int n = 0; n < nodeCount; n++)
                {
                    int np = nodesStart + n * nodeSize;
                    byte level = cab[np + 2];
                    uint typeStrOff = BinaryPrimitives.ReadUInt32LittleEndian(cab.AsSpan(np + 4));
                    uint nameStrOff = BinaryPrimitives.ReadUInt32LittleEndian(cab.AsSpan(np + 8));
                    int byteSize = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(np + 12));
                    int metaFlag = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(np + 20));
                    string tn = ResolveTreeString(cab, strStart, strBufLen, typeStrOff);
                    string nn = ResolveTreeString(cab, strStart, strBufLen, nameStrOff);
                    nodes.Add(new TypeNode(level, tn, nn, byteSize, metaFlag));
                }
                pos = strStart + strBufLen;
                if (format >= 21)
                {
                    if (pos + 4 > dataOff) return null;
                    int depCount = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;
                    if (depCount < 0 || pos + (long)depCount * 4 > dataOff) return null;
                    pos += depCount * 4;
                }
            }
            types.Add(new SerializedType(classId, nodes));
        }

        if (pos + 4 > dataOff) return null;
        int objCount = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;
        if (objCount < 0 || objCount > 100_000) return null;

        var objects = new List<ObjectEntry>(objCount);
        for (int i = 0; i < objCount; i++)
        {
            pos = (pos + 3) & ~3;
            int recOff = pos;
            int recSize = format >= 22 ? 24 : 20;
            if (pos + recSize > dataOff) return null;

            long pathId = BinaryPrimitives.ReadInt64LittleEndian(cab.AsSpan(pos)); pos += 8;
            long byteStart = format >= 22
                ? BinaryPrimitives.ReadInt64LittleEndian(cab.AsSpan(pos))
                : BinaryPrimitives.ReadUInt32LittleEndian(cab.AsSpan(pos));
            pos += format >= 22 ? 8 : 4;
            int byteSize = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(cab.AsSpan(pos))); pos += 4;
            int typeIndex = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos)); pos += 4;

            if (byteStart < 0 || byteSize < 0 || dataOff + byteStart + byteSize > cab.Length
                || typeIndex < 0 || typeIndex >= types.Count)
                return null;
            objects.Add(new ObjectEntry(pathId, byteStart, byteSize, typeIndex, recOff));
        }

        var externals = new List<string>();
        if (pos + 4 <= dataOff)
        {
            int scriptCount = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos));
            pos += 4;
            if (scriptCount >= 0 && scriptCount <= 100_000)
            {
                bool scriptsOk = true;
                for (int i = 0; i < scriptCount; i++)
                {
                    if (pos + 4 > dataOff) { scriptsOk = false; break; }
                    pos += 4; // localSerializedFileIndex
                    pos = (pos + 3) & ~3;
                    if (pos + 8 > dataOff) { scriptsOk = false; break; }
                    pos += 8; // localIdentifierInFile
                }
                if (scriptsOk && pos + 4 <= dataOff)
                {
                    int extCount = BinaryPrimitives.ReadInt32LittleEndian(cab.AsSpan(pos));
                    pos += 4;
                    if (extCount >= 0 && extCount <= 4096)
                    {
                        for (int i = 0; i < extCount; i++)
                        {
                            int z1 = Array.IndexOf<byte>(cab, 0, pos);
                            if (z1 < 0 || z1 >= dataOff) { externals.Clear(); break; }
                            pos = z1 + 1; // tempEmpty
                            if (pos + 20 > dataOff) { externals.Clear(); break; }
                            pos += 20; // guid (16) + type (4)
                            int z2 = Array.IndexOf<byte>(cab, 0, pos);
                            if (z2 < 0 || z2 >= dataOff) { externals.Clear(); break; }
                            externals.Add(Encoding.UTF8.GetString(cab, pos, z2 - pos));
                            pos = z2 + 1;
                        }
                    }
                }
            }
        }

        return new UnitySerializedFile
        {
            Format = format,
            DataOffset = dataOff,
            Types = types,
            Objects = objects,
            Externals = externals,
            RawBytes = cab
        };
    }

    public ReadOnlySpan<byte> Slice(ObjectEntry obj) =>
        RawBytes.AsSpan(checked((int)(DataOffset + obj.ByteStart)), obj.ByteSize);

    public bool IsStringTableType(int typeIndex)
    {
        var type = Types[typeIndex];
        if (type.ClassId != 114 || type.Nodes.Count == 0) return false;
        bool hasLocale = type.Nodes.Any(n => n.Name == "m_LocaleId" && n.TypeName == "LocaleIdentifier");
        bool hasTableData = type.Nodes.Any(n => n.Name == "m_TableData" && n.TypeName == "TableEntryData");
        bool hasLocalized = type.Nodes.Any(n => n.Name == "m_Localized" && n.TypeName == "string");
        bool hasId = type.Nodes.Any(n => n.Name == "m_Id" && n.TypeName == "SInt64");
        bool hasRidMeta = type.Nodes.Any(n => n.Name == "rid" && n.TypeName == "SInt64");
        return hasLocale && hasTableData && hasLocalized && hasId && hasRidMeta;
    }

    public bool IsTextAssetType(int typeIndex) => Types[typeIndex].ClassId == 49;

    public byte[] Rewrite(IReadOnlyDictionary<long, byte[]> replacements)
    {
        if (replacements.Count == 0) return RawBytes;
        int start = checked((int)DataOffset);
        byte[] header = RawBytes[..start];

        using var output = new MemoryStream(RawBytes.Length + 4096);
        output.Write(header);

        // Preserve original object ordering by ByteStart so layout stays clean & 8-byte aligned.
        var ordered = Objects.OrderBy(o => o.ByteStart).ToList();
        var updatedRecords = new Dictionary<long, (long NewStart, int NewSize, byte[] Expected)>(ordered.Count);

        foreach (var obj in ordered)
        {
            int pad = (int)((8 - ((output.Position - start) % 8)) % 8);
            if (pad > 0) output.Write(new byte[pad]);

            long newStart = output.Position - start;
            byte[] payload = replacements.TryGetValue(obj.PathId, out var rep) ? rep : Slice(obj).ToArray();
            output.Write(payload);

            Span<byte> rec = header.AsSpan(obj.RecordOffset);
            if (Format >= 22)
            {
                BinaryPrimitives.WriteInt64LittleEndian(rec[8..], newStart);
                BinaryPrimitives.WriteUInt32LittleEndian(rec[16..], (uint)payload.Length);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(rec[8..], checked((uint)newStart));
                BinaryPrimitives.WriteUInt32LittleEndian(rec[12..], (uint)payload.Length);
            }
            updatedRecords[obj.PathId] = (newStart, payload.Length, payload);
        }

        if (Format >= 22)
            BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(24), output.Length);
        else
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), checked((int)output.Length));

        output.Position = 0;
        output.Write(header);
        byte[] result = output.ToArray();

        // Read-back verification of every single object in the rewritten SerializedFile
        var reread = TryRead(result) ?? throw new InvalidDataException("تعذّر التحقق من ملف Unity المعاد بناؤه.");
        if (reread.Objects.Count != Objects.Count)
            throw new InvalidDataException("تغيّر عدد الكائنات في ملف Unity المعاد بناؤه.");
        foreach (var after in reread.Objects)
        {
            if (!updatedRecords.TryGetValue(after.PathId, out var expected)
                || !reread.Slice(after).SequenceEqual(expected.Expected))
                throw new InvalidDataException("تعذّرت مطابقة كائنات Unity بعد إعادة البناء.");
        }
        return result;
    }

    private static string ResolveTreeString(byte[] buf, int strStart, int strBufLen, uint offset)
    {
        if ((offset & 0x80000000u) != 0)
            return CommonStrings.TryGetValue((int)(offset & 0x7FFFFFFFu), out string? s) ? s : "";
        int pos = strStart + (int)offset;
        int end = strStart + strBufLen;
        if (pos < strStart || pos >= end) return "";
        int nul = Array.IndexOf<byte>(buf, 0, pos, end - pos);
        return nul < 0 ? "" : Encoding.UTF8.GetString(buf, pos, nul - pos);
    }
}
