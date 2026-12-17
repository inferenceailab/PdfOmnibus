using System.Buffers.Binary;
using System.Text;

namespace PdfOmnibus.Images.Png;

/// <summary>PNG color types (PNG spec, 11.2.2, Table 11.1).</summary>
internal enum PngColorType : byte
{
    Gray = 0,
    Rgb = 2,
    Palette = 3,
    GrayAlpha = 4,
    Rgba = 6,
}

/// <summary>
/// The chunks of a PNG file (PNG spec, 5 and 11): header, palette, transparency, and the
/// compressed image data. Pixels are not decoded here; <see cref="PngPixels"/> does that.
/// </summary>
/// <remarks>
/// <code>
/// 89 50 4E 47 0D 0A 1A 0A          signature
/// length, "IHDR", 13 bytes, CRC    header: width, height, bit depth, color type, interlace
/// length, "PLTE", ..., CRC         palette (color type 3)
/// length, "tRNS", ..., CRC         transparency (optional)
/// length, "IDAT", ..., CRC         image data: one zlib stream, split over any number of IDATs
/// 0, "IEND", CRC                   end
/// </code>
/// Every chunk's CRC is checked, so data that reaches PDF unchanged is known to be intact.
/// </remarks>
internal sealed class PngFile
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private PngFile()
    {
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Bits per sample: 1, 2, 4, 8 or 16 depending on the color type.</summary>
    public int BitDepth { get; private set; }

    public PngColorType ColorType { get; private set; }

    /// <summary>Adam7 interlacing (PNG spec, 8.2).</summary>
    public bool Interlaced { get; private set; }

    /// <summary>PLTE: 3 bytes (red, green, blue) per entry.</summary>
    public byte[]? Palette { get; private set; }

    /// <summary>tRNS, raw: one alpha per palette entry, or a gray or RGB color that is fully transparent.</summary>
    public byte[]? Transparency { get; private set; }

    /// <summary>The pixel density from the pHYs chunk, when it gives one in pixels per meter.</summary>
    public ImageResolution? Resolution { get; private set; }

    /// <summary>The IDAT chunks' contents joined together: one zlib stream.</summary>
    public byte[] ImageData { get; private set; } = [];

    /// <summary>Samples per pixel.</summary>
    public int Channels => ColorType switch
    {
        PngColorType.Gray or PngColorType.Palette => 1,
        PngColorType.GrayAlpha => 2,
        PngColorType.Rgb => 3,
        _ => 4,
    };

    /// <summary>True when some pixels can be transparent: an alpha channel or a tRNS chunk.</summary>
    public bool HasAlpha => ColorType is PngColorType.GrayAlpha or PngColorType.Rgba || Transparency is not null;

    public static PngFile Read(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith(Signature))
        {
            throw new FormatException("Not a PNG file: it must start with the 8-byte PNG signature 89 50 4E 47 0D 0A 1A 0A.");
        }

        var png = new PngFile();
        using var imageData = new MemoryStream();
        bool headerSeen = false;
        bool imageDataEnded = false;
        int position = Signature.Length;

        while (true)
        {
            // length (4), type (4), data (length), CRC (4)
            if (position + 12 > data.Length)
            {
                throw new FormatException("The PNG file is truncated: it ends before the IEND chunk.");
            }

            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            if (length > int.MaxValue || position + 12 + (long)length > data.Length)
            {
                throw new FormatException("The PNG file is truncated: a chunk runs past the end of the file.");
            }

            ReadOnlySpan<byte> type = data.Slice(position + 4, 4);
            ReadOnlySpan<byte> body = data.Slice(position + 8, (int)length);
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 8 + (int)length)..]);
            string name = Encoding.ASCII.GetString(type);

            if (Crc32.Compute(data.Slice(position + 4, 4 + (int)length)) != crc)
            {
                throw new FormatException($"The PNG chunk {name} is damaged: its CRC doesn't match.");
            }

            if (!headerSeen && name != "IHDR")
            {
                throw new FormatException("The first PNG chunk must be IHDR.");
            }

            if (imageData.Length > 0 && name != "IDAT")
            {
                imageDataEnded = true;
            }

            switch (name)
            {
                case "IHDR":
                    png.ReadHeader(body);
                    headerSeen = true;
                    break;
                case "PLTE":
                    png.ReadPalette(body);
                    break;
                case "tRNS":
                    png.Transparency = body.ToArray();
                    break;
                case "pHYs" when body.Length >= 9 && body[8] == 1:
                    // Pixels per unit, x then y; unit 1 is the meter (0 gives only the aspect ratio).
                    uint perMeterX = BinaryPrimitives.ReadUInt32BigEndian(body), perMeterY = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
                    png.Resolution = perMeterX > 0 && perMeterY > 0 ? new ImageResolution(perMeterX * 0.0254, perMeterY * 0.0254) : null;
                    break;
                case "IDAT":
                    if (imageDataEnded)
                    {
                        throw new FormatException("The PNG IDAT chunks must follow each other directly.");
                    }

                    imageData.Write(body);
                    break;
                case "IEND":
                    png.ImageData = imageData.ToArray();
                    png.Validate();
                    return png;
                default:
                    // An uppercase first letter (bit 5 clear) marks a critical chunk (5.4):
                    // a decoder that doesn't know it can't show the image correctly.
                    if ((type[0] & 0x20) == 0)
                    {
                        throw new NotSupportedException($"The PNG uses a critical chunk this decoder doesn't know: {name}.");
                    }

                    break;
            }

            position += 12 + (int)length;
        }
    }

    // IHDR (11.2.2): width, height, bit depth, color type, compression, filter, interlace.
    private void ReadHeader(ReadOnlySpan<byte> body)
    {
        if (body.Length != 13)
        {
            throw new FormatException("The PNG IHDR chunk must be 13 bytes.");
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(body);
        uint height = BinaryPrimitives.ReadUInt32BigEndian(body[4..]);
        if (width is 0 or > int.MaxValue || height is 0 or > int.MaxValue)
        {
            throw new FormatException($"The PNG size {width} x {height} is not valid.");
        }

        int bitDepth = body[8];
        int colorType = body[9];
        bool valid = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => bitDepth is 8 or 16,
            _ => false,
        };
        if (!valid)
        {
            throw new FormatException($"PNG color type {colorType} with bit depth {bitDepth} is not allowed (PNG spec, Table 11.1).");
        }

        if (body[10] != 0 || body[11] != 0 || body[12] > 1)
        {
            throw new FormatException("The PNG uses an unknown compression, filter or interlace method.");
        }

        Width = (int)width;
        Height = (int)height;
        BitDepth = bitDepth;
        ColorType = (PngColorType)colorType;
        Interlaced = body[12] == 1;
    }

    private void ReadPalette(ReadOnlySpan<byte> body)
    {
        if (body.Length == 0 || body.Length % 3 != 0 || body.Length > 256 * 3)
        {
            throw new FormatException("The PNG palette (PLTE) must hold 1 to 256 entries of 3 bytes.");
        }

        Palette = body.ToArray();
    }

    private void Validate()
    {
        if (ImageData.Length == 0)
        {
            throw new FormatException("The PNG file has no image data (IDAT).");
        }

        if (ColorType == PngColorType.Palette && Palette is null)
        {
            throw new FormatException("A palette PNG needs a PLTE chunk.");
        }

        // tRNS (11.3.2.1): an alpha per palette entry, or one 16-bit gray or RGB key. Not allowed with an alpha channel.
        if (Transparency is { } transparency)
        {
            bool valid = ColorType switch
            {
                PngColorType.Gray => transparency.Length == 2,
                PngColorType.Rgb => transparency.Length == 6,
                PngColorType.Palette => transparency.Length <= Palette!.Length / 3,
                _ => false,
            };
            if (!valid)
            {
                throw new FormatException("The PNG transparency chunk (tRNS) doesn't fit the color type.");
            }
        }
    }
}
