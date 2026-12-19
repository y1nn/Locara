using System.Buffers.Binary;

namespace Locara.Core;

/// <summary>Counts mapped code points, not table ranges. Never modifies the supplied font.</summary>
public sealed record ArabicFontMetrics(int PresentationForms, bool Tatweel, int? InheritedAdvances)
{
    internal static int U16(ReadOnlySpan<byte> b, int i) => BinaryPrimitives.ReadUInt16BigEndian(b[i..]);
    internal static int U32(ReadOnlySpan<byte> b, int i) => checked((int)BinaryPrimitives.ReadUInt32BigEndian(b[i..]));
    private static ReadOnlySpan<byte> Table(ReadOnlySpan<byte> b, ReadOnlySpan<byte> name)
    {
        int count = U16(b, 4);
        for (int i = 0; i < count; i++)
        {
            int p = 12 + i * 16;
            if (b.Slice(p, 4).SequenceEqual(name)) return b.Slice(U32(b, p + 8), U32(b, p + 12));
        }
        return default;
    }

    internal static int Glyph(ReadOnlySpan<byte> cmap, int code)
    {
        int count = U16(cmap, 2);
        if (count > 128) throw new InvalidDataException();
        for (int i = 0; i < count; i++)
        {
            int p = 4 + 8 * i;
            int platform = U16(cmap, p);
            if (platform != 0 && !(platform == 3 && U16(cmap, p + 2) is 1 or 10)) continue;
            var t = cmap[U32(cmap, p + 4)..];
            int format = U16(t, 0);
            if (format is not (4 or 12)) continue;
            t = t[..(format == 4 ? U16(t, 2) : U32(t, 4))];
            int n = format == 4 ? U16(t, 6) / 2 : U32(t, 12);
            if (t.Length < 16 || n > (t.Length - 16) / (format == 4 ? 8 : 12)) throw new InvalidDataException();
            int lo = 0, hi = n;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                int end = format == 4 ? U16(t, 14 + 2 * mid) : U32(t, 20 + 12 * mid);
                if (end < code) lo = mid + 1; else hi = mid;
            }
            if (lo == n) continue;
            int glyph;
            if (format == 12)
            {
                int start = U32(t, 16 + 12 * lo);
                if (code < start) continue;
                glyph = checked(U32(t, 24 + 12 * lo) + (code - start));
            }
            else
            {
                int start = U16(t, 16 + 2 * (n + lo));
                if (code < start) continue;
                int delta = U16(t, 16 + 2 * (2 * n + lo));
                int pos = 16 + 2 * (3 * n + lo);
                int distance = U16(t, pos);
                int raw = distance == 0 ? code : U16(t, pos + distance + 2 * (code - start));
                glyph = raw == 0 ? 0 : (raw + delta) & 65535;
            }
            if (glyph != 0) return glyph;
        }
        return 0;
    }

    private static bool Inherits(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || U16(data, 0) != 65535) return false;
        int pos = 10, flags;
        bool inherited = false;
        do
        {
            flags = U16(data, pos);
            inherited |= (flags & 0x0200) != 0;
            pos += 4 + ((flags & 1) != 0 ? 4 : 2);
            pos += (flags & 8) != 0 ? 2 : (flags & 64) != 0 ? 4 : (flags & 128) != 0 ? 8 : 0;
        } while ((flags & 32) != 0);
        if (pos > data.Length) throw new InvalidDataException();
        return inherited;
    }

    public static ArabicFontMetrics? Inspect(ReadOnlySpan<byte> bytes)
    {
        try
        {
            int signature = U32(bytes, 0);
            if (signature is not (0x00010000 or 0x4F54544F or 0x74727565)) return null;
            if (bytes.Length < 12 + U16(bytes, 4) * 16) return null;
            var cmap = Table(bytes, "cmap"u8);
            var loca = Table(bytes, "loca"u8);
            var glyf = Table(bytes, "glyf"u8);
            var head = Table(bytes, "head"u8);
            int glyphCount = U16(Table(bytes, "maxp"u8), 4);
            bool canInspect = !loca.IsEmpty || !glyf.IsEmpty;
            if (canInspect && (head.Length < 52 || U16(head, 50) > 1 || glyf.IsEmpty)) return null;
            bool wide = canInspect && U16(head, 50) == 1;
            if (canInspect && loca.Length < (glyphCount + 1) * (wide ? 4 : 2)) return null;
            int count = 0, inherited = 0;
            for (int c = 0xFE70; c <= 0xFEFF; c++)
            {
                int g = Glyph(cmap, c);
                if (g == 0 || g >= glyphCount) continue;
                count++;
                if (!canInspect) continue;
                int start = wide ? U32(loca, 4 * g) : U16(loca, 2 * g) * 2;
                int end = wide ? U32(loca, 4 * g + 4) : U16(loca, 2 * g + 2) * 2;
                if (Inherits(glyf[start..end])) inherited++;
            }
            int tatweel = Glyph(cmap, 0x640);
            return new(count, tatweel > 0 && tatweel < glyphCount, canInspect ? inherited : null);
        }
        catch (Exception e) when (e is ArgumentException or OverflowException or InvalidDataException) { return null; }
    }
}
