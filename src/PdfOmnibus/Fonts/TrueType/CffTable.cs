using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PdfOmnibus.Fonts.TrueType;

/// <summary>
/// The CFF table of an OpenType font with PostScript outlines, read far enough to subset it (Adobe Technical Note
/// #5176, "The Compact Font Format Specification"): its INDEXes, the Top DICT, the charset, and for CID-keyed fonts
/// the Font DICTs (FDArray) and which glyph uses which (FDSelect), with each Private DICT and its subroutines.
/// Charstrings are kept as bytes; nothing is drawn.
/// </summary>
/// <remarks>
/// <code>
/// Header          major, minor, header size, offset size
/// Name INDEX      the font's name
/// Top DICT INDEX  one DICT: where the charset, CharStrings, Private DICT (or FDArray and FDSelect) are
/// String INDEX    strings the DICTs refer to by number (SID), past the 391 standard ones
/// Global Subrs    subroutines every glyph can call
/// ...             charset, FDSelect, CharStrings INDEX, FDArray INDEX, Private DICTs and their Subrs
/// </code>
/// </remarks>
internal sealed class CffTable
{
    /// <summary>DICT operators (two-byte ones as 1200 + the second byte): those that hold offsets into the table, ROS and FontMatrix.</summary>
    internal const int CharsetOp = 15, EncodingOp = 16, CharStringsOp = 17, PrivateOp = 18, SubrsOp = 19,
        RosOp = 1230, FdArrayOp = 1236, FdSelectOp = 1237, FontMatrixOp = 1207;

    private readonly byte[] _data;

    private CffTable(byte[] data) => _data = data;

    /// <summary>The table's bytes.</summary>
    public ReadOnlySpan<byte> Data => _data;

    /// <summary>The header's size: where the Name INDEX starts.</summary>
    public int HeaderSize { get; private set; }

    /// <summary>The Name INDEX, the Top DICT INDEX, the String INDEX and the Global Subr INDEX, one after another.</summary>
    public CffIndex Names { get; private set; }

    public CffIndex TopDicts { get; private set; }

    public CffIndex Strings { get; private set; }

    public CffIndex GlobalSubrs { get; private set; }

    /// <summary>The Top DICT's entries, in order.</summary>
    public IReadOnlyList<CffDictEntry> TopDict { get; private set; } = [];

    /// <summary>The glyph programs, one per glyph.</summary>
    public CffIndex CharStrings { get; private set; }

    /// <summary>Whether the Top DICT starts with ROS: a CID-keyed font, with Font DICTs and FDSelect.</summary>
    public bool IsCidKeyed { get; private set; }

    /// <summary>For each glyph, its SID (name-keyed) or CID (CID-keyed): glyph 0 is .notdef, 0.</summary>
    public IReadOnlyList<int> GlyphNames { get; private set; } = [];

    /// <summary>Where the charset is in the table, and how long; empty for a predefined one.</summary>
    public (int Start, int Length) CharsetRange { get; private set; }

    /// <summary>For each glyph, the Font DICT it uses; all 0 for a name-keyed font.</summary>
    public IReadOnlyList<int> FontDictOfGlyph { get; private set; } = [];

    /// <summary>Where FDSelect is in the table, and how long; empty for a name-keyed font.</summary>
    public (int Start, int Length) FdSelectRange { get; private set; }

    /// <summary>
    /// The Font DICTs of a CID-keyed font (FDArray), each with its Private DICT and subroutines; a name-keyed font has
    /// one, standing for the Top DICT, with the Top DICT's Private DICT.
    /// </summary>
    public IReadOnlyList<CffFontDict> FontDicts { get; private set; } = [];

    /// <summary>The Top DICT's FontMatrix, or null for the default, 1/1000.</summary>
    public IReadOnlyList<double>? FontMatrix { get; private set; }

    /// <exception cref="FormatException">The table is damaged.</exception>
    public static CffTable Parse(ReadOnlySpan<byte> table)
    {
        var cff = new CffTable(table.ToArray());
        try
        {
            cff.Read();
        }
        catch (IndexOutOfRangeException error)
        {
            throw new FormatException("The font's CFF table is truncated or damaged.", error);
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new FormatException("The font's CFF table is truncated or damaged.", error);
        }

        return cff;
    }

    private void Read()
    {
        ReadOnlySpan<byte> data = _data;
        if (data.Length < 4 || data[0] != 1)
        {
            throw new FormatException(data.Length < 4 ? "The font's CFF table is too short." : $"CFF version {data[0]} isn't CFF 1 (CFF2 fonts aren't supported).");
        }

        HeaderSize = data[2];
        Names = CffIndex.Read(data, HeaderSize);
        TopDicts = CffIndex.Read(data, Names.End);
        Strings = CffIndex.Read(data, TopDicts.End);
        GlobalSubrs = CffIndex.Read(data, Strings.End);
        if (Names.Count != 1 || TopDicts.Count != 1)
        {
            throw new FormatException($"The font's CFF table holds {Names.Count} fonts; PdfOmnibus reads tables of one.");
        }

        TopDict = CffDictEntry.ReadAll(TopDicts.Item(data, 0));
        IsCidKeyed = Find(TopDict, RosOp) is not null; // ROS comes first, by the spec; found anywhere, to be lenient
        FontMatrix = Find(TopDict, FontMatrixOp)?.Numbers;

        CffDictEntry charStrings = Find(TopDict, CharStringsOp) ?? throw new FormatException("The font's CFF Top DICT has no CharStrings.");
        CharStrings = CffIndex.Read(data, Offset(charStrings, 0));
        int glyphs = CharStrings.Count;
        if (glyphs == 0)
        {
            throw new FormatException("The font's CFF table has no glyphs.");
        }

        ReadCharset(data, glyphs);
        if (IsCidKeyed)
        {
            ReadCidFontDicts(data, glyphs);
        }
        else
        {
            FontDictOfGlyph = new int[glyphs];
            FontDicts = [ReadFontDict(data, TopDict)];
        }
    }

    // The charset (charsets in TN #5176, 13): for each glyph after .notdef, its SID or CID; formats 0, 1 and 2, or
    // a predefined charset (0, 1, 2), which only name-keyed fonts may use.
    private void ReadCharset(ReadOnlySpan<byte> data, int glyphs)
    {
        var names = new int[glyphs];
        int offset = Find(TopDict, CharsetOp) is { } entry ? Offset(entry, 0) : 0;
        if (offset <= 2)
        {
            if (IsCidKeyed)
            {
                throw new FormatException("A CID-keyed CFF font can't use a predefined charset.");
            }

            for (int i = 1; i < glyphs; i++)
            {
                names[i] = i; // ISOAdobe and the expert charsets as far as their SIDs go; the names don't matter here
            }

            GlyphNames = names;
            return;
        }

        int at = offset + 1, glyph = 1;
        switch (data[offset])
        {
            case 0:
                for (; glyph < glyphs; glyph++, at += 2)
                {
                    names[glyph] = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
                }

                break;
            case 1 or 2:
                bool wide = data[offset] == 2;
                while (glyph < glyphs)
                {
                    int first = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
                    int left = wide ? BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]) : data[at + 2];
                    at += wide ? 4 : 3;
                    for (int i = 0; i <= left && glyph < glyphs; i++, glyph++)
                    {
                        names[glyph] = first + i;
                    }
                }

                break;
            default:
                throw new FormatException($"CFF charset format {data[offset]} doesn't exist.");
        }

        GlyphNames = names;
        CharsetRange = (offset, at - offset);
    }

    // FDArray and FDSelect (TN #5176, 19): the Font DICTs and which glyph uses which.
    private void ReadCidFontDicts(ReadOnlySpan<byte> data, int glyphs)
    {
        CffDictEntry fdArray = Find(TopDict, FdArrayOp) ?? throw new FormatException("The CID-keyed CFF font has no FDArray.");
        CffDictEntry fdSelect = Find(TopDict, FdSelectOp) ?? throw new FormatException("The CID-keyed CFF font has no FDSelect.");
        CffIndex dicts = CffIndex.Read(data, Offset(fdArray, 0));
        var fontDicts = new CffFontDict[dicts.Count];
        for (int i = 0; i < fontDicts.Length; i++)
        {
            fontDicts[i] = ReadFontDict(data, CffDictEntry.ReadAll(dicts.Item(data, i)));
        }

        FontDicts = fontDicts;

        var select = new int[glyphs];
        int start = Offset(fdSelect, 0), at = start + 1;
        switch (data[start])
        {
            case 0:
                for (int i = 0; i < glyphs; i++)
                {
                    select[i] = data[at + i];
                }

                at += glyphs;
                break;
            case 3:
                int ranges = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
                at += 2;
                for (int r = 0; r < ranges; r++, at += 3)
                {
                    int first = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
                    int next = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 3)..]); // the next range's first, or the sentinel
                    for (int glyph = first; glyph < Math.Min(next, glyphs); glyph++)
                    {
                        select[glyph] = data[at + 2];
                    }
                }

                at += 2; // the sentinel
                break;
            default:
                throw new FormatException($"CFF FDSelect format {data[start]} isn't supported.");
        }

        if (select.Any(fd => fd >= FontDicts.Count))
        {
            throw new FormatException("The CFF FDSelect names a Font DICT the FDArray doesn't have.");
        }

        FontDictOfGlyph = select;
        FdSelectRange = (start, at - start);
    }

    // A Font DICT (or the Top DICT of a name-keyed font) and its Private DICT, with the local subroutines.
    private CffFontDict ReadFontDict(ReadOnlySpan<byte> data, IReadOnlyList<CffDictEntry> dict)
    {
        if (Find(dict, PrivateOp) is not { Numbers.Count: 2 } privateEntry)
        {
            return new CffFontDict(dict, [], null);
        }

        double size = privateEntry.Numbers[0], offset = privateEntry.Numbers[1];
        if (!(size >= 0 && offset >= 0 && offset + size <= data.Length))
        {
            throw new FormatException("A CFF Private DICT lies outside the table.");
        }

        IReadOnlyList<CffDictEntry> privateDict = CffDictEntry.ReadAll(data.Slice((int)offset, (int)size));
        CffIndex? subrs = Find(privateDict, SubrsOp) is { } entry ? CffIndex.Read(data, (int)offset + Offset(entry, 0)) : null;
        return new CffFontDict(dict, privateDict, subrs, ((int)offset, (int)size));
    }

    internal static CffDictEntry? Find(IReadOnlyList<CffDictEntry> dict, int op) => dict.FirstOrDefault(e => e.Operator == op);

    private int Offset(CffDictEntry entry, int operand)
    {
        double value = operand < entry.Numbers.Count ? entry.Numbers[operand] : throw new FormatException($"The CFF DICT operator {entry.Operator} has no operand.");
        return value >= 0 && value <= _data.Length ? (int)value : throw new FormatException($"A CFF offset ({value}) lies outside the table.");
    }
}

/// <summary>A Font DICT, its Private DICT, that Private DICT's subroutines and where the Private DICT is in the table.</summary>
internal sealed record CffFontDict(IReadOnlyList<CffDictEntry> Dict, IReadOnlyList<CffDictEntry> Private, CffIndex? Subrs, (int Offset, int Size) PrivateRange = default);

/// <summary>An INDEX (TN #5176, 5): a count, offsets and the items' data, found in the table.</summary>
internal readonly record struct CffIndex(int Start, int End, int[] Offsets)
{
    public int Count => Offsets.Length == 0 ? 0 : Offsets.Length - 1;

    /// <summary>An item's bytes.</summary>
    public ReadOnlySpan<byte> Item(ReadOnlySpan<byte> data, int index) =>
        (uint)index < (uint)Count ? data[Offsets[index]..Offsets[index + 1]] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>The INDEX at <paramref name="start"/>.</summary>
    public static CffIndex Read(ReadOnlySpan<byte> data, int start)
    {
        int count = BinaryPrimitives.ReadUInt16BigEndian(data[start..]);
        if (count == 0)
        {
            return new CffIndex(start, start + 2, []);
        }

        int offSize = data[start + 2];
        if (offSize is < 1 or > 4)
        {
            throw new FormatException($"A CFF INDEX has offsets of {offSize} bytes.");
        }

        int offsets = start + 3, dataStart = offsets + ((count + 1) * offSize) - 1; // offsets count from 1
        var result = new int[count + 1];
        for (int i = 0; i <= count; i++)
        {
            long value = 0;
            for (int b = 0; b < offSize; b++)
            {
                value = (value << 8) | data[offsets + (i * offSize) + b];
            }

            long absolute = dataStart + value;
            if (value < 1 || absolute > data.Length || (i > 0 && absolute < result[i - 1]))
            {
                throw new FormatException("A CFF INDEX has an offset outside its data.");
            }

            result[i] = (int)absolute;
        }

        return new CffIndex(start, result[^1], result);
    }
}

/// <summary>A DICT entry (TN #5176, 4): its operator (two-byte ones as 1200 + the second byte), its operands as numbers and as bytes.</summary>
internal sealed record CffDictEntry(int Operator, IReadOnlyList<double> Numbers, byte[] Bytes)
{
    /// <summary>The entries of a DICT.</summary>
    public static IReadOnlyList<CffDictEntry> ReadAll(ReadOnlySpan<byte> dict)
    {
        var entries = new List<CffDictEntry>();
        var numbers = new List<double>();
        int start = 0, at = 0;
        while (at < dict.Length)
        {
            int b0 = dict[at];
            if (b0 <= 21)
            {
                int op = b0 == 12 ? 1200 + dict[at + 1] : b0;
                at += b0 == 12 ? 2 : 1;
                entries.Add(new CffDictEntry(op, [.. numbers], dict[start..at].ToArray()));
                numbers.Clear();
                start = at;
                continue;
            }

            (double value, int length) = ReadOperand(dict[at..]);
            numbers.Add(value);
            at += length;
        }

        if (numbers.Count > 0)
        {
            throw new FormatException("A CFF DICT ends with operands and no operator.");
        }

        return entries;
    }

    // A number: small integers in one byte, larger in two, 16 and 32-bit integers, reals in nibbles.
    private static (double Value, int Length) ReadOperand(ReadOnlySpan<byte> data) => data[0] switch
    {
        >= 32 and <= 246 => (data[0] - 139, 1),
        >= 247 and <= 250 => (((data[0] - 247) * 256) + data[1] + 108, 2),
        >= 251 and <= 254 => ((-(data[0] - 251) * 256) - data[1] - 108, 2),
        28 => (BinaryPrimitives.ReadInt16BigEndian(data[1..]), 3),
        29 => (BinaryPrimitives.ReadInt32BigEndian(data[1..]), 5),
        30 => ReadReal(data),
        var b => throw new FormatException($"A CFF DICT has byte {b}, which is neither an operand nor an operator."),
    };

    private static (double, int) ReadReal(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder();
        for (int at = 1; ; at++)
        {
            foreach (int nibble in new[] { data[at] >> 4, data[at] & 0x0F })
            {
                switch (nibble)
                {
                    case <= 9: text.Append((char)('0' + nibble)); break;
                    case 0xA: text.Append('.'); break;
                    case 0xB: text.Append('E'); break;
                    case 0xC: text.Append("E-"); break;
                    case 0xE: text.Append('-'); break;
                    case 0xF:
                        return (double.TryParse(text.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0, at + 1);
                }
            }
        }
    }
}
