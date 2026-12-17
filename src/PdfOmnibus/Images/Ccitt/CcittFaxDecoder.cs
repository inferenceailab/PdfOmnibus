namespace PdfOmnibus.Images.Ccitt;

/// <summary>
/// Decodes CCITT fax data as the CCITTFaxDecode filter does (ISO 32000-1, 7.4.6): ITU-T T.4 one-dimensional coding
/// (Modified Huffman), T.4 two-dimensional coding (Modified READ, K &gt; 0) and T.6 (Group 4, K &lt; 0), to rows of
/// 1-bit samples, most significant bit first, each row padded to a whole byte with 0 bits; 1 is white unless BlackIs1.
/// </summary>
/// <remarks>
/// <para>A row is held as its changing elements (T.4, 4.2.1.3.1): the pixels whose color differs from the one before,
/// the first against white, so the first change is to black and they alternate. A two-dimensional row is coded against
/// the one above it, the first against a white row.</para>
/// <para>Strict where data is wrong, since what a redaction keeps rests on reading every pixel where viewers read it: a
/// code no table has, a row longer than /Columns or shorter, or a changing element left of the one before fails with
/// <see cref="FormatException"/>, unless /DamagedRowsBeforeError allows damaged rows (then, as Table 11 says, the
/// row above stands in, or a white row after another damaged one). Data that ends between rows ends the image, as
/// an end-of-block code does. Uncompressed mode (T.4, 4.2.2.2; T.6, Annex A) isn't decoded: it fails with
/// <see cref="NotSupportedException"/>.</para>
/// </remarks>
internal static class CcittFaxDecoder
{
    /// <summary>The most bytes of samples decoded, as a guard against data that claims huge images.</summary>
    public const long MaxBytes = 1L << 28;

    /// <summary>The samples of the rows the data holds, no more than <paramref name="maxRows"/>: as many as come before
    /// its end-of-block code or its end, which /EndOfBlock true says override /Rows (Table 11); with /EndOfBlock false,
    /// no more than /Rows either.</summary>
    /// <exception cref="FormatException">The data is damaged, or /Columns isn't positive.</exception>
    /// <exception cref="NotSupportedException">The data uses uncompressed mode, or is too large.</exception>
    public static byte[] Decode(byte[] data, CcittFaxParameters parameters, out int rows, int maxRows = int.MaxValue)
    {
        byte[] samples = Decode(data, parameters, out CcittFaxDecoding decoding, maxRows);
        rows = decoding.Rows;
        return samples;
    }

    /// <summary>The same, saying how the data was read, where viewers read it differently (docs/research/ccitt-redaction.md,
    /// section 1.4).</summary>
    public static byte[] Decode(byte[] data, CcittFaxParameters parameters, out CcittFaxDecoding decoding, int maxRows = int.MaxValue)
    {
        int columns = parameters.Columns, k = parameters.K;
        if (columns <= 0)
        {
            throw new FormatException($"CCITT fax data with {columns} columns.");
        }

        int stride = (columns + 7) / 8, limit = parameters.Rows > 0 && !parameters.EndOfBlock ? Math.Min(parameters.Rows, maxRows) : maxRows;
        var reader = new CcittBitReader(data);
        var output = new byte[Math.Min((long)stride * Math.Min(limit, 64), MaxBytes)];

        // The changing elements of the row above and of this one, then `columns` three times, so b1 and b2 always exist.
        int[] reference = new int[columns + 3], coding = new int[columns + 3];
        int referenceCount = 0, codingCount = 0, damaged = 0;
        bool aboveDamaged = false;
        End(reference, referenceCount, columns);

        int rows = 0, withoutEndOfLine = 0, offByte = 0;
        while (rows < limit)
        {
            if (!StartRow(reader, parameters, out bool endOfLine))
            {
                break;
            }

            withoutEndOfLine += parameters.EndOfLine && !endOfLine ? 1 : 0;
            offByte += endOfLine && k > 0 && parameters.EncodedByteAlign && reader.Position % 8 != 0 ? 1 : 0;

            bool oneDimensional = k == 0 || (k > 0 && reader.Read(1) == 1);
            long start = reader.Position;
            try
            {
                if (oneDimensional)
                {
                    OneDimensional(reader, columns, coding, out codingCount);
                }
                else
                {
                    TwoDimensional(reader, columns, reference, referenceCount, coding, out codingCount);
                }

                aboveDamaged = false;
            }
            catch (FormatException) when (parameters.EndOfLine && k >= 0 && damaged < parameters.DamagedRowsBeforeError)
            {
                // A damaged row (Table 11): its end found by the next EOL; the row above in its place, or a white row
                // when that one was damaged too.
                damaged++;
                reader.Position = start;
                reader.SeekEndOfLine();
                codingCount = aboveDamaged ? 0 : referenceCount;
                reference.AsSpan(0, codingCount).CopyTo(coding);
                aboveDamaged = true;
            }

            End(coding, codingCount, columns);
            if ((long)(rows + 1) * stride > MaxBytes)
            {
                throw new NotSupportedException($"CCITT fax data of more than {MaxBytes} bytes of samples.");
            }

            if ((rows + 1) * stride > output.Length)
            {
                Array.Resize(ref output, (int)Math.Min(Math.Max(output.Length * 2L, (rows + 1L) * stride), MaxBytes));
            }

            Paint(output.AsSpan(rows * stride, stride), columns, coding, codingCount, parameters.BlackIs1);
            rows++;
            (reference, coding) = (coding, reference);
            referenceCount = codingCount;
        }

        // An end-of-block code after the last row belongs to the data (JBIG2's MMR bitplanes follow one another).
        if (reader.SkipEndOfLine())
        {
            reader.SkipEndOfLine();
        }

        decoding = new CcittFaxDecoding(rows, damaged, withoutEndOfLine, offByte, reader.Position);
        return output.Length == rows * stride ? output : output[..(rows * stride)];
    }

    // Before a row: its EOL, fill bits and byte alignment (Table 11). False when the data ends here: an end-of-block
    // code (EOFB, T.6 2.4.2; RTC, T.4 4.1.4), which ends it whatever /EndOfBlock says, or only fill bits left.
    private static bool StartRow(CcittBitReader reader, CcittFaxParameters parameters, out bool endOfLine)
    {
        if (parameters.EndOfLine && parameters.K >= 0)
        {
            // Fill bits go before the EOL (T.4, 4.1.3), however many there are; aligned rows put the EOL's end on a
            // byte, so a row starts on one after it.
            endOfLine = reader.SkipEndOfLine();
            if (!endOfLine && parameters.EncodedByteAlign)
            {
                reader.Align();
            }
        }
        else
        {
            if (parameters.EncodedByteAlign)
            {
                reader.Align();
            }

            endOfLine = reader.SkipEndOfLine();
        }

        if (reader.OnlyFillLeft)
        {
            return false;
        }

        // A second EOL right after, fill bits allowed (and its tag bit 1 first, for K > 0): the end-of-block code. No row
        // starts with as many 0 bits.
        return !(endOfLine && (parameters.K <= 0 || reader.Peek(1) == 1) && reader.EndOfLineAt(reader.Position + (parameters.K > 0 ? 1 : 0)));
    }

    // A row coded as runs (T.4, 4.1): white, black, white..., each make-up codes and a terminating code, filling it.
    private static void OneDimensional(CcittBitReader reader, int columns, int[] coding, out int count)
    {
        count = 0;
        int a0 = 0;
        for (bool white = true; ; white = !white)
        {
            a0 += Run(reader, white, columns - a0);
            if (a0 == columns)
            {
                return;
            }

            Change(coding, ref count, a0, columns);
        }
    }

    // A row coded against the one above (T.4, 4.2.1.3; T.6, 2.2): pass, horizontal and vertical modes from a0, which
    // starts just before the row, white, until it reaches the row's end.
    private static void TwoDimensional(CcittBitReader reader, int columns, int[] reference, int referenceCount, int[] coding, out int count)
    {
        count = 0;
        int a0 = -1, b = 0;
        bool white = true;
        while (a0 < columns)
        {
            // b1: the first changing element of the row above right of a0 and of the color opposite to a0's; a change at
            // an even index turns black. b2: the next one.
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

            int b1 = reference[b], b2 = reference[b + 1];
            int entry = CcittCodes.Modes[reader.Peek(CcittCodes.ModeBits)];
            if (entry == 0)
            {
                throw new FormatException("CCITT fax data holds a code no two-dimensional mode has.");
            }

            reader.Skip(entry >> 4);
            switch (entry & 0xF)
            {
                case CcittCodes.Pass:
                    a0 = b2; // a0 moves under b2, keeping its color
                    break;
                case CcittCodes.Horizontal:
                    int a1 = Math.Max(a0, 0) + Run(reader, white, columns - Math.Max(a0, 0));
                    int a2 = a1 + Run(reader, !white, columns - a1);
                    Change(coding, ref count, a1, columns);
                    Change(coding, ref count, a2, columns);
                    a0 = a2;
                    break;
                case CcittCodes.Extension:
                    throw new NotSupportedException("CCITT fax data in uncompressed mode isn't decoded.");
                case var vertical:
                    int a1v = b1 + vertical - CcittCodes.Vertical;
                    if (a1v <= a0 || a1v > columns)
                    {
                        throw new FormatException("CCITT fax data codes a changing element outside its row.");
                    }

                    Change(coding, ref count, a1v, columns);
                    a0 = a1v;
                    white = !white;
                    break;
            }
        }
    }

    // A run of one color, its make-up codes and terminating code added up; no longer than what is left of the row.
    private static int Run(CcittBitReader reader, bool white, int left)
    {
        ushort[] lookup = white ? CcittCodes.WhiteRuns : CcittCodes.BlackRuns;
        int total = 0;
        while (true)
        {
            int entry = lookup[reader.Peek(CcittCodes.RunBits)];
            if (entry == 0)
            {
                throw new FormatException($"CCITT fax data holds a code no {(white ? "white" : "black")} run has.");
            }

            reader.Skip(entry >> 12);
            int run = entry & 0xFFF;
            total += run;
            if (total > left)
            {
                throw new FormatException("CCITT fax data codes a row longer than /Columns.");
            }

            if (run < 64)
            {
                return total;
            }
        }
    }

    // A changing element at `position`: one at the same place as the last cancels it (a run of length 0 between them);
    // the row's end isn't one.
    private static void Change(int[] coding, ref int count, int position, int columns)
    {
        if (count > 0 && coding[count - 1] == position)
        {
            count--;
        }
        else if (position < columns)
        {
            coding[count++] = position;
        }
    }

    private static void End(int[] changes, int count, int columns) => changes.AsSpan(count, 3).Fill(columns);

    // The row's samples: white, then its black runs, from each change to black to the next change.
    private static void Paint(Span<byte> row, int columns, int[] changes, int count, bool blackIs1)
    {
        row.Fill(blackIs1 ? (byte)0 : (byte)0xFF);
        for (int i = 0; i < count; i += 2)
        {
            Fill(row, changes[i], i + 1 < count ? changes[i + 1] : columns, blackIs1);
        }

        if (columns % 8 != 0)
        {
            row[^1] &= (byte)(0xFF << (8 - (columns % 8))); // the padding bits 0
        }
    }

    // Sets pixels [from, to) to black: 1 bits when BlackIs1, else 0 bits.
    private static void Fill(Span<byte> row, int from, int to, bool one)
    {
        while (from < to)
        {
            int index = from >> 3, bit = from & 7, n = Math.Min(8 - bit, to - from);
            byte mask = (byte)((0xFF >> bit) & (0xFF << (8 - bit - n)));
            if (bit == 0 && n == 8)
            {
                int bytes = (to - from) >> 3;
                row.Slice(index, bytes).Fill(one ? (byte)0xFF : (byte)0);
                from += bytes << 3;
                continue;
            }

            row[index] = one ? (byte)(row[index] | mask) : (byte)(row[index] & ~mask);
            from += n;
        }
    }
}

/// <summary>How CCITT fax data was read, where viewers read it differently.</summary>
/// <param name="Rows">The rows decoded.</param>
/// <param name="DamagedRows">Damaged rows put up with, as /DamagedRowsBeforeError allows: no viewer does (section 1.2).</param>
/// <param name="RowsWithoutEndOfLine">Rows without the EOL /EndOfLine says they have: MuPDF, poppler and Ghostscript fail
/// where pdfium reads on.</param>
/// <param name="EndsOfLineOffByte">EOLs of aligned K &gt; 0 data that don't end on a byte, as libtiff puts them, but leave
/// the tag bit after them to end one, as Ghostscript does: pdfium and pdf.js misread those tag bits.</param>
/// <param name="BitsRead">Where the data read ends, an end-of-block code after the last row included.</param>
internal readonly record struct CcittFaxDecoding(int Rows, int DamagedRows, int RowsWithoutEndOfLine, int EndsOfLineOffByte, long BitsRead);

/// <summary>Reads CCITT fax data bit by bit, most significant bit first (T.4, 4.1); 0 bits past its end.</summary>
internal sealed class CcittBitReader(byte[] data)
{
    private readonly long _end = data.Length * 8L;

    // Past the last 1 bit, only fill is left.
    private readonly long _lastOne = LastOne(data);

    /// <summary>The next bit's position in the data.</summary>
    public long Position { get; set; }

    /// <summary>Whether only 0 bits are left: fill after the last row.</summary>
    public bool OnlyFillLeft => Position > _lastOne;

    /// <summary>The next <paramref name="count"/> bits, 24 at most, without reading past them.</summary>
    public int Peek(int count)
    {
        int index = (int)Math.Min(Position >> 3, int.MaxValue - 4);
        uint word = 0;
        for (int i = 0; i < 4; i++)
        {
            word = (word << 8) | (index + i < data.Length ? data[index + i] : 0u);
        }

        return (int)((word << (int)(Position & 7)) >> (32 - count));
    }

    /// <exception cref="FormatException">The data ends before the bits do.</exception>
    public void Skip(int count)
    {
        Position += count;
        if (Position > _end)
        {
            throw new FormatException("CCITT fax data ends in the middle of a row.");
        }
    }

    public int Read(int count)
    {
        int value = Peek(count);
        Skip(count);
        return value;
    }

    public void Align() => Position = (Position + 7) & ~7L;

    /// <summary>An EOL here, after any number of fill bits (T.4, 4.1.3), read past; false, reading nothing, if there's none.</summary>
    public bool SkipEndOfLine()
    {
        long end = EndOfLineEnd(Position);
        if (end < 0)
        {
            return false;
        }

        Position = end;
        return true;
    }

    /// <summary>Whether an EOL, after any number of fill bits, starts at <paramref name="position"/>.</summary>
    public bool EndOfLineAt(long position) => EndOfLineEnd(position) >= 0;

    // Past the EOL that starts at `position` after fill bits (at least eleven 0 bits, then a 1); -1 if none does.
    private long EndOfLineEnd(long position)
    {
        long at = position;
        while (at < _end && Bit(at) == 0)
        {
            at++;
        }

        return at >= _end || at - position < CcittCodes.EndOfLineBits - 1 ? -1 : at + 1;
    }

    /// <summary>To the next EOL (eleven 0 bits and a 1), or the data's end, without reading it.</summary>
    public void SeekEndOfLine()
    {
        int zeros = 0;
        for (long at = Position; at < _end; at++)
        {
            if (Bit(at) == 0)
            {
                zeros++;
            }
            else if (zeros >= CcittCodes.EndOfLineBits - 1)
            {
                Position = at - (CcittCodes.EndOfLineBits - 1);
                return;
            }
            else
            {
                zeros = 0;
            }
        }

        Position = _end;
    }

    private int Bit(long position) => (data[position >> 3] >> (7 - (int)(position & 7))) & 1;

    private static long LastOne(byte[] data)
    {
        int index = data.AsSpan().LastIndexOfAnyExcept((byte)0);
        return index < 0 ? -1 : (index * 8L) + 7 - System.Numerics.BitOperations.TrailingZeroCount(data[index]);
    }
}
