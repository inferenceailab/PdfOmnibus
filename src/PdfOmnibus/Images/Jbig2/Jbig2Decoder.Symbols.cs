namespace PdfOmnibus.Images.Jbig2;

internal static partial class Jbig2Decoder
{
    // CEIL(LOG2(n)) of 6.4.5 and 6.5.8.2.3: the bits a symbol ID of n symbols takes.
    private static int Log2(long n)
    {
        int bits = 0;
        while ((1L << bits) < n)
        {
            bits++;
        }

        return bits;
    }

    // The symbols the segments a segment refers to export, in the order it refers to them (6.5.5, 7.4.3.1.6).
    private static List<Jbig2Bitmap> InputSymbols(Segment segment, State state)
    {
        var symbols = new List<Jbig2Bitmap>();
        foreach (uint number in segment.Referred)
        {
            if (state.Results.TryGetValue(number, out object? result) && result is SymbolSet exported)
            {
                symbols.AddRange(exported.Symbols);
            }
        }

        return symbols;
    }

    // The tables segments a segment refers to, in order: its custom Huffman tables (7.4.2.1.6, 7.4.3.1.6).
    private static Queue<Jbig2HuffmanTable> CustomTables(Segment segment, State state) =>
        new(segment.Referred.Select(number => state.Results.GetValueOrDefault(number)).OfType<Jbig2HuffmanTable>());

    private static Jbig2HuffmanTable Custom(Queue<Jbig2HuffmanTable> tables) =>
        tables.TryDequeue(out Jbig2HuffmanTable? table) ? table : throw new FormatException("A JBIG2 segment selects a custom Huffman table it doesn't refer to.");

    /// <summary>A symbol dictionary segment (7.4.2): the symbols it exports.</summary>
    private static SymbolSet SymbolDictionary(byte[] data, Segment segment, State state)
    {
        int at = segment.Start, end = segment.Start + segment.Length;
        int flags = U16(data, ref at);
        bool huffman = (flags & 1) != 0, refine = (flags & 2) != 0;
        int template = (flags >> 10) & 3, refinementTemplate = (flags >> 12) & 1;
        if ((flags & 0x300) != 0)
        {
            state.Differ("retained bitmap coding contexts");
        }

        if (huffman && refine)
        {
            state.Differ("Huffman coding with refinement");
        }
        int[] adaptive = [];
        if (!huffman)
        {
            adaptive = new int[template == 0 ? 8 : 2];
            for (int i = 0; i < adaptive.Length; i++)
            {
                adaptive[i] = (sbyte)U8(data, ref at);
            }
        }

        int[] refinementAdaptive = new int[4];
        if (refine && refinementTemplate == 0)
        {
            for (int i = 0; i < 4; i++)
            {
                refinementAdaptive[i] = (sbyte)U8(data, ref at);
            }
        }

        uint exported = U32(data, ref at), count = U32(data, ref at);
        List<Jbig2Bitmap> input = InputSymbols(segment, state);
        if (count > int.MaxValue - input.Count || exported > input.Count + (long)count)
        {
            throw new FormatException("A JBIG2 symbol dictionary exports more symbols than it has.");
        }

        Queue<Jbig2HuffmanTable> custom = CustomTables(segment, state);
        Jbig2HuffmanTable? heights = null, widths = null, sizes = null, instances = null;
        if (huffman)
        {
            // 7.4.2.1.1: SDHUFFDH, SDHUFFDW, SDHUFFBMSIZE and SDHUFFAGGINST, custom tables taken in that order.
            heights = ((flags >> 2) & 3) switch { 0 => Jbig2HuffmanTable.Standard(4), 1 => Jbig2HuffmanTable.Standard(5), 3 => Custom(custom), _ => throw Selector() };
            widths = ((flags >> 4) & 3) switch { 0 => Jbig2HuffmanTable.Standard(2), 1 => Jbig2HuffmanTable.Standard(3), 3 => Custom(custom), _ => throw Selector() };
            sizes = (flags & 0x40) == 0 ? Jbig2HuffmanTable.Standard(1) : Custom(custom);
            instances = (flags & 0x80) == 0 ? Jbig2HuffmanTable.Standard(1) : Custom(custom);
        }

        var reader = huffman ? new Jbig2BitReader(data, at, end) : null;
        var coding = new Jbig2Contexts(huffman ? null : new MqDecoder(data, at, end));
        if ((flags & 0x100) != 0)
        {
            // 7.4.2.2, step 2: the generic and refinement contexts the last dictionary it refers to retained.
            coding.Use(segment.Referred.Select(number => state.Results.GetValueOrDefault(number)).OfType<SymbolSet>().LastOrDefault()?.Retained
                ?? throw new FormatException("A JBIG2 symbol dictionary uses bitmap coding contexts no dictionary it refers to retained."));
        }

        // SBSYMCODELEN (6.5.8.2.3), at least 1 bit when Huffman-coded.
        int idLength = huffman ? Math.Max(1, Log2(input.Count + (long)count)) : Log2(input.Count + (long)count);
        var symbols = new List<Jbig2Bitmap>(input);
        int height = 0;

        // 6.5.5: height classes, each a run of symbols of one height, their widths given by differences.
        while (symbols.Count - input.Count < count)
        {
            height += huffman ? heights!.Value(reader!) : coding.Value("IADH");
            if (height < 0)
            {
                throw new FormatException("A JBIG2 symbol dictionary's height class has a negative height.");
            }

            int width = 0, total = 0;
            var classWidths = new List<int>();
            while (true)
            {
                if (!huffman)
                {
                    coding.Decoder.CheckEnd();
                }

                int? difference = huffman ? widths!.Decode(reader!) : coding.Integer("IADW");
                if (difference is not int dw)
                {
                    break; // OOB ends the height class
                }

                width += dw;
                total += width;
                if (width < 0 || total < 0 || symbols.Count - input.Count + classWidths.Count >= count)
                {
                    throw new FormatException("A JBIG2 symbol dictionary's height class is damaged.");
                }

                if (refine)
                {
                    symbols.Add(Aggregate(coding, reader, instances, symbols, idLength, width, height, refinementTemplate, refinementAdaptive));
                }
                else if (huffman)
                {
                    classWidths.Add(width);
                }
                else
                {
                    // 6.5.8.1: direct-coded, the generic contexts shared by every symbol of the dictionary.
                    symbols.Add(Generic(coding.Decoder, coding.Get("GB" + template, 1 << ContextBits[template]), width, height, template, false, adaptive));
                }
            }

            if (huffman && !refine)
            {
                // 6.5.9: the height class's symbols side by side in one bitmap, uncompressed or MMR.
                int size = sizes!.Value(reader!);
                reader!.Align();
                Jbig2Bitmap collective = size == 0 ? Uncompressed(data, reader, total, height) : Mmr(data, reader.Position, reader.Position + size, total, height);
                if (size != 0)
                {
                    reader.Skip(size);
                }

                int x = 0;
                foreach (int symbolWidth in classWidths)
                {
                    symbols.Add(Part(collective, x, symbolWidth));
                    x += symbolWidth;
                }
            }
        }

        // 6.5.10: which symbols are exported, as alternating runs of "not exported" and "exported".
        var export = new List<Jbig2Bitmap>();
        bool exporting = false;
        for (int index = 0; index < symbols.Count;)
        {
            if (!huffman)
            {
                coding.Decoder.CheckEnd();
            }

            int run = huffman ? Jbig2HuffmanTable.Standard(1).Value(reader!) : coding.Value("IAEX");
            if (run < 0 || run > symbols.Count - index)
            {
                throw new FormatException("A JBIG2 symbol dictionary's export runs don't add up to its symbols.");
            }

            if (exporting)
            {
                export.AddRange(symbols.GetRange(index, run));
            }

            index += run;
            exporting = !exporting;
        }

        if (export.Count != exported)
        {
            throw new FormatException($"A JBIG2 symbol dictionary says it exports {exported} symbols and exports {export.Count}.");
        }

        return new SymbolSet(export, (flags & 0x200) != 0 ? coding.Bitmaps() : null);

        static FormatException Selector() => new("A JBIG2 segment selects a Huffman table that doesn't exist.");
    }

    // 6.5.8.2: a refinement/aggregate-coded symbol: one symbol refined (REFAGGNINST 1), or several put together by text
    // region decoding, which shares the dictionary's decoder and contexts. Huffman-coded, with Table 17's tables, the
    // IDs SBSYMCODELEN bits each, each refinement arithmetic-coded in its own BMSIZE bytes.
    private static Jbig2Bitmap Aggregate(Jbig2Contexts coding, Jbig2BitReader? reader, Jbig2HuffmanTable? instancesTable, List<Jbig2Bitmap> symbols,
        int idLength, int width, int height, int template, int[] adaptive)
    {
        bool huffman = reader is not null;
        int instances = huffman ? instancesTable!.Value(reader!) : coding.Value("IAAI");
        if (instances > 1)
        {
            var region = new TextRegion(width, height, huffman, 0, 1, 1, false, 0, 0, true, template, adaptive);
            Jbig2HuffmanTable b15 = Jbig2HuffmanTable.Standard(15);
            TextTables? tables = huffman ? new TextTables(Jbig2HuffmanTable.Standard(6), Jbig2HuffmanTable.Standard(8), Jbig2HuffmanTable.Standard(11), null, idLength,
                b15, b15, b15, b15, Jbig2HuffmanTable.Standard(1)) : null;
            return Text(huffman ? null : coding, reader, region, instances, symbols, idLength, tables, coding);
        }

        int id = huffman ? (int)reader!.Bits(idLength) : coding.Id(idLength);
        int rdx = huffman ? Jbig2HuffmanTable.Standard(15).Value(reader!) : coding.Value("IARDX");
        int rdy = huffman ? Jbig2HuffmanTable.Standard(15).Value(reader!) : coding.Value("IARDY");
        if ((uint)id >= (uint)symbols.Count)
        {
            throw new FormatException("A JBIG2 symbol refines a symbol that doesn't exist.");
        }

        return huffman
            ? RefineCoded(coding, reader!, Jbig2HuffmanTable.Standard(1).Value(reader!), width, height, template, symbols[id], rdx, rdy, adaptive)
            : Refine(coding, width, height, template, symbols[id], rdx, rdy, false, adaptive);
    }

    // A refinement arithmetic-coded in `size` bytes of Huffman-coded data, from the next byte boundary, with the
    // segment's refinement contexts (6.4.11.5, 6.5.8.2.2).
    private static Jbig2Bitmap RefineCoded(Jbig2Contexts shared, Jbig2BitReader reader, int size, int width, int height, int template, Jbig2Bitmap reference,
        int dx, int dy, int[] adaptive)
    {
        reader.Align();
        int start = reader.Position;
        if (size < 0 || start + (long)size > reader.End)
        {
            throw new FormatException("A JBIG2 refinement runs past its segment's data.");
        }

        shared.Decoder = new MqDecoder(reader.Data, start, start + size);
        Jbig2Bitmap refined = Refine(shared, width, height, template, reference, dx, dy, false, adaptive);
        reader.Skip(size);
        return refined;
    }

    // A bitmap stored row by row, each row starting on a byte (6.5.9, BMSIZE 0).
    private static Jbig2Bitmap Uncompressed(byte[] data, Jbig2BitReader reader, int width, int height)
    {
        var bitmap = new Jbig2Bitmap(width, height);
        int bytes = bitmap.Stride * height;
        if (reader.Position + bytes > data.Length)
        {
            throw new FormatException("A JBIG2 uncompressed bitmap runs past the end of the data.");
        }

        data.AsSpan(reader.Position, bytes).CopyTo(bitmap.Data);
        reader.Skip(bytes);
        return bitmap;
    }

    // `width` columns of a bitmap from column `x`.
    private static Jbig2Bitmap Part(Jbig2Bitmap bitmap, int x, int width) => Crop(bitmap, x, 0, width, bitmap.Height);

    // A text region's parameters (6.4.2): its size, coding, strips, reference corner, combination, default pixel, the
    // S offset, refinement and its template.
    private sealed record TextRegion(int Width, int Height, bool Huffman, int LogStrips, int Strips, int Corner, bool Transposed, int Operator,
        int Offset, bool Refine, int RefinementTemplate, int[] RefinementAdaptive, bool DefaultBlack = false);

    /// <summary>A text region segment (7.4.3): its bitmap.</summary>
    private static Jbig2Bitmap TextRegionSegment(byte[] data, Segment segment, State state, out RegionInfo info)
    {
        int at = segment.Start, end = segment.Start + segment.Length;
        info = RegionInformation(data, ref at);
        int flags = U16(data, ref at);
        bool huffman = (flags & 1) != 0, refine = (flags & 2) != 0;
        if (huffman && refine)
        {
            state.Differ("Huffman coding with refinement");
        }

        int log = (flags >> 2) & 3, offset = (flags >> 10) & 0x1F;
        offset = offset >= 16 ? offset - 32 : offset; // SBDSOFFSET, 5 bits signed
        int huffmanFlags = huffman ? U16(data, ref at) : 0;
        int[] adaptive = new int[4];
        if (refine && (flags & 0x8000) == 0)
        {
            for (int i = 0; i < 4; i++)
            {
                adaptive[i] = (sbyte)U8(data, ref at);
            }
        }

        uint instances = U32(data, ref at);
        if (instances > int.MaxValue)
        {
            throw new FormatException("A JBIG2 text region with too many symbol instances.");
        }

        var region = new TextRegion(info.Width, info.Height, huffman, log, 1 << log, (flags >> 4) & 3, (flags & 0x40) != 0, (flags >> 7) & 3,
            offset, refine, (flags >> 15) & 1, adaptive, DefaultBlack: (flags & 0x200) != 0);
        List<Jbig2Bitmap> symbols = InputSymbols(segment, state);
        if (!huffman)
        {
            var coding = new Jbig2Contexts(new MqDecoder(data, at, end));
            return Text(coding, null, region, (int)instances, symbols, Log2(symbols.Count), null);
        }

        // 7.4.3.1.7: the symbol ID table, coded by a run-code table of 35 lengths, then the S, T and ID tables.
        var reader = new Jbig2BitReader(data, at, end);
        var runCodes = Jbig2HuffmanTable.FromLengths([.. Enumerable.Range(0, 35).Select(_ => (int)reader.Bits(4))]);
        var lengths = new List<int>();
        while (lengths.Count < symbols.Count)
        {
            int code = runCodes.Value(reader);
            (int repeat, int length) = code switch
            {
                < 32 => (1, code),
                32 when lengths.Count > 0 => ((int)reader.Bits(2) + 3, lengths[^1]),
                33 => ((int)reader.Bits(3) + 3, 0),
                34 => ((int)reader.Bits(7) + 11, 0),
                _ => throw new FormatException("A JBIG2 text region's symbol ID table is damaged."),
            };
            lengths.AddRange(Enumerable.Repeat(length, Math.Min(repeat, symbols.Count - lengths.Count)));
        }

        reader.Align();
        Queue<Jbig2HuffmanTable> custom = CustomTables(segment, state);
        // 7.4.3.1.1: SBHUFFFS, DS, DT, RDW, RDH, RDX, RDY and RSIZE, custom tables taken in that order.
        Jbig2HuffmanTable FirstS() => (huffmanFlags & 3) switch { 0 => Jbig2HuffmanTable.Standard(6), 1 => Jbig2HuffmanTable.Standard(7), 3 => Custom(custom), _ => throw Selector() };
        Jbig2HuffmanTable DeltaS() => ((huffmanFlags >> 2) & 3) switch { 0 => Jbig2HuffmanTable.Standard(8), 1 => Jbig2HuffmanTable.Standard(9), 2 => Jbig2HuffmanTable.Standard(10), _ => Custom(custom) };
        Jbig2HuffmanTable DeltaT() => ((huffmanFlags >> 4) & 3) switch { 0 => Jbig2HuffmanTable.Standard(11), 1 => Jbig2HuffmanTable.Standard(12), 2 => Jbig2HuffmanTable.Standard(13), _ => Custom(custom) };
        Jbig2HuffmanTable? Refinement(int shift) => !refine ? null
            : ((huffmanFlags >> shift) & 3) switch { 0 => Jbig2HuffmanTable.Standard(14), 1 => Jbig2HuffmanTable.Standard(15), 3 => Custom(custom), _ => throw Selector() };
        Jbig2HuffmanTable firstS = FirstS(), deltaS = DeltaS(), deltaT = DeltaT();
        Jbig2HuffmanTable? rdw = Refinement(6), rdh = Refinement(8), rdx = Refinement(10), rdy = Refinement(12);
        Jbig2HuffmanTable? size = !refine ? null : (huffmanFlags & 0x4000) == 0 ? Jbig2HuffmanTable.Standard(1) : Custom(custom);
        var tables = new TextTables(firstS, deltaS, deltaT, Jbig2HuffmanTable.FromLengths(lengths), 0, rdw, rdh, rdx, rdy, size);
        return Text(null, reader, region, (int)instances, symbols, 0, tables, new Jbig2Contexts(null));

        static FormatException Selector() => new("A JBIG2 text region selects a Huffman table that doesn't exist.");
    }

    // A Huffman-coded text region's tables: first S, delta S, delta T, symbol IDs (or IDs of IdBits bits each, in an
    // aggregate symbol), and with refinement RDW, RDH, RDX, RDY and RSIZE.
    private sealed record TextTables(Jbig2HuffmanTable FirstS, Jbig2HuffmanTable DeltaS, Jbig2HuffmanTable DeltaT, Jbig2HuffmanTable? Ids, int IdBits,
        Jbig2HuffmanTable? Rdw = null, Jbig2HuffmanTable? Rdh = null, Jbig2HuffmanTable? Rdx = null, Jbig2HuffmanTable? Rdy = null, Jbig2HuffmanTable? Size = null);

    // The text region decoding procedure (6.4.5): strips of symbol instances, each placed by its reference corner at
    // (S, T), or (T, S) transposed, refined first when RI says so, combined into the region by its operator.
    private static Jbig2Bitmap Text(Jbig2Contexts? coding, Jbig2BitReader? reader, TextRegion region, int instances, List<Jbig2Bitmap> symbols,
        int idLength, TextTables? tables, Jbig2Contexts? shared = null)
    {
        var bitmap = new Jbig2Bitmap(region.Width, region.Height);
        bitmap.Fill(region.DefaultBlack);
        int Next(string procedure, Jbig2HuffmanTable? table) => coding is not null ? coding.Value(procedure) : table!.Value(reader!);

        long stripT = -(long)Next("IADT", tables?.DeltaT) * region.Strips, firstS = 0;
        for (int placed = 0; placed < instances;)
        {
            // 6.4.5, step 3: a strip, its T moved by DT; its first instance's S by DFS from the last strip's first.
            stripT += (long)Next("IADT", tables?.DeltaT) * region.Strips;
            long s = 0;
            for (bool first = true; ; first = false)
            {
                if (first)
                {
                    firstS += Next("IAFS", tables?.FirstS);
                    s = firstS;
                }
                else
                {
                    // IDS, OOB at the end of the strip, after its last instance too.
                    int? deltaS = coding is not null ? coding.Integer("IADS") : tables!.DeltaS.Decode(reader!);
                    if (deltaS is not int ds)
                    {
                        break;
                    }

                    s += ds + region.Offset;
                }

                if (placed >= instances)
                {
                    break;
                }

                coding?.Decoder.CheckEnd();
                long t = stripT + (region.Strips == 1 ? 0 : coding is not null ? coding.Value("IAIT") : reader!.Bits(region.LogStrips));
                int id = coding is not null ? coding.Id(idLength) : tables!.Ids is { } ids ? ids.Value(reader!) : (int)reader!.Bits(tables.IdBits);
                if ((uint)id >= (uint)symbols.Count)
                {
                    throw new FormatException("A JBIG2 text region places a symbol that doesn't exist.");
                }

                Jbig2Bitmap symbol = symbols[id];
                if (region.Refine && (coding is not null ? coding.Value("IARI") != 0 : reader!.Bit() == 1))
                {
                    // 6.4.11: the symbol refined, its size changed by RDW and RDH, its reference offset by RDX and RDY;
                    // Huffman-coded, the refinement in its own RSIZE bytes.
                    int rdw = coding?.Value("IARDW") ?? tables!.Rdw!.Value(reader!), rdh = coding?.Value("IARDH") ?? tables!.Rdh!.Value(reader!);
                    int rdx = coding?.Value("IARDX") ?? tables!.Rdx!.Value(reader!), rdy = coding?.Value("IARDY") ?? tables!.Rdy!.Value(reader!);
                    symbol = coding is not null
                        ? Refine(coding, symbol.Width + rdw, symbol.Height + rdh, region.RefinementTemplate, symbol, (rdw >> 1) + rdx, (rdh >> 1) + rdy, false,
                            region.RefinementAdaptive)
                        : RefineCoded(shared!, reader!, tables!.Size!.Value(reader!), symbol.Width + rdw, symbol.Height + rdh, region.RefinementTemplate, symbol,
                            (rdw >> 1) + rdx, (rdh >> 1) + rdy, region.RefinementAdaptive);
                }

                // Steps 3 c) vi) to x): CURS moved to the reference corner, the symbol placed, CURS moved past it.
                int w = symbol.Width, h = symbol.Height;
                bool top = (region.Corner & 1) != 0, right = (region.Corner & 2) != 0;
                if (!region.Transposed && right)
                {
                    s += w - 1;
                }
                else if (region.Transposed && !top)
                {
                    s += h - 1;
                }

                (long x, long y) = region.Transposed
                    ? (t - (right ? w - 1 : 0), s - (top ? 0 : h - 1))
                    : (s - (right ? w - 1 : 0), t - (top ? 0 : h - 1));
                if (x > int.MinValue / 2 && x < int.MaxValue / 2 && y > int.MinValue / 2 && y < int.MaxValue / 2)
                {
                    bitmap.Combine(symbol, (int)x, (int)y, region.Operator);
                }

                if (!region.Transposed && !right)
                {
                    s += w - 1;
                }
                else if (region.Transposed && top)
                {
                    s += h - 1;
                }

                placed++;
            }
        }

        return bitmap;
    }
}
