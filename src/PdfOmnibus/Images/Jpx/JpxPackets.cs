namespace PdfOmnibus.Images.Jpx;

/// <summary>
/// A tag tree (T.800, B.10.2): a value for each code-block of a precinct's band, coded from the root down, each node
/// the least of its children's. Values are learned a threshold at a time, so each node keeps the least value it could
/// still have.
/// </summary>
internal sealed class JpxTagTree
{
    private readonly int[] _widths;
    private readonly int[][] _values, _lows;

    public JpxTagTree(int width, int height)
    {
        List<int> widths = [];
        List<int[]> values = [], lows = [];
        if (width > 0 && height > 0)
        {
            while (true)
            {
                widths.Add(width);
                int[] level = new int[width * height];
                Array.Fill(level, int.MaxValue);
                values.Add(level);
                lows.Add(new int[width * height]);
                if (width == 1 && height == 1)
                {
                    break;
                }

                width = (width + 1) / 2;
                height = (height + 1) / 2;
            }
        }

        _widths = [.. widths];
        _values = [.. values];
        _lows = [.. lows];
    }

    /// <summary>Whether leaf (<paramref name="x"/>, <paramref name="y"/>)'s value is below
    /// <paramref name="threshold"/>, reading what bits that takes.</summary>
    public bool Decode(JpxBitReader bits, int x, int y, int threshold)
    {
        int low = 0;
        for (int level = _widths.Length - 1; level >= 0; level--)
        {
            int i = ((y >> level) * _widths[level]) + (x >> level);
            int[] values = _values[level], lows = _lows[level];
            if (low > lows[i])
            {
                lows[i] = low;
            }
            else
            {
                low = lows[i];
            }

            while (low < threshold && low < values[i])
            {
                if (bits.Bit() == 1)
                {
                    values[i] = low;
                }
                else
                {
                    low++;
                }
            }

            lows[i] = low;
        }

        return _values[0][(y * _widths[0]) + x] < threshold;
    }

    /// <summary>Leaf (<paramref name="x"/>, <paramref name="y"/>)'s value, reading all the bits it takes.</summary>
    public int Value(JpxBitReader bits, int x, int y)
    {
        int threshold = 1;
        while (!Decode(bits, x, y, threshold))
        {
            threshold++;
        }

        return threshold - 1;
    }
}

/// <summary>Bits of a packet header (B.10.1): most significant first; after a byte of 0xFF, the next holds 7, its top
/// bit stuffed. Reading past its data's end fails with <see cref="EndOfStreamException"/>.</summary>
internal sealed class JpxBitReader(byte[] data, int start, int end)
{
    private int _buffer, _count;

    public int Position { get; private set; } = start;

    public int Bit()
    {
        if (_count == 0)
        {
            ByteIn();
        }

        _count--;
        return (_buffer >> _count) & 1;
    }

    public int Bits(int n)
    {
        int value = 0;
        for (int i = 0; i < n; i++)
        {
            value = (value << 1) | Bit();
        }

        return value;
    }

    /// <summary>To the next byte, reading past the stuffed byte after a last byte of 0xFF (B.10.1).</summary>
    public void Align()
    {
        if ((_buffer & 0xFF) == 0xFF)
        {
            ByteIn();
        }

        _count = 0;
    }

    private void ByteIn()
    {
        if (Position >= end)
        {
            throw new EndOfStreamException();
        }

        _buffer = ((_buffer << 8) & 0xFFFF) | data[Position++];
        _count = (_buffer & 0xFF00) == 0xFF00 ? 7 : 8;
    }
}

/// <summary>
/// Reads a tile's packets (T.800, B.9 to B.12): in their progression order, with POC's changes, each packet's header
/// (inline, or packed in PPM or PPT) giving each code-block of its precinct the coding passes and bytes its body brings.
/// </summary>
internal static class JpxPackets
{
    /// <summary>
    /// The packets of <paramref name="tile"/>, from its data (its tile-parts' data together) and, when given, its packed
    /// packet headers. Data that ends before the last packet does leaves the code-blocks with what came before;
    /// <paramref name="differences"/> says so.
    /// </summary>
    public static void Read(JpxTile tile, byte[] data, byte[]? headers, List<string> differences)
    {
        var body = new Cursor(data);
        var packed = headers is null ? null : new Cursor(headers);
        try
        {
            foreach (var (l, r, c, k) in Order(tile))
            {
                JpxPrecinct precinct = tile.Components[c].Resolutions[r].Precinct(k);
                if (l < precinct.NextLayer)
                {
                    continue; // sent by an earlier progression (A.6.6)
                }

                precinct.NextLayer = l + 1;
                if (tile.Defaults.Sop && body.Left >= 6 && data[body.Position] == 0xFF && data[body.Position + 1] == 0x91)
                {
                    body.Position += 6; // SOP (A.8.1)
                }

                Cursor header = packed ?? body;
                var bits = new JpxBitReader(header.Data, header.Position, header.Data.Length);
                var contributions = Header(bits, precinct, l, tile.Components[c].Coding.BlockStyle);
                header.Position = bits.Position;
                if (tile.Defaults.Eph)
                {
                    if (header.Left >= 2 && header.Data[header.Position] == 0xFF && header.Data[header.Position + 1] == 0x92)
                    {
                        header.Position += 2; // EPH (A.8.2)
                    }
                    else
                    {
                        differences.Add("a packet header without its EPH marker");
                    }
                }

                for (int i = 0; i < contributions.Count; i++)
                {
                    var (block, length) = contributions[i];
                    if (length > body.Left)
                    {
                        // As OpenJPEG reads data cut short (t2.c, not strict): this code-block and the packet's
                        // later ones lose all their data, earlier layers' too.
                        for (int j = i; j < contributions.Count; j++)
                        {
                            contributions[j].Block.Chunks.Clear();
                            contributions[j].Block.Passes = 0;
                        }

                        body.Position = data.Length;
                        throw new EndOfStreamException();
                    }

                    block.Chunks.Add((body.Position, length));
                    body.Position += length;
                }
            }
        }
        catch (EndOfStreamException)
        {
            differences.Add("a tile's data ending before its last packet");
        }
    }

    // A packet header (B.10): an empty packet's 0, or a 1, then for each code-block of each band in raster order whether
    // it is included, its zero bit-planes when first included, its new coding passes, Lblock's increase and the length
    // of what each codeword segment it reaches gets.
    private static List<(JpxCodeBlock Block, int Length)> Header(JpxBitReader bits, JpxPrecinct precinct, int layer, int style)
    {
        List<(JpxCodeBlock, int)> contributions = [];
        if (bits.Bit() == 0)
        {
            bits.Align();
            return contributions;
        }

        foreach (JpxPrecinctBand band in precinct.Bands)
        {
            for (int i = 0; i < band.Blocks.Length; i++)
            {
                JpxCodeBlock block = band.Blocks[i];
                int x = i % band.BlocksWide, y = i / band.BlocksWide;
                bool first = !block.Included;
                bool included = first ? band.Inclusion.Decode(bits, x, y, layer + 1) : bits.Bit() == 1;
                if (!included)
                {
                    continue;
                }

                if (first)
                {
                    block.ZeroPlanes = band.ZeroPlanes.Value(bits, x, y);
                    block.Included = true;
                }

                int passes = Passes(bits);
                while (bits.Bit() == 1)
                {
                    block.LengthBits++;
                }

                if (block.Segments.Count == 0 || block.Segments[^1].Passes == block.Segments[^1].MaxPasses)
                {
                    block.Segments.Add(new JpxSegment(MaxPasses(block, style)));
                }

                block.Passes += passes;
                int total = 0;
                while (true)
                {
                    JpxSegment segment = block.Segments[^1];
                    int added = Math.Min(segment.MaxPasses - segment.Passes, passes);
                    int lengthBits = block.LengthBits + Log2(added);
                    if (lengthBits > 31)
                    {
                        throw new FormatException($"A packet header gives a code-block's length in {lengthBits} bits.");
                    }

                    int length = bits.Bits(lengthBits);
                    segment.Passes += added;
                    segment.Length += length;
                    total += length;
                    passes -= added;
                    if (passes == 0)
                    {
                        break;
                    }

                    block.Segments.Add(new JpxSegment(MaxPasses(block, style)));
                }

                contributions.Add((block, total));
            }
        }

        bits.Align();
        return contributions;
    }

    // The coding passes a codeword segment holds (B.10.7.1, D.6): one each when every pass is terminated; with the
    // arithmetic coding bypass, the first ten, then two raw (significance and refinement) and one cleanup in turn; else
    // all of them.
    private static int MaxPasses(JpxCodeBlock block, int style)
    {
        if ((style & JpxCoding.TerminateAll) != 0)
        {
            return 1;
        }

        if ((style & JpxCoding.Bypass) != 0)
        {
            return block.Segments.Count == 0 ? 10 : block.Segments[^1].MaxPasses is 1 or 10 ? 2 : 1;
        }

        return 109;
    }

    // The number of coding passes (Table B.4).
    private static int Passes(JpxBitReader bits)
    {
        if (bits.Bit() == 0)
        {
            return 1;
        }

        if (bits.Bit() == 0)
        {
            return 2;
        }

        int n = bits.Bits(2);
        if (n != 3)
        {
            return 3 + n;
        }

        n = bits.Bits(5);
        return n != 31 ? 6 + n : 37 + bits.Bits(7);
    }

    private static int Log2(int n) => 31 - int.LeadingZeroCount(n);

    /// <summary>
    /// The packets of a tile in order (B.12): each progression of its POC in turn, or COD's alone, as layer, resolution,
    /// component and precinct. Position-driven orders take each precinct where B.12.1.3 to B.12.1.5's walk over the
    /// reference grid first reaches it.
    /// </summary>
    public static IEnumerable<(int Layer, int Resolution, int Component, int Precinct)> Order(JpxTile tile)
    {
        int layers = tile.Defaults.Layers, components = tile.Components.Length;
        int resolutions = tile.Components.Max(c => c.Resolutions.Length);
        IReadOnlyList<JpxProgression> progressions = tile.Progressions.Count > 0
            ? tile.Progressions
            : [new JpxProgression(0, 0, layers, resolutions, components, tile.Defaults.Order)];
        foreach (JpxProgression progression in progressions)
        {
            int le = Math.Min(progression.LayerEnd, layers), re = Math.Min(progression.ResolutionEnd, resolutions);
            int rs = progression.ResolutionStart, cs = progression.ComponentStart, ce = Math.Min(progression.ComponentEnd, components);
            switch (progression.Order)
            {
                case 0: // LRCP
                    for (int l = 0; l < le; l++)
                    {
                        for (int r = rs; r < re; r++)
                        {
                            for (int c = cs; c < ce; c++)
                            {
                                foreach (int k in Precincts(tile, c, r))
                                {
                                    yield return (l, r, c, k);
                                }
                            }
                        }
                    }

                    break;
                case 1: // RLCP
                    for (int r = rs; r < re; r++)
                    {
                        for (int l = 0; l < le; l++)
                        {
                            for (int c = cs; c < ce; c++)
                            {
                                foreach (int k in Precincts(tile, c, r))
                                {
                                    yield return (l, r, c, k);
                                }
                            }
                        }
                    }

                    break;
                default: // RPCL, PCRL, CPRL
                    List<(long A, long B, long C, long D, int R, int Comp, int K)> places = [];
                    for (int c = cs; c < ce; c++)
                    {
                        for (int r = rs; r < Math.Min(re, tile.Components[c].Resolutions.Length); r++)
                        {
                            foreach (var (k, x, y) in Places(tile, c, r))
                            {
                                places.Add(progression.Order switch
                                {
                                    2 => (r, y, x, c, r, c, k),
                                    3 => (y, x, c, r, r, c, k),
                                    _ => (c, y, x, r, r, c, k),
                                });
                            }
                        }
                    }

                    places.Sort((a, b) => (a.A, a.B, a.C, a.D).CompareTo((b.A, b.B, b.C, b.D)));
                    foreach (var place in places)
                    {
                        for (int l = 0; l < le; l++)
                        {
                            yield return (l, place.R, place.Comp, place.K);
                        }
                    }

                    break;
            }
        }
    }

    private static IEnumerable<int> Precincts(JpxTile tile, int c, int r)
    {
        JpxResolution[] resolutions = tile.Components[c].Resolutions;
        int count = r < resolutions.Length ? resolutions[r].PrecinctsWide * resolutions[r].PrecinctsHigh : 0;
        for (int k = 0; k < count; k++)
        {
            yield return k;
        }
    }

    // Where on the reference grid B.12.1.3's walk first meets each precinct of resolution r of component c: at a
    // multiple of XRsiz 2^(PPx + NL - r), or at the tile's left edge for a first precinct that doesn't start on one;
    // likewise down.
    private static IEnumerable<(int K, long X, long Y)> Places(JpxTile tile, int c, int r)
    {
        JpxTileComponent component = tile.Components[c];
        JpxResolution resolution = component.Resolutions[r];
        int down = component.Coding.Levels - r;
        long scaleX = (long)component.Info.Dx << down, scaleY = (long)component.Info.Dy << down;
        for (int j = 0; j < resolution.PrecinctsHigh; j++)
        {
            long y = j == 0 && resolution.Y0 % (1L << resolution.PrecinctHeight) != 0
                ? tile.Y0
                : (((long)(resolution.Y0 >> resolution.PrecinctHeight) + j) << resolution.PrecinctHeight) * scaleY;
            for (int i = 0; i < resolution.PrecinctsWide; i++)
            {
                long x = i == 0 && resolution.X0 % (1L << resolution.PrecinctWidth) != 0
                    ? tile.X0
                    : (((long)(resolution.X0 >> resolution.PrecinctWidth) + i) << resolution.PrecinctWidth) * scaleX;
                yield return ((j * resolution.PrecinctsWide) + i, x, y);
            }
        }
    }

    private sealed class Cursor(byte[] data)
    {
        public byte[] Data { get; } = data;

        public int Position { get; set; }

        public int Left => Data.Length - Position;
    }
}
