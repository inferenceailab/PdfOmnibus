namespace PdfOmnibus.Images.Jbig2;

/// <summary>
/// The arithmetic integer decoding procedures of JBIG2 (ITU-T T.88, Annex A.2 and A.3), each with its own 512 contexts
/// (IADH, IADW, IAEX, IAAI, IADT, IAFS, IADS, IAIT, IARI, IARDW, IARDH, IARDX, IARDY), and IAID's 2^SBSYMCODELEN; with
/// the generic and refinement contexts of the bitmaps a segment codes, so that a symbol dictionary and the text region
/// decoding its aggregate symbols share them, as 6.5.8.2 says.
/// </summary>
internal sealed class Jbig2Contexts(MqDecoder? decoder)
{
    private readonly Dictionary<string, byte[]> _contexts = [];
    private MqDecoder? _decoder = decoder;

    /// <summary>The decoder; a new one for each refinement of a Huffman-coded segment (6.4.11, 6.5.8.2.2), which
    /// shares the segment's refinement contexts.</summary>
    public MqDecoder Decoder
    {
        get => _decoder ?? throw new InvalidOperationException("No arithmetic decoder yet.");
        set => _decoder = value;
    }

    /// <summary>Copies of the generic and refinement contexts, for a symbol dictionary that retains them (7.4.2.1.1).</summary>
    public Dictionary<string, byte[]> Bitmaps() =>
        _contexts.Where(entry => entry.Key.StartsWith("GB", StringComparison.Ordinal) || entry.Key.StartsWith("GR", StringComparison.Ordinal))
            .ToDictionary(entry => entry.Key, entry => (byte[])entry.Value.Clone());

    /// <summary>Starts from contexts a symbol dictionary retained.</summary>
    public void Use(Dictionary<string, byte[]> retained)
    {
        foreach (var (name, contexts) in retained)
        {
            _contexts[name] = (byte[])contexts.Clone();
        }
    }

    /// <summary>The contexts of a procedure or a bitmap coding, made the first time they're needed.</summary>
    public byte[] Get(string name, int size)
    {
        if (!_contexts.TryGetValue(name, out byte[]? contexts) || contexts.Length != size)
        {
            _contexts[name] = contexts = new byte[size];
        }

        return contexts;
    }

    /// <summary>The integer decoding procedure (A.2) of <paramref name="procedure"/>: null for OOB.</summary>
    /// <exception cref="FormatException">The value doesn't fit 32 bits.</exception>
    public int? Integer(string procedure)
    {
        byte[] contexts = Get(procedure, 512);
        int previous = 1;

        long Bits(int count)
        {
            long value = 0;
            for (int i = 0; i < count; i++)
            {
                int bit = Decoder.Decode(contexts, previous);
                previous = previous < 256 ? (previous << 1) | bit : (((previous << 1) | bit) & 511) | 256;
                value = (value << 1) | (uint)bit;
            }

            return value;
        }

        // A.2, Table A.1: the sign, then a prefix of 1 bits saying how many bits the value has, and from where.
        long sign = Bits(1);
        long value = Bits(1) == 0 ? Bits(2)
            : Bits(1) == 0 ? Bits(4) + 4
            : Bits(1) == 0 ? Bits(6) + 20
            : Bits(1) == 0 ? Bits(8) + 84
            : Bits(1) == 0 ? Bits(12) + 340
            : Bits(32) + 4436;
        if (sign == 1 && value == 0)
        {
            return null;
        }

        long signed = sign == 1 ? -value : value;
        return signed is >= int.MinValue and <= int.MaxValue ? (int)signed : throw new FormatException("A JBIG2 integer doesn't fit 32 bits.");
    }

    /// <summary>An integer that can't be OOB.</summary>
    public int Value(string procedure) => Integer(procedure) ?? throw new FormatException($"JBIG2 data holds OOB where {procedure} can't.");

    /// <summary>The IAID decoding procedure (A.3): a symbol ID of <paramref name="length"/> bits.</summary>
    public int Id(int length)
    {
        byte[] contexts = Get("IAID", 1 << length);
        int previous = 1;
        for (int i = 0; i < length; i++)
        {
            previous = (previous << 1) | Decoder.Decode(contexts, previous);
        }

        return previous - (1 << length);
    }
}

/// <summary>Reads JBIG2 data bit by bit, most significant first, for Huffman-coded segments (Annex B).</summary>
internal sealed class Jbig2BitReader(byte[] data, int start, int end)
{
    private int _bit = 8;

    public byte[] Data => data;

    public int End => end;

    /// <summary>The byte the next bit is read from, or after the byte read last once aligned.</summary>
    public int Position { get; private set; } = start;

    public int Bit()
    {
        if (_bit == 8)
        {
            if (Position >= end)
            {
                throw new FormatException("Huffman-coded JBIG2 data ends early.");
            }

            _bit = 0;
        }

        int value = (data[Position] >> (7 - _bit)) & 1;
        if (++_bit == 8)
        {
            Position++;
        }

        return value;
    }

    public long Bits(int count)
    {
        long value = 0;
        for (int i = 0; i < count; i++)
        {
            value = (value << 1) | (uint)Bit();
        }

        return value;
    }

    /// <summary>To the next byte boundary.</summary>
    public void Align()
    {
        if (_bit is > 0 and < 8)
        {
            Position++;
        }

        _bit = 8;
    }

    /// <summary>Skips <paramref name="bytes"/> whole bytes, from a byte boundary.</summary>
    public void Skip(int bytes)
    {
        Align();
        Position += bytes;
    }
}

/// <summary>
/// A JBIG2 Huffman table (Annex B): lines of a prefix code and a range of values, the lowest range open downwards and
/// the highest upwards, maybe an OOB line. Standard tables B.1 to B.15 are given with their codes; others get theirs by
/// the assignment of B.3.
/// </summary>
internal sealed class Jbig2HuffmanTable
{
    // A line: RANGELOW, PREFLEN, RANGELEN, the code, and whether it's the lower range (values RANGELOW - offset) or OOB.
    private readonly record struct Line(long Low, int PrefixLength, int RangeLength, int Code, bool Lower = false, bool OutOfBand = false);

    private readonly Dictionary<(int Length, int Code), Line> _lines = [];
    private readonly int _longest;

    private Jbig2HuffmanTable(List<Line> lines, bool assign)
    {
        if (assign)
        {
            // B.3: codes for each prefix length, in order, counting up from the last length's, doubled.
            int longest = lines.Count == 0 ? 0 : lines.Max(line => line.PrefixLength);
            var counts = new int[longest + 1];
            foreach (Line line in lines)
            {
                counts[line.PrefixLength]++;
            }

            counts[0] = 0;
            int first = 0;
            for (int length = 1; length <= longest; length++)
            {
                first = (first + counts[length - 1]) << 1;
                int code = first;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].PrefixLength == length)
                    {
                        lines[i] = lines[i] with { Code = code++ };
                    }
                }
            }
        }

        foreach (Line line in lines.Where(line => line.PrefixLength > 0))
        {
            if (line.PrefixLength > 32 || !_lines.TryAdd((line.PrefixLength, line.Code), line))
            {
                throw new FormatException("A JBIG2 Huffman table has two lines with one code.");
            }

            _longest = Math.Max(_longest, line.PrefixLength);
        }
    }

    /// <summary>The next value; null for OOB.</summary>
    /// <exception cref="FormatException">The bits are no code of the table, or the value doesn't fit 32 bits.</exception>
    public int? Decode(Jbig2BitReader reader)
    {
        int code = 0;
        for (int length = 1; length <= _longest; length++)
        {
            code = (code << 1) | reader.Bit();
            if (_lines.TryGetValue((length, code), out Line line))
            {
                if (line.OutOfBand)
                {
                    return null;
                }

                long offset = reader.Bits(line.RangeLength), value = line.Lower ? line.Low - offset : line.Low + offset;
                return value is >= int.MinValue and <= int.MaxValue ? (int)value : throw new FormatException("A JBIG2 Huffman value doesn't fit 32 bits.");
            }
        }

        throw new FormatException("JBIG2 data holds a code its Huffman table doesn't have.");
    }

    /// <summary>A value that can't be OOB.</summary>
    public int Value(Jbig2BitReader reader) => Decode(reader) ?? throw new FormatException("JBIG2 data holds OOB where a value must be.");

    /// <summary>A table of one line per value 0 to count − 1 with the given code lengths, codes assigned (B.3): the
    /// run-code table and the symbol ID table of a Huffman-coded text region (7.4.3.1.7).</summary>
    public static Jbig2HuffmanTable FromLengths(IReadOnlyList<int> lengths) =>
        new([.. lengths.Select((length, value) => new Line(value, length, 0, 0))], assign: true);

    /// <summary>A table a tables segment codes (7.4.13, B.2).</summary>
    public static Jbig2HuffmanTable FromSegment(byte[] data, int start, int end)
    {
        if (end - start < 9)
        {
            throw new FormatException("A JBIG2 tables segment shorter than 9 bytes.");
        }

        int flags = data[start];
        int low = (int)(((uint)data[start + 1] << 24) | ((uint)data[start + 2] << 16) | ((uint)data[start + 3] << 8) | data[start + 4]);
        int high = (int)(((uint)data[start + 5] << 24) | ((uint)data[start + 6] << 16) | ((uint)data[start + 7] << 8) | data[start + 8]);
        int prefixBits = ((flags >> 1) & 7) + 1, rangeBits = ((flags >> 4) & 7) + 1;
        if (low >= high)
        {
            throw new FormatException("A JBIG2 tables segment's lowest value isn't below its highest.");
        }

        var reader = new Jbig2BitReader(data, start + 9, end);
        var lines = new List<Line>();
        for (long current = low; current < high;)
        {
            int prefix = (int)reader.Bits(prefixBits), range = (int)reader.Bits(rangeBits);
            if (range > 32)
            {
                throw new FormatException("A JBIG2 tables segment's line has a range of more than 32 bits.");
            }

            lines.Add(new Line(current, prefix, range, 0));
            current += 1L << range;
        }

        lines.Add(new Line(low - 1L, (int)reader.Bits(prefixBits), 32, 0, Lower: true));
        lines.Add(new Line(high, (int)reader.Bits(prefixBits), 32, 0));
        if ((flags & 1) != 0)
        {
            lines.Add(new Line(0, (int)reader.Bits(prefixBits), 0, 0, OutOfBand: true));
        }

        return new Jbig2HuffmanTable(lines, assign: true);
    }

    private static readonly Jbig2HuffmanTable?[] Standards = new Jbig2HuffmanTable?[16];

    /// <summary>Standard table B.<paramref name="number"/> (B.5, Tables B.1 to B.15).</summary>
    public static Jbig2HuffmanTable Standard(int number)
    {
        if (Standards[number] is { } made)
        {
            return made;
        }

        // RANGELOW, PREFLEN, RANGELEN and code of each line, the lower range line marked by "lower" (RANGELEN 32, values
        // below RANGELOW + 1), the upper by RANGELEN 32 last; OOB as (PREFLEN, code).
        (long Low, int PrefixLength, int RangeLength, int Code, bool Lower)[] lines = number switch
        {
            1 => [(0, 1, 4, 0x0, false), (16, 2, 8, 0x2, false), (272, 3, 16, 0x6, false), (65808, 3, 32, 0x7, false)],
            2 => [(0, 1, 0, 0x0, false), (1, 2, 0, 0x2, false), (2, 3, 0, 0x6, false), (3, 4, 3, 0xE, false), (11, 5, 6, 0x1E, false),
                  (75, 6, 32, 0x3E, false)],
            3 => [(-256, 8, 8, 0xFE, false), (0, 1, 0, 0x0, false), (1, 2, 0, 0x2, false), (2, 3, 0, 0x6, false), (3, 4, 3, 0xE, false),
                  (11, 5, 6, 0x1E, false), (-257, 8, 32, 0xFF, true), (75, 7, 32, 0x7E, false)],
            4 => [(1, 1, 0, 0x0, false), (2, 2, 0, 0x2, false), (3, 3, 0, 0x6, false), (4, 4, 3, 0xE, false), (12, 5, 6, 0x1E, false),
                  (76, 5, 32, 0x1F, false)],
            5 => [(-255, 7, 8, 0x7E, false), (1, 1, 0, 0x0, false), (2, 2, 0, 0x2, false), (3, 3, 0, 0x6, false), (4, 4, 3, 0xE, false),
                  (12, 5, 6, 0x1E, false), (-256, 7, 32, 0x7F, true), (76, 6, 32, 0x3E, false)],
            6 => [(-2048, 5, 10, 0x1C, false), (-1024, 4, 9, 0x8, false), (-512, 4, 8, 0x9, false), (-256, 4, 7, 0xA, false),
                  (-128, 5, 6, 0x1D, false), (-64, 5, 5, 0x1E, false), (-32, 4, 5, 0xB, false), (0, 2, 7, 0x0, false), (128, 3, 7, 0x2, false),
                  (256, 3, 8, 0x3, false), (512, 4, 9, 0xC, false), (1024, 4, 10, 0xD, false), (-2049, 6, 32, 0x3E, true), (2048, 6, 32, 0x3F, false)],
            7 => [(-1024, 4, 9, 0x8, false), (-512, 3, 8, 0x0, false), (-256, 4, 7, 0x9, false), (-128, 5, 6, 0x1A, false),
                  (-64, 5, 5, 0x1B, false), (-32, 4, 5, 0xA, false), (0, 4, 5, 0xB, false), (32, 5, 5, 0x1C, false), (64, 5, 6, 0x1D, false),
                  (128, 4, 7, 0xC, false), (256, 3, 8, 0x1, false), (512, 3, 9, 0x2, false), (1024, 3, 10, 0x3, false),
                  (-1025, 5, 32, 0x1E, true), (2048, 5, 32, 0x1F, false)],
            8 => [(-15, 8, 3, 0xFC, false), (-7, 9, 1, 0x1FC, false), (-5, 8, 1, 0xFD, false), (-3, 9, 0, 0x1FD, false), (-2, 7, 0, 0x7C, false),
                  (-1, 4, 0, 0xA, false), (0, 2, 1, 0x0, false), (2, 5, 0, 0x1A, false), (3, 6, 0, 0x3A, false), (4, 3, 4, 0x4, false),
                  (20, 6, 1, 0x3B, false), (22, 4, 4, 0xB, false), (38, 4, 5, 0xC, false), (70, 5, 6, 0x1B, false), (134, 5, 7, 0x1C, false),
                  (262, 6, 7, 0x3C, false), (390, 7, 8, 0x7D, false), (646, 6, 10, 0x3D, false), (-16, 9, 32, 0x1FE, true), (1670, 9, 32, 0x1FF, false)],
            9 => [(-31, 8, 4, 0xFC, false), (-15, 9, 2, 0x1FC, false), (-11, 8, 2, 0xFD, false), (-7, 9, 1, 0x1FD, false), (-5, 7, 1, 0x7C, false),
                  (-3, 4, 1, 0xA, false), (-1, 3, 1, 0x2, false), (1, 3, 1, 0x3, false), (3, 5, 1, 0x1A, false), (5, 6, 1, 0x3A, false),
                  (7, 3, 5, 0x4, false), (39, 6, 2, 0x3B, false), (43, 4, 5, 0xB, false), (75, 4, 6, 0xC, false), (139, 5, 7, 0x1B, false),
                  (267, 5, 8, 0x1C, false), (523, 6, 8, 0x3C, false), (779, 7, 9, 0x7D, false), (1291, 6, 11, 0x3D, false),
                  (-32, 9, 32, 0x1FE, true), (3339, 9, 32, 0x1FF, false)],
            10 => [(-21, 7, 4, 0x7A, false), (-5, 8, 0, 0xFC, false), (-4, 7, 0, 0x7B, false), (-3, 5, 0, 0x18, false), (-2, 2, 2, 0x0, false),
                   (2, 5, 0, 0x19, false), (3, 6, 0, 0x36, false), (4, 7, 0, 0x7C, false), (5, 8, 0, 0xFD, false), (6, 2, 6, 0x1, false),
                   (70, 5, 5, 0x1A, false), (102, 6, 5, 0x37, false), (134, 6, 6, 0x38, false), (198, 6, 7, 0x39, false), (326, 6, 8, 0x3A, false),
                   (582, 6, 9, 0x3B, false), (1094, 6, 10, 0x3C, false), (2118, 7, 11, 0x7D, false), (-22, 8, 32, 0xFE, true), (4166, 8, 32, 0xFF, false)],
            11 => [(1, 1, 0, 0x0, false), (2, 2, 1, 0x2, false), (4, 4, 0, 0xC, false), (5, 4, 1, 0xD, false), (7, 5, 1, 0x1C, false),
                   (9, 5, 2, 0x1D, false), (13, 6, 2, 0x3C, false), (17, 7, 2, 0x7A, false), (21, 7, 3, 0x7B, false), (29, 7, 4, 0x7C, false),
                   (45, 7, 5, 0x7D, false), (77, 7, 6, 0x7E, false), (141, 7, 32, 0x7F, false)],
            12 => [(1, 1, 0, 0x0, false), (2, 2, 0, 0x2, false), (3, 3, 1, 0x6, false), (5, 5, 0, 0x1C, false), (6, 5, 1, 0x1D, false),
                   (8, 6, 1, 0x3C, false), (10, 7, 0, 0x7A, false), (11, 7, 1, 0x7B, false), (13, 7, 2, 0x7C, false), (17, 7, 3, 0x7D, false),
                   (25, 7, 4, 0x7E, false), (41, 8, 5, 0xFE, false), (73, 8, 32, 0xFF, false)],
            13 => [(1, 1, 0, 0x0, false), (2, 3, 0, 0x4, false), (3, 4, 0, 0xC, false), (4, 5, 0, 0x1C, false), (5, 4, 1, 0xD, false),
                   (7, 3, 3, 0x5, false), (15, 6, 1, 0x3A, false), (17, 6, 2, 0x3B, false), (21, 6, 3, 0x3C, false), (29, 6, 4, 0x3D, false),
                   (45, 6, 5, 0x3E, false), (77, 7, 6, 0x7E, false), (141, 7, 32, 0x7F, false)],
            14 => [(-2, 3, 0, 0x4, false), (-1, 3, 0, 0x5, false), (0, 1, 0, 0x0, false), (1, 3, 0, 0x6, false), (2, 3, 0, 0x7, false)],
            15 => [(-24, 7, 4, 0x7C, false), (-8, 6, 2, 0x3C, false), (-4, 5, 1, 0x1C, false), (-2, 4, 0, 0xC, false), (-1, 3, 0, 0x4, false),
                   (0, 1, 0, 0x0, false), (1, 3, 0, 0x5, false), (2, 4, 0, 0xD, false), (3, 5, 1, 0x1D, false), (5, 6, 2, 0x3D, false),
                   (9, 7, 4, 0x7D, false), (-25, 7, 32, 0x7E, true), (25, 7, 32, 0x7F, false)],
            _ => throw new FormatException($"JBIG2 has no standard Huffman table B.{number}."),
        };

        // The tables with OOB (B.2, B.3, B.8, B.9, B.10), and its code.
        (int Length, int Code)? outOfBand = number switch
        {
            2 => (6, 0x3F),
            3 => (6, 0x3E),
            8 => (2, 0x1),
            9 => (2, 0x0),
            10 => (2, 0x2),
            _ => null,
        };
        List<Line> all = [.. lines.Select(line => new Line(line.Low, line.PrefixLength, line.RangeLength, line.Code, line.Lower))];
        if (outOfBand is var (length, code))
        {
            all.Add(new Line(0, length, 0, code, OutOfBand: true));
        }

        return Standards[number] = new Jbig2HuffmanTable(all, assign: false);
    }
}
