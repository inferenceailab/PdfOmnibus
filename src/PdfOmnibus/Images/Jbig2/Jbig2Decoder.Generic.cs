namespace PdfOmnibus.Images.Jbig2;

internal static partial class Jbig2Decoder
{
    // Bits of each template's context (6.2.5.3, Figures 3 to 6).
    private static readonly int[] ContextBits = [16, 13, 10, 10];

    // 6.2.5.7, step 3 b): the context the SLTP bit of typical prediction is decoded in, for each template. These are
    // contexts of ordinary pixels too, so each template's context bits must be numbered as the figures number them.
    private static readonly int[] TypicalContext = [0x9B25, 0x0795, 0x00E5, 0x0195];

    /// <summary>
    /// The generic region decoding procedure with arithmetic coding (6.2.5.7): each pixel decoded in the context its
    /// template's pixels and adaptive pixels (<paramref name="adaptive"/>, x and y in turn) make, rows the SLTP bit
    /// says are typical copied from the row above, pixels <paramref name="skip"/> marks left 0 (USESKIP).
    /// </summary>
    internal static Jbig2Bitmap Generic(MqDecoder decoder, byte[] contexts, int width, int height, int template, bool typical,
        int[] adaptive, Jbig2Bitmap? skip = null)
    {
        var bitmap = new Jbig2Bitmap(width, height);
        int ltp = 0;
        for (int y = 0; y < height; y++)
        {
            if (typical)
            {
                ltp ^= decoder.Decode(contexts, TypicalContext[template]);
                if (ltp == 1)
                {
                    if (y > 0)
                    {
                        bitmap.Row(y - 1).CopyTo(bitmap.Row(y));
                    }

                    continue;
                }
            }

            switch (template)
            {
                case 0:
                    Template0(decoder, contexts, bitmap, y, adaptive, skip);
                    break;
                case 1:
                    Template1(decoder, contexts, bitmap, y, adaptive, skip);
                    break;
                case 2:
                    Template2(decoder, contexts, bitmap, y, adaptive, skip);
                    break;
                default:
                    Template3(decoder, contexts, bitmap, y, adaptive, skip);
                    break;
            }
        }

        return bitmap;
    }

    // Template 0 (Figure 3): row y-2 x-1 to x+1 (bits 14 to 12), row y-1 x-2 to x+2 (bits 9 to 5), row y x-4 to x-1
    // (bits 3 to 0), adaptive pixels A1 to A4 at bits 4, 10, 11 and 15. Each row's pixels kept in a register that
    // shifts left as x moves right.
    private static void Template0(MqDecoder decoder, byte[] contexts, Jbig2Bitmap bitmap, int y, int[] a, Jbig2Bitmap? skip)
    {
        int line1 = (bitmap[1, y - 2]) | (bitmap[0, y - 2] << 1);
        int line2 = (bitmap[2, y - 1]) | (bitmap[1, y - 1] << 1) | (bitmap[0, y - 1] << 2);
        int line3 = 0;
        for (int x = 0; x < bitmap.Width; x++)
        {
            int bit = 0;
            if (skip is null || skip[x, y] == 0)
            {
                int context = line3 | (bitmap[x + a[0], y + a[1]] << 4) | (line2 << 5) | (bitmap[x + a[2], y + a[3]] << 10)
                    | (bitmap[x + a[4], y + a[5]] << 11) | (line1 << 12) | (bitmap[x + a[6], y + a[7]] << 15);
                bit = decoder.Decode(contexts, context);
                if (bit != 0)
                {
                    bitmap[x, y] = 1;
                }
            }

            line1 = ((line1 << 1) | bitmap[x + 2, y - 2]) & 0x07;
            line2 = ((line2 << 1) | bitmap[x + 3, y - 1]) & 0x1F;
            line3 = ((line3 << 1) | bit) & 0x0F;
        }
    }

    // Template 1 (Figure 4): row y-2 x-1 to x+2 (bits 12 to 9), row y-1 x-2 to x+2 (bits 8 to 4), row y x-3 to x-1
    // (bits 2 to 0), A1 at bit 3.
    private static void Template1(MqDecoder decoder, byte[] contexts, Jbig2Bitmap bitmap, int y, int[] a, Jbig2Bitmap? skip)
    {
        int line1 = (bitmap[2, y - 2]) | (bitmap[1, y - 2] << 1) | (bitmap[0, y - 2] << 2);
        int line2 = (bitmap[2, y - 1]) | (bitmap[1, y - 1] << 1) | (bitmap[0, y - 1] << 2);
        int line3 = 0;
        for (int x = 0; x < bitmap.Width; x++)
        {
            int bit = 0;
            if (skip is null || skip[x, y] == 0)
            {
                int context = line3 | (bitmap[x + a[0], y + a[1]] << 3) | (line2 << 4) | (line1 << 9);
                bit = decoder.Decode(contexts, context);
                if (bit != 0)
                {
                    bitmap[x, y] = 1;
                }
            }

            line1 = ((line1 << 1) | bitmap[x + 3, y - 2]) & 0x0F;
            line2 = ((line2 << 1) | bitmap[x + 3, y - 1]) & 0x1F;
            line3 = ((line3 << 1) | bit) & 0x07;
        }
    }

    // Template 2 (Figure 5): row y-2 x-1 to x+1 (bits 9 to 7), row y-1 x-2 to x+1 (bits 6 to 3), row y x-2 and x-1
    // (bits 1 and 0), A1 at bit 2.
    private static void Template2(MqDecoder decoder, byte[] contexts, Jbig2Bitmap bitmap, int y, int[] a, Jbig2Bitmap? skip)
    {
        int line1 = (bitmap[1, y - 2]) | (bitmap[0, y - 2] << 1);
        int line2 = (bitmap[1, y - 1]) | (bitmap[0, y - 1] << 1);
        int line3 = 0;
        for (int x = 0; x < bitmap.Width; x++)
        {
            int bit = 0;
            if (skip is null || skip[x, y] == 0)
            {
                int context = line3 | (bitmap[x + a[0], y + a[1]] << 2) | (line2 << 3) | (line1 << 7);
                bit = decoder.Decode(contexts, context);
                if (bit != 0)
                {
                    bitmap[x, y] = 1;
                }
            }

            line1 = ((line1 << 1) | bitmap[x + 2, y - 2]) & 0x07;
            line2 = ((line2 << 1) | bitmap[x + 2, y - 1]) & 0x0F;
            line3 = ((line3 << 1) | bit) & 0x03;
        }
    }

    // Template 3 (Figure 6): row y-1 x-3 to x+1 (bits 9 to 5), row y x-4 to x-1 (bits 3 to 0), A1 at bit 4.
    private static void Template3(MqDecoder decoder, byte[] contexts, Jbig2Bitmap bitmap, int y, int[] a, Jbig2Bitmap? skip)
    {
        int line1 = (bitmap[1, y - 1]) | (bitmap[0, y - 1] << 1);
        int line2 = 0;
        for (int x = 0; x < bitmap.Width; x++)
        {
            int bit = 0;
            if (skip is null || skip[x, y] == 0)
            {
                int context = line2 | (bitmap[x + a[0], y + a[1]] << 4) | (line1 << 5);
                bit = decoder.Decode(contexts, context);
                if (bit != 0)
                {
                    bitmap[x, y] = 1;
                }
            }

            line1 = ((line1 << 1) | bitmap[x + 2, y - 1]) & 0x1F;
            line2 = ((line2 << 1) | bit) & 0x0F;
        }
    }
}
