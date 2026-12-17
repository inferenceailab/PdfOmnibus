using System.Buffers.Binary;
using System.Text;

namespace PdfOmnibus.Fonts.TrueType;

/// <summary>
/// Writes the CFF program of an .otf font for embedding (FontFile3 /CIDFontType0C, ISO 32000-1, 9.9): a CID-keyed
/// CFF whose CIDs are the font's glyph IDs, holding only the glyphs used and the subroutines they call.
/// </summary>
/// <remarks>
/// <para>A glyph's CID is its glyph ID in the font file, so the 2-byte codes in content streams, /W and the ToUnicode
/// map are glyph IDs for CFF fonts as for TrueType ones; the charset gives each glyph of the subset its CID. The
/// subroutines keep their numbers, which the charstrings call them by: those no glyph calls are left empty
/// (<see cref="CffCharStrings"/> finds them), unless the charstrings can't be followed, and then all are kept.</para>
/// <para>A name-keyed CFF is turned into a CID-keyed one with a single Font DICT, which gets the Top DICT's Private
/// DICT; a CID-keyed CFF keeps its Font DICTs. Either way the charset maps each glyph to the CID of its own number
/// and the ROS becomes Adobe-Identity-0, matching the CIDSystemInfo PdfOmnibus writes.</para>
/// <para>Readers disagree on how a Font DICT's FontMatrix combines with the Top DICT's: some multiply them, others
/// let the Font DICT's replace the Top DICT's. So, as pdf.js does before handing a font to the browser, the Top DICT
/// gets none and each Font DICT gets the product (Font DICT, then Top DICT), or none when that is the default 1/1000:
/// the arrangement every reader draws the same.</para>
/// <para>Every offset is written as a 5-byte integer, so the layout is known before any offset is.</para>
/// </remarks>
internal static class CffSubsetter
{
    private const byte Return = 11;

    // Top DICT operators left out of the subset: those it writes itself (ROS, CIDCount, the offsets), and those that
    // describe the original font (UniqueID, XUID, UIDBase), its encoding (meaningless in a CIDFont) or another font
    // (SyntheticBase).
    private static readonly HashSet<int> Rewritten =
    [
        13, 14, CffTable.CharsetOp, CffTable.EncodingOp, CffTable.CharStringsOp, CffTable.PrivateOp, 1220,
        CffTable.RosOp, 1234, 1235, CffTable.FdArrayOp, CffTable.FdSelectOp, CffTable.FontMatrixOp,
    ];

    private static readonly double[] DefaultMatrix = [0.001, 0, 0, 0.001, 0, 0];

    private const int CidCountOp = 1234;

    /// <summary>The CFF program holding <paramref name="glyphs"/> (glyph IDs) and .notdef.</summary>
    /// <exception cref="ArgumentException">The font has TrueType outlines.</exception>
    public static byte[] Subset(TrueTypeFont font, IEnumerable<int> glyphs)
    {
        CffTable cff = font.Cff ?? throw new ArgumentException("The font has TrueType outlines, not CFF.", nameof(font));
        ReadOnlySpan<byte> data = cff.Data;
        int[] kept = [.. new SortedSet<int>(glyphs) { 0 }];
        ArgumentOutOfRangeException.ThrowIfNegative(kept[0], nameof(glyphs));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(kept[^1], cff.CharStrings.Count, nameof(glyphs));
        CffCharStrings.Use? use = CffCharStrings.Find(cff, kept);
        if (use is { Seac: true })
        {
            // An accented glyph made of two others found through the standard encoding: keep every glyph.
            kept = [.. Enumerable.Range(0, cff.CharStrings.Count)];
        }

        // Strings: the font's own, plus Adobe and Identity for the ROS if it doesn't have them.
        var strings = new List<byte[]>();
        for (int i = 0; i < cff.Strings.Count; i++)
        {
            strings.Add(cff.Strings.Item(data, i).ToArray());
        }

        int adobe = StringId(strings, "Adobe"), identity = StringId(strings, "Identity");

        // The Font DICTs, each with its Private DICT and that one's subroutines.
        var fontDicts = new List<(byte[] Dict, byte[] Private, byte[] Subrs)>();
        for (int f = 0; f < cff.FontDicts.Count; f++)
        {
            CffFontDict fd = cff.FontDicts[f];
            byte[] subrs = fd.Subrs is { } index ? Subroutines(data, index, use?.Local[f]) : [];
            byte[] privateDict = PrivateDict(fd.Private, subrs.Length > 0);
            List<byte> dict = [];
            if (cff.IsCidKeyed)
            {
                foreach (CffDictEntry entry in fd.Dict.Where(e => e.Operator is not (CffTable.PrivateOp or CffTable.FontMatrixOp)))
                {
                    dict.AddRange(entry.Bytes);
                }
            }
            else
            {
                dict.AddRange(Operator(1238, Number(StringId(strings, FontDictName(cff, data))))); // FontName
            }

            if (Matrix(cff.FontMatrix, cff.IsCidKeyed ? CffTable.Find(fd.Dict, CffTable.FontMatrixOp)?.Numbers : null) is { } matrix)
            {
                dict.AddRange(Operator(CffTable.FontMatrixOp, [.. matrix.SelectMany(Real)]));
            }

            fontDicts.Add(([.. dict, .. new byte[11]], privateDict, subrs)); // 11: the Private operator, written later
        }

        byte[] charset = Charset(kept);
        byte[] fdSelect = FdSelect([.. kept.Select(glyph => cff.FontDictOfGlyph[glyph])]);
        var programs = new byte[kept.Length][];
        for (int i = 0; i < kept.Length; i++)
        {
            programs[i] = cff.CharStrings.Item(data, kept[i]).ToArray();
        }

        byte[] charStrings = Index(programs);

        // The Top DICT: ROS first, in short numbers (veraPDF looks for ROS reading only those), the font's other
        // entries, then CIDCount and the offsets, at fixed sizes.
        List<byte> topEntries = [.. Operator(CffTable.RosOp, [.. Number(adobe), .. Number(identity), .. Number(0)])];
        foreach (CffDictEntry entry in cff.TopDict.Where(e => !Rewritten.Contains(e.Operator)))
        {
            topEntries.AddRange(entry.Bytes);
        }

        topEntries.AddRange(Operator(CidCountOp, Number(kept[^1] + 1)));
        int topSize = topEntries.Count + (4 * 6) + 2; // charset, FDSelect, CharStrings, FDArray: 5 + 1 or 2 bytes each

        byte[] header = [1, 0, 4, 4];
        byte[] names = data[cff.Names.Start..cff.Names.End].ToArray();
        byte[] stringIndex = Index(strings);
        byte[] globalSubrs = Subroutines(data, cff.GlobalSubrs, use?.Global);
        int topIndexSize = IndexSize(1, topSize);

        int at = header.Length + names.Length + topIndexSize + stringIndex.Length + globalSubrs.Length;
        int charsetAt = at, fdSelectAt = charsetAt + charset.Length, charStringsAt = fdSelectAt + fdSelect.Length;
        int fdArrayAt = charStringsAt + charStrings.Length;
        int fdArraySize = IndexSize(fontDicts.Count, fontDicts.Sum(fd => fd.Dict.Length));
        int privateAt = fdArrayAt + fdArraySize;

        // The Font DICTs' Private operators, now that the Private DICTs' places are known.
        var fdItems = new List<byte[]>();
        foreach (var (dict, privateDict, subrs) in fontDicts)
        {
            byte[] item = dict;
            Operator(CffTable.PrivateOp, [.. Integer(privateDict.Length), .. Integer(privateAt)]).CopyTo(item, item.Length - 11);
            fdItems.Add(item);
            privateAt += privateDict.Length + subrs.Length;
        }

        topEntries.AddRange(Operator(CffTable.CharsetOp, Integer(charsetAt)));
        topEntries.AddRange(Operator(CffTable.FdSelectOp, Integer(fdSelectAt)));
        topEntries.AddRange(Operator(CffTable.CharStringsOp, Integer(charStringsAt)));
        topEntries.AddRange(Operator(CffTable.FdArrayOp, Integer(fdArrayAt)));

        var output = new List<byte>(privateAt);
        output.AddRange(header);
        output.AddRange(names);
        output.AddRange(Index([[.. topEntries]]));
        output.AddRange(stringIndex);
        output.AddRange(globalSubrs);
        output.AddRange(charset);
        output.AddRange(fdSelect);
        output.AddRange(charStrings);
        output.AddRange(Index(fdItems));
        foreach (var (_, privateDict, subrs) in fontDicts)
        {
            output.AddRange(privateDict);
            output.AddRange(subrs);
        }

        return [.. output];
    }

    // A Font DICT's FontMatrix with the Top DICT's folded in; null when that is the default.
    private static double[]? Matrix(IReadOnlyList<double>? top, IReadOnlyList<double>? fontDict)
    {
        if (top is { Count: < 6 } || fontDict is { Count: < 6 })
        {
            throw new FormatException("A CFF FontMatrix has fewer than 6 numbers.");
        }

        double[]? matrix = (top, fontDict) switch
        {
            (null, null) => null,
            (null, { } f) => [.. f.Take(6)],
            ({ } m, null) => [.. m.Take(6)],
            ({ } m, { } f) =>
            [
                (f[0] * m[0]) + (f[1] * m[2]), (f[0] * m[1]) + (f[1] * m[3]),
                (f[2] * m[0]) + (f[3] * m[2]), (f[2] * m[1]) + (f[3] * m[3]),
                (f[4] * m[0]) + (f[5] * m[2]) + m[4], (f[4] * m[1]) + (f[5] * m[3]) + m[5],
            ],
        };
        return matrix is null || matrix.SequenceEqual(DefaultMatrix) ? null : matrix;
    }

    // The Private DICT's entries, with Subrs (when there are subroutines) pointing just past the DICT.
    private static byte[] PrivateDict(IReadOnlyList<CffDictEntry> entries, bool hasSubrs)
    {
        List<byte> dict = [];
        foreach (CffDictEntry entry in entries.Where(e => e.Operator != CffTable.SubrsOp))
        {
            dict.AddRange(entry.Bytes);
        }

        if (hasSubrs)
        {
            dict.AddRange(Operator(CffTable.SubrsOp, Integer(dict.Count + 6))); // relative to the DICT: just past it
        }

        return [.. dict];
    }

    // The name of a name-keyed font's single Font DICT: the font's name with a suffix, as Adobe's tools name them.
    private static string FontDictName(CffTable cff, ReadOnlySpan<byte> data) =>
        Encoding.ASCII.GetString(cff.Names.Item(data, 0)) + "-CID";

    // A subroutine INDEX with the same count, so numbers stay; those not called are a bare return. All kept without
    // a list of the called ones.
    private static byte[] Subroutines(ReadOnlySpan<byte> data, CffIndex subrs, bool[]? called)
    {
        if (called is null)
        {
            return data[subrs.Start..subrs.End].ToArray();
        }

        var items = new byte[subrs.Count][];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = called[i] ? subrs.Item(data, i).ToArray() : [Return];
        }

        return Index(items);
    }

    // Charset format 2 (TN #5176, 13): the CIDs of glyphs 1 onwards, in ranges of consecutive CIDs.
    private static byte[] Charset(int[] cids)
    {
        var charset = new List<byte> { 2 };
        for (int i = 1; i < cids.Length;)
        {
            int first = i;
            while (i + 1 < cids.Length && cids[i + 1] == cids[i] + 1)
            {
                i++;
            }

            charset.AddRange([(byte)(cids[first] >> 8), (byte)cids[first], (byte)((i - first) >> 8), (byte)(i - first)]);
            i++;
        }

        return [.. charset];
    }

    // FDSelect format 3: a range for each run of glyphs with the same Font DICT, then the sentinel.
    private static byte[] FdSelect(int[] fontDictOfGlyph)
    {
        int count = fontDictOfGlyph.Length;
        var ranges = new List<(int First, int FontDict)>();
        for (int glyph = 0; glyph < count; glyph++)
        {
            if (ranges.Count == 0 || ranges[^1].FontDict != fontDictOfGlyph[glyph])
            {
                ranges.Add((glyph, fontDictOfGlyph[glyph]));
            }
        }

        var select = new byte[3 + (ranges.Count * 3) + 2];
        select[0] = 3;
        BinaryPrimitives.WriteUInt16BigEndian(select.AsSpan(1), (ushort)ranges.Count);
        for (int i = 0; i < ranges.Count; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(select.AsSpan(3 + (i * 3)), (ushort)ranges[i].First);
            select[5 + (i * 3)] = (byte)ranges[i].FontDict;
        }

        BinaryPrimitives.WriteUInt16BigEndian(select.AsSpan(select.Length - 2), (ushort)count);
        return select;
    }

    // A string's ID: the 391 standard strings come first, then the String INDEX; added to it when it isn't there.
    private static int StringId(List<byte[]> strings, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        int index = strings.FindIndex(s => s.AsSpan().SequenceEqual(bytes));
        if (index < 0)
        {
            strings.Add(bytes);
            index = strings.Count - 1;
        }

        return 391 + index;
    }

    // An INDEX (TN #5176, 5): count, offset size, offsets from 1, data.
    private static byte[] Index(IEnumerable<byte[]> items)
    {
        byte[][] list = [.. items];
        if (list.Length == 0)
        {
            return [0, 0];
        }

        int dataSize = list.Sum(item => item.Length);
        int offSize = OffsetSize(dataSize + 1);
        var index = new byte[IndexSize(list.Length, dataSize)];
        BinaryPrimitives.WriteUInt16BigEndian(index, (ushort)list.Length);
        index[2] = (byte)offSize;
        int offsets = 3, at = 3 + ((list.Length + 1) * offSize), offset = 1;
        for (int i = 0; i <= list.Length; i++)
        {
            for (int b = 0; b < offSize; b++)
            {
                index[offsets + (i * offSize) + b] = (byte)(offset >> (8 * (offSize - 1 - b)));
            }

            if (i < list.Length)
            {
                list[i].CopyTo(index, at);
                at += list[i].Length;
                offset += list[i].Length;
            }
        }

        return index;
    }

    private static int IndexSize(int count, int dataSize) => count == 0 ? 2 : 3 + ((count + 1) * OffsetSize(dataSize + 1)) + dataSize;

    private static int OffsetSize(int largest) => largest < 0x100 ? 1 : largest < 0x10000 ? 2 : largest < 0x1000000 ? 3 : 4;

    // A DICT integer in its shortest form (TN #5176, Table 3), for numbers that aren't offsets.
    private static byte[] Number(int value) => value switch
    {
        >= -107 and <= 107 => [(byte)(value + 139)],
        >= 108 and <= 1131 => [(byte)(((value - 108) >> 8) + 247), (byte)(value - 108)],
        >= -1131 and <= -108 => [(byte)(((-value - 108) >> 8) + 251), (byte)(-value - 108)],
        >= short.MinValue and <= short.MaxValue => [28, (byte)(value >> 8), (byte)value],
        _ => Integer(value),
    };

    // A DICT number as a 5-byte integer (operator 29), the same size whatever its value: for offsets.
    private static byte[] Integer(int value)
    {
        var number = new byte[5];
        number[0] = 29;
        BinaryPrimitives.WriteInt32BigEndian(number.AsSpan(1), value);
        return number;
    }

    // A DICT real number (TN #5176, Table 5): 30, then the shortest round-trip text of the number in nibbles, then 0xF.
    private static byte[] Real(double value)
    {
        string text = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture).Replace("E+", "E", StringComparison.Ordinal);
        var nibbles = new List<int>();
        for (int i = 0; i < text.Length; i++)
        {
            nibbles.Add(text[i] switch
            {
                >= '0' and <= '9' => text[i] - '0',
                '.' => 0xA,
                'E' when i + 1 < text.Length && text[i + 1] == '-' => 0xC,
                'E' => 0xB,
                '-' => 0xE,
                var c => throw new InvalidOperationException($"'{c}' in a number."),
            });
            if (nibbles[^1] == 0xC)
            {
                i++; // the minus is part of E-
            }
        }

        nibbles.Add(0xF);
        if (nibbles.Count % 2 == 1)
        {
            nibbles.Add(0xF);
        }

        var bytes = new byte[1 + (nibbles.Count / 2)];
        bytes[0] = 30;
        for (int i = 0; i < nibbles.Count; i += 2)
        {
            bytes[1 + (i / 2)] = (byte)((nibbles[i] << 4) | nibbles[i + 1]);
        }

        return bytes;
    }

    // Operands then the operator: one byte, or 12 and a second byte for operators from 1200.
    private static byte[] Operator(int op, byte[] operands) =>
        op >= 1200 ? [.. operands, 12, (byte)(op - 1200)] : [.. operands, (byte)op];
}
