using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>JPEG images embedded unchanged with DCTDecode (ISO 32000-1, 7.4.8, 8.9.5).</summary>
public class JpegTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg", name));

    // Draws the image on a page and returns its XObject.
    private static PdfStream XObjectFor(PdfImage image, out PdfDocument document)
    {
        document = new PdfDocument();
        document.AddPage().Content.DrawImage(image, 0, 0, 100, 50);
        return document.Objects.Entries.Select(entry => entry.Value).OfType<PdfStream>()
            .Single(stream => stream.Dictionary["Subtype"] is PdfName { Value: "Image" });
    }

    // ---------------------------------------------------------------- fixtures made by tools/fixtures/make_jpegs.py

    [Theory]
    [InlineData("gray.jpg", DeviceColorSpace.DeviceGray)]
    [InlineData("rgb.jpg", DeviceColorSpace.DeviceRgb)]
    [InlineData("rgb-progressive.jpg", DeviceColorSpace.DeviceRgb)]
    [InlineData("cmyk-adobe.jpg", DeviceColorSpace.DeviceCmyk)]
    public void Header_gives_size_and_color_space(string file, DeviceColorSpace space)
    {
        PdfImage image = PdfImage.FromJpeg(Fixture(file));

        Assert.Equal(32, image.Width);
        Assert.Equal(16, image.Height);
        Assert.Equal(space, image.ColorSpace);
        Assert.Equal(8, image.BitsPerComponent);
    }

    [Theory]
    [InlineData("gray.jpg", "/DeviceGray")]
    [InlineData("rgb.jpg", "/DeviceRGB")]
    [InlineData("rgb-progressive.jpg", "/DeviceRGB")]
    [InlineData("cmyk-adobe.jpg", "/DeviceCMYK")]
    public void Jpeg_goes_into_the_file_unchanged_with_DCTDecode(string file, string colorSpace)
    {
        byte[] jpeg = Fixture(file);
        PdfStream xobject = XObjectFor(PdfImage.FromJpeg(jpeg), out PdfDocument document);

        Assert.Equal(jpeg, xobject.Data);
        Assert.Equal(new PdfName("DCTDecode"), xobject.Dictionary["Filter"]);
        Assert.Contains($"/Width 32 /Height 16 /ColorSpace {colorSpace} /BitsPerComponent 8", PdfAssert.SaveAndCheck(document));
    }

    [Fact]
    public void Adobe_cmyk_gets_an_inverting_decode_array()
    {
        PdfStream xobject = XObjectFor(PdfImage.FromJpeg(Fixture("cmyk-adobe.jpg")), out _);
        Assert.Equal("[1 0 1 0 1 0 1 0]", xobject.Dictionary["Decode"]!.ToString());
    }

    [Theory]
    [InlineData("gray.jpg")]
    [InlineData("rgb.jpg")]
    [InlineData("rgb-progressive.jpg")]
    public void Other_jpegs_have_no_decode_array(string file) =>
        Assert.Null(XObjectFor(PdfImage.FromJpeg(Fixture(file)), out _).Dictionary["Decode"]);

    [Fact]
    public void Stream_overload_reads_the_same_image()
    {
        using var stream = new MemoryStream(Fixture("rgb.jpg"));
        PdfImage image = PdfImage.FromJpeg(stream);
        Assert.Equal((32, 16, DeviceColorSpace.DeviceRgb), (image.Width, image.Height, image.ColorSpace));
    }

    // ---------------------------------------------------------------- synthetic headers for the edge cases

    private static byte[] Segment(byte marker, params byte[] content) =>
        [0xFF, marker, (byte)((content.Length + 2) >> 8), (byte)(content.Length + 2), .. content];

    private static byte[] Frame(byte marker = 0xC0, byte precision = 8, int height = 16, int width = 32, byte components = 3) =>
        Segment(marker, [precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, components,
            .. Enumerable.Range(1, components).SelectMany(id => new byte[] { (byte)id, 0x11, 0 })]);

    private static readonly byte[] Adobe = Segment(0xEE, [.. "Adobe"u8, 0, 100, 0, 0, 0, 0, 0]);

    // SOI, the given segments, then the start of a scan.
    private static byte[] Jpeg(params byte[][] segments) =>
        [0xFF, 0xD8, .. segments.SelectMany(segment => segment), 0xFF, 0xDA, 0x00, 0x02];

    [Fact]
    public void Fill_bytes_before_a_marker_are_skipped()
    {
        PdfImage image = PdfImage.FromJpeg(Jpeg([0xFF, 0xFF], Frame(height: 600, width: 800)));
        Assert.Equal((800, 600), (image.Width, image.Height));
    }

    [Fact]
    public void Adobe_marker_after_the_frame_header_still_counts()
    {
        PdfImage image = PdfImage.FromJpeg(Jpeg(Frame(components: 4), Adobe));
        Assert.NotNull(XObjectFor(image, out _).Dictionary["Decode"]);
    }

    [Fact]
    public void Adobe_marker_on_an_rgb_jpeg_adds_no_decode_array() =>
        Assert.Null(XObjectFor(PdfImage.FromJpeg(Jpeg(Adobe, Frame(components: 3))), out _).Dictionary["Decode"]);

    [Fact]
    public void Data_that_is_not_a_jpeg_throws()
    {
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        var error = Assert.Throws<FormatException>(() => PdfImage.FromJpeg(png));
        Assert.Contains("FF D8", error.Message);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF })]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x40, 8, 0 })]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 })]
    public void Truncated_or_empty_files_throw(byte[] data) =>
        Assert.Throws<FormatException>(() => PdfImage.FromJpeg(data));

    [Fact]
    public void Scan_before_frame_header_throws() =>
        Assert.Throws<FormatException>(() => PdfImage.FromJpeg(Jpeg()));

    [Theory]
    [InlineData(0xC3)] // lossless
    [InlineData(0xC9)] // arithmetic coding
    public void Jpeg_variants_pdf_cannot_hold_are_rejected(byte marker)
    {
        var error = Assert.Throws<NotSupportedException>(() => PdfImage.FromJpeg(Jpeg(Frame(marker))));
        Assert.Contains($"SOF{marker - 0xC0}", error.Message);
    }

    [Fact]
    public void Twelve_bit_and_two_component_jpegs_are_rejected()
    {
        Assert.Throws<NotSupportedException>(() => PdfImage.FromJpeg(Jpeg(Frame(precision: 12))));
        Assert.Throws<NotSupportedException>(() => PdfImage.FromJpeg(Jpeg(Frame(components: 2))));
    }
}
