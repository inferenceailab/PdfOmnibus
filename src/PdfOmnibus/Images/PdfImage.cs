using System.Buffers.Binary;
using System.Security.Cryptography;
using PdfOmnibus.Content;
using PdfOmnibus.Images.Png;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Images;

/// <summary>
/// An image to place on pages (ISO 32000-1, 8.9). Create it once and draw it as often as you like
/// with <see cref="ContentBuilder.DrawImage"/>: the document stores it once, as an image XObject,
/// and each page refers to it by a short name such as /Im1.
/// </summary>
/// <remarks>
/// Images have no size in points. Their pixels are stretched over whatever rectangle
/// <see cref="ContentBuilder.DrawImage"/> is given, so the same image can be drawn small or large.
/// </remarks>
public sealed partial class PdfImage
{
    // Adobe CMYK JPEGs store 255 - value. Decode maps each component's [0 1] range to [1 0] (8.9.5.2).
    private static readonly double[] InvertedCmyk = [1, 0, 1, 0, 1, 0, 1, 0];

    private readonly byte[] _data;
    private readonly Encoding _encoding;
    private readonly byte[]? _palette;
    private readonly bool _invertedCmyk;
    private string? _contentKey;

    private PdfImage(int width, int height, DeviceColorSpace colorSpace, byte[] data, Encoding encoding,
        int bitsPerComponent = 8, byte[]? palette = null, byte[]? alpha = null, bool invertedCmyk = false)
    {
        Width = width;
        Height = height;
        ColorSpace = colorSpace;
        BitsPerComponent = bitsPerComponent;
        _data = data;
        _encoding = encoding;
        _palette = palette;
        Alpha = alpha;
        _invertedCmyk = invertedCmyk;
    }

    /// <summary>How the image data is stored in the XObject.</summary>
    private enum Encoding
    {
        /// <summary>Uncompressed samples; compressed with Flate on save.</summary>
        Raw,

        /// <summary>A JPEG file, unchanged: DCTDecode.</summary>
        Jpeg,

        /// <summary>PNG image data, unchanged: FlateDecode with the PNG predictor.</summary>
        PngPredicted,
    }

    /// <summary>
    /// How many pixels the file puts in an inch, when it says: a BMP's pixels per meter, a PNG's pHYs chunk, a JPEG's
    /// JFIF density, a TIFF's XResolution and YResolution. Null when it gives none. Layout that sizes images by their own
    /// resolution starts from this.
    /// </summary>
    public ImageResolution? Resolution { get; private init; }

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    /// <summary>The color space the pixels are in. Palette PNGs report DeviceRgb, the space of their palette.</summary>
    public DeviceColorSpace ColorSpace { get; }

    /// <summary>
    /// Bits per color component: 8, or a PNG's own depth (1 to 16) when its data goes into the PDF unchanged.
    /// </summary>
    public int BitsPerComponent { get; }

    /// <summary>
    /// One alpha byte per pixel (0 transparent, 255 opaque), or null when every pixel is opaque.
    /// Written as the image's soft mask (/SMask, 11.6.5.3).
    /// </summary>
    internal byte[]? Alpha { get; }

    /// <summary>True when some pixels are partly or fully transparent.</summary>
    public bool HasTransparency => Alpha is not null;

    /// <summary>
    /// A SHA-256 over everything that ends up in the XObject: encoding, size, color space, bit depth,
    /// palette, decode array, data and alpha. Two images with the same key produce identical XObjects,
    /// so the document stores them once, even when they were created separately. Computed on first use.
    /// </summary>
    internal string ContentKey => _contentKey ??= ComputeContentKey();

    /// <summary>
    /// An image from raw 8-bit samples (8.9.3). Rows run from top to bottom, each row from left
    /// to right, with one byte per color component: 1 byte per pixel for gray, 3 for RGB, 4 for CMYK.
    /// <paramref name="alpha"/>, if given, has one byte per pixel in the same order: 0 is fully
    /// transparent, 255 fully opaque.
    /// </summary>
    /// <example>A 2 x 1 image, red then blue: <c>FromPixels(2, 1, DeviceColorSpace.DeviceRgb, [255, 0, 0, 0, 0, 255])</c></example>
    public static PdfImage FromPixels(int width, int height, DeviceColorSpace colorSpace, byte[] samples, byte[]? alpha = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(samples);

        long expected = (long)width * height * DeviceColorSpaces.ComponentCount(colorSpace);
        if (samples.LongLength != expected)
        {
            throw new ArgumentException(
                $"A {width} x {height} {colorSpace} image needs {expected} bytes, but {samples.Length} were given.",
                nameof(samples));
        }

        if (alpha is not null && alpha.LongLength != (long)width * height)
        {
            throw new ArgumentException(
                $"A {width} x {height} image needs {(long)width * height} alpha bytes, but {alpha.Length} were given.",
                nameof(alpha));
        }

        // Copy, so changing the caller's arrays later can't change the image.
        return new PdfImage(width, height, colorSpace, [.. samples], Encoding.Raw,
            alpha: alpha is null ? null : TransparentOrNull([.. alpha]));
    }

    /// <summary>
    /// A JPEG image. The file goes into the PDF unchanged, and PDF viewers decode it themselves
    /// (DCTDecode, 7.4.8), so there is no quality loss and no decoding work here. Only the header
    /// is read, for the size and color space. Baseline and progressive JPEGs in gray, RGB or CMYK
    /// are supported.
    /// </summary>
    /// <exception cref="FormatException">The data is not a JPEG file, or it is damaged.</exception>
    /// <exception cref="NotSupportedException">A JPEG variant PDF can't hold, such as lossless or 12-bit.</exception>
    public static PdfImage FromJpeg(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        JpegInfo info = JpegHeader.Read(data);
        DeviceColorSpace space = info.Components switch
        {
            1 => DeviceColorSpace.DeviceGray,
            3 => DeviceColorSpace.DeviceRgb,
            _ => DeviceColorSpace.DeviceCmyk,
        };

        return new PdfImage(info.Width, info.Height, space, [.. data], Encoding.Jpeg,
            invertedCmyk: info.Components == 4 && info.AdobeMarker)
        { Resolution = info.Resolution };
    }

    /// <summary>A JPEG image read from a stream. See <see cref="FromJpeg(byte[])"/>.</summary>
    public static PdfImage FromJpeg(Stream stream) => FromJpeg(ReadAll(stream));

    /// <summary>
    /// A PNG image: gray, RGB or palette, 1 to 16 bits, with or without transparency or interlacing.
    /// </summary>
    /// <remarks>
    /// When a PNG has no transparency and isn't interlaced, its compressed data goes into the PDF
    /// unchanged: PDF's FlateDecode filter understands PNG's row filters (/Predictor 15, 7.4.4.4),
    /// so nothing is decoded and the file stays as small as the PNG. Otherwise the PNG is decoded to
    /// 8-bit samples, and its transparency (an alpha channel, or a tRNS chunk for palette, gray or RGB
    /// PNGs) becomes a soft mask. Gamma and color profile chunks are ignored.
    /// </remarks>
    /// <exception cref="FormatException">The data is not a PNG file, or it is damaged.</exception>
    /// <exception cref="NotSupportedException">The PNG uses a critical chunk this decoder doesn't know.</exception>
    public static PdfImage FromPng(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        PngFile png = PngFile.Read(data);
        DeviceColorSpace space = png.ColorType is PngColorType.Gray or PngColorType.GrayAlpha
            ? DeviceColorSpace.DeviceGray
            : DeviceColorSpace.DeviceRgb;

        if (!png.HasAlpha && !png.Interlaced)
        {
            return new PdfImage(png.Width, png.Height, space, png.ImageData, Encoding.PngPredicted,
                bitsPerComponent: png.BitDepth, palette: png.Palette is { } palette && png.ColorType == PngColorType.Palette ? palette : null)
            { Resolution = png.Resolution };
        }

        PngPixels pixels = PngPixels.Decode(png);
        return new PdfImage(png.Width, png.Height, space, pixels.Color, Encoding.Raw,
            alpha: pixels.Alpha is null ? null : TransparentOrNull(pixels.Alpha))
        { Resolution = png.Resolution };
    }

    /// <summary>A PNG image read from a stream. See <see cref="FromPng(byte[])"/>.</summary>
    public static PdfImage FromPng(Stream stream) => FromPng(ReadAll(stream));

    /// <summary>
    /// A BMP image: Windows and OS/2 bitmaps with 1, 4 or 8-bit palettes, 16, 24 or 32-bit pixels (32-bit with alpha
    /// when a mask gives it), RLE8 or RLE4 compression, rows bottom-up or top-down. It is decoded to 8-bit RGB samples,
    /// as Pillow decodes it.
    /// </summary>
    /// <exception cref="FormatException">The data is not a BMP file, it is damaged, or it uses JPEG or PNG compression.</exception>
    public static PdfImage FromBmp(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        BmpPixels bmp = BmpDecoder.Decode(data);
        return new PdfImage(bmp.Width, bmp.Height, DeviceColorSpace.DeviceRgb, bmp.Rgb, Encoding.Raw,
            alpha: bmp.Alpha is null ? null : TransparentOrNull(bmp.Alpha))
        { Resolution = bmp.DpiX is { } x && bmp.DpiY is { } y ? new ImageResolution(x, y) : null };
    }

    /// <summary>A BMP image read from a stream. See <see cref="FromBmp(byte[])"/>.</summary>
    public static PdfImage FromBmp(Stream stream) => FromBmp(ReadAll(stream));

    /// <summary>
    /// A TIFF image, its first when it has several: gray, palette, RGB or CMYK, with or without alpha, uncompressed or
    /// compressed with LZW, Deflate or PackBits. CMYK stays CMYK, each ink as the file has it. It is decoded to 8-bit samples.
    /// </summary>
    /// <remarks>Color profiles in the file are ignored, as is its orientation.</remarks>
    /// <exception cref="FormatException">The data is not a TIFF file, or it is damaged.</exception>
    /// <exception cref="NotSupportedException">A kind of TIFF that isn't decoded, such as fax or JPEG compression, tiles, or 16 bits a color.</exception>
    /// <example><code>
    /// page.Content.DrawImage(PdfImage.FromTiff(File.ReadAllBytes("cover-cmyk.tif")), 0, 0, 595, 842);
    /// </code></example>
    public static PdfImage FromTiff(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        TiffPixels tiff = TiffDecoder.Decode(data);
        return new PdfImage(tiff.Width, tiff.Height, tiff.Space, tiff.Samples, Encoding.Raw, alpha: tiff.Alpha is null ? null : TransparentOrNull(tiff.Alpha))
        { Resolution = tiff.Resolution };
    }

    /// <summary>A TIFF image read from a stream. See <see cref="FromTiff(byte[])"/>.</summary>
    public static PdfImage FromTiff(Stream stream) => FromTiff(ReadAll(stream));

    /// <summary>A JPEG, PNG, BMP or TIFF image, whichever the data is, as its first bytes say.</summary>
    /// <exception cref="FormatException">The data is none of them, or it is damaged.</exception>
    /// <exception cref="NotSupportedException">A variant PDF can't hold or PdfOmnibus doesn't decode.</exception>
    public static PdfImage Load(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data switch
        {
            [0xFF, 0xD8, ..] => FromJpeg(data),
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => FromPng(data),
            _ when BmpDecoder.IsBmp(data) => FromBmp(data),
            _ when TiffDecoder.IsTiff(data) => FromTiff(data),
            _ => throw new FormatException("The image is not JPEG, PNG, BMP or TIFF."),
        };
    }

    /// <summary>A JPEG, PNG, BMP or TIFF image read from a stream. See <see cref="Load(byte[])"/>.</summary>
    public static PdfImage Load(Stream stream) => Load(ReadAll(stream));

    /// <summary>
    /// The image XObject (8.9.5, Table 89): a stream whose dictionary describes the pixels and whose
    /// data holds them.
    /// <code>
    /// raw pixels: &lt;&lt; /Type /XObject /Subtype /Image /Width 256 /Height 256 /ColorSpace /DeviceRGB
    ///                /BitsPerComponent 8 /Filter /FlateDecode /Length 1234 &gt;&gt;
    /// JPEG:       ... /Filter /DCTDecode, and for Adobe CMYK also /Decode [1 0 1 0 1 0 1 0]
    /// PNG:        ... /Filter /FlateDecode /DecodeParms &lt;&lt; /Predictor 15 /Colors 3 /BitsPerComponent 8 /Columns 256 &gt;&gt;
    ///             palette PNGs: /ColorSpace [/Indexed /DeviceRGB 15 &lt;palette bytes&gt;]
    /// with alpha: ... /SMask 12 0 R, a second image holding the alpha as gray (see <see cref="CreateSoftMask"/>)
    /// </code>
    /// </summary>
    /// <param name="objects">The document's objects: a soft mask has to be an indirect object of its own.</param>
    internal PdfStream CreateXObject(PdfObjectTable objects)
    {
        var dictionary = new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Image"),
            ["Width"] = new PdfInteger(Width),
            ["Height"] = new PdfInteger(Height),
            ["ColorSpace"] = _palette is { } palette
                // Indexed color space (8.6.6.3): base space, highest index, then the color table.
                ? new PdfArray(new PdfName("Indexed"), DeviceColorSpaces.Name(ColorSpace), new PdfInteger((palette.Length / DeviceColorSpaces.ComponentCount(ColorSpace)) - 1),
                    new PdfString(palette, PdfStringFormat.Hexadecimal))
                : DeviceColorSpaces.Name(ColorSpace),
            ["BitsPerComponent"] = new PdfInteger(BitsPerComponent),
        };

        if (_invertedCmyk)
        {
            dictionary["Decode"] = PdfArray.FromNumbers(InvertedCmyk);
        }

        if (Alpha is { } alpha)
        {
            dictionary["SMask"] = objects.Add(CreateSoftMask(alpha));
        }

        var stream = new PdfStream(_data, dictionary);
        switch (_encoding)
        {
            case Encoding.Raw:
                stream.CompressFlate();
                break;

            case Encoding.Jpeg:
                // The JPEG bytes are already compressed; the filter tells the viewer how to read them.
                stream.Dictionary["Filter"] = new PdfName("DCTDecode");
                break;

            case Encoding.PngPredicted:
                // Flate with PNG row filters (7.4.4.4, Table 10): the viewer undoes them per row.
                stream.Dictionary["Filter"] = new PdfName("FlateDecode");
                stream.Dictionary["DecodeParms"] = new PdfDictionary
                {
                    ["Predictor"] = new PdfInteger(15),
                    ["Colors"] = new PdfInteger(_palette is null ? DeviceColorSpaces.ComponentCount(ColorSpace) : 1),
                    ["BitsPerComponent"] = new PdfInteger(BitsPerComponent),
                    ["Columns"] = new PdfInteger(Width),
                };
                break;
        }

        return stream;
    }

    /// <summary>
    /// The soft mask (11.6.5.3): a gray image of the same size whose samples are the alpha values,
    /// 0 fully transparent to 1 (byte 255) fully opaque. Where the mask is transparent, whatever was
    /// drawn underneath shows through.
    /// <code>&lt;&lt; /Type /XObject /Subtype /Image /Width 256 /Height 256 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode &gt;&gt;</code>
    /// </summary>
    private PdfStream CreateSoftMask(byte[] alpha)
    {
        var mask = new PdfStream(alpha, new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Image"),
            ["Width"] = new PdfInteger(Width),
            ["Height"] = new PdfInteger(Height),
            ["ColorSpace"] = new PdfName("DeviceGray"),
            ["BitsPerComponent"] = new PdfInteger(8),
        });
        mask.CompressFlate();
        return mask;
    }

    private string ComputeContentKey()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // Fixed-size header first, so the variable-length parts can't run into each other.
        Span<byte> header = stackalloc byte[28];
        BinaryPrimitives.WriteInt32LittleEndian(header, (int)_encoding);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], Width);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], Height);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], (int)ColorSpace);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], BitsPerComponent);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], (_invertedCmyk ? 1 : 0) | (_palette is null ? 0 : 2) | (Alpha is null ? 0 : 4));
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], _data.Length);
        hash.AppendData(header);
        hash.AppendData(_data);
        if (_palette is not null)
        {
            hash.AppendData(_palette);
        }

        if (Alpha is not null)
        {
            hash.AppendData(Alpha);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // A mask that is opaque everywhere changes nothing, so it isn't written.
    private static byte[]? TransparentOrNull(byte[] alpha) => alpha.AsSpan().ContainsAnyExcept((byte)255) ? alpha : null;

    private static byte[] ReadAll(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
