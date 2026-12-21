using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Locara.Core;

/// <summary>Loose Creation Engine string tables with UTF-8 payloads.</summary>
public sealed class CreationStringTableFormat : IFormatHandler
{
    internal static CreationStringTableFormat NullTerminated { get; } = new(lengthPrefixed: false);
    internal static CreationStringTableFormat LengthPrefixed { get; } = new(lengthPrefixed: true);

    private const int HeaderSize = 8;
    private const int DirectoryEntrySize = 8;
    private const int MaxTableSize = 128 * 1024 * 1024;
    private const int MaxEntries = 1_000_000;
    private readonly bool lengthPrefixed;

    private CreationStringTableFormat(bool lengthPrefixed) => this.lengthPrefixed = lengthPrefixed;

    public string Name => "creation-strings";

    public static CreationStringTableFormat? ForPath(string path)
    {
        path = LocaleClassifier.StripContainerPrefix(path);
        int slash = path.LastIndexOf('/');
        if (slash < 0 || !Path.GetFileName(path[..slash]).Equals("Strings", StringComparison.OrdinalIgnoreCase))
            return null;
        string stem = Path.GetFileNameWithoutExtension(path);
        int separator = stem.LastIndexOf('_');
        if (separator <= 0 || !LocaleClassifier.IsKnownLocaleToken(stem[(separator + 1)..])) return null;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".strings" => NullTerminated,
            ".dlstrings" or ".ilstrings" => LengthPrefixed,
            _ => null
        };
    }

    public bool Supports(string path) => ForPath(path) == this;

    // A .strings resource can also be a text catalog. Inspect only its header.
    internal static bool HasBinaryHeader(string path)
    {
        try
        {
            Identity.RequireNoLinks(path);
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[HeaderSize];
            int read = stream.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
            if (read == HeaderSize && HeaderLength(header) == stream.Length)
                return true;
            var prefix = header[..read];
            return !TextEncodingHelper.HasUtf8Bom(prefix) && !TextEncodingHelper.HasUtf16LeBom(prefix)
                && !TextEncodingHelper.HasUtf16BeBom(prefix) && !TextEncodingHelper.HasUtf32Bom(prefix)
                && prefix.Contains((byte)0);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<TextSlot> Extract(byte[] bytes)
    {
        var table = Parse(bytes);
        var slots = new List<TextSlot>(table.Entries.Length);
        foreach (var entry in table.Entries)
        {
            string value = table.Records[entry.Offset].Value;
            if (!string.IsNullOrWhiteSpace(value)) slots.Add(new(Locator(entry.Id), value));
        }
        return slots;
    }

    public byte[] Apply(byte[] bytes, IReadOnlyDictionary<string, string> translations)
    {
        var table = Parse(bytes);
        var replacements = new Dictionary<uint, string>();
        foreach (var entry in table.Entries)
        {
            string source = table.Records[entry.Offset].Value;
            if (!string.IsNullOrWhiteSpace(source) && translations.TryGetValue(Locator(entry.Id), out var target)
                && target != source)
            {
                if (target.Contains('\0'))
                    throw new InvalidDataException("A Creation Engine string contains an embedded NUL.");
                if (Tokens.Validate(source, target).Length != 0)
                    throw new InvalidDataException("A Creation Engine string translation changed its placeholders.");
                replacements.Add(entry.Id, target);
            }
        }
        if (replacements.Count == 0) return bytes;

        using var output = new MemoryStream(bytes.Length);
        output.Write(bytes.AsSpan(0, table.DataStart));
        int previous = 0;
        var offsets = new int[table.Entries.Length];
        // Directory order need not match physical order. Multiple IDs can share one physical record.
        foreach (var group in table.Entries.GroupBy(entry => entry.Offset).OrderBy(group => group.Key))
        {
            int offset = group.Key;
            var record = table.Records[offset];
            output.Write(bytes.AsSpan(table.DataStart + previous, offset - previous));
            var variants = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in group)
            {
                string value = replacements.GetValueOrDefault(entry.Id, record.Value);
                if (!variants.TryGetValue(value, out int replacementOffset))
                {
                    replacementOffset = checked((int)output.Position - table.DataStart);
                    variants.Add(value, replacementOffset);
                    if (value == record.Value)
                        output.Write(bytes.AsSpan(table.DataStart + offset, record.End - offset));
                    else
                        WriteRecord(output, value);
                }
                offsets[entry.Index] = replacementOffset;
            }
            previous = record.End;
        }
        output.Write(bytes.AsSpan(table.DataStart + previous));
        if (output.Length > MaxTableSize) throw Malformed();
        byte[] rebuilt = output.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(rebuilt.AsSpan(4, 4), rebuilt.Length - table.DataStart);
        for (int i = 0; i < offsets.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(rebuilt.AsSpan(HeaderSize + i * DirectoryEntrySize + 4, 4), offsets[i]);
        return rebuilt;
    }

    private Table Parse(byte[] bytes)
    {
        if (bytes.Length < HeaderSize || bytes.Length > MaxTableSize || HeaderLength(bytes) != bytes.Length)
            throw Malformed();
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (count > MaxEntries) throw Malformed();
        int dataStart = HeaderSize + (int)count * DirectoryEntrySize;
        ReadOnlySpan<byte> data = bytes.AsSpan(dataStart);
        var entries = new Entry[(int)count];
        var ids = new HashSet<uint>();
        var offsets = new SortedSet<int>();
        for (int i = 0; i < entries.Length; i++)
        {
            var directoryEntry = bytes.AsSpan(HeaderSize + i * DirectoryEntrySize, DirectoryEntrySize);
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(directoryEntry);
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(directoryEntry[4..]);
            if (offset >= data.Length || !ids.Add(id)) throw Malformed();
            offsets.Add((int)offset);
            entries[i] = new(id, (int)offset, i);
        }

        int previousEnd = 0;
        var records = new Dictionary<int, Record>(offsets.Count);
        foreach (int offset in offsets)
        {
            if (offset < previousEnd) throw Malformed();
            var tail = data[offset..];
            ReadOnlySpan<byte> payload;
            if (lengthPrefixed)
            {
                if (tail.Length < 4) throw Malformed();
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(tail);
                if (length == 0 || length > tail.Length - 4 || tail[4 + (int)length - 1] != 0)
                    throw Malformed();
                payload = tail.Slice(4, (int)length - 1);
                if (payload.Contains((byte)0)) throw Malformed();
                previousEnd = offset + 4 + (int)length;
            }
            else
            {
                int terminator = tail.IndexOf((byte)0);
                if (terminator < 0) throw Malformed();
                payload = tail[..terminator];
                previousEnd = offset + terminator + 1;
            }
            try
            {
                records.Add(offset, new(previousEnd, TextEncodingHelper.StrictUtf8NoBom.GetString(payload)));
            }
            catch (DecoderFallbackException error)
            {
                throw new InvalidDataException("A Creation Engine string table contains an unsupported encoding.", error);
            }
        }
        return new(dataStart, entries, records);
    }

    private void WriteRecord(Stream output, string value)
    {
        byte[] encoded = TextEncodingHelper.EncodeText(value, TextEncodingHelper.StrictUtf8NoBom, []);
        if (output.Position + encoded.Length + 5 > MaxTableSize) throw Malformed();
        if (lengthPrefixed)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, encoded.Length + 1);
            output.Write(length);
        }
        output.Write(encoded);
        output.WriteByte(0);
    }

    private static long HeaderLength(ReadOnlySpan<byte> header) => HeaderSize
        + DirectoryEntrySize * (long)BinaryPrimitives.ReadUInt32LittleEndian(header)
        + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);

    private static string Locator(uint id) => "id:" + id.ToString("X8", CultureInfo.InvariantCulture);
    private static InvalidDataException Malformed() => new("Malformed Creation Engine string table.");

    private sealed record Table(int DataStart, Entry[] Entries, Dictionary<int, Record> Records);
    private readonly record struct Entry(uint Id, int Offset, int Index);
    private readonly record struct Record(int End, string Value);
}
