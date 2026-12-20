using System.Security.Cryptography;
using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// TIFF decoding against Pillow: tools/fixtures/make_tiff_fixtures.py drew the files in
/// tests/PdfOmnibus.Tests/Fixtures/tiff, in every form the decoder reads and some it must refuse, and wrote what Pillow
/// decodes from each. CMYK images above all, whose inks must arrive in the PDF as the file has them.
/// </summary>
public class TiffTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "tiff");

    // name -> "width height space sha256-of-the-samples sha256-of-the-alpha"
    private static readonly Dictionary<string, string[]> Expected = File.ReadAllLines(Path.Combine(Folder, "expected.txt"))
        .Select(line => line.Split(' '))
        .ToDictionary(parts => parts[0], parts => parts[1..]);

    public static TheoryData<string> Files() => [.. Expected.Keys];

    public static TheoryData<string> Damaged() => [.. Directory.GetFiles(Folder, "error-*.tif").Select(file => Path.GetFileName(file))];

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Folder, name));

    private static string Sha(byte[]? data) => data is null ? "-" : Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    [Theory]
    [MemberData(nameof(Files))]
    public void Tiff_file_decodes_as_pillow_decodes_it(string name)
    {
        TiffPixels pixels = TiffDecoder.Decode(Read(name));

        Assert.Equal(string.Join(' ', Expected[name]), $"{pixels.Width} {pixels.Height} {pixels.Space} {Sha(pixels.Samples)} {Sha(pixels.Alpha)}");
    }

    [Theory]
    [MemberData(nameof(Damaged))]
    public void A_damaged_file_is_a_format_error(string name) => Assert.Throws<FormatException>(() => PdfImage.FromTiff(Read(name)));

    [Theory]
    [InlineData("refused-fax.tif", "fax compression")]
    [InlineData("refused-jpeg.tif", "JPEG compression")]
    [InlineData("refused-compression.tif", "kind 50000 compression")]
    [InlineData("refused-16bit.tif", "1 samples of 16 bits")]
    [InlineData("refused-planes.tif", "a plane for each color")]
    [InlineData("refused-tiles.tif", "in tiles")]
    [InlineData("refused-lab.tif", "colors of kind 8")]
    [InlineData("refused-other-inks.tif", "inks other than CMYK")]
    [InlineData("refused-reversed-bits.tif", "bits in reverse")]
    [InlineData("refused-signed.tif", "samples other than whole numbers")]
    [InlineData("refused-differences.tif", "differences of kind 2 between samples of 4 bits")]
    public void What_isnt_read_is_refused_by_name(string name, string named) =>
        Assert.Contains(named, Assert.Throws<NotSupportedException>(() => PdfImage.FromTiff(Read(name))).Message, StringComparison.Ordinal);

    [Fact]
    public void Each_byte_of_a_file_can_be_damaged_without_another_kind_of_error()
    {
        foreach (string name in new[] { "big-endian-cmyk.tif", "cmyk-strips.tif", "4bit-palette.tif", "cmyk-lzw-differences.tif", "gray-alpha-packbits.tif" })
        {
            byte[] whole = Read(name);
            for (int at = 0; at < whole.Length; at++)
            {
                byte[] damaged = [.. whole];
                damaged[at] ^= 0xFF;
                Decode(damaged);
                Decode(whole[..at]);
            }
        }

        static void Decode(byte[] data)
        {
            try
            {
                TiffDecoder.Decode(data);
            }
            catch (Exception e) when (e is FormatException or NotSupportedException)
            {
            }
        }
    }

    [Fact]
    public void Alpha_is_read_where_the_file_says_that_a_sample_is_it()
    {
        TiffPixels cmyk = TiffDecoder.Decode(Read("alpha-cmyk.tif")), unsaid = TiffDecoder.Decode(Read("alpha-not-said.tif"));

        Assert.Equal(Expected["cmyk.tif"][3], Sha(cmyk.Samples));
        Assert.Equal(Enumerable.Range(0, 13 * 7).Select(i => (byte)(i % 13 * 20)), cmyk.Alpha!);
        Assert.Equal(Expected["cmyk.tif"][3], Sha(unsaid.Samples));
        Assert.Null(unsaid.Alpha);
    }

    [Fact]
    public void Colors_multiplied_by_their_alpha_are_divided_by_it()
    {
        TiffPixels pixels = TiffDecoder.Decode(Read("alpha-multiplied.tif"));

        Assert.Equal([255, 128, 0, 10, 20, 30, 0, 0, 0, 85, 170, 255], pixels.Samples); // 50 of 100 is 127.5
        Assert.Equal([100, 255, 0, 3], pixels.Alpha!);
    }

    [Fact]
    public void The_resolution_is_per_inch_whatever_the_file_counts_in()
    {
        Assert.Equal(new ImageResolution(300, 200), PdfImage.FromTiff(Read("big-endian-cmyk.tif")).Resolution);
        Assert.Equal(new ImageResolution(254, 127), PdfImage.FromTiff(Read("cmyk-strips.tif")).Resolution); // 100 and 50 in a centimeter
        Assert.Equal(new ImageResolution(300, 150), PdfImage.FromTiff(Read("rgb.tif")).Resolution);
        Assert.Null(PdfImage.FromTiff(Read("8bit-white-is-zero.tif")).Resolution); // the pixels' shape only
        Assert.Null(PdfImage.FromTiff(Read("4bit-gray.tif")).Resolution);
    }

    [Fact]
    public void Inks_arrive_in_the_pdf_as_the_file_has_them()
    {
        PdfImage image = PdfImage.Load(Read("cmyk-lzw-differences.tif"));
        Assert.Equal((13, 7, DeviceColorSpace.DeviceCmyk, false), (image.Width, image.Height, image.ColorSpace, image.HasTransparency));

        var document = new PdfDocument();
        document.AddPage(new PageSize(100, 100)).Content.DrawImage(image, 0, 0, 100, 100);
        using var stream = new MemoryStream();
        document.Save(stream);

        PdfDocument saved = PdfDocument.Open(stream.ToArray());
        PdfStream drawn = Assert.Single(saved.Objects.Entries.Select(e => e.Value).OfType<PdfStream>(), s => s.Dictionary["Subtype"] is PdfName { Value: "Image" });
        Assert.Equal("DeviceCMYK", Assert.IsType<PdfName>(drawn.Dictionary["ColorSpace"]).Value);
        Assert.False(drawn.Dictionary.ContainsKey("Decode"));
        Assert.Equal(Expected["cmyk.tif"][3], Sha(drawn.GetDecodedData()));
    }

    [Fact]
    public void Load_tells_a_tiff_in_either_byte_order_and_from_a_stream()
    {
        Assert.Equal(DeviceColorSpace.DeviceCmyk, PdfImage.Load(Read("big-endian-cmyk.tif")).ColorSpace);
        Assert.Equal(DeviceColorSpace.DeviceRgb, PdfImage.FromTiff(new MemoryStream(Read("palette-lzw.tif"))).ColorSpace);
        Assert.True(PdfImage.Load(Read("rgb-alpha.tif")).HasTransparency);
        Assert.Throws<FormatException>(() => PdfImage.FromTiff("BM"u8.ToArray()));
        Assert.Throws<ArgumentNullException>(() => PdfImage.FromTiff((byte[])null!));
    }
}
