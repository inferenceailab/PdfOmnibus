namespace PdfOmnibus.Images.Jpeg;

/// <summary>
/// The 8×8 discrete cosine transforms of JPEG (ITU-T T.81, A.3.3), and the zigzag order coefficients are coded in
/// (figure A.6).
/// </summary>
/// <remarks>
/// <code>
/// FDCT  S(v,u) = ¼ C(u) C(v) Σx Σy s(y,x) cos((2x+1)uπ/16) cos((2y+1)vπ/16)
/// IDCT  s(y,x) = ¼ Σu Σv C(u) C(v) S(v,u) cos((2x+1)uπ/16) cos((2y+1)vπ/16)     C(0) = 1/√2, C(k) = 1 otherwise
/// </code>
/// Both run as two passes of one-dimensional transforms, rows then columns, in double precision; samples are level
/// shifted by 128 (A.3.1) and rounded to the nearest integer at the end. libjpeg's integer transform is within one
/// level of the exact one, so of this.
/// </remarks>
internal static class JpegDct
{
    /// <summary>Where the k-th coefficient in zigzag order goes in the block's row-major order.</summary>
    public static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55,
        62, 63,
    ];

    // Basis[x * 8 + u] = C(u) cos((2x+1)uπ/16) / 2: one dimension of either transform.
    private static readonly double[] Basis = CreateBasis();

    /// <summary>
    /// Samples from a block's quantized coefficients (row-major), each times its quantization step (A.3.4), written
    /// to <paramref name="samples"/> at <paramref name="offset"/> with rows <paramref name="stride"/> apart, clamped to 0..255.
    /// </summary>
    public static void Inverse(ReadOnlySpan<short> coefficients, ReadOnlySpan<ushort> quantization, Span<byte> samples, int offset, int stride)
    {
        Span<double> block = stackalloc double[64];
        Span<double> rows = stackalloc double[64];
        for (int i = 0; i < 64; i++)
        {
            block[i] = coefficients[i] * quantization[i];
        }

        // Rows: for each row v of coefficients, the eight horizontal samples x.
        for (int v = 0; v < 8; v++)
        {
            for (int x = 0; x < 8; x++)
            {
                double sum = 0;
                for (int u = 0; u < 8; u++)
                {
                    sum += Basis[(x * 8) + u] * block[(v * 8) + u];
                }

                rows[(v * 8) + x] = sum;
            }
        }

        // Columns: for each x, the eight vertical samples y.
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                double sum = 0;
                for (int v = 0; v < 8; v++)
                {
                    sum += Basis[(y * 8) + v] * rows[(v * 8) + x];
                }

                samples[offset + (y * stride) + x] = (byte)Math.Clamp((int)Math.Round(sum + 128, MidpointRounding.AwayFromZero), 0, 255);
            }
        }
    }

    /// <summary>
    /// Quantized coefficients (row-major) from a block's samples, read from <paramref name="samples"/> at
    /// <paramref name="offset"/> with rows <paramref name="stride"/> apart: the forward transform, each coefficient
    /// divided by its quantization step and rounded (A.3.5).
    /// </summary>
    public static void Forward(ReadOnlySpan<byte> samples, int offset, int stride, ReadOnlySpan<ushort> quantization, Span<short> coefficients)
    {
        Span<double> columns = stackalloc double[64];
        for (int x = 0; x < 8; x++)
        {
            for (int v = 0; v < 8; v++)
            {
                double sum = 0;
                for (int y = 0; y < 8; y++)
                {
                    sum += Basis[(y * 8) + v] * (samples[offset + (y * stride) + x] - 128);
                }

                columns[(v * 8) + x] = sum;
            }
        }

        for (int v = 0; v < 8; v++)
        {
            for (int u = 0; u < 8; u++)
            {
                double sum = 0;
                for (int x = 0; x < 8; x++)
                {
                    sum += Basis[(x * 8) + u] * columns[(v * 8) + x];
                }

                int index = (v * 8) + u;
                coefficients[index] = (short)Math.Clamp(Math.Round(sum / quantization[index], MidpointRounding.AwayFromZero), short.MinValue, short.MaxValue);
            }
        }
    }

    private static double[] CreateBasis()
    {
        var basis = new double[64];
        for (int x = 0; x < 8; x++)
        {
            for (int u = 0; u < 8; u++)
            {
                basis[(x * 8) + u] = (u == 0 ? 1 / Math.Sqrt(2) : 1) * Math.Cos(((2 * x) + 1) * u * Math.PI / 16) / 2;
            }
        }

        return basis;
    }
}
