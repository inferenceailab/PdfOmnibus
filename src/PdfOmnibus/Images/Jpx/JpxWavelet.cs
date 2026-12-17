namespace PdfOmnibus.Images.Jpx;

/// <summary>
/// The inverse discrete wavelet transform of a tile-component (ITU-T T.800, Annex F): from the lowest resolution up,
/// each level's four sub-bands, laid out as OpenJPEG lays them (LL, HL to its right, LH below, HH below right), become
/// the next resolution's samples, each row filtered (HOR_SR) and then each column (VER_SR) (F.3.2).
/// </summary>
internal static class JpxWavelet
{
    /// <summary>The reversible 5-3 transform (F.3.8.1) of a tile-component <paramref name="width"/> samples wide.</summary>
    public static void Inverse53(int[] data, int width, JpxTileComponent component)
    {
        int levels = component.Resolutions.Length - 1;
        int[] line = new int[Math.Max(component.X1 - component.X0, component.Y1 - component.Y0)];
        int[] work = new int[line.Length];
        for (int r = 1; r <= levels; r++)
        {
            JpxResolution resolution = component.Resolutions[r], lower = component.Resolutions[r - 1];
            int w = resolution.X1 - resolution.X0, h = resolution.Y1 - resolution.Y0;
            int lowWidth = lower.X1 - lower.X0, lowHeight = lower.Y1 - lower.Y0;
            if (w > 0 && h > 0)
            {
                for (int y = 0; y < h; y++)
                {
                    Array.Copy(data, y * width, line, 0, w);
                    Synthesize53(line, work, w, lowWidth, resolution.X0 & 1);
                    Array.Copy(line, 0, data, y * width, w);
                }

                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y++)
                    {
                        line[y] = data[(y * width) + x];
                    }

                    Synthesize53(line, work, h, lowHeight, resolution.Y0 & 1);
                    for (int y = 0; y < h; y++)
                    {
                        data[(y * width) + x] = line[y];
                    }
                }
            }
        }
    }

    // 1D_SR (F.3.6) with the 5-3 filter: line holds n coefficients, the low-pass first (those at even positions on the
    // grid, which start at parity p), then the high-pass; they come back as samples in order. The periodic symmetric
    // extension (F.3.7) mirrors about the first and last sample.
    private static void Synthesize53(int[] line, int[] x, int n, int low, int parity)
    {
        if (n == 1)
        {
            if (parity == 1)
            {
                line[0] /= 2;
            }

            return;
        }

        for (int m = 0; m < low; m++)
        {
            x[parity + (2 * m)] = line[m];
        }

        for (int m = 0; m < n - low; m++)
        {
            x[1 - parity + (2 * m)] = line[low + m];
        }

        // F-5: the even positions, then F-6: the odd ones.
        for (int j = parity; j < n; j += 2)
        {
            x[j] -= (Mirror(x, j - 1, n) + Mirror(x, j + 1, n) + 2) >> 2;
        }

        for (int j = 1 - parity; j < n; j += 2)
        {
            x[j] += (Mirror(x, j - 1, n) + Mirror(x, j + 1, n)) >> 1;
        }

        Array.Copy(x, line, n);
    }

    private static int Mirror(int[] x, int j, int n) => x[j < 0 ? -j : j >= n ? (2 * n) - 2 - j : j];

    // F.3.8.2's lifting constants, in single precision as OpenJPEG has them (dwt.c), and its scaling of the high-pass
    // coefficients: 2/K's historic value rather than 1/K, the 2 made up by leaving the sub-band gains out of the
    // dequantization step (tcd.c, BUG_WEIRD_TWO_INVK). Every viewer that uses OpenJPEG decodes with these.
    private const float Alpha = -1.586134342f, Beta = -0.052980118f, Gamma = 0.882911075f, Delta = 0.443506852f;
    private const float K = 1.230174105f, TwoInverseK = 1.625732422f;

    /// <summary>The irreversible 9-7 transform (F.3.8.2) of a tile-component <paramref name="width"/> samples wide,
    /// in single precision, each operation as OpenJPEG does it, so that the samples round as theirs do.</summary>
    public static void Inverse97(float[] data, int width, JpxTileComponent component)
    {
        int levels = component.Resolutions.Length - 1;
        float[] line = new float[Math.Max(component.X1 - component.X0, component.Y1 - component.Y0)];
        float[] work = new float[line.Length];
        for (int r = 1; r <= levels; r++)
        {
            JpxResolution resolution = component.Resolutions[r], lower = component.Resolutions[r - 1];
            int w = resolution.X1 - resolution.X0, h = resolution.Y1 - resolution.Y0;
            int lowWidth = lower.X1 - lower.X0, lowHeight = lower.Y1 - lower.Y0;
            if (w > 0 && h > 0)
            {
                for (int y = 0; y < h; y++)
                {
                    Array.Copy(data, y * width, line, 0, w);
                    Synthesize97(line, work, w, lowWidth, resolution.X0 & 1);
                    Array.Copy(line, 0, data, y * width, w);
                }

                for (int x = 0; x < w; x++)
                {
                    for (int y = 0; y < h; y++)
                    {
                        line[y] = data[(y * width) + x];
                    }

                    Synthesize97(line, work, h, lowHeight, resolution.Y0 & 1);
                    for (int y = 0; y < h; y++)
                    {
                        data[(y * width) + x] = line[y];
                    }
                }
            }
        }
    }

    // 1D_SR with the 9-7 filter: low-pass coefficients scaled by K and high-pass by 2/K, then four lifting steps, the
    // low-pass positions updated from their neighbours, then the high-pass, twice (F-7). A signal of one sample stays as
    // it is, as in OpenJPEG (the odd sample's halving of F.3.6 is in its step size there).
    private static void Synthesize97(float[] line, float[] x, int n, int low, int parity)
    {
        if (n == 1)
        {
            return;
        }

        for (int m = 0; m < low; m++)
        {
            x[parity + (2 * m)] = line[m] * K;
        }

        for (int m = 0; m < n - low; m++)
        {
            x[1 - parity + (2 * m)] = line[low + m] * TwoInverseK;
        }

        Lift(x, n, parity, -Delta);
        Lift(x, n, 1 - parity, -Gamma);
        Lift(x, n, parity, -Beta);
        Lift(x, n, 1 - parity, -Alpha);
        Array.Copy(x, line, n);
    }

    // x[j] + (left + right) * c at every other position from start, a missing neighbour mirrored.
    private static void Lift(float[] x, int n, int start, float c)
    {
        for (int j = start; j < n; j += 2)
        {
            float left = x[j > 0 ? j - 1 : 1], right = x[j + 1 < n ? j + 1 : n - 2];
            x[j] = x[j] + ((left + right) * c);
        }
    }
}
