namespace PdfOmnibus.Images.Ccitt;

/// <summary>
/// Codes 1-bit samples as ITU-T T.6 (Group 4) data: every row two-dimensional, coded against the one above (the first
/// against a white row), no EOLs, no byte alignment, ended by EOFB. Read back with /K -1, /Columns, /Rows and the
/// same /BlackIs1 (ISO 32000-1, 7.4.6). As libtiff codes it, mode for mode.
/// </summary>
internal static class CcittFaxEncoder
{
    /// <summary>The coded data of <paramref name="rows"/> rows of <paramref name="columns"/> samples, each row padded to
    /// a whole byte; 1 is black when <paramref name="blackIs1"/>, else white. Padding bits are ignored.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> samples, int columns, int rows, bool blackIs1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        int stride = (columns + 7) / 8;
        if (samples.Length < (long)stride * rows)
        {
            throw new ArgumentException($"{rows} rows of {columns} samples need {(long)stride * rows} bytes, not {samples.Length}.", nameof(samples));
        }

        var writer = new CcittBitWriter();
        var codes = new List<(int Code, int Length)>();
        // Changing elements, then `columns` three times, as the decoder holds them.
        int[] reference = new int[columns + 3], coding = new int[columns + 3];
        int referenceCount = 0;
        reference.AsSpan(0, 3).Fill(columns);
        for (int row = 0; row < rows; row++)
        {
            int count = Changes(samples.Slice(row * stride, stride), columns, blackIs1, coding);
            Row(writer, codes, columns, reference, referenceCount, coding);
            (reference, coding) = (coding, reference);
            referenceCount = count;
        }

        // EOFB (T.6, 2.4.2): two EOLs.
        writer.Write(CcittCodes.EndOfLine, CcittCodes.EndOfLineBits);
        writer.Write(CcittCodes.EndOfLine, CcittCodes.EndOfLineBits);
        return writer.ToArray();
    }

    // One row (T.6, 2.2; T.4, 4.2.1.3.2, Figure 7): from a0, before the row and white, pass mode while b2 is left of
    // a1, vertical mode while a1 is within 3 of b1, horizontal mode otherwise.
    private static void Row(CcittBitWriter writer, List<(int Code, int Length)> codes, int columns, int[] reference, int referenceCount, int[] coding)
    {
        int a0 = -1, a = 0, b = 0;
        bool white = true;
        while (a0 < columns)
        {
            // a1: the next changing element of the row right of a0; b1 and b2 as the decoder finds them.
            while (coding[a] <= a0)
            {
                a++;
            }

            while (b > 0 && reference[b - 1] > a0)
            {
                b--;
            }

            while (b < referenceCount && reference[b] <= a0)
            {
                b++;
            }

            if ((b & 1) != (white ? 0 : 1))
            {
                b++;
            }

            int a1 = coding[a], b1 = reference[b], b2 = reference[b + 1];
            if (b2 < a1)
            {
                Mode(writer, CcittCodes.Pass);
                a0 = b2;
            }
            else if (Math.Abs(a1 - b1) <= 3)
            {
                Mode(writer, CcittCodes.Vertical + a1 - b1);
                a0 = a1;
                white = !white;
            }
            else
            {
                int a2 = coding[a + 1];
                Mode(writer, CcittCodes.Horizontal);
                codes.Clear();
                CcittCodes.Run(a1 - Math.Max(a0, 0), white, codes);
                CcittCodes.Run(a2 - a1, !white, codes);
                foreach (var (code, length) in codes)
                {
                    writer.Write(code, length);
                }

                a0 = a2;
            }
        }
    }

    private static void Mode(CcittBitWriter writer, int mode)
    {
        var (code, length) = ModeCodes[mode];
        writer.Write(code, length);
    }

    private static readonly (int Code, int Length)[] ModeCodes =
        [.. Enumerable.Range(0, 11).Select(mode => mode is CcittCodes.Pass or CcittCodes.Horizontal or (>= CcittCodes.Vertical - 3 and <= CcittCodes.Vertical + 3) ? CcittCodes.Mode(mode) : default)];

    // The row's changing elements (T.4, 4.2.1.3.1), against white before it, then `columns` three times; their count.
    private static int Changes(ReadOnlySpan<byte> row, int columns, bool blackIs1, int[] changes)
    {
        int count = 0;
        bool black = false;
        for (int x = 0; x < columns;)
        {
            int value = blackIs1 ? row[x >> 3] : ~row[x >> 3] & 0xFF; // 1 bits black
            if ((x & 7) == 0 && value == (black ? 0xFF : 0) && x + 8 <= columns)
            {
                x += 8; // a byte of the color the row already has
                continue;
            }

            if (((value >> (7 - (x & 7))) & 1) == 1 != black)
            {
                changes[count++] = x;
                black = !black;
            }

            x++;
        }

        changes.AsSpan(count, 3).Fill(columns);
        return count;
    }
}

/// <summary>Writes bits most significant first, the last byte padded with 0 bits.</summary>
internal sealed class CcittBitWriter
{
    private readonly MemoryStream _output = new();
    private ulong _bits;
    private int _count;

    public void Write(int code, int length)
    {
        _bits = (_bits << length) | (uint)code;
        _count += length;
        while (_count >= 8)
        {
            _count -= 8;
            _output.WriteByte((byte)(_bits >> _count));
        }
    }

    public byte[] ToArray()
    {
        if (_count > 0)
        {
            _output.WriteByte((byte)(_bits << (8 - _count)));
            _count = 0;
        }

        return _output.ToArray();
    }
}
