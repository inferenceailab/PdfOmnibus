namespace PdfOmnibus.Images.Png;

/// <summary>
/// Undoes PNG's per-row filters (PNG spec, 9). Each row starts with a filter type byte; the bytes
/// after it store differences from neighbours, which compress better. PDF's FlateDecode filter with
/// /Predictor 15 does exactly the same (ISO 32000-1, 7.4.4.4), which is why PNG data can go into a
/// PDF unchanged.
/// </summary>
internal static class PngFilters
{
    /// <summary>
    /// Restores one row in place. <paramref name="prior"/> is the previous row after unfiltering
    /// (all zeros for the first row), <paramref name="bytesPerPixel"/> is at least 1.
    /// </summary>
    public static void Unfilter(byte filter, Span<byte> row, ReadOnlySpan<byte> prior, int bytesPerPixel)
    {
        switch (filter)
        {
            case 0: // None
                break;

            case 1: // Sub: the byte to the left
                for (int i = bytesPerPixel; i < row.Length; i++)
                {
                    row[i] += row[i - bytesPerPixel];
                }

                break;

            case 2: // Up: the byte above
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] += prior[i];
                }

                break;

            case 3: // Average of left and above, rounded down
                for (int i = 0; i < row.Length; i++)
                {
                    int left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
                    row[i] += (byte)((left + prior[i]) >> 1);
                }

                break;

            case 4: // Paeth: whichever of left, above and upper-left is closest to left + above - upper-left
                for (int i = 0; i < row.Length; i++)
                {
                    int left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
                    int upperLeft = i >= bytesPerPixel ? prior[i - bytesPerPixel] : 0;
                    row[i] += Paeth(left, prior[i], upperLeft);
                }

                break;

            default:
                throw new FormatException($"Unknown PNG filter type {filter}; only 0 to 4 exist.");
        }
    }

    /// <summary>
    /// Filters one row (PNG spec, 9.2), choosing for it the filter whose output has the least sum of absolute values,
    /// each byte read as signed, as libpng's heuristic does (PNG spec, 12.8). <paramref name="output"/> takes the
    /// filter type byte and then the row, one byte longer than it.
    /// </summary>
    public static void Filter(ReadOnlySpan<byte> row, ReadOnlySpan<byte> prior, int bytesPerPixel, Span<byte> output)
    {
        Span<byte> trial = row.Length <= 4096 ? stackalloc byte[row.Length] : new byte[row.Length];
        long best = long.MaxValue;
        for (byte filter = 0; filter <= 4; filter++)
        {
            long sum = 0;
            for (int i = 0; i < row.Length; i++)
            {
                int left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0, above = prior[i];
                int upperLeft = i >= bytesPerPixel ? prior[i - bytesPerPixel] : 0;
                int predicted = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => above,
                    3 => (left + above) >> 1,
                    _ => Paeth(left, above, upperLeft),
                };
                trial[i] = (byte)(row[i] - predicted);
                sum += Math.Abs((int)(sbyte)trial[i]);
            }

            if (sum < best)
            {
                best = sum;
                output[0] = filter;
                trial.CopyTo(output[1..]);
            }
        }
    }

    private static byte Paeth(int left, int above, int upperLeft)
    {
        int estimate = left + above - upperLeft;
        int toLeft = Math.Abs(estimate - left);
        int toAbove = Math.Abs(estimate - above);
        int toUpperLeft = Math.Abs(estimate - upperLeft);
        return (byte)(toLeft <= toAbove && toLeft <= toUpperLeft ? left : toAbove <= toUpperLeft ? above : upperLeft);
    }
}
