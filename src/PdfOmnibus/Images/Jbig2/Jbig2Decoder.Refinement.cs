namespace PdfOmnibus.Images.Jbig2;

internal static partial class Jbig2Decoder
{
    // 6.3.5.3, Figures 12 to 15: each refinement template's pixels of the bitmap being decoded, then of the reference
    // (relative to the pixel the decoded one refines), as (dx, dy) from the most significant context bit down; template
    // 0's adaptive pixels GRA1 (decoded) and GRA2 (reference) at the end of each list.
    private static readonly (int X, int Y)[][] RefinementCoding = [[(0, -1), (1, -1), (-1, 0)], [(-1, -1), (0, -1), (1, -1), (-1, 0)]];
    private static readonly (int X, int Y)[][] RefinementReference =
        [[(0, -1), (1, -1), (-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1)], [(0, -1), (-1, 0), (0, 0), (1, 0), (0, 1), (1, 1)]];

    // 6.3.5.6, step 3 b): the context of TPGRON's SLTP bit: the reference's centre pixel 1, every other 0.
    private static readonly int[] RefinementTypicalContext = [0x0020, 0x0008];

    /// <summary>
    /// The generic refinement region decoding procedure (6.3.5.6): a bitmap of <paramref name="width"/> by
    /// <paramref name="height"/> decoded against <paramref name="reference"/>, offset by (<paramref name="dx"/>,
    /// <paramref name="dy"/>); with TPGRON, rows the SLTP bit marks take each pixel whose reference neighbourhood is all
    /// one colour from it.
    /// </summary>
    internal static Jbig2Bitmap Refine(Jbig2Contexts coding, int width, int height, int template, Jbig2Bitmap reference, int dx, int dy,
        bool typical, int[] adaptive)
    {
        if (template is not (0 or 1))
        {
            throw new FormatException($"JBIG2 refinement template {template}.");
        }

        (int X, int Y)[] own = template == 0 ? [.. RefinementCoding[0], (adaptive[0], adaptive[1])] : RefinementCoding[1];
        (int X, int Y)[] other = template == 0 ? [.. RefinementReference[0], (adaptive[2], adaptive[3])] : RefinementReference[1];
        byte[] contexts = coding.Get("GR" + template, 1 << (own.Length + other.Length));
        var bitmap = new Jbig2Bitmap(width, height);
        int ltp = 0;
        for (int y = 0; y < height; y++)
        {
            if (typical)
            {
                ltp ^= coding.Decoder.Decode(contexts, RefinementTypicalContext[template]);
            }

            for (int x = 0; x < width; x++)
            {
                if (ltp == 1 && Uniform(reference, x - dx, y - dy) is int value)
                {
                    bitmap[x, y] = value;
                    continue;
                }

                int context = 0;
                foreach (var (ox, oy) in own)
                {
                    context = (context << 1) | bitmap[x + ox, y + oy];
                }

                foreach (var (ox, oy) in other)
                {
                    context = (context << 1) | reference[x - dx + ox, y - dy + oy];
                }

                if (coding.Decoder.Decode(contexts, context) != 0)
                {
                    bitmap[x, y] = 1;
                }
            }
        }

        return bitmap;
    }

    // TPGRVAL (6.3.5.6, step 3 d): the colour of the 3 × 3 pixels of the reference around (x, y), if they're all one.
    private static int? Uniform(Jbig2Bitmap reference, int x, int y)
    {
        int first = reference[x - 1, y - 1];
        for (int oy = -1; oy <= 1; oy++)
        {
            for (int ox = -1; ox <= 1; ox++)
            {
                if (reference[x + ox, y + oy] != first)
                {
                    return null;
                }
            }
        }

        return first;
    }
}
