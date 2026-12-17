namespace PdfOmnibus.Images.Jpx;

/// <summary>
/// Decodes a code-block's coefficients (ITU-T T.800, Annex D): bit-plane by bit-plane from the most significant the
/// block codes, in a cleanup pass first and then a significance propagation, magnitude refinement and cleanup pass for
/// each plane, in stripes of four rows; with the MQ decoder (Annex C) and its 19 contexts, or raw where the arithmetic
/// coding bypass leaves passes uncoded; with every code-block style (Table A.19).
/// </summary>
/// <remarks>
/// <para>A coefficient is kept, as OpenJPEG keeps it, at twice its magnitude so that the half of the last decoded
/// bit-plane fits: one becoming significant in bit-plane p is 1.5 × 2^p, and each refinement moves it by half of its
/// plane, the midpoint reconstruction of E.1.1.2 with r = 1/2.</para>
/// <para>Each coefficient's flags hold its eight neighbours' significance and its four direct neighbours' signs, set
/// as each neighbour becomes significant, so a context is a table lookup (Tables D.1 to D.4).</para>
/// </remarks>
internal sealed class JpxBlockDecoder
{
    // A neighbour's significance: north, south, west, east, then the diagonals; the direct ones' signs; the
    // coefficient's own state.
    private const int North = 1, South = 2, West = 4, East = 8, NorthWest = 16, NorthEast = 32, SouthWest = 64, SouthEast = 128;
    private const int Neighbours = 0xFF, NorthNegative = 1 << 8, SouthNegative = 1 << 9, WestNegative = 1 << 10, EastNegative = 1 << 11;
    private const int Significant = 1 << 12, Visited = 1 << 13, Refined = 1 << 14;
    private const int RefinementContexts = 14, RunContext = 17, UniformContext = 18;

    // Table D.1 for each orientation (LL and LH, HL, LL and LH, HH), indexed by the neighbours' significance bits.
    private static readonly byte[][] ZeroContexts = [Zero(0), Zero(1), Zero(0), Zero(3)];

    // Tables D.2 and D.3: the sign's context and its XOR bit (in bit 7), indexed by the direct neighbours' significance
    // (low four bits) and signs (high four).
    private static readonly byte[] SignContexts = Signs();

    private readonly byte[] _contexts = new byte[19];
    private readonly int _width, _height, _stride;
    private readonly int[] _flags, _values;
    private readonly byte[] _zero;
    private readonly bool _causal;
    private MqDecoder? _mq;
    private RawDecoder? _raw;

    private JpxBlockDecoder(int width, int height, int orientation, bool causal)
    {
        _width = width;
        _height = height;
        _stride = width + 2;
        _flags = new int[_stride * (height + 2)];
        _values = new int[width * height];
        _zero = ZeroContexts[orientation];
        _causal = causal;
        ResetContexts();
    }

    /// <summary>
    /// The coefficients of a <paramref name="width"/> by <paramref name="height"/> code-block of a band of orientation
    /// <paramref name="orientation"/> (0 LL, 1 HL, 2 LH, 3 HH), at twice their magnitude, row by row: its coding passes
    /// over <paramref name="planes"/> bit-planes (Mb less its zero bit-planes, plus the region of interest's shift),
    /// from <paramref name="data"/>, codeword segment by segment.
    /// </summary>
    /// <exception cref="FormatException">The block has more bit-planes than 30, which OpenJPEG doesn't decode either.</exception>
    public static int[] Decode(byte[] data, IReadOnlyList<JpxSegment> segments, int width, int height, int orientation, int style, int planes)
    {
        var decoder = new JpxBlockDecoder(width, height, orientation, (style & JpxCoding.VerticallyCausal) != 0);
        if (planes >= 31)
        {
            throw new FormatException($"A code-block has {planes} bit-planes, more than 30.");
        }

        int type = 2, plane = planes, pass = 0, at = 0;
        foreach (JpxSegment segment in segments)
        {
            if (plane < 1)
            {
                break;
            }

            int start = Math.Min(at, data.Length), end = Math.Min(at + segment.Length, data.Length);
            at += segment.Length;
            bool raw = (style & JpxCoding.Bypass) != 0 && pass >= 10 && type < 2; // D.6: after the first four planes
            if (raw)
            {
                decoder._raw = new RawDecoder(data, start, end);
            }
            else
            {
                decoder._mq = new MqDecoder(data, start, end);
            }

            for (int n = 0; n < segment.Passes && plane >= 1; n++, pass++)
            {
                switch (type)
                {
                    case 0:
                        decoder.Significance(plane, raw);
                        break;
                    case 1:
                        decoder.Refinement(plane, raw);
                        break;
                    default:
                        decoder.Cleanup(plane, (style & JpxCoding.Segmentation) != 0);
                        break;
                }

                if ((style & JpxCoding.Reset) != 0 && !raw)
                {
                    decoder.ResetContexts(); // D.4.2
                }

                if (++type == 3)
                {
                    type = 0;
                    plane--;
                }
            }
        }

        return decoder._values;
    }

    // Table D.7: the uniform context in state 46, the run-length context in state 3, zero coding context 0 in state 4,
    // every other in state 0; every MPS 0.
    private void ResetContexts()
    {
        Array.Clear(_contexts);
        _contexts[UniformContext] = 46 << 1;
        _contexts[RunContext] = 3 << 1;
        _contexts[0] = 4 << 1;
    }

    private int Decode(int context) => _mq!.Decode(_contexts, context);

    // D.3.1: the significance propagation pass, over coefficients not yet significant with a significant neighbour.
    private void Significance(int plane, bool raw)
    {
        int oneAndHalf = (1 << plane) | (1 << (plane - 1));
        for (int y0 = 0; y0 < _height; y0 += 4)
        {
            int rows = Math.Min(4, _height - y0);
            for (int x = 0; x < _width; x++)
            {
                int i = ((y0 + 1) * _stride) + x + 1;
                for (int y = y0; y < y0 + rows; y++, i += _stride)
                {
                    int flags = _flags[i];
                    if ((flags & Significant) != 0 || (flags & Neighbours) == 0)
                    {
                        continue;
                    }

                    if (raw ? _raw!.Bit() == 1 : Decode(_zero[flags & Neighbours]) == 1)
                    {
                        Become(i, (y * _width) + x, y, oneAndHalf, raw ? _raw!.Bit() : Sign(flags));
                    }

                    _flags[i] |= Visited;
                }
            }
        }
    }

    // D.3.3: the magnitude refinement pass, over coefficients significant before this bit-plane.
    private void Refinement(int plane, bool raw)
    {
        int half = 1 << (plane - 1);
        for (int y0 = 0; y0 < _height; y0 += 4)
        {
            int rows = Math.Min(4, _height - y0);
            for (int x = 0; x < _width; x++)
            {
                int i = ((y0 + 1) * _stride) + x + 1;
                for (int y = y0; y < y0 + rows; y++, i += _stride)
                {
                    int flags = _flags[i];
                    if ((flags & (Significant | Visited)) != Significant)
                    {
                        continue;
                    }

                    // Table D.4: the first refinement by whether any neighbour is significant, then context 16.
                    int bit = raw ? _raw!.Bit()
                        : Decode((flags & Refined) != 0 ? RefinementContexts + 2 : (flags & Neighbours) != 0 ? RefinementContexts + 1 : RefinementContexts);
                    int k = (y * _width) + x, step = bit == 1 ? half : -half;
                    _values[k] += _values[k] < 0 ? -step : step;
                    _flags[i] = flags | Refined;
                }
            }
        }
    }

    // D.3.4: the cleanup pass, over coefficients the significance pass left; a full column of four with no significant
    // neighbour is coded at once in run-length mode.
    private void Cleanup(int plane, bool segmentation)
    {
        int oneAndHalf = (1 << plane) | (1 << (plane - 1)), s = _stride;
        for (int y0 = 0; y0 < _height; y0 += 4)
        {
            int rows = Math.Min(4, _height - y0);
            for (int x = 0; x < _width; x++)
            {
                int top = ((y0 + 1) * s) + x + 1, y = y0;
                if (rows == 4 && ((_flags[top] | _flags[top + s] | _flags[top + (2 * s)] | _flags[top + (3 * s)]) & (Significant | Visited | Neighbours)) == 0)
                {
                    if (Decode(RunContext) == 0)
                    {
                        continue; // all four stay insignificant
                    }

                    int run = Decode(UniformContext) << 1;
                    run |= Decode(UniformContext);
                    y = y0 + run;
                    int i = top + (run * s);
                    Become(i, (y * _width) + x, y, oneAndHalf, Sign(_flags[i]));
                    y++;
                }

                for (int i = top + ((y - y0) * s); y < y0 + rows; y++, i += s)
                {
                    int flags = _flags[i];
                    if ((flags & (Significant | Visited)) == 0 && Decode(_zero[flags & Neighbours]) == 1)
                    {
                        Become(i, (y * _width) + x, y, oneAndHalf, Sign(flags));
                    }

                    _flags[i] &= ~Visited;
                }
            }
        }

        if (segmentation)
        {
            // D.5: a segmentation symbol, 1010, in the uniform context; what it says isn't checked.
            for (int n = 0; n < 4; n++)
            {
                Decode(UniformContext);
            }
        }
    }

    // Coefficient i becomes significant with its sign; its neighbours learn so. In vertically causal mode (D.7) a
    // stripe's last row doesn't see the next stripe's: a first row's coefficient doesn't tell the row above.
    private void Become(int i, int k, int y, int oneAndHalf, int sign)
    {
        _values[k] = sign == 1 ? -oneAndHalf : oneAndHalf;
        int s = _stride;
        _flags[i] |= Significant;
        _flags[i - 1] |= East | (sign == 1 ? EastNegative : 0);
        _flags[i + 1] |= West | (sign == 1 ? WestNegative : 0);
        _flags[i + s] |= North | (sign == 1 ? NorthNegative : 0);
        _flags[i + s - 1] |= NorthEast;
        _flags[i + s + 1] |= NorthWest;
        if (!_causal || (y & 3) != 0)
        {
            _flags[i - s] |= South | (sign == 1 ? SouthNegative : 0);
            _flags[i - s - 1] |= SouthEast;
            _flags[i - s + 1] |= SouthWest;
        }
    }

    // D.3.2: the sign, in the context its direct neighbours give it.
    private int Sign(int flags)
    {
        int entry = SignContexts[(flags & 0xF) | ((flags >> 4) & 0xF0)];
        return Decode(entry & 0x7F) ^ (entry >> 7);
    }

    // Table D.1 for one orientation, over every combination of significant neighbours.
    private static byte[] Zero(int orientation)
    {
        byte[] table = new byte[256];
        for (int bits = 0; bits < 256; bits++)
        {
            int h = ((bits & West) != 0 ? 1 : 0) + ((bits & East) != 0 ? 1 : 0);
            int v = ((bits & North) != 0 ? 1 : 0) + ((bits & South) != 0 ? 1 : 0);
            int d = int.PopCount(bits & (NorthWest | NorthEast | SouthWest | SouthEast));
            int context;
            if (orientation == 3)
            {
                int hv = h + v;
                context = d switch
                {
                    0 => hv == 0 ? 0 : hv == 1 ? 1 : 2,
                    1 => hv == 0 ? 3 : hv == 1 ? 4 : 5,
                    2 => hv == 0 ? 6 : 7,
                    _ => 8,
                };
            }
            else
            {
                // LL and LH as given; HL with h and v swapped.
                int a = orientation == 1 ? v : h, b = orientation == 1 ? h : v;
                context = a switch
                {
                    0 => b == 0 ? (d == 0 ? 0 : d == 1 ? 1 : 2) : b == 1 ? 3 : 4,
                    1 => b == 0 ? (d == 0 ? 5 : 6) : 7,
                    _ => 8,
                };
            }

            table[bits] = (byte)context;
        }

        return table;
    }

    // Tables D.2 and D.3 over every combination of the direct neighbours' significance (bits 0 to 3: north, south,
    // west, east) and signs (bits 4 to 7).
    private static byte[] Signs()
    {
        byte[] table = new byte[256];
        for (int bits = 0; bits < 256; bits++)
        {
            int Contribution(int neighbour) => (bits & (1 << neighbour)) == 0 ? 0 : (bits & (16 << neighbour)) != 0 ? -1 : 1;
            int v = Math.Clamp(Contribution(0) + Contribution(1), -1, 1), h = Math.Clamp(Contribution(2) + Contribution(3), -1, 1);
            int context = h == 0 ? (v == 0 ? 9 : 10) : 12 + (h * v); // h = 1: v 1, 0, -1 give 13, 12, 11; h = -1: 11, 12, 13
            int xor = h == 0 ? (v < 0 ? 1 : 0) : h < 0 ? 1 : 0;
            table[bits] = (byte)(context | (xor << 7));
        }

        return table;
    }

    // Raw bits of a pass the arithmetic coding bypass leaves uncoded (D.6): most significant first, a byte after 0xFF
    // holding 7; past the data, 1s, as OpenJPEG reads its padding.
    private sealed class RawDecoder(byte[] data, int start, int end)
    {
        private int _position = start, _byte, _count;

        public int Bit()
        {
            if (_count == 0)
            {
                if (_byte == 0xFF)
                {
                    int next = _position < end ? data[_position] : 0xFF;
                    if (next > 0x8F)
                    {
                        _count = 8; // a marker, or the end: 1s
                    }
                    else
                    {
                        _byte = next;
                        _position++;
                        _count = 7;
                    }
                }
                else
                {
                    _byte = _position < end ? data[_position] : 0xFF;
                    _position++;
                    _count = 8;
                }
            }

            _count--;
            return (_byte >> _count) & 1;
        }
    }
}
