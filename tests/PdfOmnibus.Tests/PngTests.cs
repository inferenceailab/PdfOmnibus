using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Images.Png;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// PNG decoding against PngSuite (tests/PdfOmnibus.Tests/Fixtures/pngsuite), with pypng as the reference:
/// tools/fixtures/make_png_reference.py wrote the expected pixels.
/// </summary>
public class PngTests
{
    private static readonly string Suite = Path.Combine(AppContext.BaseDirectory, "Fixtures", "pngsuite");

    // name -> "width height sha256" or "error ..."
    private static readonly Dictionary<string, string[]> Expected = File.ReadAllLines(Path.Combine(Suite, "expected-rgba8.txt"))
        .Select(line => line.Split(' '))
        .ToDictionary(parts => parts[0], parts => parts[1..]);

    public static TheoryData<string> AllFiles() => [.. Expected.Keys];

    public static TheoryData<string> ValidFiles() => [.. Expected.Where(e => e.Value[0] != "error").Select(e => e.Key)];

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Suite, name));

    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    // The image the page draws as /Im1 (a transparent image also has a soft mask stream).
    private static PdfStream XObjectFor(PdfImage image)
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.DrawImage(image, 0, 0, 100, 100);
        var reference = (PdfReference)((PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)["XObject"]!)["Im1"]!;
        return (PdfStream)document.Objects.Entries.Single(entry => entry.Reference == reference).Value;
    }

    private static byte[] Inflate(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    // ---------------------------------------------------------------- the decoder against pypng

    [Theory]
    [MemberData(nameof(AllFiles))]
    public void Pngsuite_file_decodes_like_the_reference(string name)
    {
        string[] expected = Expected[name];
        byte[] data = Read(name);

        if (expected[0] == "error")
        {
            Assert.Throws<FormatException>(() => PngPixels.Decode(PngFile.Read(data)));
            return;
        }

        PngPixels pixels = PngPixels.Decode(PngFile.Read(data));
        Assert.Equal(int.Parse(expected[0]), pixels.Width);
        Assert.Equal(int.Parse(expected[1]), pixels.Height);
        Assert.Equal(expected[2], Sha256(pixels.ToRgba8()));
    }

    // ---------------------------------------------------------------- the PDF side

    [Theory]
    [MemberData(nameof(ValidFiles))]
    public void Pdf_image_shows_the_same_pixels_as_the_reference(string name)
    {
        byte[] data = Read(name);
        PngFile png = PngFile.Read(data);
        PdfImage image = PdfImage.FromPng(data);
        PdfStream xobject = XObjectFor(image);

        if (!png.HasAlpha && !png.Interlaced)
        {
            // Fast path: the PNG data is in the PDF unchanged.
            Assert.Equal(png.ImageData, xobject.Data);
            Assert.Equal(png.BitDepth, image.BitsPerComponent);
            Assert.Equal(Expected[name][2], Sha256(DecodeLikeAViewer(xobject)));
        }
        else
        {
            // Slow path: decoded 8-bit samples; alpha with any transparent pixel becomes the soft mask.
            Assert.Null(xobject.Dictionary["DecodeParms"]);
            Assert.Equal(8, image.BitsPerComponent);
            PngPixels pixels = PngPixels.Decode(png);
            Assert.Equal(pixels.Color, Inflate(xobject.Data));
            byte[]? expectedAlpha = pixels.Alpha is { } alpha && alpha.Any(a => a != 255) ? alpha : null;
            Assert.Equal(expectedAlpha, image.Alpha);
            Assert.Equal(expectedAlpha is not null, xobject.Dictionary["SMask"] is PdfReference);
        }
    }

    /// <summary>
    /// Decodes a fast-path XObject using only what its dictionary says, the way a PDF viewer would:
    /// FlateDecode, then the PNG predictor (7.4.4.4), then BitsPerComponent and the color space.
    /// Returns RGBA, 4 bytes per pixel, alpha always 255.
    /// </summary>
    private static byte[] DecodeLikeAViewer(PdfStream xobject)
    {
        PdfDictionary dictionary = xobject.Dictionary;
        int Integer(PdfDictionary d, string key) => (int)((PdfInteger)d[key]!).Value;

        int width = Integer(dictionary, "Width");
        int height = Integer(dictionary, "Height");
        int bits = Integer(dictionary, "BitsPerComponent");
        Assert.Equal(new PdfName("FlateDecode"), dictionary["Filter"]);
        var parms = (PdfDictionary)dictionary["DecodeParms"]!;
        Assert.Equal(15, Integer(parms, "Predictor"));
        Assert.Equal(bits, Integer(parms, "BitsPerComponent"));
        Assert.Equal(width, Integer(parms, "Columns"));
        int colors = Integer(parms, "Colors");

        byte[]? palette = null;
        if (dictionary["ColorSpace"] is PdfArray indexed)
        {
            Assert.Equal("[/Indexed /DeviceRGB", indexed.ToString()[..20]);
            palette = ((PdfString)indexed[3]).Bytes.ToArray();
            Assert.Equal((Integer(new PdfDictionary { ["h"] = indexed[2] }, "h") + 1) * 3, palette.Length);
            Assert.Equal(1, colors);
        }
        else
        {
            Assert.Equal(dictionary["ColorSpace"] is PdfName { Value: "DeviceGray" } ? 1 : 3, colors);
        }

        byte[] data = Inflate(xobject.Data);
        int rowBytes = ((width * colors * bits) + 7) / 8;
        var prior = new byte[rowBytes];
        var rgba = new byte[width * height * 4];

        for (int y = 0; y < height; y++)
        {
            byte[] row = data.AsSpan((y * (rowBytes + 1)) + 1, rowBytes).ToArray();
            PngFilters.Unfilter(data[y * (rowBytes + 1)], row, prior, Math.Max(1, colors * bits / 8));
            for (int x = 0; x < width; x++)
            {
                int pixel = ((y * width) + x) * 4;
                for (int c = 0; c < 3; c++)
                {
                    rgba[pixel + c] = palette is not null
                        ? palette[(Sample(row, (x * colors), bits) * 3) + c]
                        : ToByte(Sample(row, (x * colors) + (colors == 1 ? 0 : c), bits), bits);
                }

                rgba[pixel + 3] = 255;
            }

            prior = row;
        }

        return rgba;
    }

    private static int Sample(byte[] row, int index, int bits) => bits switch
    {
        8 => row[index],
        16 => BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(index * 2)),
        _ => (row[index * bits / 8] >> (8 - bits - (index * bits % 8))) & ((1 << bits) - 1),
    };

    // The value's place in [0, 1] (the default /Decode), as an 8-bit device value.
    private static byte ToByte(int value, int bits) =>
        bits == 16 ? (byte)(((value * 255) + 32767) / 65535) : (byte)(value * 255 / ((1 << bits) - 1));

    [Fact]
    public void Palette_png_uses_an_indexed_color_space_and_its_own_bit_depth()
    {
        PdfStream xobject = XObjectFor(PdfImage.FromPng(Read("basn3p02.png")));

        Assert.StartsWith("[/Indexed /DeviceRGB 3 <", xobject.Dictionary["ColorSpace"]!.ToString());
        Assert.Equal("2", xobject.Dictionary["BitsPerComponent"]!.ToString());
        Assert.Equal("<< /Predictor 15 /Colors 1 /BitsPerComponent 2 /Columns 32 >>", xobject.Dictionary["DecodeParms"]!.ToString());
    }

    [Fact]
    public void Sixteen_bit_rgb_goes_in_unchanged_at_16_bits()
    {
        PdfStream xobject = XObjectFor(PdfImage.FromPng(Read("basn2c16.png")));
        Assert.Equal("<< /Predictor 15 /Colors 3 /BitsPerComponent 16 /Columns 32 >>", xobject.Dictionary["DecodeParms"]!.ToString());
    }

    [Fact]
    public void Stream_overload_reads_the_same_image()
    {
        using var stream = new MemoryStream(Read("basn2c08.png"));
        PdfImage image = PdfImage.FromPng(stream);
        Assert.Equal((32, 32, DeviceColorSpace.DeviceRgb), (image.Width, image.Height, image.ColorSpace));
    }

    [Fact]
    public void Every_valid_pngsuite_file_saves_in_a_valid_pdf()
    {
        var document = new PdfDocument();
        ContentBuilder content = document.AddPage().Content;
        int i = 0;
        foreach (string name in Expected.Where(e => e.Value[0] != "error").Select(e => e.Key))
        {
            content.DrawImage(PdfImage.FromPng(Read(name)), 20 + (i % 13 * 44), 780 - (i / 13 * 44), 40, 40);
            i++;
        }

        PdfAssert.SaveAndCheck(document);
    }

    // ---------------------------------------------------------------- errors

    private static byte[] Chunk(string type, params byte[] body)
    {
        byte[] typeAndBody = [.. System.Text.Encoding.ASCII.GetBytes(type), .. body];
        var crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.Compute(typeAndBody));
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)body.Length);
        return [.. length, .. typeAndBody, .. crc];
    }

    [Fact]
    public void Unknown_critical_chunk_is_rejected_and_unknown_ancillary_chunk_is_skipped()
    {
        byte[] original = Read("basn0g08.png");
        int afterHeader = 8 + 25; // signature + IHDR chunk
        byte[] With(byte[] chunk) => [.. original[..afterHeader], .. chunk, .. original[afterHeader..]];

        var error = Assert.Throws<NotSupportedException>(() => PdfImage.FromPng(With(Chunk("ABCD", 1, 2, 3))));
        Assert.Contains("ABCD", error.Message);
        Assert.Equal(32, PdfImage.FromPng(With(Chunk("abCD", 1, 2, 3))).Width);
    }

    [Fact]
    public void Non_png_and_truncated_data_throw()
    {
        Assert.Throws<FormatException>(() => PdfImage.FromPng(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg", "rgb.jpg"))));
        byte[] png = Read("basn0g08.png");
        Assert.Throws<FormatException>(() => PdfImage.FromPng(png[..(png.Length - 20)]));
    }
}
