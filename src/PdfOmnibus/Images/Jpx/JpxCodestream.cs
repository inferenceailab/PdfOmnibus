using System.Buffers.Binary;

namespace PdfOmnibus.Images.Jpx;

/// <summary>A component of the image (SIZ, T.800 A.5.1): its bit depth, whether signed, its sub-sampling.</summary>
internal readonly record struct JpxComponentInfo(int Precision, bool Signed, int Dx, int Dy);

/// <summary>
/// How a tile-component is coded (COD and COC, A.6.1 and A.6.2): decomposition levels, code-block size exponents
/// (xcb, ycb), code-block style, the wavelet, and each resolution's precinct size exponents (PPx, PPy).
/// </summary>
internal sealed record JpxCoding(int Levels, int BlockWidth, int BlockHeight, int BlockStyle, bool Reversible, byte[] Precincts)
{
    /// <summary>Code-block style bits (Table A.19).</summary>
    public const int Bypass = 1, Reset = 2, TerminateAll = 4, VerticallyCausal = 8, Predictable = 16, Segmentation = 32;

    /// <summary>PPx of resolution <paramref name="r"/>.</summary>
    public int PrecinctWidth(int r) => Precincts[r] & 0xF;

    /// <summary>PPy of resolution <paramref name="r"/>.</summary>
    public int PrecinctHeight(int r) => Precincts[r] >> 4;
}

/// <summary>The coding style for every component (COD, A.6.1): SOP and EPH markers, progression order, layers, the
/// multiple component transform, and the default <see cref="JpxCoding"/>.</summary>
internal sealed record JpxDefaults(bool Sop, bool Eph, int Order, int Layers, bool Mct, JpxCoding Coding);

/// <summary>Quantization (QCD and QCC, A.6.4 and A.6.5): none (0), scalar derived (1) or expounded (2), guard bits,
/// and each sub-band's exponent and mantissa (one for derived quantization).</summary>
internal sealed record JpxQuantization(int Style, int GuardBits, (int Exponent, int Mantissa)[] Steps);

/// <summary>One progression of a POC marker segment (A.6.6): from resolution and component, to layer, resolution and
/// component (exclusive), in an order.</summary>
internal readonly record struct JpxProgression(int ResolutionStart, int ComponentStart, int LayerEnd, int ResolutionEnd, int ComponentEnd, int Order);

/// <summary>The marker segments of a header, main or tile-part, that the decoding of a tile takes (A.6.1).</summary>
internal sealed class JpxParameters
{
    public JpxDefaults? Defaults { get; set; }

    public Dictionary<int, JpxCoding> Codings { get; } = [];

    public JpxQuantization? Quantization { get; set; }

    public Dictionary<int, JpxQuantization> Quantizations { get; } = [];

    public Dictionary<int, int> Shifts { get; } = [];

    public List<JpxProgression> Progressions { get; } = [];
}

/// <summary>A tile-part (A.4.2): its tile, its packed packet headers (PPT) and where its data is.</summary>
internal sealed record JpxTilePart(int Tile, int Index, List<(int Index, int Start, int End)> PackedHeaders, int Start, int End);

/// <summary>
/// The codestream's syntax (ITU-T T.800, Annex A): the main header (SIZ, COD, COC, QCD, QCC, RGN, POC, PPM; TLM, PLM,
/// CRG, COM and others read past), then tile-parts, each a header (SOT; COD, COC, QCD, QCC, RGN in a tile's first;
/// POC, PPT, PLT, COM in any) and its data after SOD, to EOC.
/// </summary>
internal sealed class JpxCodestream
{
    // Limits, against data that would make the decoder take too long or too much memory.
    private const long MaxSamples = 1L << 28;

    private JpxCodestream(byte[] data) => Data = data;

    /// <summary>The data the codestream is in.</summary>
    public byte[] Data { get; }

    /// <summary>The reference grid's size (Xsiz, Ysiz) and the image area's offset (XOsiz, YOsiz) (B.2).</summary>
    public int Width { get; private set; }

    public int Height { get; private set; }

    public int X0 { get; private set; }

    public int Y0 { get; private set; }

    /// <summary>The tiles' size and offset (XTsiz, YTsiz, XTOsiz, YTOsiz) (B.3).</summary>
    public int TileWidth { get; private set; }

    public int TileHeight { get; private set; }

    public int TileX0 { get; private set; }

    public int TileY0 { get; private set; }

    public int TilesWide { get; private set; }

    public int TilesHigh { get; private set; }

    public JpxComponentInfo[] Components { get; private set; } = [];

    public JpxParameters Main { get; } = new();

    /// <summary>The main header's packed packet headers (PPM), each tile-part's in codestream order.</summary>
    public List<byte[]> PackedTileParts { get; } = [];

    /// <summary>Each tile's parameters from its tile-part headers.</summary>
    public Dictionary<int, JpxParameters> TileParameters { get; } = [];

    public List<JpxTilePart> TileParts { get; } = [];

    /// <summary>What the decoder read past or made do with, which viewers may read differently.</summary>
    public List<string> Differences { get; } = [];

    /// <summary>Reads the codestream from <paramref name="start"/> to <paramref name="end"/>.</summary>
    /// <exception cref="FormatException">It is damaged.</exception>
    /// <exception cref="NotSupportedException">It uses what PdfOmnibus doesn't decode, or is too large.</exception>
    public static JpxCodestream Read(byte[] data, int start, int end)
    {
        var codestream = new JpxCodestream(data);
        codestream.Parse(start, end);
        return codestream;
    }

    private void Parse(int start, int end)
    {
        var reader = new Reader(Data, start, end);
        if (reader.Marker() != 0xFF4F)
        {
            throw new FormatException("The codestream doesn't start with SOC.");
        }

        if (reader.Marker() != 0xFF51)
        {
            throw new FormatException("The codestream's SOC isn't followed by SIZ.");
        }

        Size(reader.Segment());
        List<(int Index, byte[] Data)> ppm = [];
        while (true)
        {
            int marker = reader.Marker();
            if (marker == 0xFF90)
            {
                break; // SOT: the first tile-part
            }

            if (marker == 0xFFD9)
            {
                throw new FormatException("The codestream ends before its first tile-part.");
            }

            if (marker is >= 0xFF30 and <= 0xFF3F)
            {
                continue; // markers without a segment (A.1.4)
            }

            var segment = reader.Segment();
            if (marker == 0xFF60)
            {
                if (segment.Length < 1)
                {
                    throw new FormatException("A PPM marker segment is empty.");
                }

                ppm.Add((segment[0], segment[1..].ToArray()));
            }
            else
            {
                Parameter(marker, segment, Main);
            }
        }

        if (Main.Defaults is null || Main.Quantization is null)
        {
            throw new FormatException("The main header has no COD or no QCD marker segment.");
        }

        if (ppm.Count > 0)
        {
            Packed(ppm);
        }

        TileParts.Clear();
        HashSet<int> seen = [];
        int at = reader.Position - 2; // SOT's start
        while (true)
        {
            // SOT (A.4.2): Lsot, Isot, Psot, TPsot, TNsot.
            var sot = reader.Segment();
            if (sot.Length < 8)
            {
                throw new FormatException("An SOT marker segment is cut short.");
            }

            int tile = BinaryPrimitives.ReadUInt16BigEndian(sot);
            long length = BinaryPrimitives.ReadUInt32BigEndian(sot[2..]);
            int part = sot[6];
            if (tile >= TilesWide * TilesHigh)
            {
                throw new FormatException($"A tile-part is of tile {tile}, of {TilesWide * TilesHigh}.");
            }

            bool first = seen.Add(tile);
            var parameters = TileParameters.TryGetValue(tile, out JpxParameters? found) ? found : TileParameters[tile] = new JpxParameters();
            List<(int Index, int Start, int End)> ppt = [];
            int marker;
            while ((marker = reader.Marker()) != 0xFF93)
            {
                if (marker is >= 0xFF30 and <= 0xFF3F)
                {
                    continue;
                }

                int segmentStart = reader.Position;
                var segment = reader.Segment();
                if (marker == 0xFF61)
                {
                    if (segment.Length < 1)
                    {
                        throw new FormatException("A PPT marker segment is empty.");
                    }

                    ppt.Add((segment[0], segmentStart + 3, segmentStart + 2 + segment.Length));
                }
                else if (marker is 0xFF52 or 0xFF53 or 0xFF5C or 0xFF5D or 0xFF5E && !first)
                {
                    Differences.Add("coding or quantization parameters in a tile-part other than a tile's first");
                }
                else
                {
                    Parameter(marker, segment, parameters);
                }
            }

            // The data after SOD, to Psot's end; a Psot of 0 runs to EOC (A.4.2).
            long stop = length == 0 ? end : at + length;
            if (stop > end || stop < reader.Position)
            {
                Differences.Add("a tile-part longer than the data left");
                stop = end;
            }

            if (length == 0 && end - reader.Position >= 2 && Data[end - 2] == 0xFF && Data[end - 1] == 0xD9)
            {
                stop = end - 2;
            }

            TileParts.Add(new JpxTilePart(tile, part, ppt, reader.Position, (int)stop));
            reader.Position = (int)stop;
            if (reader.Position >= end - 1)
            {
                if (length != 0)
                {
                    Differences.Add("no EOC marker");
                }

                break;
            }

            at = reader.Position;
            marker = reader.Marker();
            if (marker == 0xFFD9)
            {
                if (reader.Position < end)
                {
                    Differences.Add("data after the EOC marker");
                }

                break;
            }

            if (marker != 0xFF90)
            {
                throw new FormatException($"A tile-part is followed by marker {marker:X4}, not SOT or EOC.");
            }
        }

        for (int tile = 0; tile < TilesWide * TilesHigh; tile++)
        {
            if (!seen.Contains(tile))
            {
                Differences.Add("tiles without data");
                break;
            }
        }
    }

    // SIZ (A.5.1): the reference grid, the tiles, the components.
    private void Size(ReadOnlySpan<byte> siz)
    {
        if (siz.Length < 38)
        {
            throw new FormatException("The SIZ marker segment is cut short.");
        }

        // Rsiz (Table A.10): capabilities of Part 2, or extended ones a CAP marker segment lists, which viewers support
        // unevenly (docs/research/jpx-redaction.md, 9.1).
        int capabilities = BinaryPrimitives.ReadUInt16BigEndian(siz);
        if ((capabilities & 0xC000) != 0)
        {
            throw new NotSupportedException("The codestream uses capabilities of ISO/IEC 15444-2 or extended ones (Rsiz), which PdfOmnibus doesn't decode.");
        }

        uint[] values = new uint[8];
        for (int i = 0; i < 8; i++)
        {
            values[i] = BinaryPrimitives.ReadUInt32BigEndian(siz[(2 + (4 * i))..]);
        }

        long width = values[0], height = values[1], x0 = values[2], y0 = values[3], tileWidth = values[4], tileHeight = values[5], tileX0 = values[6], tileY0 = values[7];
        int count = BinaryPrimitives.ReadUInt16BigEndian(siz[34..]);
        if (width <= x0 || height <= y0 || tileWidth == 0 || tileHeight == 0 || tileX0 > x0 || tileY0 > y0
            || tileX0 + tileWidth <= x0 || tileY0 + tileHeight <= y0 || width > int.MaxValue || height > int.MaxValue
            || tileWidth > int.MaxValue || tileHeight > int.MaxValue)
        {
            throw new FormatException($"The SIZ marker segment's grid ({width} by {height} from {x0}, {y0}; tiles {tileWidth} by {tileHeight} from {tileX0}, {tileY0}) is impossible.");
        }

        if (count is 0 or > 16384 || siz.Length < 36 + (3 * count))
        {
            throw new FormatException($"The SIZ marker segment has {count} components.");
        }

        Width = (int)width;
        Height = (int)height;
        X0 = (int)x0;
        Y0 = (int)y0;
        TileWidth = (int)tileWidth;
        TileHeight = (int)tileHeight;
        TileX0 = (int)tileX0;
        TileY0 = (int)tileY0;
        TilesWide = (int)((width - tileX0 + tileWidth - 1) / tileWidth);
        TilesHigh = (int)((height - tileY0 + tileHeight - 1) / tileHeight);
        if ((long)TilesWide * TilesHigh > 65535)
        {
            throw new FormatException($"The image has {(long)TilesWide * TilesHigh} tiles, more than tile-parts can number.");
        }

        Components = new JpxComponentInfo[count];
        long samples = 0;
        for (int c = 0; c < count; c++)
        {
            int ssiz = siz[36 + (3 * c)], dx = siz[37 + (3 * c)], dy = siz[38 + (3 * c)];
            int precision = (ssiz & 0x7F) + 1;
            if (dx == 0 || dy == 0)
            {
                throw new FormatException($"Component {c} is sub-sampled by {dx} by {dy}.");
            }

            if (precision > 31)
            {
                throw new NotSupportedException($"Component {c} is {precision} bits deep, more than PdfOmnibus decodes (31).");
            }

            Components[c] = new JpxComponentInfo(precision, (ssiz & 0x80) != 0, dx, dy);
            samples += (Ceil(width, dx) - Ceil(x0, dx)) * (Ceil(height, dy) - Ceil(y0, dy));
        }

        if (samples > MaxSamples)
        {
            throw new NotSupportedException($"The image has {samples} samples, more than PdfOmnibus decodes ({MaxSamples}).");
        }
    }

    // A marker segment of the main header or a tile-part header that sets parameters.
    private void Parameter(int marker, ReadOnlySpan<byte> segment, JpxParameters parameters)
    {
        int componentBytes = Components.Length < 257 ? 1 : 2;
        int Component(ReadOnlySpan<byte> at)
        {
            if (at.Length < componentBytes)
            {
                throw new FormatException($"Marker segment {marker:X4} is cut short.");
            }

            int c = componentBytes == 1 ? at[0] : BinaryPrimitives.ReadUInt16BigEndian(at);
            if (c >= Components.Length)
            {
                throw new FormatException($"Marker segment {marker:X4} is for component {c}, of {Components.Length}.");
            }

            return c;
        }

        switch (marker)
        {
            case 0xFF52: // COD (A.6.1)
                if (segment.Length < 5)
                {
                    throw new FormatException("A COD marker segment is cut short.");
                }

                int order = segment[1], layers = BinaryPrimitives.ReadUInt16BigEndian(segment[2..]), mct = segment[4];
                if (order > 4 || layers == 0)
                {
                    throw new FormatException($"A COD marker segment has progression order {order} and {layers} layers.");
                }

                if ((segment[0] & 0xF8) != 0)
                {
                    throw new NotSupportedException("The codestream's COD uses coding styles of ISO/IEC 15444-2.");
                }

                parameters.Defaults = new JpxDefaults((segment[0] & 2) != 0, (segment[0] & 4) != 0, order, layers, mct != 0, Coding(segment[5..], (segment[0] & 1) != 0));
                if (mct > 1)
                {
                    throw new NotSupportedException($"The codestream uses multiple component transform {mct}, of ISO/IEC 15444-2.");
                }

                break;
            case 0xFF53: // COC (A.6.2)
                int coded = Component(segment);
                if (segment.Length < componentBytes + 1)
                {
                    throw new FormatException("A COC marker segment is cut short.");
                }

                parameters.Codings[coded] = Coding(segment[(componentBytes + 1)..], (segment[componentBytes] & 1) != 0);
                break;
            case 0xFF5C: // QCD (A.6.4)
                parameters.Quantization = Quantization(segment);
                break;
            case 0xFF5D: // QCC (A.6.5)
                parameters.Quantizations[Component(segment)] = Quantization(segment[componentBytes..]);
                break;
            case 0xFF5E: // RGN (A.6.3): implicit (max-shift) only
                int shifted = Component(segment);
                if (segment.Length < componentBytes + 2 || segment[componentBytes] != 0)
                {
                    throw new FormatException("An RGN marker segment is cut short or of a style T.800 doesn't define.");
                }

                parameters.Shifts[shifted] = segment[componentBytes + 1];
                break;
            case 0xFF5F: // POC (A.6.6)
                int size = 5 + (2 * componentBytes);
                if (segment.Length < size)
                {
                    throw new FormatException("A POC marker segment is cut short.");
                }

                for (int at = 0; at + size <= segment.Length; at += size)
                {
                    var entry = segment[at..];
                    int cs = componentBytes == 1 ? entry[1] : BinaryPrimitives.ReadUInt16BigEndian(entry[1..]);
                    int le = BinaryPrimitives.ReadUInt16BigEndian(entry[(1 + componentBytes)..]);
                    int re = entry[3 + componentBytes];
                    int ce = componentBytes == 1 ? entry[4 + componentBytes] : BinaryPrimitives.ReadUInt16BigEndian(entry[(4 + componentBytes)..]);
                    int po = entry[4 + (2 * componentBytes)];
                    if (po > 4)
                    {
                        throw new FormatException($"A POC marker segment has progression order {po}.");
                    }

                    parameters.Progressions.Add(new JpxProgression(entry[0], cs, le, re, ce == 0 && componentBytes == 1 ? 256 : ce, po));
                }

                break;
            case 0xFF50:
                throw new NotSupportedException("The codestream lists extended capabilities (CAP), which PdfOmnibus doesn't decode.");
            case 0xFF55 or 0xFF57 or 0xFF58 or 0xFF59 or 0xFF63 or 0xFF64:
                break; // TLM, PLM, PLT, CPF, CRG, COM: nothing the decoding takes
            case >= 0xFF70 and <= 0xFF7F:
                throw new NotSupportedException($"The codestream uses marker {marker:X4} of ISO/IEC 15444-2, which PdfOmnibus doesn't decode.");
            default:
                Differences.Add($"marker {marker:X4}, which T.800 doesn't define");
                break;
        }
    }

    // SPcod or SPcoc (Table A.15): levels, code-block size, style, transform, then precinct sizes when defined.
    private static JpxCoding Coding(ReadOnlySpan<byte> sp, bool precincts)
    {
        if (sp.Length < 5)
        {
            throw new FormatException("A COD or COC marker segment is cut short.");
        }

        int levels = sp[0], width = sp[1] + 2, height = sp[2] + 2, style = sp[3], transform = sp[4];
        if (levels > 32 || width > 10 || height > 10 || width + height > 12)
        {
            throw new FormatException($"A COD or COC marker segment has {levels} levels and code-blocks of 2^{width} by 2^{height}.");
        }

        if ((style & 0x40) != 0)
        {
            throw new NotSupportedException("The codestream uses HT code-blocks (ISO/IEC 15444-15), which PdfOmnibus doesn't decode.");
        }

        if (transform > 1)
        {
            throw new NotSupportedException($"The codestream uses wavelet transform {transform}, of ISO/IEC 15444-2.");
        }

        byte[] sizes = new byte[levels + 1];
        for (int r = 0; r <= levels; r++)
        {
            if (!precincts)
            {
                sizes[r] = 0xFF; // 2^15 by 2^15
            }
            else if (sp.Length < 6 + r)
            {
                throw new FormatException("A COD or COC marker segment is cut short of its precinct sizes.");
            }
            else
            {
                sizes[r] = sp[5 + r];
                if (r > 0 && ((sizes[r] & 0xF) == 0 || (sizes[r] >> 4) == 0))
                {
                    throw new FormatException("A precinct of a resolution above the lowest is 1 sample wide or high.");
                }
            }
        }

        return new JpxCoding(levels, width, height, style & 0x3F, transform == 1, sizes);
    }

    // Sqcd and SPqcd (Tables A.28 to A.30).
    private static JpxQuantization Quantization(ReadOnlySpan<byte> segment)
    {
        if (segment.Length < 1)
        {
            throw new FormatException("A QCD or QCC marker segment is cut short.");
        }

        int style = segment[0] & 0x1F, guard = segment[0] >> 5;
        var steps = new List<(int, int)>();
        if (style == 0)
        {
            for (int at = 1; at < segment.Length; at++)
            {
                steps.Add((segment[at] >> 3, 0));
            }
        }
        else if (style is 1 or 2)
        {
            for (int at = 1; at + 2 <= segment.Length; at += 2)
            {
                int value = BinaryPrimitives.ReadUInt16BigEndian(segment[at..]);
                steps.Add((value >> 11, value & 0x7FF));
            }
        }
        else
        {
            throw new FormatException($"A QCD or QCC marker segment has quantization style {style}.");
        }

        if (steps.Count == 0)
        {
            throw new FormatException("A QCD or QCC marker segment has no step sizes.");
        }

        return new JpxQuantization(style, guard, [.. steps]);
    }

    // PPM (A.7.4): the segments in order of Zppm, together a series of Nppm and as many bytes of packed headers, one for
    // each tile-part in codestream order; Nppm may run on from one marker segment to the next.
    private void Packed(List<(int Index, byte[] Data)> ppm)
    {
        byte[] all = [.. ppm.OrderBy(p => p.Index).SelectMany(p => p.Data)];
        for (int at = 0; at < all.Length;)
        {
            if (all.Length - at < 4)
            {
                throw new FormatException("A PPM marker segment is cut short.");
            }

            long length = BinaryPrimitives.ReadUInt32BigEndian(all.AsSpan(at));
            at += 4;
            if (length > all.Length - at)
            {
                throw new FormatException("A PPM marker segment is cut short.");
            }

            PackedTileParts.Add(all[at..(at + (int)length)]);
            at += (int)length;
        }
    }

    private static long Ceil(long a, long b) => (a + b - 1) / b;

    // The codestream's bytes: markers, and marker segments with their lengths.
    private sealed class Reader(byte[] data, int start, int end)
    {
        public int Position { get; set; } = start;

        public int Marker()
        {
            if (end - Position < 2)
            {
                throw new FormatException("The codestream ends inside a header.");
            }

            int marker = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(Position));
            if ((marker & 0xFF00) != 0xFF00)
            {
                throw new FormatException($"The codestream has {marker:X4} where a marker belongs.");
            }

            Position += 2;
            return marker;
        }

        public ReadOnlySpan<byte> Segment()
        {
            if (end - Position < 2)
            {
                throw new FormatException("The codestream ends inside a header.");
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(Position));
            if (length < 2 || length > end - Position)
            {
                throw new FormatException($"A marker segment's length ({length}) runs past the codestream's end.");
            }

            var segment = data.AsSpan(Position + 2, length - 2);
            Position += length;
            return segment;
        }
    }
}
