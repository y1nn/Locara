using System.Buffers.Binary;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class DiagnosticFontTests
{
    [Theory]
    [InlineData(1, "001")]
    [InlineData(507, "507")]
    [InlineData(999, "999")]
    public void MarkerUsesDigitGlyphsAndPreservesOtherMappings(int slot, string digits)
    {
        byte[] original = LoadAmiriBold();
        byte[] snapshot = (byte[])original.Clone();
        byte[] marked = DiagnosticFont.Mark(original, slot);
        Assert.Equal(snapshot, original);
        var originalCmap = Table(original, "cmap"u8);
        var markedCmap = Table(marked, "cmap"u8);
        for (int code = 0; code <= ushort.MaxValue; code++)
        {
            int markerIndex = DiagnosticFont.Marker.IndexOf((char)code);
            int expected = ArabicFontMetrics.Glyph(originalCmap, markerIndex < 0 ? code : digits[markerIndex]);
            Assert.Equal(expected, ArabicFontMetrics.Glyph(markedCmap, code));
        }

        Assert.Equal(0xB1B0AFBAu, Checksum(marked));
        int cmapRecord = FindRecord(marked, "cmap"u8);
        int cmapOffset = ArabicFontMetrics.U32(marked, cmapRecord + 8);
        int roundedCmapLength = (markedCmap.Length + 3) & ~3;
        Assert.Equal(BinaryPrimitives.ReadUInt32BigEndian(marked.AsSpan(cmapRecord + 4)),
            Checksum(marked.AsSpan(cmapOffset, roundedCmapLength)));
        Assert.True(Table(original, "glyf"u8).SequenceEqual(Table(marked, "glyf"u8)));
        Assert.Equal(ArabicFontMetrics.Inspect(original), ArabicFontMetrics.Inspect(marked));
    }

    [Fact]
    public void RejectsUnsupportedFontAndSlots()
    {
        byte[] font = LoadAmiriBold();
        Assert.Throws<ArgumentOutOfRangeException>(() => DiagnosticFont.Mark(font, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiagnosticFont.Mark(font, 1000));
        Assert.Throws<InvalidDataException>(() => DiagnosticFont.Mark([1, 2, 3], 1));
    }

    [Fact]
    public void InspectsBundledTrueTypeAndRejectsBrokenTables()
    {
        byte[] font = LoadAmiriBold();
        var metrics = Assert.IsType<ArabicFontMetrics>(ArabicFontMetrics.Inspect(font));
        Assert.InRange(metrics.PresentationForms, 100, 144);
        Assert.True(metrics.Tatweel);
        Assert.InRange(Assert.IsType<int>(metrics.InheritedAdvances), 1, metrics.PresentationForms);
        Assert.Null(ArabicFontMetrics.Inspect(font.AsSpan(0, 7)));

        int locaRecord = FindRecord(font, "loca"u8);
        BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(locaRecord + 12), 2);
        Assert.Null(ArabicFontMetrics.Inspect(font));
    }

    private static byte[] LoadAmiriBold() =>
        ArabicFontCatalog.LoadBytes(ArabicFontCatalog.BuiltInFonts.Single(f => f.Id == DiagnosticFont.FontId));

    private static ReadOnlySpan<byte> Table(byte[] font, ReadOnlySpan<byte> name)
    {
        int record = FindRecord(font, name);
        return font.AsSpan(ArabicFontMetrics.U32(font, record + 8), ArabicFontMetrics.U32(font, record + 12));
    }

    private static int FindRecord(byte[] font, ReadOnlySpan<byte> name)
    {
        int count = ArabicFontMetrics.U16(font, 4);
        for (int index = 0; index < count; index++)
        {
            int record = 12 + index * 16;
            if (font.AsSpan(record, 4).SequenceEqual(name)) return record;
        }
        throw new InvalidDataException("A test font table is missing.");
    }

    private static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        uint result = 0;
        for (int offset = 0; offset < bytes.Length; offset += 4)
            result = unchecked(result + BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]));
        return result;
    }
}
