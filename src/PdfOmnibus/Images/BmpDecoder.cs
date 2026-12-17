using System.Buffers.Binary;
using System.Numerics;

namespace PdfOmnibus.Images;

/// <summary>A decoded BMP: 8-bit RGB pixels, rows top to bottom, alpha where the file has it, and its resolution.</summary>
internal sealed record BmpPixels(int Width, int Height, byte[] Rgb, byte[]? Alpha, double? DpiX, double? DpiY)
{
    /// <summary>The pixels as 8-bit RGBA: what the tests compare with Pillow's.</summary>
    public byte[] ToRgba8()
    {
        var rgba = new byte[Width * Height * 4];
        for (int i = 0; i < Width * Height; i++)
        {
            rgba[i * 4] = Rgb[i * 3];
            rgba[(i * 4) + 1] = Rgb[(i * 3) + 1];
            rgba[(i * 4) + 2] = Rgb[(i * 3) + 2];
            rgba[(i * 4) + 3] = Alpha?[i] ?? 255;
        }

        return rgba;
    }
}

/// <summary>
/// Decodes Windows and OS/2 bitmaps, as Microsoft documents them: the core header (OS/2 1.x), the info header and its
/// V2 to V5 successors; 1, 4 and 8-bit palettes, 16-bit (5-5-5, or masks), 24-bit, 32-bit (masks, alpha); RLE8 and
/// RLE4; rows bottom-up or top-down. Malformed files throw <see cref="FormatException"/>.
/// </summary>
/// <remarks>
/// Where the format leaves room, it decodes as Pillow does, the reference its tests compare with: 32-bit pixels have
/// alpha only when a mask says where; mask values scale to 8 bits as <c>value * 255 / max</c>, rounded down; pixels an
/// RLE delta skips are palette index 0.
/// </remarks>
internal static class BmpDecoder
{
    private const int BiRgb = 0, BiRle8 = 1, BiRle4 = 2, BiBitfields = 3, BiAlphaBitfields = 6;

    public static bool IsBmp(ReadOnlySpan<byte> data) => data.Length >= 26 && data[0] == 'B' && data[1] == 'M';

    public static BmpPixels Decode(ReadOnlySpan<byte> data)
    {
        if (!IsBmp(data))
        {
            throw new FormatException("Not a BMP file: it doesn't start with BM.");
        }

        int offset = (int)Read32(data, 10);
        int size = (int)Read32(data, 14);
        if (size is not (12 or 40 or 52 or 56 or 64 or 108 or 124) || 14 + size > data.Length)
        {
            throw new FormatException($"A BMP header of {size} bytes isn't one PdfOmnibus knows.");
        }

        int width, height, bits, compression = BiRgb, colors = 0;
        double? dpiX = null, dpiY = null;
        uint[]? masks = null;
        int paletteEntry = 4;
        if (size == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
            height = BinaryPrimitives.ReadInt16LittleEndian(data[20..]);
            bits = BinaryPrimitives.ReadUInt16LittleEndian(data[24..]);
            paletteEntry = 3;
        }
        else
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
            height = BinaryPrimitives.ReadInt32LittleEndian(data[22..]);
            bits = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]);
            compression = (int)Read32(data, 30);
            int ppmX = BinaryPrimitives.ReadInt32LittleEndian(data[38..]), ppmY = BinaryPrimitives.ReadInt32LittleEndian(data[42..]);
            (dpiX, dpiY) = (ppmX > 0 ? ppmX * 0.0254 : null, ppmY > 0 ? ppmY * 0.0254 : null);
            colors = (int)Read32(data, 46);
            if (compression is BiBitfields or BiAlphaBitfields)
            {
                // The masks: inside a V2 header or later, else right after the info header.
                int count = compression == BiAlphaBitfields || size >= 56 ? 4 : 3;
                int at = size >= 52 ? 54 : 14 + size;
                if (at + (4 * count) > data.Length)
                {
                    throw new FormatException("The BMP's color masks are cut short.");
                }

                masks = new uint[count];
                for (int i = 0; i < count; i++)
                {
                    masks[i] = Read32(data, at + (4 * i));
                }

                if (size == 40 || size == 64)
                {
                    size += 4 * count; // the palette, if any, follows the masks
                }
            }
            else if (size >= 108 && bits == 32 && compression == BiRgb)
            {
                masks = null; // BI_RGB ignores the V4 masks
            }
        }

        bool topDown = height < 0;
        height = Math.Abs(height);
        if (width <= 0 || height <= 0 || (long)width * height > 1 << 28)
        {
            throw new FormatException($"A BMP of {width} by {height} pixels can't be decoded.");
        }

        if (compression is not (BiRgb or BiRle8 or BiRle4 or BiBitfields or BiAlphaBitfields)
            || (compression == BiRle8 && bits != 8) || (compression == BiRle4 && bits != 4)
            || (compression is BiBitfields or BiAlphaBitfields && bits is not (16 or 32))
            || bits is not (1 or 4 or 8 or 16 or 24 or 32))
        {
            throw new FormatException($"BMP compression {compression} with {bits} bits per pixel isn't supported.");
        }

        if (topDown && compression is BiRle8 or BiRle4)
        {
            throw new FormatException("A run-length BMP can't be top-down.");
        }

        byte[][] palette = [];
        if (bits <= 8)
        {
            int count = colors > 0 ? Math.Min(colors, 1 << bits) : 1 << bits;
            int at = 14 + size;
            count = Math.Min(count, Math.Max(0, (Math.Min(offset, data.Length) - at) / paletteEntry));
            palette = new byte[count][];
            for (int i = 0; i < count; i++)
            {
                int entry = at + (i * paletteEntry);
                palette[i] = [data[entry + 2], data[entry + 1], data[entry]];
            }
        }

        if (offset < 14 + size || offset > data.Length)
        {
            throw new FormatException("The BMP's pixel data starts outside the file.");
        }

        var rgb = new byte[width * height * 3];
        byte[]? alpha = masks is { Length: 4 } && masks[3] != 0 && bits == 32 ? new byte[width * height] : null;
        ReadOnlySpan<byte> pixels = data[offset..];
        if (compression is BiRle8 or BiRle4)
        {
            byte[] indexes = Rle(pixels, width, height, compression == BiRle4);
            for (int i = 0; i < indexes.Length; i++)
            {
                SetIndexed(rgb, i, indexes[i], palette);
            }

            return new BmpPixels(width, height, rgb, null, dpiX, dpiY);
        }

        int stride = (((width * bits) + 31) / 32) * 4;
        if ((long)stride * height > pixels.Length)
        {
            throw new FormatException("The BMP's pixel data is cut short.");
        }

        masks ??= bits switch
        {
            16 => [0x7C00, 0x03E0, 0x001F],
            32 => [0x00FF0000, 0x0000FF00, 0x000000FF],
            _ => null,
        };
        for (int y = 0; y < height; y++)
        {
            ReadOnlySpan<byte> row = pixels.Slice((topDown ? y : height - 1 - y) * stride, stride);
            for (int x = 0; x < width; x++)
            {
                int i = (y * width) + x;
                switch (bits)
                {
                    case 1 or 4 or 8:
                        int bit = x * bits;
                        int index = (row[bit / 8] >> (8 - bits - (bit % 8))) & ((1 << bits) - 1);
                        SetIndexed(rgb, i, index, palette);
                        break;
                    case 24:
                        rgb[i * 3] = row[(x * 3) + 2];
                        rgb[(i * 3) + 1] = row[(x * 3) + 1];
                        rgb[(i * 3) + 2] = row[x * 3];
                        break;
                    default:
                        uint value = bits == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                        rgb[i * 3] = Scale(value, masks![0]);
                        rgb[(i * 3) + 1] = Scale(value, masks[1]);
                        rgb[(i * 3) + 2] = Scale(value, masks[2]);
                        if (alpha is not null)
                        {
                            alpha[i] = Scale(value, masks[3]);
                        }

                        break;
                }
            }
        }

        return new BmpPixels(width, height, rgb, alpha, dpiX, dpiY);
    }

    // RLE8 and RLE4 (Microsoft's "Bitmap Compression"): runs, absolute runs padded to a word, end of line, end of
    // bitmap, delta. Rows come bottom-up; the result is top-down. Pixels never set stay index 0.
    private static byte[] Rle(ReadOnlySpan<byte> data, int width, int height, bool four)
    {
        var indexes = new byte[width * height];
        int x = 0, y = 0, at = 0; // y counts rows from the bottom
        void Put(int index)
        {
            if (x < width && y < height)
            {
                indexes[((height - 1 - y) * width) + x] = (byte)index;
            }

            x++;
        }

        // Every pixel is set once the last row is: data may end there, with or without an end of bitmap.
        bool Complete() => y > height - 1 || (y == height - 1 && x >= width);
        while (y < height)
        {
            if (at + 2 > data.Length)
            {
                return Complete() ? indexes : throw new FormatException("The BMP's run-length data ends before the image does.");
            }

            int count = data[at], value = data[at + 1];
            at += 2;
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    Put(four ? (i % 2 == 0 ? value >> 4 : value & 0x0F) : value);
                }

                continue;
            }

            switch (value)
            {
                case 0:
                    (x, y) = (0, y + 1);
                    break;
                case 1:
                    // An end of bitmap before every row is there: Pillow refuses it, and so does PdfOmnibus.
                    return Complete() ? indexes : throw new FormatException("The BMP's run-length data ends before the image does.");
                case 2:
                    if (at + 2 > data.Length)
                    {
                        throw new FormatException("The BMP's run-length delta is cut short.");
                    }

                    (x, y) = (x + data[at], y + data[at + 1]);
                    at += 2;
                    break;
                default:
                    int bytes = four ? (value + 1) / 2 : value;
                    if (at + bytes > data.Length)
                    {
                        throw new FormatException("The BMP's absolute run is cut short.");
                    }

                    for (int i = 0; i < value; i++)
                    {
                        Put(four ? (i % 2 == 0 ? data[at + (i / 2)] >> 4 : data[at + (i / 2)] & 0x0F) : data[at + i]);
                    }

                    at += bytes + (bytes % 2);
                    break;
            }
        }

        return indexes;
    }

    private static void SetIndexed(byte[] rgb, int i, int index, byte[][] palette)
    {
        if (index < palette.Length)
        {
            rgb[i * 3] = palette[index][0];
            rgb[(i * 3) + 1] = palette[index][1];
            rgb[(i * 3) + 2] = palette[index][2];
        }
    }

    // A masked component as 8 bits: value * 255 / max, rounded down, as Pillow's unpackers do.
    private static byte Scale(uint value, uint mask)
    {
        if (mask == 0)
        {
            return 0;
        }

        int shift = BitOperations.TrailingZeroCount(mask);
        uint max = mask >> shift;
        return (byte)((((value & mask) >> shift) * 255UL) / max);
    }

    private static uint Read32(ReadOnlySpan<byte> data, int at) =>
        at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) : throw new FormatException("The BMP header is cut short.");
}
