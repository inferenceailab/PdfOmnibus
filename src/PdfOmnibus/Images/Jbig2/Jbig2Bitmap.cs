namespace PdfOmnibus.Images.Jbig2;

/// <summary>
/// A JBIG2 bitmap (ITU-T T.88, 4.2): rows of pixels, most significant bit first, each row a whole number of bytes,
/// 1 black and 0 white. Pixels outside it read as 0, as the decoding procedures say (6.2.5.2).
/// </summary>
internal sealed class Jbig2Bitmap
{
    /// <summary>The most bytes a bitmap may take, as a guard against data that claims huge images.</summary>
    public const long MaxBytes = 1L << 28;

    /// <summary>A white bitmap.</summary>
    /// <exception cref="FormatException">The size is negative.</exception>
    /// <exception cref="NotSupportedException">It would take more than <see cref="MaxBytes"/>.</exception>
    public Jbig2Bitmap(int width, int height)
    {
        if (width < 0 || height < 0)
        {
            throw new FormatException($"A JBIG2 bitmap of {width} by {height} pixels.");
        }

        if ((width + 7L) / 8 * height > MaxBytes)
        {
            throw new NotSupportedException($"A JBIG2 bitmap of {width} by {height} pixels is larger than PdfOmnibus decodes.");
        }

        Width = width;
        Height = height;
        Stride = (width + 7) / 8;
        Data = new byte[Stride * height];
    }

    public int Width { get; }

    public int Height { get; private set; }

    /// <summary>Bytes a row.</summary>
    public int Stride { get; }

    /// <summary>The rows, 1 black.</summary>
    public byte[] Data { get; private set; }

    public int this[int x, int y]
    {
        get => (uint)x < (uint)Width && (uint)y < (uint)Height ? (Data[(y * Stride) + (x >> 3)] >> (7 - (x & 7))) & 1 : 0;
        set
        {
            int index = (y * Stride) + (x >> 3), mask = 0x80 >> (x & 7);
            Data[index] = (byte)(value != 0 ? Data[index] | mask : Data[index] & ~mask);
        }
    }

    /// <summary>Every pixel black, or white.</summary>
    public void Fill(bool black) => Data.AsSpan().Fill(black ? (byte)0xFF : (byte)0);

    /// <summary>Row <paramref name="y"/>.</summary>
    public Span<byte> Row(int y) => Data.AsSpan(y * Stride, Stride);

    /// <summary>More rows, of the pixel <paramref name="black"/> says (a striped page of unknown height, 7.4.8.2).</summary>
    public void Grow(int height, bool black)
    {
        if (height <= Height)
        {
            return;
        }

        if ((long)Stride * height > MaxBytes)
        {
            throw new NotSupportedException($"A JBIG2 page of more than {height} rows is larger than PdfOmnibus decodes.");
        }

        byte[] data = new byte[Stride * height];
        Data.CopyTo(data, 0);
        data.AsSpan(Data.Length).Fill(black ? (byte)0xFF : (byte)0);
        Data = data;
        Height = height;
    }

    /// <summary>Only the first <paramref name="height"/> rows.</summary>
    public void Crop(int height)
    {
        if (height < Height)
        {
            Data = Data[..(Stride * height)];
            Height = height;
        }
    }

    /// <summary>
    /// Combines <paramref name="region"/> into this bitmap with its top-left at (<paramref name="x"/>,
    /// <paramref name="y"/>) (T.88, 6.1, Table 1 and 7.4.1.5): OR (0), AND (1), XOR (2), XNOR (3) or REPLACE (4). What
    /// falls outside this bitmap is dropped.
    /// </summary>
    public void Combine(Jbig2Bitmap region, int x, int y, int operation)
    {
        if (x >= 0 && (x & 7) == 0)
        {
            CombineBytes(region, x, y, operation);
            return;
        }

        for (int row = Math.Max(0, -y); row < region.Height && y + row < Height; row++)
        {
            for (int column = Math.Max(0, -x); column < region.Width && x + column < Width; column++)
            {
                int old = this[x + column, y + row], value = region[column, row];
                this[x + column, y + row] = operation switch
                {
                    0 => old | value,
                    1 => old & value,
                    2 => old ^ value,
                    3 => 1 - (old ^ value),
                    _ => value,
                };
            }
        }
    }

    // The same, a byte at a time, for a region that starts on a byte of this bitmap: each byte's pixels in the region
    // (and in this bitmap) by a mask, the others kept.
    private void CombineBytes(Jbig2Bitmap region, int x, int y, int operation)
    {
        int first = x >> 3, columns = Math.Min(region.Width, Width - x);
        if (columns <= 0)
        {
            return;
        }

        int bytes = (columns + 7) >> 3;
        byte lastMask = (byte)(0xFF << ((8 - (columns & 7)) & 7));
        for (int row = Math.Max(0, -y); row < region.Height && y + row < Height; row++)
        {
            Span<byte> target = Data.AsSpan(((y + row) * Stride) + first, bytes);
            ReadOnlySpan<byte> source = region.Data.AsSpan(row * region.Stride, bytes);
            for (int i = 0; i < bytes; i++)
            {
                int mask = i == bytes - 1 ? lastMask : 0xFF, old = target[i], value = source[i];
                int combined = operation switch
                {
                    0 => old | value,
                    1 => old & value,
                    2 => old ^ value,
                    3 => ~(old ^ value),
                    _ => value,
                };
                target[i] = (byte)((old & ~mask) | (combined & mask));
            }
        }
    }
}
