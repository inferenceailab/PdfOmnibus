using PdfOmnibus.Images.Png;

namespace PdfOmnibus.Filters;

/// <summary>
/// Predictors for Flate and LZW data (ISO 32000-1, 7.4.4.4, Table 8): before compression, each value was
/// replaced by its difference from a neighbor, which compresses better for images. Decoding adds the
/// neighbors back.
/// </summary>
/// <remarks>
/// <para>Predictor 2 is TIFF's: each component minus the same component of the pixel to its left.</para>
/// <para>Predictors 10 to 15 are PNG's (RFC 2083): every row starts with a byte naming its filter (None,
/// Sub, Up, Average or Paeth), whatever the /Predictor number says, so the same code as PNG images decodes them.</para>
/// </remarks>
internal static class Predictors
{
    /// <exception cref="FormatException">An unknown predictor or a PNG row filter outside 0 to 4.</exception>
    public static byte[] Undo(byte[] data, int predictor, int colors, int bitsPerComponent, int columns)
    {
        if (predictor == 1)
        {
            return data;
        }

        if (colors < 1 || columns < 1 || bitsPerComponent is not (1 or 2 or 4 or 8 or 16))
        {
            throw new FormatException($"Predictor parameters Colors {colors}, BitsPerComponent {bitsPerComponent}, Columns {columns} are not valid.");
        }

        int rowLength = (int)(((long)colors * bitsPerComponent * columns + 7) / 8);
        int bytesPerPixel = Math.Max(1, (colors * bitsPerComponent + 7) / 8);
        return predictor switch
        {
            2 => UndoTiff(data, colors, bitsPerComponent, columns, rowLength),
            >= 10 and <= 15 => UndoPng(data, rowLength, bytesPerPixel),
            _ => throw new FormatException($"Predictor {predictor} is not defined; 1, 2 and 10 to 15 are."),
        };
    }

    /// <summary>
    /// Samples with PNG predictors (/Predictor 15): each row of <paramref name="columns"/> pixels of
    /// <paramref name="colors"/> components of <paramref name="bitsPerComponent"/> bits, rows whole bytes, filtered as
    /// <see cref="PngFilters.Filter"/> chooses, its filter type byte first.
    /// </summary>
    public static byte[] Png(byte[] samples, int colors, int bitsPerComponent, int columns)
    {
        int rowLength = (int)(((long)colors * bitsPerComponent * columns + 7) / 8);
        int bytesPerPixel = Math.Max(1, (colors * bitsPerComponent + 7) / 8);
        int rows = rowLength == 0 ? 0 : samples.Length / rowLength;
        var output = new byte[rows * (rowLength + 1)];
        ReadOnlySpan<byte> prior = new byte[rowLength];
        for (int row = 0; row < rows; row++)
        {
            ReadOnlySpan<byte> current = samples.AsSpan(row * rowLength, rowLength);
            PngFilters.Filter(current, prior, bytesPerPixel, output.AsSpan(row * (rowLength + 1), rowLength + 1));
            prior = current;
        }

        return output;
    }

    private static byte[] UndoPng(byte[] data, int rowLength, int bytesPerPixel)
    {
        int rows = (data.Length + rowLength) / (rowLength + 1); // a short last row still counts
        var output = new byte[rows * rowLength];
        Span<byte> prior = new byte[rowLength];
        int length = 0;
        for (int row = 0, source = 0; row < rows && source < data.Length; row++)
        {
            byte filter = data[source++];
            int available = Math.Min(rowLength, data.Length - source);
            Span<byte> current = output.AsSpan(row * rowLength, rowLength);
            data.AsSpan(source, available).CopyTo(current);
            source += available;
            PngFilters.Unfilter(filter, current, prior, bytesPerPixel);
            current.CopyTo(prior);
            length = (row * rowLength) + available;
        }

        return output[..length];
    }

    // Each component value plus the same component of the pixel before it, in its own bit width.
    private static byte[] UndoTiff(byte[] data, int colors, int bits, int columns, int rowLength)
    {
        byte[] output = (byte[])data.Clone();
        int mask = (1 << bits) - 1;
        for (int start = 0; start + rowLength <= output.Length; start += rowLength)
        {
            Span<byte> row = output.AsSpan(start, rowLength);
            for (int sample = colors; sample < colors * columns; sample++)
            {
                int value = (Read(row, sample, bits) + Read(row, sample - colors, bits)) & mask;
                Write(row, sample, bits, value);
            }
        }

        return output;
    }

    private static int Read(ReadOnlySpan<byte> row, int sample, int bits)
    {
        if (bits == 16)
        {
            return (row[sample * 2] << 8) | row[(sample * 2) + 1];
        }

        int bit = sample * bits;
        return (row[bit / 8] >> (8 - bits - (bit % 8))) & ((1 << bits) - 1);
    }

    private static void Write(Span<byte> row, int sample, int bits, int value)
    {
        if (bits == 16)
        {
            row[sample * 2] = (byte)(value >> 8);
            row[(sample * 2) + 1] = (byte)value;
            return;
        }

        int bit = sample * bits, shift = 8 - bits - (bit % 8);
        int mask = ((1 << bits) - 1) << shift;
        row[bit / 8] = (byte)((row[bit / 8] & ~mask) | ((value << shift) & mask));
    }
}
