using System.Buffers.Binary;
using System.IO.Compression;

namespace PdfOmnibus.Images.Png;

/// <summary>
/// Decoded PNG pixels in the shape PDF wants: 8 bits per component, gray or RGB, with alpha in a
/// separate plane (PDF keeps transparency in a soft mask).
/// </summary>
/// <remarks>
/// Decoding steps: inflate the zlib data, undo each row's filter (<see cref="PngFilters"/>),
/// unpack samples of 1 to 16 bits, put interlaced passes in place, then apply the palette and
/// transparency. Samples become 8-bit like this:
/// <list type="bullet">
/// <item>1, 2 and 4 bits scale exactly: value · 255 / (2^depth − 1)</item>
/// <item>16 bits round: value · 255 / 65535</item>
/// </list>
/// Gamma, background and significant-bits chunks are ignored; the stored values are used as they are.
/// </remarks>
internal sealed class PngPixels
{
    // Adam7 passes (PNG spec, 8.2): first column, first row, column step, row step.
    private static readonly (int X, int Y, int DX, int DY)[] Adam7 =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    private PngPixels(int width, int height, int colorChannels, byte[] color, byte[]? alpha)
    {
        Width = width;
        Height = height;
        ColorChannels = colorChannels;
        Color = color;
        Alpha = alpha;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>1 for gray, 3 for RGB. Palette images become RGB.</summary>
    public int ColorChannels { get; }

    /// <summary>Width × Height × ColorChannels bytes, rows from top to bottom.</summary>
    public byte[] Color { get; }

    /// <summary>Width × Height alpha bytes (0 transparent, 255 opaque), or null when the image is opaque.</summary>
    public byte[]? Alpha { get; }

    public static PngPixels Decode(PngFile png)
    {
        int width = png.Width;
        int height = png.Height;
        int colorChannels = png.ColorType is PngColorType.Gray or PngColorType.GrayAlpha ? 1 : 3;

        long pixelCount = (long)width * height;
        if (pixelCount * colorChannels > Array.MaxLength)
        {
            throw new NotSupportedException($"The PNG is too large to decode: {width} x {height} pixels.");
        }

        var color = new byte[pixelCount * colorChannels];
        byte[]? alpha = png.HasAlpha ? new byte[pixelCount] : null;
        var writer = new PixelWriter(png, color, alpha);

        IEnumerable<(int X, int Y, int DX, int DY)> passes = png.Interlaced ? Adam7 : [(0, 0, 1, 1)];
        int bitsPerPixel = png.Channels * png.BitDepth;
        byte[] raw = Inflate(png.ImageData, ExpectedLength(width, height, bitsPerPixel, passes));

        int offset = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            // Pixels in this pass; a pass can be empty for very small images.
            int passWidth = (width - x0 + dx - 1) / dx;
            int passHeight = (height - y0 + dy - 1) / dy;
            if (passWidth <= 0 || passHeight <= 0)
            {
                continue;
            }

            int rowBytes = (int)(((long)passWidth * bitsPerPixel + 7) / 8);
            int bytesPerPixel = Math.Max(1, bitsPerPixel / 8);
            var prior = new byte[rowBytes];
            var row = new byte[rowBytes];

            for (int y = 0; y < passHeight; y++)
            {
                byte filter = raw[offset];
                raw.AsSpan(offset + 1, rowBytes).CopyTo(row);
                offset += rowBytes + 1;

                PngFilters.Unfilter(filter, row, prior, bytesPerPixel);
                for (int x = 0; x < passWidth; x++)
                {
                    writer.Write(row, x, (((long)(y0 + (y * dy))) * width) + x0 + (x * dx));
                }

                (prior, row) = (row, prior);
            }
        }

        return new PngPixels(width, height, colorChannels, color, alpha);
    }

    /// <summary>Gray, RGB and alpha as RGBA, 4 bytes per pixel. For tests and comparisons.</summary>
    public byte[] ToRgba8()
    {
        var rgba = new byte[(long)Width * Height * 4];
        for (long i = 0; i < (long)Width * Height; i++)
        {
            for (int c = 0; c < 3; c++)
            {
                rgba[(i * 4) + c] = Color[(i * ColorChannels) + (ColorChannels == 1 ? 0 : c)];
            }

            rgba[(i * 4) + 3] = Alpha is null ? (byte)255 : Alpha[i];
        }

        return rgba;
    }

    // Filtered size: per pass, each row is a filter byte plus its packed samples.
    private static long ExpectedLength(int width, int height, int bitsPerPixel, IEnumerable<(int X, int Y, int DX, int DY)> passes)
    {
        long total = 0;
        foreach (var (x0, y0, dx, dy) in passes)
        {
            long passWidth = (width - x0 + dx - 1) / dx;
            long passHeight = (height - y0 + dy - 1) / dy;
            if (passWidth > 0 && passHeight > 0)
            {
                total += passHeight * (1 + (((passWidth * bitsPerPixel) + 7) / 8));
            }
        }

        return total;
    }

    // Inflates exactly the bytes the image needs, so a damaged or hostile stream can't make it allocate more.
    private static byte[] Inflate(byte[] zlibData, long expectedLength)
    {
        if (expectedLength > Array.MaxLength)
        {
            throw new NotSupportedException("The PNG is too large to decode.");
        }

        var raw = new byte[expectedLength];
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(zlibData), CompressionMode.Decompress);
            zlib.ReadExactly(raw);
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
        {
            throw new FormatException("The PNG image data is damaged or too short: it can't be decompressed.", error);
        }

        return raw;
    }

    /// <summary>Turns one unfiltered pixel into 8-bit color and alpha at its place in the image.</summary>
    private sealed class PixelWriter(PngFile png, byte[] color, byte[]? alpha)
    {
        private readonly PngColorType _colorType = png.ColorType;
        private readonly int _depth = png.BitDepth;
        private readonly int _channels = png.Channels;
        private readonly byte[]? _palette = png.Palette;
        private readonly byte[]? _transparency = png.Transparency;

        public void Write(ReadOnlySpan<byte> row, int x, long pixel)
        {
            switch (_colorType)
            {
                case PngColorType.Gray:
                    {
                        int gray = Sample(row, x, 0);
                        color[pixel] = ToByte(gray);
                        if (alpha is not null)
                        {
                            alpha[pixel] = gray == Key(0) ? (byte)0 : (byte)255;
                        }

                        break;
                    }

                case PngColorType.Rgb:
                    {
                        int r = Sample(row, x, 0);
                        int g = Sample(row, x, 1);
                        int b = Sample(row, x, 2);
                        color[pixel * 3] = ToByte(r);
                        color[(pixel * 3) + 1] = ToByte(g);
                        color[(pixel * 3) + 2] = ToByte(b);
                        if (alpha is not null)
                        {
                            alpha[pixel] = r == Key(0) && g == Key(1) && b == Key(2) ? (byte)0 : (byte)255;
                        }

                        break;
                    }

                case PngColorType.Palette:
                    {
                        int index = Sample(row, x, 0);
                        if ((index * 3) + 2 >= _palette!.Length)
                        {
                            throw new FormatException($"A PNG pixel uses palette entry {index}, but the palette has {_palette.Length / 3}.");
                        }

                        color[pixel * 3] = _palette[index * 3];
                        color[(pixel * 3) + 1] = _palette[(index * 3) + 1];
                        color[(pixel * 3) + 2] = _palette[(index * 3) + 2];
                        if (alpha is not null)
                        {
                            alpha[pixel] = index < _transparency!.Length ? _transparency[index] : (byte)255;
                        }

                        break;
                    }

                case PngColorType.GrayAlpha:
                    color[pixel] = ToByte(Sample(row, x, 0));
                    alpha![pixel] = ToByte(Sample(row, x, 1));
                    break;

                default: // RGBA
                    color[pixel * 3] = ToByte(Sample(row, x, 0));
                    color[(pixel * 3) + 1] = ToByte(Sample(row, x, 1));
                    color[(pixel * 3) + 2] = ToByte(Sample(row, x, 2));
                    alpha![pixel] = ToByte(Sample(row, x, 3));
                    break;
            }
        }

        // Sample c of pixel x. Depths below 8 are packed from the high bits down.
        private int Sample(ReadOnlySpan<byte> row, int x, int c)
        {
            long index = ((long)x * _channels) + c;
            switch (_depth)
            {
                case 8:
                    return row[(int)index];
                case 16:
                    return BinaryPrimitives.ReadUInt16BigEndian(row[(int)(index * 2)..]);
                default:
                    long bit = index * _depth;
                    int shift = 8 - _depth - (int)(bit & 7);
                    return (row[(int)(bit >> 3)] >> shift) & ((1 << _depth) - 1);
            }
        }

        private byte ToByte(int value) => _depth switch
        {
            8 => (byte)value,
            16 => (byte)(((value * 255) + 32767) / 65535),
            _ => (byte)(value * 255 / ((1 << _depth) - 1)),
        };

        // tRNS key component c (16 bits each), masked to the bit depth.
        private int Key(int c) => BinaryPrimitives.ReadUInt16BigEndian(_transparency.AsSpan(c * 2)) & ((1 << _depth) - 1);
    }
}
