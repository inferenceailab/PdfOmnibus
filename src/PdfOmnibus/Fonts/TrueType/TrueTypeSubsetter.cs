using System.Buffers.Binary;
using System.Text;

namespace PdfOmnibus.Fonts.TrueType;

/// <summary>
/// Builds a smaller TrueType font holding only the glyphs a document uses, for embedding
/// (ISO 32000-1, 9.9; OpenType spec). A full font like Noto Sans is over 600 KB; the subset for a
/// page of text is a few KB.
/// </summary>
/// <remarks>
/// <para>
/// <b>Glyph IDs are kept.</b> Unused glyphs stay in the font with empty outlines, and the glyph count
/// is cut to the highest glyph used. That way composite glyphs (like Á, built from A and an accent)
/// still point at the right components without rewriting them, and PDF content can use the font's
/// own glyph IDs as character codes (Identity-H).
/// </para>
/// <para>Tables in the subset:</para>
/// <list type="bullet">
/// <item>rebuilt: glyf, loca (long offsets), hmtx, hhea, maxp, head (checksum, loca format), post (version 3, no glyph names), cmap (only kept glyphs)</item>
/// <item>copied unchanged: cvt, fpgm and prep (hinting), OS/2, name, gasp</item>
/// <item>dropped: everything else, such as GSUB, GPOS, GDEF and kern (PdfOmnibus positions glyphs itself) and hdmx, LTSH, VDMX (tied to the old glyph count)</item>
/// </list>
/// <para>When the glyphs asked for draw nothing, a space say, .notdef has no outline either, and the hinting isn't copied:
/// there is nothing to hint, and it can be most of the file.</para>
/// </remarks>
internal static class TrueTypeSubsetter
{
    private static readonly string[] CopiedTables = ["OS/2", "name"];
    private static readonly string[] HintingTables = ["cvt ", "fpgm", "prep", "gasp"];

    /// <summary>
    /// A font file with the given glyphs, plus .notdef and every component of a composite glyph.
    /// </summary>
    public static byte[] Subset(TrueTypeFont font, IEnumerable<int> glyphIds)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(glyphIds);
        int[] requested = [.. glyphIds];
        SortedSet<int> kept = Closure(font, requested);
        bool draws = requested.Any(glyph => !font.GetGlyphData(glyph).IsEmpty);
        int glyphCount = kept.Max + 1;

        try
        {
            var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            (tables["glyf"], tables["loca"]) = BuildGlyfAndLoca(font, draws ? kept : [], glyphCount);
            tables["hmtx"] = BuildHmtx(font, glyphCount);
            tables["hhea"] = Patch(font.GetTable("hhea"), table => BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(34), (ushort)glyphCount));
            tables["maxp"] = Patch(font.GetTable("maxp"), table => BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(4), (ushort)glyphCount));
            tables["head"] = Patch(font.GetTable("head"), table =>
            {
                BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8), 0); // checkSumAdjustment, set once the file is complete
                BinaryPrimitives.WriteInt16BigEndian(table.AsSpan(50), 1); // indexToLocFormat: long offsets
            });
            tables["post"] = BuildPost(font.GetTable("post"));
            tables["cmap"] = BuildCmap(font.CharacterToGlyph.Where(m => kept.Contains(m.Value)).OrderBy(m => m.Key).ToList());
            foreach (string tag in CopiedTables.Concat(draws ? HintingTables : []).Where(tag => !font.GetTable(tag).IsEmpty))
            {
                tables[tag] = font.GetTable(tag).ToArray();
            }

            return Assemble(tables);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new FormatException("The font is damaged: a table is too short to subset.", error);
        }
    }

    /// <summary>The requested glyphs plus .notdef and, recursively, every composite glyph's components.</summary>
    internal static SortedSet<int> Closure(TrueTypeFont font, IEnumerable<int> glyphIds)
    {
        var kept = new SortedSet<int>();
        var pending = new Stack<int>(glyphIds.Prepend(0)); // .notdef is always kept
        while (pending.TryPop(out int glyph))
        {
            if (glyph < 0 || glyph >= font.GlyphCount)
            {
                throw new ArgumentOutOfRangeException(nameof(glyphIds), glyph, $"The font has glyphs 0 to {font.GlyphCount - 1}.");
            }

            // Already kept: skip, which also stops a damaged font with cyclic components.
            if (kept.Add(glyph))
            {
                foreach (int component in Components(font.GetGlyphData(glyph)))
                {
                    pending.Push(component);
                }
            }
        }

        return kept;
    }

    /// <summary>
    /// The glyph IDs a composite glyph is built from ("glyf" table, composite glyph description).
    /// A simple glyph (numberOfContours ≥ 0) has none.
    /// </summary>
    internal static List<int> Components(ReadOnlySpan<byte> glyph)
    {
        var components = new List<int>();
        if (glyph.Length < 10 || BinaryPrimitives.ReadInt16BigEndian(glyph) >= 0)
        {
            return components;
        }

        int offset = 10; // after numberOfContours and the bounding box
        while (true)
        {
            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(glyph[offset..]);
            components.Add(BinaryPrimitives.ReadUInt16BigEndian(glyph[(offset + 2)..]));
            offset += 4;
            offset += (flags & 0x0001) != 0 ? 4 : 2; // ARG_1_AND_2_ARE_WORDS: two 16-bit or two 8-bit arguments
            if ((flags & 0x0008) != 0)
            {
                offset += 2; // WE_HAVE_A_SCALE
            }
            else if ((flags & 0x0040) != 0)
            {
                offset += 4; // WE_HAVE_AN_X_AND_Y_SCALE
            }
            else if ((flags & 0x0080) != 0)
            {
                offset += 8; // WE_HAVE_A_TWO_BY_TWO
            }

            if ((flags & 0x0020) == 0)
            {
                return components; // no MORE_COMPONENTS
            }
        }
    }

    // Kept glyphs keep their bytes; the rest get no bytes at all (two equal loca offsets).
    private static (byte[] Glyf, byte[] Loca) BuildGlyfAndLoca(TrueTypeFont font, SortedSet<int> kept, int glyphCount)
    {
        using var glyf = new MemoryStream();
        var loca = new byte[(glyphCount + 1) * 4];
        for (int glyph = 0; glyph < glyphCount; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)glyf.Length);
            if (kept.Contains(glyph))
            {
                glyf.Write(font.GetGlyphData(glyph));
                glyf.Write(new byte[(4 - (int)(glyf.Length % 4)) % 4]); // keep glyphs 4-byte aligned
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyphCount * 4), (uint)glyf.Length);
        return (glyf.ToArray(), loca);
    }

    // One (advance, left side bearing) pair per glyph; hhea's numberOfHMetrics says so.
    private static byte[] BuildHmtx(TrueTypeFont font, int glyphCount)
    {
        var hmtx = new byte[glyphCount * 4];
        for (int glyph = 0; glyph < glyphCount; glyph++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(glyph * 4), (ushort)font.GetAdvanceWidth(glyph));
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((glyph * 4) + 2), (short)font.GetLeftSideBearing(glyph));
        }

        return hmtx;
    }

    // Version 3: the 32-byte header without glyph names, which would have to match the old glyph count.
    private static byte[] BuildPost(ReadOnlySpan<byte> original)
    {
        var post = new byte[32];
        original[..Math.Min(32, original.Length)].CopyTo(post);
        BinaryPrimitives.WriteUInt32BigEndian(post, 0x00030000);
        return post;
    }

    // A (3, 1) format 4 subtable for the BMP, and a (3, 10) format 12 one when characters beyond it are kept.
    private static byte[] BuildCmap(List<KeyValuePair<int, int>> mappings)
    {
        byte[] format4 = BuildFormat4([.. mappings.Where(m => m.Key < 0xFFFF)]);
        byte[]? format12 = mappings.Any(m => m.Key > 0xFFFF) ? BuildFormat12(mappings) : null;

        int records = format12 is null ? 1 : 2;
        using var cmap = new MemoryStream();
        WriteU16(cmap, 0);
        WriteU16(cmap, records);
        int offset = 4 + (records * 8);
        WriteU16(cmap, 3);
        WriteU16(cmap, 1);
        WriteU32(cmap, (uint)offset);
        if (format12 is not null)
        {
            WriteU16(cmap, 3);
            WriteU16(cmap, 10);
            WriteU32(cmap, (uint)(offset + format4.Length));
        }

        cmap.Write(format4);
        cmap.Write(format12);
        return cmap.ToArray();
    }

    // Segments of consecutive code points whose glyphs are also consecutive, so one idDelta maps each.
    private static byte[] BuildFormat4(List<KeyValuePair<int, int>> mappings)
    {
        var segments = new List<(int Start, int End, int Delta)>();
        foreach (var (codePoint, glyph) in mappings)
        {
            if (segments.Count > 0 && segments[^1].End == codePoint - 1 && segments[^1].Delta == glyph - codePoint)
            {
                segments[^1] = segments[^1] with { End = codePoint };
            }
            else
            {
                segments.Add((codePoint, codePoint, glyph - codePoint));
            }
        }

        segments.Add((0xFFFF, 0xFFFF, 1)); // the required last segment, mapping to glyph 0
        int count = segments.Count;
        int entrySelector = (int)Math.Log2(count);
        int searchRange = 2 * (1 << entrySelector);

        using var table = new MemoryStream();
        WriteU16(table, 4);
        WriteU16(table, 16 + (count * 8));
        WriteU16(table, 0); // language
        WriteU16(table, count * 2);
        WriteU16(table, searchRange);
        WriteU16(table, entrySelector);
        WriteU16(table, (count * 2) - searchRange);
        segments.ForEach(s => WriteU16(table, s.End));
        WriteU16(table, 0); // reservedPad
        segments.ForEach(s => WriteU16(table, s.Start));
        segments.ForEach(s => WriteU16(table, s.Delta & 0xFFFF));
        segments.ForEach(_ => WriteU16(table, 0)); // idRangeOffset: every segment uses its delta
        if (table.Length > ushort.MaxValue)
        {
            throw new NotSupportedException("Too many characters for one format 4 cmap subtable.");
        }

        return table.ToArray();
    }

    private static byte[] BuildFormat12(List<KeyValuePair<int, int>> mappings)
    {
        var groups = new List<(int Start, int End, int Glyph)>();
        foreach (var (codePoint, glyph) in mappings)
        {
            if (groups.Count > 0 && groups[^1].End == codePoint - 1 && groups[^1].Glyph + (codePoint - groups[^1].Start) == glyph)
            {
                groups[^1] = groups[^1] with { End = codePoint };
            }
            else
            {
                groups.Add((codePoint, codePoint, glyph));
            }
        }

        using var table = new MemoryStream();
        WriteU16(table, 12);
        WriteU16(table, 0);
        WriteU32(table, (uint)(16 + (groups.Count * 12)));
        WriteU32(table, 0); // language
        WriteU32(table, (uint)groups.Count);
        foreach (var (start, end, glyph) in groups)
        {
            WriteU32(table, (uint)start);
            WriteU32(table, (uint)end);
            WriteU32(table, (uint)glyph);
        }

        return table.ToArray();
    }

    /// <summary>
    /// The table directory and the tables, each 4-byte aligned, with checksums. The head table's
    /// checkSumAdjustment makes the whole file sum to 0xB1B0AFBA.
    /// </summary>
    private static byte[] Assemble(SortedDictionary<string, byte[]> tables)
    {
        int count = tables.Count;
        int entrySelector = (int)Math.Log2(count);
        int searchRange = (1 << entrySelector) * 16;

        using var file = new MemoryStream();
        WriteU32(file, 0x00010000);
        WriteU16(file, count);
        WriteU16(file, searchRange);
        WriteU16(file, entrySelector);
        WriteU16(file, (count * 16) - searchRange);

        int offset = 12 + (count * 16);
        int headOffset = 0;
        foreach (var (tag, data) in tables) // sorted by tag, as the spec requires
        {
            file.Write(Encoding.ASCII.GetBytes(tag));
            WriteU32(file, Checksum(data));
            WriteU32(file, (uint)offset);
            WriteU32(file, (uint)data.Length);
            if (tag == "head")
            {
                headOffset = offset;
            }

            offset += (data.Length + 3) & ~3;
        }

        foreach (byte[] data in tables.Values)
        {
            file.Write(data);
            file.Write(new byte[((data.Length + 3) & ~3) - data.Length]);
        }

        byte[] font = file.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headOffset + 8), unchecked(0xB1B0AFBA - Checksum(font)));
        return font;
    }

    /// <summary>The sum of the data as big-endian 32-bit words, zero-padded to a multiple of 4.</summary>
    internal static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        Span<byte> word = stackalloc byte[4];
        for (int i = 0; i < data.Length; i += 4)
        {
            word.Clear(); // the last word may be partial: zero-padded
            data[i..Math.Min(i + 4, data.Length)].CopyTo(word);
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(word));
        }

        return sum;
    }

    private static byte[] Patch(ReadOnlySpan<byte> original, Action<byte[]> change)
    {
        byte[] table = original.ToArray();
        change(table);
        return table;
    }

    private static void WriteU16(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)value);
        stream.Write(buffer);
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }
}
