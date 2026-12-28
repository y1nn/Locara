using System.Buffers.Binary;
using System.Text;

namespace Locara.Core;

internal static class Lz4Block
{
    public static byte[] Decompress(ReadOnlySpan<byte> src, int uncompressedSize)
    {
        if (uncompressedSize < 0) throw new InvalidDataException("حجم بيانات LZ4 غير صالح.");
        if (uncompressedSize == 0) return [];
        byte[] dst = new byte[uncompressedSize];
        int s = 0, d = 0;
        while (s < src.Length)
        {
            byte token = src[s++];
            int litLen = token >> 4;
            if (litLen == 15)
            {
                byte b;
                do
                {
                    if (s >= src.Length) throw new InvalidDataException("بيانات LZ4 مقطوعة أثناء قراءة طول النص الحرفي.");
                    b = src[s++];
                    litLen += b;
                } while (b == 255);
            }
            if (s + litLen > src.Length || d + litLen > uncompressedSize)
                throw new InvalidDataException("بيانات LZ4 خارج الحدود.");
            src.Slice(s, litLen).CopyTo(dst.AsSpan(d, litLen));
            s += litLen;
            d += litLen;
            if (s >= src.Length) break;

            if (s + 2 > src.Length) throw new InvalidDataException("بيانات LZ4 مقطوعة عند إزاحة المطابقة.");
            int offset = src[s] | (src[s + 1] << 8);
            s += 2;
            if (offset <= 0 || offset > d) throw new InvalidDataException("إزاحة LZ4 غير صالحة.");

            int matchLen = (token & 0x0F) + 4;
            if ((token & 0x0F) == 15)
            {
                byte b;
                do
                {
                    if (s >= src.Length) throw new InvalidDataException("بيانات LZ4 مقطوعة أثناء قراءة طول المطابقة.");
                    b = src[s++];
                    matchLen += b;
                } while (b == 255);
            }
            if (d + matchLen > uncompressedSize)
                throw new InvalidDataException("تجاوز حجم فك ضغط LZ4 المتوقع.");
            int matchPos = d - offset;
            for (int i = 0; i < matchLen; i++)
                dst[d++] = dst[matchPos + i];
        }
        if (d != uncompressedSize)
            throw new InvalidDataException($"حجم فك ضغط LZ4 غير مطابق ({d} != {uncompressedSize}).");
        return dst;
    }

    public static byte[] Compress(ReadOnlySpan<byte> src)
    {
        if (src.Length == 0) return [];
        const int hashLog = 14;
        const int hashSize = 1 << hashLog;
        const int minMatch = 4;
        const int mfLimit = 12;
        const int lastLiterals = 5;

        int[] hashTable = new int[hashSize];
        Array.Fill(hashTable, -1);

        using var ms = new MemoryStream(src.Length);
        int anchor = 0;
        int ip = 0;
        int matchLimit = src.Length - lastLiterals;
        int mflimitPos = src.Length - mfLimit;

        if (src.Length >= mfLimit)
        {
            while (ip <= mflimitPos)
            {
                uint seq = BinaryPrimitives.ReadUInt32LittleEndian(src[ip..]);
                int h = (int)((seq * 2654435761u) >> (32 - hashLog));
                int candidate = hashTable[h];
                hashTable[h] = ip;

                if (candidate >= 0 && ip - candidate <= 65535
                    && BinaryPrimitives.ReadUInt32LittleEndian(src[candidate..]) == seq)
                {
                    int matchLen = minMatch;
                    while (ip + matchLen < matchLimit && src[candidate + matchLen] == src[ip + matchLen])
                        matchLen++;

                    int litLen = ip - anchor;
                    int tokenLit = Math.Min(litLen, 15);
                    int tokenMatch = Math.Min(matchLen - minMatch, 15);
                    ms.WriteByte((byte)((tokenLit << 4) | tokenMatch));

                    if (litLen >= 15) WriteExtraLength(ms, litLen - 15);
                    ms.Write(src.Slice(anchor, litLen));

                    int offset = ip - candidate;
                    ms.WriteByte((byte)(offset & 0xFF));
                    ms.WriteByte((byte)((offset >> 8) & 0xFF));

                    if (matchLen - minMatch >= 15) WriteExtraLength(ms, matchLen - minMatch - 15);

                    ip += matchLen;
                    anchor = ip;
                    if (ip <= mflimitPos)
                    {
                        int prev = ip - 2;
                        uint prevSeq = BinaryPrimitives.ReadUInt32LittleEndian(src[prev..]);
                        hashTable[(int)((prevSeq * 2654435761u) >> (32 - hashLog))] = prev;
                    }
                    continue;
                }
                ip++;
            }
        }

        int remLit = src.Length - anchor;
        ms.WriteByte((byte)(Math.Min(remLit, 15) << 4));
        if (remLit >= 15) WriteExtraLength(ms, remLit - 15);
        ms.Write(src[anchor..]);
        return ms.ToArray();
    }

    private static void WriteExtraLength(Stream output, int len)
    {
        while (len >= 255)
        {
            output.WriteByte(255);
            len -= 255;
        }
        output.WriteByte((byte)len);
    }
}

internal static class UnityCrc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        uint[] table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int j = 0; j < 8; j++)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : (c >> 1);
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = (crc >> 8) ^ Table[(crc ^ data[i]) & 0xFF];
        return ~crc;
    }
}

internal sealed record UnityFsNode(string Name, uint Flags, byte[] Bytes);
internal sealed record UnityFsBlockInfo(int Uncompressed, int Compressed, ushort Flags);
internal sealed record UnityFsNodeMeta(long Offset, long Size, uint Flags, string Name);

internal sealed record UnityFsHeader(
    uint Version,
    string UnityVersion,
    string UnityRevision,
    uint Flags,
    byte[] DataHash,
    long DataStart,
    int OriginalBlocksInfoCompressedSize,
    long BlocksInfoOffset,
    bool BlocksInfoAtEnd,
    IReadOnlyList<UnityFsBlockInfo> Blocks,
    IReadOnlyList<UnityFsNodeMeta> Nodes,
    long TotalUncompressed);

internal static class UnityFsFormat
{
    public const int ChunkSize = 0x20000; // 128 KiB strict Unity ArchiveStorage interior block size
    public const int CompressionNone = 0;
    public const int CompressionLzma = 1;
    public const int CompressionLz4 = 2;
    public const int CompressionLz4Hc = 3;
    private const int MaxBlocksInfoBytes = 32 * 1024 * 1024;

    private readonly record struct HeaderPrefix(
        uint Version,
        string UnityVersion,
        string UnityRevision,
        long DeclaredSize,
        int CompInfoSize,
        int UncompInfoSize,
        uint Flags,
        long InfoOffset,
        bool BlocksInfoAtEnd,
        long DataStart);

    public static bool IsUnityFs(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 32 && bytes[..8].SequenceEqual("UnityFS\0"u8);

    public static UnityFsHeader ReadHeader(ReadOnlySpan<byte> data, long maxUncompressedBytes)
    {
        if (!IsUnityFs(data))
            throw new InvalidDataException("الملف ليس حزمة UnityFS صالحة.");

        var prefix = ReadHeaderPrefix(data, data.Length, strict: true);
        int infoComp = (int)(prefix.Flags & 0x3F);
        byte[] blocksInfo = DecompressChunk(
            data.Slice(checked((int)prefix.InfoOffset), prefix.CompInfoSize),
            prefix.UncompInfoSize,
            infoComp);

        ParseBlocksAndNodes(blocksInfo, maxUncompressedBytes, validateNodeBounds: true,
            out var dataHash, out var blocks, out var nodes, out long totalUncompressed);

        return new(
            prefix.Version,
            prefix.UnityVersion,
            prefix.UnityRevision,
            prefix.Flags,
            dataHash,
            prefix.DataStart,
            prefix.CompInfoSize,
            prefix.InfoOffset,
            prefix.BlocksInfoAtEnd,
            blocks,
            nodes,
            totalUncompressed);
    }

    public static UnityFsHeader? TryReadHeader(FileStream fs)
    {
        if (fs.Length < 64) return null;
        fs.Position = 0;
        byte[] head = new byte[(int)Math.Min(512, fs.Length)];
        fs.ReadExactly(head);
        if (!head.AsSpan(0, 8).SequenceEqual("UnityFS\0"u8)) return null;

        HeaderPrefix prefix;
        try { prefix = ReadHeaderPrefix(head, fs.Length, strict: false); }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { return null; }

        if (prefix.UncompInfoSize > MaxBlocksInfoBytes) return null;

        fs.Position = prefix.InfoOffset;
        byte[] compInfo = new byte[prefix.CompInfoSize];
        fs.ReadExactly(compInfo);

        int infoComp = (int)(prefix.Flags & 0x3F);
        byte[] blocksInfo = DecompressChunk(compInfo, prefix.UncompInfoSize, infoComp);

        try
        {
            ParseBlocksAndNodes(blocksInfo, maxUncompressedBytes: null, validateNodeBounds: false,
                out var dataHash, out var blocks, out var nodes, out long totalUncompressed);
            return new(
                prefix.Version,
                prefix.UnityVersion,
                prefix.UnityRevision,
                prefix.Flags,
                dataHash,
                prefix.DataStart,
                prefix.CompInfoSize,
                prefix.InfoOffset,
                prefix.BlocksInfoAtEnd,
                blocks,
                nodes,
                totalUncompressed);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static HeaderPrefix ReadHeaderPrefix(ReadOnlySpan<byte> head, long totalLength, bool strict)
    {
        int pos = 8; // skip "UnityFS\0"
        uint version = ReadU32BE(head, ref pos);
        if (version is < 6 or > 8)
            throw new NotSupportedException($"إصدار حزمة UnityFS ({version}) غير مدعوم حالياً.");

        string unityVersion = ReadCString(head, ref pos);
        string unityRevision = ReadCString(head, ref pos);
        long declaredSize = ReadI64BE(head, ref pos);
        if (declaredSize != totalLength)
            throw new InvalidDataException("حجم حزمة UnityFS لا يطابق ترويستها.");

        int compInfoSize = ReadI32BE(head, ref pos);
        int uncompInfoSize = ReadI32BE(head, ref pos);
        uint flags = ReadU32BE(head, ref pos);

        if (version >= 7) pos = (pos + 15) & ~15;

        bool blocksInfoAtEnd = (flags & 0x80) != 0;
        long infoOffset = blocksInfoAtEnd ? totalLength - compInfoSize : pos;
        if (compInfoSize < 0 || infoOffset < 0 || infoOffset + compInfoSize > totalLength || uncompInfoSize <= 0)
            throw new InvalidDataException("فهرس كتل حزمة UnityFS تالف.");

        long dataStart = blocksInfoAtEnd ? pos : pos + compInfoSize;
        if ((flags & 0x200) != 0) dataStart = (dataStart + 15) & ~15;

        if (strict && dataStart > totalLength)
            throw new InvalidDataException("فهرس كتل حزمة UnityFS تالف.");

        return new(version, unityVersion, unityRevision, declaredSize, compInfoSize, uncompInfoSize, flags, infoOffset, blocksInfoAtEnd, dataStart);
    }

    private static void ParseBlocksAndNodes(
        ReadOnlySpan<byte> blocksInfo,
        long? maxUncompressedBytes,
        bool validateNodeBounds,
        out byte[] dataHash,
        out List<UnityFsBlockInfo> blocks,
        out List<UnityFsNodeMeta> nodes,
        out long totalUncompressed)
    {
        if (blocksInfo.Length < 24)
            throw new InvalidDataException("بيانات فهرس UnityFS ناقصة.");

        dataHash = blocksInfo[..16].ToArray();
        int ip = 16;

        int blockCount = ReadI32BE(blocksInfo, ref ip);
        if (blockCount < 0 || ip + (long)blockCount * 10 > blocksInfo.Length)
            throw new InvalidDataException("عدد كتل حزمة UnityFS غير صالح.");

        blocks = new List<UnityFsBlockInfo>(blockCount);
        totalUncompressed = 0;
        for (int i = 0; i < blockCount; i++)
        {
            int bu = ReadI32BE(blocksInfo, ref ip);
            int bc = ReadI32BE(blocksInfo, ref ip);
            ushort bf = ReadU16BE(blocksInfo, ref ip);
            if (bu < 0 || bc < 0)
                throw new InvalidDataException("كتلة UnityFS غير صالحة.");
            blocks.Add(new(bu, bc, bf));
            totalUncompressed += bu;
        }

        if (maxUncompressedBytes is { } limit && totalUncompressed > limit)
            throw new InvalidDataException("حجم حزمة UnityFS بعد فك الضغط يتجاوز الحد المسموح.");

        int nodeCount = ReadI32BE(blocksInfo, ref ip);
        if (nodeCount < 0 || nodeCount > 4096)
            throw new InvalidDataException("عدد ملفات UnityFS غير صالح.");

        nodes = new List<UnityFsNodeMeta>(nodeCount);
        for (int i = 0; i < nodeCount; i++)
        {
            long no = ReadI64BE(blocksInfo, ref ip);
            long ns = ReadI64BE(blocksInfo, ref ip);
            uint nf = ReadU32BE(blocksInfo, ref ip);
            string name = ReadCString(blocksInfo, ref ip);
            if (validateNodeBounds && (no < 0 || ns < 0 || no + ns > totalUncompressed))
                throw new InvalidDataException("حدود ملف داخلي في UnityFS غير صالحة.");
            nodes.Add(new(no, ns, nf, name));
        }
    }

    public static byte[] DecompressChunk(ReadOnlySpan<byte> chunk, int uncompressedSize, int compType) => compType switch
    {
        CompressionNone => chunk.Length == uncompressedSize
            ? chunk.ToArray()
            : throw new InvalidDataException("حجم الكتلة غير المضغوطة غير مطابق."),
        CompressionLz4 or CompressionLz4Hc => Lz4Block.Decompress(chunk, uncompressedSize),
        CompressionLzma => throw new NotSupportedException("ضغط LZMA داخل حزم Unity غير مدعوم حالياً (يدعم Locara حزم LZ4/LZ4HC أو غير المضغوطة)."),
        _ => throw new NotSupportedException($"نوع ضغط UnityFS ({compType}) غير مدعوم.")
    };

    public static byte[] BuildBlocksInfo(
        byte[] dataHash,
        IReadOnlyList<UnityFsBlockInfo> blocks,
        IReadOnlyList<UnityFsNodeMeta> nodes)
    {
        using var bi = new MemoryStream();
        bi.Write(dataHash.Length == 16 ? dataHash : new byte[16]);
        WriteI32BE(bi, blocks.Count);
        foreach (var b in blocks)
        {
            WriteI32BE(bi, b.Uncompressed);
            WriteI32BE(bi, b.Compressed);
            WriteU16BE(bi, b.Flags);
        }
        WriteI32BE(bi, nodes.Count);
        foreach (var n in nodes)
        {
            WriteI64BE(bi, n.Offset);
            WriteI64BE(bi, n.Size);
            WriteU32BE(bi, n.Flags);
            WriteCString(bi, n.Name);
        }
        return bi.ToArray();
    }

    public static byte[] EncodeBlocksInfo(byte[] blocksInfo, uint originalFlags, bool useLz4, out uint outFlags)
    {
        byte[] encoded = blocksInfo;
        outFlags = originalFlags & ~0x3Fu;
        if (useLz4)
        {
            byte[] compInfo = Lz4Block.Compress(blocksInfo);
            if (compInfo.Length < blocksInfo.Length)
            {
                encoded = compInfo;
                outFlags |= CompressionLz4;
            }
        }
        outFlags |= 0x40u; // BlocksAndDirectoryInfoCombined
        return encoded;
    }

    public static void WriteHeaderAndLeadingBlocksInfo(
        Stream output,
        uint version,
        string unityVersion,
        string unityRevision,
        byte[] encodedBlocksInfo,
        int rawBlocksInfoLength,
        uint outFlags,
        out long sizeFieldPos)
    {
        WriteCString(output, "UnityFS");
        WriteU32BE(output, version);
        WriteCString(output, unityVersion);
        WriteCString(output, unityRevision);
        sizeFieldPos = output.Position;
        WriteI64BE(output, 0); // patched after payload write
        WriteI32BE(output, encodedBlocksInfo.Length);
        WriteI32BE(output, rawBlocksInfoLength);
        WriteU32BE(output, outFlags);

        if (version >= 7) WriteAlign16(output);
        if ((outFlags & 0x80u) == 0)
        {
            output.Write(encodedBlocksInfo);
            if ((outFlags & 0x200u) != 0) WriteAlign16(output);
        }
    }

    public static string ReadCString(ReadOnlySpan<byte> data, ref int pos)
    {
        int start = pos;
        while (pos < data.Length && data[pos] != 0) pos++;
        if (pos >= data.Length) throw new InvalidDataException("نص مقطوع داخل ترويسة UnityFS.");
        string s = Encoding.UTF8.GetString(data.Slice(start, pos - start));
        pos++;
        return s;
    }

    public static int ReadI32BE(ReadOnlySpan<byte> d, ref int p) { int v = BinaryPrimitives.ReadInt32BigEndian(d[p..]); p += 4; return v; }
    public static uint ReadU32BE(ReadOnlySpan<byte> d, ref int p) { uint v = BinaryPrimitives.ReadUInt32BigEndian(d[p..]); p += 4; return v; }
    public static long ReadI64BE(ReadOnlySpan<byte> d, ref int p) { long v = BinaryPrimitives.ReadInt64BigEndian(d[p..]); p += 8; return v; }
    public static ushort ReadU16BE(ReadOnlySpan<byte> d, ref int p) { ushort v = BinaryPrimitives.ReadUInt16BigEndian(d[p..]); p += 2; return v; }

    public static void WriteCString(Stream s, string v) { s.Write(Encoding.UTF8.GetBytes(v)); s.WriteByte(0); }
    public static void WriteI32BE(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v); s.Write(b); }
    public static void WriteU32BE(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); s.Write(b); }
    public static void WriteI64BE(Stream s, long v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteInt64BigEndian(b, v); s.Write(b); }
    public static void WriteU16BE(Stream s, ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); s.Write(b); }
    public static void WriteAlign16(Stream s) { int pad = (int)((16 - (s.Position % 16)) % 16); if (pad > 0) s.Write(new byte[pad]); }
}

internal sealed class UnityFsBundle
{
    private const long MaxBundleUncompressedBytes = 128L * 1024 * 1024;
    public const int CompressionNone = UnityFsFormat.CompressionNone;
    public const int CompressionLzma = UnityFsFormat.CompressionLzma;
    public const int CompressionLz4 = UnityFsFormat.CompressionLz4;
    public const int CompressionLz4Hc = UnityFsFormat.CompressionLz4Hc;

    public uint Version { get; init; }
    public string UnityVersion { get; init; } = "5.x.x";
    public string UnityRevision { get; init; } = "";
    public uint Flags { get; init; }
    public byte[] DataHash { get; init; } = new byte[16];
    public IReadOnlyList<UnityFsNode> Nodes { get; init; } = [];
    public uint UncompressedStreamCrc32 { get; init; }

    public static bool IsUnityFs(ReadOnlySpan<byte> bytes) => UnityFsFormat.IsUnityFs(bytes);

    public static UnityFsBundle Read(ReadOnlySpan<byte> data)
    {
        var header = UnityFsFormat.ReadHeader(data, MaxBundleUncompressedBytes);

        byte[] stream = new byte[(int)header.TotalUncompressed];
        int bp = checked((int)header.DataStart);
        int wp = 0;
        int limit = header.BlocksInfoAtEnd ? checked((int)header.BlocksInfoOffset) : data.Length;
        foreach (var blk in header.Blocks)
        {
            if (bp + blk.Compressed > limit)
                throw new InvalidDataException("تجاوزت كتل UnityFS حجم الملف.");
            byte[] chunk = UnityFsFormat.DecompressChunk(data.Slice(bp, blk.Compressed), blk.Uncompressed, blk.Flags & 0x3F);
            Buffer.BlockCopy(chunk, 0, stream, wp, blk.Uncompressed);
            bp += blk.Compressed;
            wp += blk.Uncompressed;
        }

        uint streamCrc = UnityCrc32.Compute(stream);
        var nodes = new List<UnityFsNode>(header.Nodes.Count);
        foreach (var meta in header.Nodes)
        {
            byte[] slice = new byte[(int)meta.Size];
            Buffer.BlockCopy(stream, (int)meta.Offset, slice, 0, (int)meta.Size);
            nodes.Add(new UnityFsNode(meta.Name, meta.Flags, slice));
        }

        return new UnityFsBundle
        {
            Version = header.Version,
            UnityVersion = header.UnityVersion,
            UnityRevision = header.UnityRevision,
            Flags = header.Flags,
            DataHash = header.DataHash,
            Nodes = nodes,
            UncompressedStreamCrc32 = streamCrc
        };
    }

    public byte[] Write(IReadOnlyList<UnityFsNode> updatedNodes, out uint newUncompressedCrc32)
    {
        long totalLen = updatedNodes.Sum(n => (long)n.Bytes.Length);
        if (totalLen > MaxBundleUncompressedBytes)
            throw new InvalidDataException("حجم حزمة UnityFS الناتجة يتجاوز الحد المسموح.");

        byte[] stream = new byte[(int)totalLen];
        var nodeMetas = new List<UnityFsNodeMeta>(updatedNodes.Count);
        int cursor = 0;
        for (int i = 0; i < updatedNodes.Count; i++)
        {
            var node = updatedNodes[i];
            Buffer.BlockCopy(node.Bytes, 0, stream, cursor, node.Bytes.Length);
            nodeMetas.Add(new UnityFsNodeMeta(cursor, node.Bytes.Length, node.Flags, node.Name));
            cursor += node.Bytes.Length;
        }
        newUncompressedCrc32 = UnityCrc32.Compute(stream);

        bool useLz4 = (Flags & 0x3F) is CompressionLz4 or CompressionLz4Hc;
        const int chunkSize = UnityFsFormat.ChunkSize;
        var blockInfos = new List<UnityFsBlockInfo>();
        var chunkPayloads = new List<byte[]>();
        for (int off = 0; off < stream.Length; off += chunkSize)
        {
            int len = Math.Min(chunkSize, stream.Length - off);
            ReadOnlySpan<byte> slice = stream.AsSpan(off, len);
            if (useLz4)
            {
                byte[] comp = Lz4Block.Compress(slice);
                if (comp.Length < len)
                {
                    blockInfos.Add(new(len, comp.Length, CompressionLz4));
                    chunkPayloads.Add(comp);
                    continue;
                }
            }
            blockInfos.Add(new(len, len, CompressionNone));
            chunkPayloads.Add(slice.ToArray());
        }
        if (blockInfos.Count == 0)
        {
            blockInfos.Add(new(0, 0, CompressionNone));
            chunkPayloads.Add([]);
        }

        byte[] blocksInfo = UnityFsFormat.BuildBlocksInfo(DataHash, blockInfos, nodeMetas);
        byte[] encodedBlocksInfo = UnityFsFormat.EncodeBlocksInfo(blocksInfo, Flags, useLz4, out uint outFlags);
        bool atEnd = (outFlags & 0x80u) != 0;

        using var output = new MemoryStream();
        UnityFsFormat.WriteHeaderAndLeadingBlocksInfo(
            output, Version, UnityVersion, UnityRevision, encodedBlocksInfo, blocksInfo.Length, outFlags, out long sizeFieldPos);
        foreach (var data in chunkPayloads)
            output.Write(data);
        if (atEnd)
            output.Write(encodedBlocksInfo);

        byte[] result = output.ToArray();
        BinaryPrimitives.WriteInt64BigEndian(result.AsSpan((int)sizeFieldPos), result.Length);
        return result;
    }
}

internal static class UnityFsStream
{
    public static IReadOnlyList<string> ListSerializedNodeNames(string bundlePath)
    {
        try
        {
            using var fs = File.OpenRead(bundlePath);
            var header = UnityFsFormat.TryReadHeader(fs);
            if (header == null) return [];
            return header.Nodes
                .Where(n => (n.Flags & 4) != 0 && n.Size > 0 && n.Size <= 128L * 1024 * 1024)
                .Select(n => n.Name)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    public static byte[]? TryReadNode(string bundlePath, string nodeName)
    {
        try
        {
            using var fs = File.OpenRead(bundlePath);
            var header = UnityFsFormat.TryReadHeader(fs);
            if (header == null) return null;
            var target = header.Nodes.FirstOrDefault(n => n.Name.Equals(nodeName, StringComparison.OrdinalIgnoreCase));
            if (target == null || target.Size <= 0 || target.Size > 128L * 1024 * 1024) return null;

            byte[] dst = new byte[(int)target.Size];
            long streamPos = 0;
            long filePos = header.DataStart;
            long targetEnd = target.Offset + target.Size;

            foreach (var blk in header.Blocks)
            {
                long blkEnd = streamPos + blk.Uncompressed;
                if (blkEnd > target.Offset && streamPos < targetEnd)
                {
                    fs.Position = filePos;
                    byte[] raw = new byte[blk.Compressed];
                    fs.ReadExactly(raw);
                    byte[] uncomp = UnityFsFormat.DecompressChunk(raw, blk.Uncompressed, blk.Flags & 0x3F);
                    long copyStart = Math.Max(streamPos, target.Offset);
                    long copyEnd = Math.Min(blkEnd, targetEnd);
                    Buffer.BlockCopy(uncomp, (int)(copyStart - streamPos), dst, (int)(copyStart - target.Offset), (int)(copyEnd - copyStart));
                }
                streamPos = blkEnd;
                filePos += blk.Compressed;
                if (streamPos >= targetEnd) break;
            }
            return dst;
        }
        catch
        {
            return null;
        }
    }

    public static void PatchNode(string sourceBundlePath, string destinationBundlePath, string nodeName,
        byte[] newNodeBytes, CancellationToken cancellation)
    {
        using var src = File.OpenRead(sourceBundlePath);
        var header = UnityFsFormat.TryReadHeader(src) ?? throw new InvalidDataException("تعذّرت قراءة ترويسة حزمة UnityFS.");

        int targetIdx = -1;
        for (int i = 0; i < header.Nodes.Count; i++)
        {
            if (header.Nodes[i].Name.Equals(nodeName, StringComparison.OrdinalIgnoreCase))
            {
                targetIdx = i;
                break;
            }
        }
        if (targetIdx < 0) throw new FileNotFoundException("لم يُعثر على العقدة المطلوبة داخل حزمة UnityFS.", nodeName);

        var target = header.Nodes[targetIdx];
        long targetStart = target.Offset;
        long targetEnd = target.Offset + target.Size;

        // Identify the contiguous range of blocks overlapping [targetStart, targetEnd)
        int firstOverlap = -1;
        int lastOverlap = -1;
        long firstOverlapStreamStart = 0;
        long lastOverlapStreamEnd = 0;
        long firstOverlapFileStart = 0;
        long afterOverlapFileStart = 0;

        long sPos = 0;
        long fPos = header.DataStart;
        var blockFileOffsets = new long[header.Blocks.Count];
        for (int i = 0; i < header.Blocks.Count; i++)
        {
            blockFileOffsets[i] = fPos;
            long blkEnd = sPos + header.Blocks[i].Uncompressed;
            if (blkEnd > targetStart && sPos < targetEnd)
            {
                if (firstOverlap < 0)
                {
                    firstOverlap = i;
                    firstOverlapStreamStart = sPos;
                    firstOverlapFileStart = fPos;
                }
                lastOverlap = i;
                lastOverlapStreamEnd = blkEnd;
                afterOverlapFileStart = fPos + header.Blocks[i].Compressed;
            }
            sPos = blkEnd;
            fPos += header.Blocks[i].Compressed;
        }
        if (firstOverlap < 0) throw new InvalidDataException("نطاق العقدة خارج كتل حزمة UnityFS.");

        // Read prefix bytes before targetStart in firstOverlap, and suffix bytes after targetEnd in lastOverlap
        byte[] prefixBytes = [];
        if (targetStart > firstOverlapStreamStart)
        {
            src.Position = firstOverlapFileStart;
            var firstBlk = header.Blocks[firstOverlap];
            byte[] rawFirst = new byte[firstBlk.Compressed];
            src.ReadExactly(rawFirst);
            byte[] uncompFirst = UnityFsFormat.DecompressChunk(rawFirst, firstBlk.Uncompressed, firstBlk.Flags & 0x3F);
            int prefixLen = checked((int)(targetStart - firstOverlapStreamStart));
            prefixBytes = uncompFirst[..prefixLen];
        }

        byte[] suffixBytes = [];
        if (lastOverlapStreamEnd > targetEnd)
        {
            src.Position = blockFileOffsets[lastOverlap];
            var lastBlk = header.Blocks[lastOverlap];
            byte[] rawLast = new byte[lastBlk.Compressed];
            src.ReadExactly(rawLast);
            byte[] uncompLast = UnityFsFormat.DecompressChunk(rawLast, lastBlk.Uncompressed, lastBlk.Flags & 0x3F);
            int skipLen = checked((int)(targetEnd - (lastOverlapStreamEnd - lastBlk.Uncompressed)));
            suffixBytes = uncompLast[skipLen..];
        }

        // Unity ArchiveStorage requires EVERY interior block (0 .. N-2) to be strictly 128 KiB (0x20000).
        // When patching a node before the final block (e.g. resources.assets before resources.assets.resS),
        // insert zero gap padding between the patched node and suffixBytes so spliced.Length is an exact multiple of 128 KiB!
        const int chunkSize = UnityFsFormat.ChunkSize;
        bool useLz4 = (header.Flags & 0x3F) is UnityFsFormat.CompressionLz4 or UnityFsFormat.CompressionLz4Hc;
        int rawSplicedLen = prefixBytes.Length + newNodeBytes.Length + suffixBytes.Length;
        int gapPad = lastOverlap < header.Blocks.Count - 1
            ? (chunkSize - (rawSplicedLen % chunkSize)) % chunkSize
            : 0;

        byte[] spliced = new byte[rawSplicedLen + gapPad];
        Buffer.BlockCopy(prefixBytes, 0, spliced, 0, prefixBytes.Length);
        Buffer.BlockCopy(newNodeBytes, 0, spliced, prefixBytes.Length, newNodeBytes.Length);
        Buffer.BlockCopy(suffixBytes, 0, spliced, prefixBytes.Length + newNodeBytes.Length + gapPad, suffixBytes.Length);

        var replacementBlocks = new List<(UnityFsBlockInfo Info, byte[] Data)>();
        for (int off = 0; off < spliced.Length; off += chunkSize)
        {
            cancellation.ThrowIfCancellationRequested();
            int len = Math.Min(chunkSize, spliced.Length - off);
            ReadOnlySpan<byte> slice = spliced.AsSpan(off, len);
            if (useLz4)
            {
                byte[] comp = Lz4Block.Compress(slice);
                if (comp.Length < len)
                {
                    replacementBlocks.Add((new UnityFsBlockInfo(len, comp.Length, UnityFsFormat.CompressionLz4), comp));
                    continue;
                }
            }
            replacementBlocks.Add((new UnityFsBlockInfo(len, len, UnityFsFormat.CompressionNone), slice.ToArray()));
        }

        // Assemble updated block list and shifted node table
        var newBlocks = new List<UnityFsBlockInfo>(header.Blocks.Count - (lastOverlap - firstOverlap + 1) + replacementBlocks.Count);
        for (int i = 0; i < firstOverlap; i++) newBlocks.Add(header.Blocks[i]);
        foreach (var rb in replacementBlocks) newBlocks.Add(rb.Info);
        for (int i = lastOverlap + 1; i < header.Blocks.Count; i++) newBlocks.Add(header.Blocks[i]);

        long nodeShift = (newNodeBytes.LongLength - target.Size) + gapPad;
        var newNodes = new List<UnityFsNodeMeta>(header.Nodes.Count);
        foreach (var node in header.Nodes)
        {
            if (ReferenceEquals(node, target))
                newNodes.Add(node with { Size = newNodeBytes.LongLength });
            else if (node.Offset >= targetEnd)
                newNodes.Add(node with { Offset = node.Offset + nodeShift });
            else
                newNodes.Add(node);
        }

        byte[] blocksInfo = UnityFsFormat.BuildBlocksInfo(header.DataHash, newBlocks, newNodes);
        byte[] encodedBlocksInfo = UnityFsFormat.EncodeBlocksInfo(blocksInfo, header.Flags, useLz4, out uint outFlags);
        bool atEnd = (outFlags & 0x80u) != 0;

        Directory.CreateDirectory(Path.GetDirectoryName(destinationBundlePath)!);
        using (var dst = File.Open(destinationBundlePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            UnityFsFormat.WriteHeaderAndLeadingBlocksInfo(
                dst, header.Version, header.UnityVersion, header.UnityRevision,
                encodedBlocksInfo, blocksInfo.Length, outFlags, out long sizeFieldPos);

            // Stream raw compressed blocks BEFORE target directly (zero decompression!)
            long beforeBytes = firstOverlapFileStart - header.DataStart;
            if (beforeBytes > 0)
            {
                src.Position = header.DataStart;
                Containers.Copy(src, dst, beforeBytes, cancellation, checkEnd: false);
            }

            // Write replacement compressed chunks
            foreach (var rb in replacementBlocks)
            {
                cancellation.ThrowIfCancellationRequested();
                dst.Write(rb.Data);
            }

            // Stream raw compressed blocks AFTER target directly (zero decompression!)
            long afterEndPos = atEnd ? (src.Length - header.OriginalBlocksInfoCompressedSize) : src.Length;
            long afterBytes = afterEndPos - afterOverlapFileStart;
            if (afterBytes > 0)
            {
                src.Position = afterOverlapFileStart;
                Containers.Copy(src, dst, afterBytes, cancellation, checkEnd: false);
            }

            if (atEnd) dst.Write(encodedBlocksInfo);

            long finalSize = dst.Position;
            dst.Position = sizeFieldPos;
            UnityFsFormat.WriteI64BE(dst, finalSize);
            dst.Flush(flushToDisk: true);
        }

        // Verify read-back of the patched node AND strict 128 KiB interior block invariant
        using (var verifyFs = File.OpenRead(destinationBundlePath))
        {
            var verifyHeader = UnityFsFormat.TryReadHeader(verifyFs)
                ?? throw new IOException("تعذّرت قراءة ترويسة UnityFS بعد إعادة البناء.");
            for (int i = 0; i < verifyHeader.Blocks.Count - 1; i++)
            {
                if (verifyHeader.Blocks[i].Uncompressed != chunkSize)
                    throw new IOException($"كتلة UnityFS الداخلية {i} غير محاذية لـ 128 KiB.");
            }
        }
        byte[]? verify = TryReadNode(destinationBundlePath, nodeName);
        if (verify == null || !verify.AsSpan().SequenceEqual(newNodeBytes))
            throw new IOException("تعذّر التحقق من عقدة UnityFS بعد إعادة البناء.");
    }
}
