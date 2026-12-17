using PdfOmnibus.Images.Ccitt;

namespace PdfOmnibus.Images.Jbig2;

/// <summary>
/// Decodes JBIG2 data as the JBIG2Decode filter does (ISO 32000-1, 7.4.7): the segments of /JBIG2Globals, then the
/// stream's, in the embedded organisation (ITU-T T.88, Annex D.3: segment headers each followed by their data, no file
/// header), make one page. Its bitmap is 1 for black; the filter's samples are the other way round, 1 for white.
/// </summary>
/// <remarks>
/// <para>Every segment type PDF may hold: page information and striping, end of stripe and of page (7.4.8 to 7.4.10);
/// generic regions, arithmetic (templates 0 to 3, adaptive pixels, typical prediction) or MMR (6.2, 7.4.6), of known or
/// unknown length (7.2.7); generic refinement regions with typical prediction (6.3, 7.4.7); symbol dictionaries, direct,
/// refined or aggregated, arithmetic or Huffman-coded, retaining and reusing bitmap coding contexts (6.5, 7.4.2); text
/// regions with refinement, arithmetic or Huffman-coded (6.4, 7.4.3); pattern dictionaries and halftone regions with
/// skipping (6.6, 6.7, 7.4.4, 7.4.5); the standard Huffman tables and tables segments (Annex B, 7.4.13); immediate and
/// intermediate regions, combined as Table 1 says. A JBIG2 file header before the segments, which PDF leaves out, is
/// read past and reported (<see cref="Jbig2Decoding"/>).</para>
/// <para>Strict where data is wrong: a segment that runs past the data, a reference to a symbol or pattern that doesn't
/// exist, or a field out of its range fails with <see cref="FormatException"/>; colour extension and extended templates
/// fail with <see cref="NotSupportedException"/>, naming them.</para>
/// </remarks>
internal static partial class Jbig2Decoder
{
    /// <summary>The page bitmap of the stream <paramref name="data"/> after <paramref name="globals"/>.</summary>
    /// <exception cref="FormatException">The data is damaged.</exception>
    /// <exception cref="NotSupportedException">The data uses what PdfOmnibus doesn't decode, or is too large.</exception>
    public static Jbig2Bitmap Decode(byte[]? globals, byte[] data) => Decode(globals, data, out _);

    /// <summary>The same, saying how the data was read, where viewers read it differently.</summary>
    public static Jbig2Bitmap Decode(byte[]? globals, byte[] data, out Jbig2Decoding decoding)
    {
        var state = new State();
        if (globals is not null)
        {
            Read(globals, state, global: true);
        }

        Read(data, state, global: false);
        Jbig2Bitmap page = state.Finish();
        decoding = new Jbig2Decoding([.. state.Differences.Order(StringComparer.Ordinal)]);
        return page;
    }

    /// <summary>The JBIG2Decode filter's samples: the page bitmap with 1 for white, rows padded to bytes with 0.</summary>
    public static byte[] Samples(Jbig2Bitmap page)
    {
        byte[] samples = new byte[page.Data.Length];
        byte last = (byte)(page.Width % 8 == 0 ? 0xFF : 0xFF << (8 - (page.Width % 8)));
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = (byte)(~page.Data[i] & (i % page.Stride == page.Stride - 1 ? last : 0xFF));
        }

        return samples;
    }

    // What the segments read so far made: the page, its flags, the stripes' end, the results later segments refer to.
    private sealed class State
    {
        public Jbig2Bitmap? Page;
        public bool DefaultBlack, Striped;
        public int DefaultOperator, StripeEnd = -1;
        public bool Ended;
        public readonly Dictionary<uint, object> Results = [];

        // What viewers read differently (docs/research/jbig2-redaction.md, sections 2.4 and 9.3), and the segment
        // numbers of /JBIG2Globals, which pdfium looks up there first and jbig2dec in the image first.
        public readonly HashSet<string> Differences = [];
        public readonly HashSet<uint> GlobalNumbers = [];

        public void Differ(string what) => Differences.Add(what);

        public Jbig2Bitmap Finish()
        {
            if (Page is null)
            {
                throw new FormatException("JBIG2 data without a page information segment.");
            }

            if (Striped && StripeEnd >= 0)
            {
                Page.Crop(StripeEnd + 1);
            }

            return Page;
        }
    }

    // What a symbol dictionary exports, and a pattern dictionary's patterns, kept for the segments that refer to them.
    private sealed record SymbolSet(List<Jbig2Bitmap> Symbols, Dictionary<string, byte[]>? Retained = null);

    private sealed record PatternSet(List<Jbig2Bitmap> Patterns);

    // A refinement region segment (7.4.7): the intermediate region it refers to refined, or the page where it lies.
    private static Jbig2Bitmap RefinementRegion(byte[] data, Segment segment, State state, out RegionInfo info)
    {
        int at = segment.Start, end = segment.Start + segment.Length;
        info = RegionInformation(data, ref at);
        int flags = U8(data, ref at), template = flags & 1;
        int[] adaptive = new int[4];
        if (template == 0)
        {
            for (int i = 0; i < 4; i++)
            {
                adaptive[i] = (sbyte)U8(data, ref at);
            }
        }

        if (segment.Referred.Length == 0 && (info.X != 0 || info.Y != 0))
        {
            state.Differ("a refinement of the page away from its origin");
        }

        Jbig2Bitmap reference = segment.Referred.Length > 0
            ? state.Results.GetValueOrDefault(segment.Referred[0]) as Jbig2Bitmap ?? throw new FormatException("A JBIG2 refinement region refers to no region.")
            : Crop(Page(state), info.X, info.Y, info.Width, info.Height);
        var coding = new Jbig2Contexts(new MqDecoder(data, at, end));
        return Refine(coding, info.Width, info.Height, template, reference, 0, 0, (flags & 2) != 0, adaptive);
    }

    // The part of a bitmap at (x, y), `width` by `height`, 0 where it falls outside.
    private static Jbig2Bitmap Crop(Jbig2Bitmap bitmap, int x, int y, int width, int height)
    {
        var part = new Jbig2Bitmap(width, height);
        for (int row = 0; row < height; row++)
        {
            for (int column = 0; column < width; column++)
            {
                if (bitmap[x + column, y + row] != 0)
                {
                    part[column, row] = 1;
                }
            }
        }

        return part;
    }

    // One segment's header (7.2).
    private readonly record struct Segment(uint Number, int Type, uint[] Referred, uint Page, int Start, int Length, bool UnknownLength = false);

    private static void Read(byte[] data, State state, bool global)
    {
        int at = 0;
        if (data.AsSpan().StartsWith(FileHeader))
        {
            // A JBIG2 file's header (D.4), which PDF leaves out (7.4.7) and viewers read past: its flags, and the page
            // count unless it's unknown. In the random-access organisation (D.2) every segment header comes first.
            at = FileHeader.Length;
            state.Differ("a JBIG2 file header, which PDF leaves out");
            int flags = U8(data, ref at);
            if ((flags & 2) == 0)
            {
                at += 4;
            }

            if ((flags & 1) == 0)
            {
                RandomAccess(data, at, state, global);
                return;
            }
        }

        while (at < data.Length && !state.Ended)
        {
            Segment segment = Header(data, ref at);
            if (segment.Length < 0)
            {
                // An immediate generic region of unknown length (7.2.7): its data ends with a marker and its row count.
                segment = segment with { Length = UnknownLength(data, segment.Start), UnknownLength = true };
            }

            if ((long)segment.Start + segment.Length > data.Length)
            {
                throw new FormatException($"JBIG2 segment {segment.Number} runs past the end of the data.");
            }

            Process(data, segment, state, global);
            at = segment.Start + segment.Length;
        }

        // Whole segments after the end of the page (or of the file): jbig2dec draws them, pdfium doesn't. Bytes that
        // make no whole segment every viewer leaves.
        if (state.Ended && WholeSegment(data, at))
        {
            state.Differ("segments after the end of the page");
        }
    }

    private static bool WholeSegment(byte[] data, int at)
    {
        try
        {
            Segment segment = Header(data, ref at);
            return segment.Length >= 0 && (long)segment.Start + segment.Length <= data.Length;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    // The ID string a JBIG2 file starts with (D.4.1).
    private static readonly byte[] FileHeader = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A];

    // The random-access organisation (D.2): the segment headers to the end of file segment, then their data in order.
    private static void RandomAccess(byte[] data, int at, State state, bool global)
    {
        var segments = new List<Segment>();
        while (at < data.Length)
        {
            Segment segment = Header(data, ref at);
            if (segment.Length < 0)
            {
                throw new FormatException("A JBIG2 segment of unknown length in the random-access organisation.");
            }

            segments.Add(segment);
            if (segment.Type == 51)
            {
                break;
            }
        }

        foreach (Segment segment in segments)
        {
            if ((long)at + segment.Length > data.Length)
            {
                throw new FormatException($"JBIG2 segment {segment.Number} runs past the end of the data.");
            }

            Process(data, segment with { Start = at }, state, global);
            at += segment.Length;
            if (state.Ended)
            {
                return;
            }
        }
    }

    // The segment header (7.2.2 to 7.2.7); the data length -1 when unknown.
    private static Segment Header(byte[] data, ref int at)
    {
        uint number = U32(data, ref at);
        int flags = U8(data, ref at);
        int first = U8(data, ref at), count = first >> 5;
        if (count == 7)
        {
            // The long form (7.2.4): a 29-bit count, then a retention bit for it and each segment it refers to.
            at--;
            count = (int)(U32(data, ref at) & 0x1FFFFFFF);
            if (count > data.Length)
            {
                throw new FormatException($"JBIG2 segment {number} refers to {count} segments.");
            }

            at += (count + 8) / 8;
        }
        else if (count > 4)
        {
            throw new FormatException($"JBIG2 segment {number} has a referred-to segment count of {count} in the short form.");
        }

        int size = number <= 256 ? 1 : number <= 65536 ? 2 : 4;
        var referred = new uint[count];
        for (int i = 0; i < count; i++)
        {
            referred[i] = size == 1 ? (uint)U8(data, ref at) : size == 2 ? (uint)U16(data, ref at) : U32(data, ref at);
        }

        uint page = (flags & 0x40) != 0 ? U32(data, ref at) : (uint)U8(data, ref at);
        uint length = U32(data, ref at);
        return new Segment(number, flags & 0x3F, referred, page, at, length == 0xFFFFFFFF ? -1 : (int)Math.Min(length, int.MaxValue));
    }

    private static void Process(byte[] data, Segment segment, State state, bool global)
    {
        if (segment.Referred.Length > 4)
        {
            state.Differ("a segment referring to more than four others");
        }

        if (segment.Page != (global ? 0u : 1u))
        {
            state.Differ("a page association other than PDF's");
        }

        if (global)
        {
            state.GlobalNumbers.Add(segment.Number);
            if (segment.Type is not (0 or 16 or 52 or 53 or 62))
            {
                state.Differ("/JBIG2Globals holding more than dictionaries and tables");
            }
        }
        else if (state.GlobalNumbers.Contains(segment.Number))
        {
            state.Differ("a segment number used both in /JBIG2Globals and in the image");
        }

        if (segment.Type is 4 or 20 or 36 or 40)
        {
            state.Differ("intermediate regions");
        }

        switch (segment.Type)
        {
            case 48:
                PageInformation(data, segment, state);
                break;
            case 49 or 51:
                state.Ended = true; // end of page, end of file
                break;
            case 50:
                // End of stripe (7.4.10): the page's last row so far.
                int at = segment.Start;
                state.StripeEnd = (int)Math.Min(U32(data, ref at), int.MaxValue - 1);
                Page(state).Grow(state.StripeEnd + 1, state.DefaultBlack);
                break;
            case 36 or 38 or 39:
                Region(state, segment, GenericRegion(data, segment, state, out RegionInfo info), info, intermediate: segment.Type == 36);
                break;
            case 0:
                state.Results[segment.Number] = SymbolDictionary(data, segment, state);
                break;
            case 4 or 6 or 7:
                Region(state, segment, TextRegionSegment(data, segment, state, out RegionInfo text), text, intermediate: segment.Type == 4);
                break;
            case 16:
                state.Results[segment.Number] = new PatternSet(PatternDictionary(data, segment));
                break;
            case 20 or 22 or 23:
                Region(state, segment, HalftoneRegion(data, segment, state, out RegionInfo halftone), halftone, intermediate: segment.Type == 20);
                break;
            case 40 or 42 or 43:
                Region(state, segment, RefinementRegion(data, segment, state, out RegionInfo refined), refined, intermediate: segment.Type == 40);
                break;
            case 53:
                state.Results[segment.Number] = Jbig2HuffmanTable.FromSegment(data, segment.Start, segment.Start + segment.Length);
                break;
            case 62:
                // An extension (7.4.14) a decoder must understand, which pdfium and jbig2dec treat differently.
                if (segment.Length >= 4 && (data[segment.Start] & 0x80) != 0)
                {
                    state.Differ("a necessary extension");
                }

                break;
            case 52:
                break; // profiles: nothing a decoder needs (7.4.11)
            default:
                throw new FormatException($"JBIG2 segment {segment.Number} has the unknown type {segment.Type}.");
        }
    }

    private static Jbig2Bitmap Page(State state) => state.Page ?? throw new FormatException("A JBIG2 region before the page information segment.");

    // Page information (7.4.8): the size, the default pixel and operator, striping. A height of 0xFFFFFFFF says end of
    // stripe segments give it.
    private static void PageInformation(byte[] data, Segment segment, State state)
    {
        if (segment.Length < 19)
        {
            throw new FormatException("A JBIG2 page information segment shorter than 19 bytes.");
        }

        if (state.Page is not null)
        {
            state.Differ("a second page");
        }

        int at = segment.Start;
        uint width = U32(data, ref at), height = U32(data, ref at);
        at += 8; // resolution
        int flags = U8(data, ref at), striping = U16(data, ref at);
        state.DefaultBlack = (flags & 0x04) != 0;
        state.DefaultOperator = (flags >> 3) & 3;
        state.Striped = (striping & 0x8000) != 0 && height == 0xFFFFFFFF;
        if (width > int.MaxValue || (height > int.MaxValue && !state.Striped))
        {
            throw new FormatException($"A JBIG2 page of {width} by {height} pixels.");
        }

        state.Page = new Jbig2Bitmap((int)width, state.Striped ? 0 : (int)height);
        state.Page.Fill(state.DefaultBlack);
    }

    // A region's result: kept for the segments that refer to it (intermediate), or put on the page (immediate) with the
    // region's combination operator, the page growing to hold it when its height is still unknown.
    private static void Region(State state, Segment segment, Jbig2Bitmap region, RegionInfo info, bool intermediate)
    {
        if (intermediate)
        {
            state.Results[segment.Number] = region;
            return;
        }

        Jbig2Bitmap page = Page(state);
        if (state.Striped)
        {
            page.Grow((int)Math.Min((long)info.Y + region.Height, int.MaxValue), state.DefaultBlack);
        }

        page.Combine(region, info.X, info.Y, info.Operator);
    }

    // Region segment information (7.4.1).
    private readonly record struct RegionInfo(int Width, int Height, int X, int Y, int Operator);

    private static RegionInfo RegionInformation(byte[] data, ref int at)
    {
        uint width = U32(data, ref at), height = U32(data, ref at), x = U32(data, ref at), y = U32(data, ref at);
        int flags = U8(data, ref at);
        if (width > int.MaxValue || x > int.MaxValue || y > int.MaxValue || (flags & 7) > 4)
        {
            throw new FormatException("A JBIG2 region's information is out of range.");
        }

        if ((flags & 8) != 0)
        {
            throw new NotSupportedException("JBIG2 colour extension isn't decoded.");
        }

        return new RegionInfo((int)width, (int)Math.Min(height, int.MaxValue), (int)x, (int)y, flags & 7);
    }

    // Where an immediate generic region of unknown length ends (7.2.7): after the marker that ends its coded data
    // (0xFF 0xAC, or 0x00 0x00 with MMR) and the 4-byte row count after it.
    private static int UnknownLength(byte[] data, int start)
    {
        int at = start + 17;
        bool mmr = (U8(data, ref at) & 1) != 0;
        for (int i = at; i + 5 < data.Length; i++)
        {
            if (mmr ? data[i] == 0 && data[i + 1] == 0 : data[i] == 0xFF && data[i + 1] == 0xAC)
            {
                return i + 6 - start;
            }
        }

        throw new FormatException("A JBIG2 generic region of unknown length without its end marker.");
    }

    // A generic region segment (7.4.6): its information, flags, adaptive pixels and coded data.
    private static Jbig2Bitmap GenericRegion(byte[] data, Segment segment, State state, out RegionInfo info)
    {
        int at = segment.Start, end = segment.Start + segment.Length;
        info = RegionInformation(data, ref at);
        int flags = U8(data, ref at);
        bool mmr = (flags & 1) != 0, typical = (flags & 8) != 0;
        int template = (flags >> 1) & 3;
        if ((flags & 0x10) != 0)
        {
            throw new NotSupportedException("JBIG2 generic regions with the extended template (EXTTEMPLATE) aren't decoded.");
        }

        int[] adaptive = [];
        if (!mmr)
        {
            adaptive = new int[template == 0 ? 8 : 2];
            for (int i = 0; i < adaptive.Length; i++)
            {
                adaptive[i] = (sbyte)U8(data, ref at);
            }
        }

        if (segment.UnknownLength)
        {
            // The row count after the end marker (7.2.7) is the region's height.
            int last = end - 4;
            int rows = (int)Math.Min(U32(data, ref last), int.MaxValue);
            if (rows != info.Height)
            {
                state.Differ("a region of unknown length whose row count isn't its height");
            }

            info = info with { Height = rows };
            end -= 4;
        }

        int height = info.Height;
        return mmr ? Mmr(data, at, end, info.Width, height)
            : Generic(new MqDecoder(data, at, end), new byte[1 << ContextBits[template]], info.Width, height, template, typical, adaptive);
    }

    // An MMR-coded region (6.2.6): T.6 data, 1 for black, as the CCITT fax decoder reads it.
    private static Jbig2Bitmap Mmr(byte[] data, int start, int end, int width, int height)
    {
        var bitmap = new Jbig2Bitmap(width, height);
        if (width == 0 || height == 0)
        {
            return bitmap;
        }

        var parameters = new CcittFaxParameters { K = -1, Columns = width, Rows = height, EndOfBlock = false, BlackIs1 = true };
        byte[] rows = CcittFaxDecoder.Decode(data[start..end], parameters, out CcittFaxDecoding decoding);
        if (decoding.Rows < height)
        {
            throw new FormatException($"A JBIG2 MMR region holds {decoding.Rows} of its {height} rows.");
        }

        rows.CopyTo(bitmap.Data, 0);
        return bitmap;
    }

    private static int U8(byte[] data, ref int at) =>
        at < data.Length ? data[at++] : throw new FormatException("JBIG2 data ends inside a segment header or field.");

    private static int U16(byte[] data, ref int at) => (U8(data, ref at) << 8) | U8(data, ref at);

    private static uint U32(byte[] data, ref int at) => ((uint)U16(data, ref at) << 16) | (uint)U16(data, ref at);
}

/// <summary>How JBIG2 data was read: what in it viewers read differently (docs/research/jbig2-redaction.md, section 9.3),
/// such as a file header, which PDF leaves out and pdfium shows blank, or intermediate regions, which jbig2dec
/// mishandles. Empty when pdfium and jbig2dec show the same page.</summary>
internal readonly record struct Jbig2Decoding(IReadOnlyList<string> Differences);
