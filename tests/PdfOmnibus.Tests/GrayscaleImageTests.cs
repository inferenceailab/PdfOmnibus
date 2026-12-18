using System.IO.Compression;
using PdfOmnibus.Content;
using PdfOmnibus.Fo;
using PdfOmnibus.Images;
using PdfOmnibus.Images.Jpeg;
using PdfOmnibus.Images.Png;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Images turned gray: <see cref="PdfImage.ToGrayscale"/>, and the XSL-FO formatter's <see cref="FoOptions.Grayscale"/>.</summary>
public class GrayscaleImageTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    private static byte[] Read(params string[] path) => File.ReadAllBytes(Path.Combine([Fixtures, .. path]));

    // 0.3 red + 0.59 green + 0.11 blue, rounded.
    private static byte Gray(byte r, byte g, byte b) => (byte)Math.Round((0.3m * r) + (0.59m * g) + (0.11m * b), MidpointRounding.AwayFromZero);

    // Where a JPEG marker is.
    private static int At(byte[] jpeg, byte marker) => jpeg.AsSpan().IndexOf(new byte[] { 0xFF, marker });

    /// <summary>The image's XObject as a saved file holds it, and its soft mask.</summary>
    private static (PdfStream Image, PdfStream? Mask) Saved(PdfImage image)
    {
        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(image, 0, 0, 100, 100);
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument opened = PdfDocument.Open(stream.ToArray());
        List<PdfStream> images = [.. opened.Objects.Entries.Select(e => e.Value).OfType<PdfStream>().Where(s => s.Dictionary["Subtype"] is PdfName { Value: "Image" })];
        PdfStream shown = images.Single(s => s.Dictionary["SMask"] is not null || images.Count == 1);
        return (shown, opened.Objects.Resolve<PdfStream>(shown.Dictionary["SMask"]));
    }

    // Its samples as gray levels of 0 to 255, rows from the top, whatever the encoding.
    private static byte[] Levels(PdfStream image)
    {
        if (image.Dictionary["Filter"] is PdfName { Value: "DCTDecode" })
        {
            JpegImage jpeg = JpegImage.Read(image.Data);
            Assert.Single(jpeg.Components);
            return jpeg.ToSamples();
        }

        byte[] data = Filters.StreamFilters.Decode(image);
        int bits = (int)((PdfInteger)image.Dictionary["BitsPerComponent"]!).Value, width = (int)((PdfInteger)image.Dictionary["Width"]!).Value;
        int height = (int)((PdfInteger)image.Dictionary["Height"]!).Value, row = ((width * bits) + 7) / 8;
        byte[]? palette = image.Dictionary["ColorSpace"] is PdfArray { Count: 4 } indexed ? ((PdfString)indexed[3]).Bytes.ToArray() : null;
        return [.. Enumerable.Range(0, height).SelectMany(y => Enumerable.Range(0, width).Select(x =>
        {
            int value = (data[(y * row) + (x * bits / 8)] >> (8 - bits - (x * bits % 8))) & ((1 << bits) - 1);
            return palette is null ? (byte)value : palette[value];
        }))];
    }

    // Every color PNG of PngSuite: RGB of 8 and 16 bits, palettes of 1 to 8, interlaced or not, with and without alpha.
    public static TheoryData<string> ColorPngs() =>
        [.. File.ReadAllLines(Path.Combine(Fixtures, "pngsuite", "expected-rgba8.txt")).Select(line => line.Split(' ')).Where(parts => parts[1] != "error")
            .Select(parts => parts[0]).Where(name => PngFile.Read(Read("pngsuite", name)).ColorType is PngColorType.Rgb or PngColorType.Rgba or PngColorType.Palette)];

    [Theory]
    [MemberData(nameof(ColorPngs))]
    public void A_color_png_is_the_gray_of_each_of_its_pixels(string name)
    {
        byte[] file = Read("pngsuite", name);
        PngPixels pixels = PngPixels.Decode(PngFile.Read(file));
        PdfImage color = PdfImage.FromPng(file), gray = color.ToGrayscale();

        Assert.Equal((color.Width, color.Height, DeviceColorSpace.DeviceGray, color.HasTransparency), (gray.Width, gray.Height, gray.ColorSpace, gray.HasTransparency));
        Assert.Equal(color.Resolution, gray.Resolution);
        var (image, mask) = Saved(gray);
        Assert.Equal([.. Enumerable.Range(0, color.Width * color.Height).Select(i => Gray(pixels.Color[3 * i], pixels.Color[(3 * i) + 1], pixels.Color[(3 * i) + 2]))], Levels(image));
        Assert.Equal(color.Alpha, mask is null ? null : Levels(mask));
    }

    [Fact]
    public void A_palette_png_keeps_its_data_and_gets_a_gray_palette()
    {
        PdfImage color = PdfImage.FromPng(Read("pngsuite", "basn3p04.png"));

        var (before, _) = Saved(color);
        var (after, _) = Saved(color.ToGrayscale());

        Assert.Equal(before.Data, after.Data);
        var space = (PdfArray)after.Dictionary["ColorSpace"]!;
        Assert.Equal("DeviceGray", ((PdfName)space[1]).Value);
        Assert.Equal(((PdfInteger)space[2]).Value + 1, ((PdfString)space[3]).Bytes.Length);
    }

    // The Y of each fixture, as libjpeg decodes it (tools/fixtures/make_jpeg_fixtures.py): the same coefficients,
    // without the two color components.
    [Theory]
    [InlineData("rgb-444")]
    [InlineData("rgb-422")]
    [InlineData("rgb-420")]
    [InlineData("rgb-420-progressive")]
    [InlineData("rgb-420-restarts")]
    [InlineData("rgb-444-optimized")]
    public void A_color_jpeg_keeps_its_brightness_as_it_was_compressed(string name)
    {
        byte[] file = Read("jpeg-decode", name + ".jpg");
        byte[] ycc = Read("jpeg-decode", name + ".ycc");

        var (image, _) = Saved(PdfImage.FromJpeg(file).ToGrayscale());

        Assert.Equal("DeviceGray", ((PdfName)image.Dictionary["ColorSpace"]!).Value);
        Assert.True(image.Data.Length < file.Length);
        byte[] levels = Levels(image);
        Assert.Equal(ycc.Length / 3, levels.Length);
        Assert.True(levels.Where((level, i) => Math.Abs(level - ycc[3 * i]) > 1).Count() == 0);
        JpegImage before = JpegImage.Read(file), after = JpegImage.Read(image.Data);
        for (int row = 0; row < after.Components[0].BlocksDown; row++)
        {
            for (int column = 0; column < after.Components[0].BlocksAcross; column++)
            {
                Assert.True(before.Components[0].Block(row, column).SequenceEqual(after.Components[0].Block(row, column)));
            }
        }
    }

    [Fact]
    public void A_jpeg_in_cmyk_or_rgb_is_compressed_anew_as_finely_as_it_was()
    {
        // Pillow's CMYK file is inverted, as Adobe's are: the .raw beside it holds the colors, 255 full ink.
        byte[] cmyk = Read("jpeg-decode", "cmyk.raw");
        byte[] expected = [.. cmyk.Chunk(4).Select(c => (byte)Math.Round((1 - (c[3] / 255.0)) * (255 - (0.3 * c[0]) - (0.59 * c[1]) - (0.11 * c[2]))))];
        var (image, _) = Saved(PdfImage.FromJpeg(Read("jpeg-decode", "cmyk.jpg")).ToGrayscale());
        Assert.Null(image.Dictionary["Decode"]);
        byte[] levels = Levels(image);
        Assert.Equal(expected.Length, levels.Length);
        Assert.True(levels.Zip(expected, (a, b) => Math.Abs(a - b)).Average() < 3);

        // The same samples called RGB: components named R, G and B, and no JFIF marker.
        byte[] rgb = Read("jpeg-decode", "rgb-444.jpg");
        rgb[At(rgb, 0xE0) + 1] = 0xE5;
        int frame = At(rgb, 0xC0), scan = At(rgb, 0xDA);
        for (int i = 0; i < 3; i++)
        {
            rgb[frame + 10 + (3 * i)] = rgb[scan + 5 + (2 * i)] = (byte)"RGB"[i];
        }

        JpegImage decoded = JpegImage.Read(rgb);
        Assert.False(decoded.Transformed());
        byte[] colors = decoded.ToSamples();
        byte[] gray = Levels(Saved(PdfImage.FromJpeg(rgb).ToGrayscale()).Image);
        Assert.True(gray.Select((level, i) => Math.Abs(level - Gray(colors[3 * i], colors[(3 * i) + 1], colors[(3 * i) + 2]))).Average() < 3);
    }

    [Fact]
    public void Samples_turn_gray_and_gray_images_are_returned_as_they_are()
    {
        var rgb = PdfImage.FromPixels(2, 2, DeviceColorSpace.DeviceRgb, [255, 0, 0, 0, 255, 0, 0, 0, 255, 10, 20, 30], [0, 85, 170, 255]);
        var (image, mask) = Saved(rgb.ToGrayscale());
        Assert.Equal([Gray(255, 0, 0), Gray(0, 255, 0), Gray(0, 0, 255), Gray(10, 20, 30)], Levels(image));
        Assert.Equal([0, 85, 170, 255], Levels(mask!));

        // No ink, black only, every ink, and half of all four: black darkens what the others leave, as it does for colors.
        var cmyk = PdfImage.FromPixels(4, 1, DeviceColorSpace.DeviceCmyk, [0, 0, 0, 0, 0, 0, 0, 100, 255, 255, 255, 100, 128, 128, 128, 128]);
        Assert.Equal([255, 155, 0, 63], Levels(Saved(cmyk.ToGrayscale()).Image));

        PdfImage gray = PdfImage.FromPng(Read("pngsuite", "basn0g08.png"));
        Assert.Same(gray, gray.ToGrayscale());
    }

    [Fact]
    public void Damaged_data_is_refused()
    {
        Assert.Throws<FormatException>(() => PdfImage.FromJpeg(DamagedJpeg()).ToGrayscale());
        Assert.Throws<FormatException>(() => PdfImage.FromPng(WithData(Read("pngsuite", "basn2c08.png"), [1, 2, 3, 4, 5, 6, 7, 8])).ToGrayscale());
    }

    // A JPEG whose header says what it is and whose first Huffman table is of no class there is.
    private static byte[] DamagedJpeg()
    {
        byte[] jpeg = Read("jpeg-decode", "rgb-444.jpg");
        jpeg[At(jpeg, 0xC4) + 4] = 0xFF;
        return jpeg;
    }

    // A PNG with other image data in its one IDAT chunk.
    private static byte[] WithData(byte[] png, byte[] data)
    {
        int at = png.AsSpan().IndexOf("IDAT"u8) - 4, length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
        byte[] chunk = [.. "IDAT"u8, .. data], lengthBytes = new byte[4], crc = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(lengthBytes, data.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32.Compute(chunk));
        return [.. png[..at], .. lengthBytes, .. chunk, .. crc, .. png[(at + 12 + length)..]];
    }

    // ---------------------------------------------------------------- the formatter

    private static (string Space, string Filter, int Length) Formatted(byte[] image, bool grayscale)
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body">
                <fo:block><fo:external-graphic src="url('data:image/any;base64,{Convert.ToBase64String(image)}')"/></fo:block>
              </fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        new FoFormatter(FoDocument.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(fo)), new FoOptions { Grayscale = grayscale })).Format(document);
        PdfStream stream = Assert.Single(document.Objects.Entries.Select(e => e.Value).OfType<PdfStream>(), s => s.Dictionary["Subtype"] is PdfName { Value: "Image" });
        return (((PdfName)stream.Dictionary["ColorSpace"]!).Value, ((PdfName)stream.Dictionary["Filter"]!).Value, stream.Data.Length);
    }

    [Fact]
    public void Gray_output_has_gray_images_and_color_output_has_them_as_they_are()
    {
        byte[] photo = Read("jpeg-decode", "rgb-420.jpg"), drawing = Read("pngsuite", "basn2c08.png");

        Assert.Equal(("DeviceRGB", "DCTDecode", photo.Length), Formatted(photo, grayscale: false));
        Assert.Equal("DeviceRGB", Formatted(drawing, grayscale: false).Space);
        var (space, filter, length) = Formatted(photo, grayscale: true);
        Assert.Equal(("DeviceGray", "DCTDecode"), (space, filter));
        Assert.True(length < photo.Length);
        Assert.Equal("DeviceGray", Formatted(drawing, grayscale: true).Space);
    }

    [Fact]
    public void An_image_that_cant_be_decoded_keeps_its_colors()
    {
        byte[] damaged = DamagedJpeg();

        Assert.Equal(("DeviceRGB", "DCTDecode", damaged.Length), Formatted(damaged, grayscale: true));
    }

    [Fact]
    public void An_image_in_an_svg_turns_gray_with_the_output_and_is_written_once()
    {
        string image = $"href='data:;base64,{Convert.ToBase64String(Read("pngsuite", "basn2c08.png"))}' width='10' height='10'";
        (int Images, string Space) Drawn(bool grayscale)
        {
            string fo = $"""
                <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
                  <fo:layout-master-set><fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
                  <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body"><fo:block><fo:instream-foreign-object>
                    <svg width="50" height="50"><image id="i" {image}/><use href="#i" x="20"/></svg>
                  </fo:instream-foreign-object></fo:block></fo:flow></fo:page-sequence>
                </fo:root>
                """;
            var document = new PdfDocument();
            new FoFormatter(FoDocument.Load(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(fo)), new FoOptions { Grayscale = grayscale })).Format(document);
            var recorder = new Images();
            Reopened(document).Pages[0].ReadContent(recorder);
            Assert.Equal(2, recorder.Drawn.Count);
            return (recorder.Drawn.Distinct().Count(), ((PdfName)recorder.Drawn[0].Dictionary["ColorSpace"]!).Value);
        }

        Assert.Equal((1, "DeviceRGB"), Drawn(grayscale: false));
        Assert.Equal((1, "DeviceGray"), Drawn(grayscale: true));
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    private sealed class Images : PdfOmnibus.Reading.IContentListener
    {
        public List<PdfStream> Drawn { get; } = [];

        public void DrawImage(PdfOmnibus.Reading.ImageEvent image) => Drawn.Add(image.XObject!);
    }
}
