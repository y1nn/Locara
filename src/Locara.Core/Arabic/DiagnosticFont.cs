using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using static Locara.Core.ArabicFontMetrics;

namespace Locara.Core;

public static class DiagnosticFont
{
    public const string Marker = "+#@";
    internal const string FontId = "builtin:amiri-bold";
    private static readonly Lazy<byte[]> OriginalFace = new(() =>
        ArabicFontCatalog.LoadBytes(ArabicFontCatalog.BuiltInFonts.Single(font => font.Id == FontId)));

    /// <summary>Marks a private test copy of the bundled Amiri Bold font.</summary>
    internal static byte[] Mark(byte[] original, int slot)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentOutOfRangeException.ThrowIfLessThan(slot, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 999);
        if (!original.AsSpan().SequenceEqual(OriginalFace.Value))
            throw new InvalidDataException("Diagnostic marking requires the bundled Amiri Bold font.");

        int cmapRecord = FindRecord(original, "cmap"u8);
        int originalCmapOffset = U32(original, cmapRecord + 8);
        int originalCmapLength = U32(original, cmapRecord + 12);
        var cmap = original.AsSpan(originalCmapOffset, originalCmapLength);

        // Both Unicode records in Amiri Bold share the same format 4 subtable.
        const int encodingLength = 20;
        if (U16(cmap, 2) != 2 || U32(cmap, 8) != encodingLength ||
            U32(cmap, 16) != encodingLength || U16(cmap, encodingLength) != 4)
            throw new InvalidDataException("Unexpected diagnostic font character map.");

        string digits = slot.ToString("D3", CultureInfo.InvariantCulture);
        var replacements = new int[Marker.Length];
        for (int index = 0; index < replacements.Length; index++)
            replacements[index] = Glyph(cmap, digits[index]);
        if (replacements.Contains(0))
            throw new InvalidDataException("The diagnostic font lacks ASCII digit glyphs.");

        var segments = new List<(int Start, int End, int Delta)>();
        for (int code = 0; code < ushort.MaxValue; code++)
        {
            int marker = Marker.IndexOf((char)code);
            int glyph = marker >= 0 ? replacements[marker] : Glyph(cmap, code);
            if (glyph == 0) continue;
            int delta = (glyph - code) & ushort.MaxValue;
            if (segments.Count != 0 && segments[^1].End + 1 == code && segments[^1].Delta == delta)
                segments[^1] = (segments[^1].Start, code, delta);
            else
                segments.Add((code, code, delta));
        }
        segments.Add((ushort.MaxValue, ushort.MaxValue, 1));

        int subtableLength = 16 + 8 * segments.Count;
        int cmapLength = encodingLength + subtableLength;
        int cmapOffset = (original.Length + 3) & ~3;
        var marked = new byte[(cmapOffset + cmapLength + 3) & ~3];
        original.CopyTo(marked, 0);
        marked.AsSpan(originalCmapOffset, originalCmapLength).Clear();
        cmap[..encodingLength].CopyTo(marked.AsSpan(cmapOffset));
        var subtable = marked.AsSpan(cmapOffset + encodingLength, subtableLength);
        int searchRange = 2 << BitOperations.Log2((uint)segments.Count);
        Put16(subtable, 0, 4);
        Put16(subtable, 2, subtableLength);
        Put16(subtable, 6, 2 * segments.Count);
        Put16(subtable, 8, searchRange);
        Put16(subtable, 10, BitOperations.Log2((uint)segments.Count));
        Put16(subtable, 12, 2 * segments.Count - searchRange);
        for (int index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            Put16(subtable, 14 + 2 * index, segment.End);
            Put16(subtable, 16 + 2 * (segments.Count + index), segment.Start);
            Put16(subtable, 16 + 2 * (2 * segments.Count + index), segment.Delta);
        }

        Put32(marked, cmapRecord + 4, Checksum(marked.AsSpan(cmapOffset)));
        Put32(marked, cmapRecord + 8, (uint)cmapOffset);
        Put32(marked, cmapRecord + 12, (uint)cmapLength);
        int adjustment = U32(marked, FindRecord(marked, "head"u8) + 8) + 8;
        Put32(marked, adjustment, 0);
        Put32(marked, adjustment, unchecked(0xB1B0AFBAu - Checksum(marked)));
        return marked;
    }

    private static int FindRecord(ReadOnlySpan<byte> font, ReadOnlySpan<byte> table)
    {
        int count = U16(font, 4);
        for (int index = 0; index < count; index++)
        {
            int record = 12 + index * 16;
            if (font.Slice(record, 4).SequenceEqual(table)) return record;
        }
        throw new InvalidDataException("The diagnostic font is missing a required table.");
    }

    private static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        uint sum = 0;
        for (int offset = 0; offset < bytes.Length; offset += 4)
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]));
        return sum;
    }

    private static void Put16(Span<byte> bytes, int offset, int value) =>
        BinaryPrimitives.WriteUInt16BigEndian(bytes[offset..], checked((ushort)value));

    private static void Put32(Span<byte> bytes, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32BigEndian(bytes[offset..], value);
}
