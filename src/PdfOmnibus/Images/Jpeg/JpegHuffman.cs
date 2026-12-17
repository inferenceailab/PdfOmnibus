namespace PdfOmnibus.Images.Jpeg;

/// <summary>
/// A Huffman table of a JPEG file (ITU-T T.81, Annex C and F.2.2.3): its codes made from how many there are of each length
/// (BITS) and the symbols they stand for (HUFFVAL), and a lookup on the next 16 bits for decoding.
/// </summary>
internal sealed class JpegHuffmanTable
{
    // The next 16 bits of the data → (code length << 8) | symbol; 0 where no code starts so.
    private readonly ushort[] _lookup = new ushort[1 << 16];

    private JpegHuffmanTable(byte[] counts, byte[] symbols)
    {
        Counts = counts;
        Symbols = symbols;
    }

    /// <summary>How many codes there are of each length, 1 to 16 bits (BITS).</summary>
    public byte[] Counts { get; }

    /// <summary>The symbols, shortest codes first (HUFFVAL).</summary>
    public byte[] Symbols { get; }

    /// <summary>The table, its codes generated as C.2 says: each length's codes count up from the last length's, doubled.</summary>
    /// <exception cref="FormatException">The counts make codes longer than their length allows, or don't match the symbols.</exception>
    public static JpegHuffmanTable Create(ReadOnlySpan<byte> counts, ReadOnlySpan<byte> symbols)
    {
        var table = new JpegHuffmanTable(counts.ToArray(), symbols.ToArray());
        int code = 0, index = 0;
        for (int length = 1; length <= 16; length++)
        {
            for (int i = 0; i < counts[length - 1]; i++, index++, code++)
            {
                if (index >= symbols.Length || code >= 1 << length)
                {
                    throw new FormatException("A JPEG Huffman table has more codes than its lengths allow.");
                }

                int first = code << (16 - length), count = 1 << (16 - length);
                table._lookup.AsSpan(first, count).Fill((ushort)((length << 8) | symbols[index]));
            }

            code <<= 1;
        }

        return table;
    }

    /// <summary>The next symbol in the data.</summary>
    /// <exception cref="FormatException">The bits are no code of the table.</exception>
    public int Decode(JpegBitReader reader)
    {
        int entry = _lookup[reader.Peek(16)];
        if (entry == 0)
        {
            throw new FormatException("JPEG data holds a code its Huffman table doesn't have.");
        }

        reader.Skip(entry >> 8);
        return entry & 0xFF;
    }
}

/// <summary>
/// Reads the entropy-coded data of a JPEG scan bit by bit, most significant first (F.2.2.5): a 0xFF byte is followed
/// by a stuffed 0x00 (B.1.1.5), and a marker ends the data, after which only zeros are read.
/// </summary>
internal sealed class JpegBitReader(byte[] data, int position)
{
    private ulong _bits;
    private int _count, _padding;

    /// <summary>Where the next byte would be read: at the marker that ended the data, once it has.</summary>
    public int Position { get; private set; } = position;

    /// <summary>The marker that ended the data, or -1 while there is data.</summary>
    public int Marker { get; private set; } = -1;

    public int Peek(int count)
    {
        Fill();
        return (int)((_bits >> (_count - count)) & ((1UL << count) - 1));
    }

    public void Skip(int count)
    {
        Fill();
        _count -= count;
    }

    public int Read(int count)
    {
        if (count == 0)
        {
            return 0;
        }

        int value = Peek(count);
        _count -= count;
        return value;
    }

    public int ReadBit() => Read(1);

    /// <summary>A value of <paramref name="size"/> bits, sign-extended as F.2.2.1 (EXTEND) says.</summary>
    public int Receive(int size)
    {
        int value = Read(size);
        return size == 0 ? 0 : value < 1 << (size - 1) ? value - (1 << size) + 1 : value;
    }

    /// <summary>
    /// At a restart interval's end (B.2.4.4, F.2.2.5): the bits left in the byte dropped, the RSTn marker read past.
    /// </summary>
    public void Restart()
    {
        _bits = 0;
        _count = 0;
        _padding = 0;
        if (Marker < 0)
        {
            // Data left before the marker: look for it.
            while (Position + 1 < data.Length && !(data[Position] == 0xFF && data[Position + 1] is >= 0xD0 and <= 0xD7))
            {
                Position++;
            }
        }

        if (Position + 1 < data.Length && data[Position] == 0xFF && data[Position + 1] is >= 0xD0 and <= 0xD7)
        {
            Position += 2;
            Marker = -1;
        }
    }

    /// <summary>Where the marker after the scan's data starts, past any data that wasn't read.</summary>
    public int End()
    {
        int at = Position;
        while (at + 1 < data.Length && !(data[at] == 0xFF && data[at + 1] != 0 && data[at + 1] is not (>= 0xD0 and <= 0xD7)))
        {
            at++;
        }

        return at;
    }

    private void Fill()
    {
        while (_count <= 56)
        {
            int value = 0;
            if (Marker < 0 && Position < data.Length)
            {
                value = data[Position];
                if (value == 0xFF)
                {
                    int next = Position + 1 < data.Length ? data[Position + 1] : -1;
                    if (next == 0)
                    {
                        Position += 2;
                    }
                    else
                    {
                        Marker = next;
                        value = 0;
                    }
                }
                else
                {
                    Position++;
                }
            }
            else
            {
                Marker = Marker < 0 ? 0xD9 : Marker; // the data ran out: as if EOI came
                if (++_padding > 1024)
                {
                    throw new FormatException("A JPEG scan's data ends before its blocks do.");
                }
            }

            _bits = (_bits << 8) | (uint)value;
            _count += 8;
        }
    }
}
