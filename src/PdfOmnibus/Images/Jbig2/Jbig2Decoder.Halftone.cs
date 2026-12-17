using PdfOmnibus.Images.Ccitt;

namespace PdfOmnibus.Images.Jbig2;

internal static partial class Jbig2Decoder
{
    /// <summary>A pattern dictionary segment (7.4.4, 6.7.5): its patterns, cut from one collective bitmap.</summary>
    private static List<Jbig2Bitmap> PatternDictionary(byte[] data, Segment segment)
    {
        int at = segment.Start, end = segment.Start + segment.Length;
        int flags = U8(data, ref at), width = U8(data, ref at), height = U8(data, ref at);
        uint gray = U32(data, ref at);
        bool mmr = (flags & 1) != 0;
        int template = (flags >> 1) & 3;
        if (width == 0 || height == 0 || (gray + 1L) * width > int.MaxValue)
        {
            throw new FormatException("A JBIG2 pattern dictionary's patterns have no size, or too many.");
        }

        // 6.7.5, step 2: A1 one pattern to the left; the others where template 0 has them by default.
        int collectiveWidth = (int)((gray + 1) * width);
        Jbig2Bitmap collective = mmr ? Mmr(data, at, end, collectiveWidth, height)
            : Generic(new MqDecoder(data, at, end), new byte[1 << ContextBits[template]], collectiveWidth, height, template, false,
                [-width, 0, -3, -1, 2, -2, -2, -2]);
        return [.. Enumerable.Range(0, (int)gray + 1).Select(i => Part(collective, i * width, width))];
    }

    /// <summary>A halftone region segment (7.4.5, 6.6.5): the patterns its gray-scale image picks, placed on its grid.</summary>
    private static Jbig2Bitmap HalftoneRegion(byte[] data, Segment segment, State state, out RegionInfo info)
    {
        int at = segment.Start, end = segment.Start + segment.Length;
        info = RegionInformation(data, ref at);
        int flags = U8(data, ref at);
        bool mmr = (flags & 1) != 0, enableSkip = (flags & 8) != 0;
        int template = (flags >> 1) & 3, operation = (flags >> 4) & 7;
        if (operation != 0 || (flags & 0x80) != 0)
        {
            state.Differ("a halftone combined other than by OR, or on black");
        }

        uint gridWidth = U32(data, ref at), gridHeight = U32(data, ref at);
        int gridX = (int)U32(data, ref at), gridY = (int)U32(data, ref at);
        int vectorX = U16(data, ref at), vectorY = U16(data, ref at);
        if (operation > 4 || gridWidth > int.MaxValue || gridHeight > int.MaxValue || gridWidth * (long)gridHeight > Jbig2Bitmap.MaxBytes)
        {
            throw new FormatException("A JBIG2 halftone region's fields are out of range.");
        }

        List<Jbig2Bitmap> patterns = segment.Referred.Select(number => state.Results.GetValueOrDefault(number)).OfType<PatternSet>().FirstOrDefault()?.Patterns
            ?? throw new FormatException("A JBIG2 halftone region without its pattern dictionary.");
        int patternWidth = patterns[0].Width, patternHeight = patterns[0].Height;

        var region = new Jbig2Bitmap(info.Width, info.Height);
        region.Fill((flags & 0x80) != 0);

        // 6.6.5.1: grid cells whose pattern would fall wholly outside the region are skipped.
        Jbig2Bitmap? skip = null;
        if (enableSkip)
        {
            skip = new Jbig2Bitmap((int)gridWidth, (int)gridHeight);
            for (int m = 0; m < gridHeight; m++)
            {
                for (int n = 0; n < gridWidth; n++)
                {
                    long x = ((long)gridX + (m * (long)vectorY) + (n * (long)vectorX)) >> 8, y = ((long)gridY + (m * (long)vectorX) - (n * (long)vectorY)) >> 8;
                    if (x + patternWidth <= 0 || x >= info.Width || y + patternHeight <= 0 || y >= info.Height)
                    {
                        skip[n, m] = 1;
                    }
                }
            }
        }

        // C.5: the gray-scale image's bitplanes, most significant first, each generic-coded (contexts shared) or MMR, then
        // Gray-decoded: each plane XORed with the one above it.
        int bits = Log2(patterns.Count);
        var planes = new Jbig2Bitmap[bits];
        var decoder = mmr ? null : new MqDecoder(data, at, end);
        byte[] contexts = new byte[1 << ContextBits[template]];
        int[] adaptive = [template <= 1 ? 3 : 2, -1, -3, -1, 2, -2, -2, -2];
        long position = at * 8L;
        for (int j = bits - 1; j >= 0; j--)
        {
            if (mmr)
            {
                // Each plane's MMR data ends with EOFB; the next starts on a byte.
                int start = (int)((position + 7) / 8);
                var parameters = new CcittFaxParameters { K = -1, Columns = (int)gridWidth, Rows = (int)gridHeight, EndOfBlock = true, BlackIs1 = true };
                byte[] rows = CcittFaxDecoder.Decode(data[start..end], parameters, out CcittFaxDecoding decoding, maxRows: (int)gridHeight);
                if (decoding.Rows < gridHeight)
                {
                    throw new FormatException("A JBIG2 halftone bitplane holds fewer rows than its grid.");
                }

                planes[j] = new Jbig2Bitmap((int)gridWidth, (int)gridHeight);
                rows.CopyTo(planes[j].Data, 0);
                position = (start * 8L) + decoding.BitsRead;
            }
            else
            {
                planes[j] = Generic(decoder!, contexts, (int)gridWidth, (int)gridHeight, template, false, adaptive, skip);
            }
        }

        // 6.6.5.2: each cell's pattern at x = (HGX + m·HRY + n·HRX) / 256, y = (HGY + m·HRX − n·HRY) / 256.
        for (int m = 0; m < gridHeight; m++)
        {
            for (int n = 0; n < gridWidth; n++)
            {
                int index = 0, bit = 0;
                for (int j = bits - 1; j >= 0; j--)
                {
                    bit ^= planes[j][n, m];
                    index |= bit << j;
                }

                if (index >= patterns.Count)
                {
                    throw new FormatException("A JBIG2 halftone region picks a pattern its dictionary doesn't have.");
                }

                long x = ((long)gridX + (m * (long)vectorY) + (n * (long)vectorX)) >> 8, y = ((long)gridY + (m * (long)vectorX) - (n * (long)vectorY)) >> 8;
                if (x > -patternWidth && x < info.Width && y > -patternHeight && y < info.Height)
                {
                    region.Combine(patterns[index], (int)x, (int)y, operation);
                }
            }
        }

        return region;
    }
}
