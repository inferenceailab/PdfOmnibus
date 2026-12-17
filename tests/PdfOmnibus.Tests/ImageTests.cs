using System.IO.Compression;
using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Image XObjects, /XObject resources and the Do operator (ISO 32000-1, 8.8, 8.9).</summary>
public class ImageTests
{
    // 2 x 1 RGB: a red pixel, then a blue one.
    private static readonly byte[] RedBlue = [255, 0, 0, 0, 0, 255];

    private static PdfImage NewImage() => PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceRgb, RedBlue);

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    private static PdfDictionary XObjects(PdfPage page) =>
        (PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)["XObject"]!;

    private static List<PdfStream> ImageStreams(PdfDocument document) =>
        [.. document.Objects.Entries
            .Select(entry => entry.Value)
            .OfType<PdfStream>()
            .Where(stream => stream.Dictionary["Subtype"] is PdfName { Value: "Image" })];

    private static byte[] Inflate(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    // ---------------------------------------------------------------- PdfImage.FromPixels

    [Fact]
    public void Wrong_sample_count_throws_and_says_what_is_expected()
    {
        var error = Assert.Throws<ArgumentException>(() => PdfImage.FromPixels(2, 2, DeviceColorSpace.DeviceRgb, RedBlue));
        Assert.Contains("needs 12 bytes, but 6 were given", error.Message);
    }

    [Fact]
    public void Zero_size_or_unknown_color_space_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfImage.FromPixels(0, 1, DeviceColorSpace.DeviceGray, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfImage.FromPixels(1, 1, (DeviceColorSpace)9, [0]));
    }

    [Fact]
    public void Samples_are_copied()
    {
        byte[] samples = [10, 20];
        var document = new PdfDocument();
        PdfImage image = PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, samples);
        samples[0] = 99;

        document.AddPage().Content.DrawImage(image, 0, 0, 10, 10);
        Assert.Equal([10, 20], Inflate(ImageStreams(document).Single().Data));
    }

    // ---------------------------------------------------------------- the image XObject

    [Theory]
    [InlineData(DeviceColorSpace.DeviceGray, 1, "/DeviceGray")]
    [InlineData(DeviceColorSpace.DeviceRgb, 3, "/DeviceRGB")]
    [InlineData(DeviceColorSpace.DeviceCmyk, 4, "/DeviceCMYK")]
    public void Image_dictionary_describes_the_pixels(DeviceColorSpace space, int components, string name)
    {
        var document = new PdfDocument();
        byte[] samples = new byte[3 * 2 * components];
        document.AddPage().Content.DrawImage(PdfImage.FromPixels(3, 2, space, samples), 0, 0, 30, 20);

        Assert.Contains(
            $"<< /Type /XObject /Subtype /Image /Width 3 /Height 2 /ColorSpace {name} /BitsPerComponent 8 /Filter /FlateDecode",
            PdfAssert.SaveAndCheck(document));
    }

    [Fact]
    public void Pixel_data_is_compressed_and_round_trips()
    {
        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(NewImage(), 0, 0, 10, 10);

        Assert.Equal(RedBlue, Inflate(ImageStreams(document).Single().Data));
    }

    // ---------------------------------------------------------------- the Do operator and resources

    [Fact]
    public void DrawImage_writes_q_cm_Do_Q()
    {
        PdfPage page = new PdfDocument().AddPage();
        page.Content.DrawImage(NewImage(), 10, 20, 100, 50);

        Assert.Equal("q\n100 0 0 50 10 20 cm\n/Im1 Do\nQ\n", Text(page.Content));
        Assert.IsType<PdfReference>(XObjects(page)["Im1"]);
    }

    [Fact]
    public void Negative_size_mirrors_and_zero_size_throws()
    {
        Assert.Equal("q\n-100 0 0 50 110 20 cm\n/Im1 Do\nQ\n",
            Text(new PdfDocument().AddPage().Content.DrawImage(NewImage(), 110, 20, -100, 50)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfDocument().AddPage().Content.DrawImage(NewImage(), 0, 0, 0, 50));
    }

    [Fact]
    public void Same_image_twice_on_a_page_uses_one_name()
    {
        PdfImage image = NewImage();
        PdfPage page = new PdfDocument().AddPage();
        page.Content.DrawImage(image, 0, 0, 10, 10).DrawImage(image, 20, 0, 10, 10);

        Assert.Equal(2, Text(page.Content).Split("/Im1 Do").Length - 1);
        Assert.Equal(1, XObjects(page).Count);
    }

    [Fact]
    public void Same_image_on_two_pages_is_stored_once()
    {
        PdfImage image = NewImage();
        var document = new PdfDocument();
        PdfPage first = document.AddPage();
        PdfPage second = document.AddPage();
        first.Content.DrawImage(image, 0, 0, 10, 10);
        second.Content.DrawImage(image, 0, 0, 10, 10);

        Assert.Equal(XObjects(first)["Im1"], XObjects(second)["Im1"]);
        Assert.Single(ImageStreams(document));
    }

    [Fact]
    public void Different_images_get_different_names()
    {
        PdfImage blueRed = PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceRgb, [0, 0, 255, 255, 0, 0]);
        PdfPage page = new PdfDocument().AddPage();
        page.Content.DrawImage(NewImage(), 0, 0, 10, 10).DrawImage(blueRed, 20, 0, 10, 10);

        Assert.EndsWith("/Im2 Do\nQ\n", Text(page.Content));
    }

    [Fact]
    public void Images_are_only_allowed_at_page_level()
    {
        PdfImage image = NewImage();
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().AddPage().Content.BeginText().DrawImage(image, 0, 0, 1, 1));
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().AddPage().Content.MoveTo(0, 0).DrawImage(image, 0, 0, 1, 1));
    }

    [Fact]
    public void Images_save_as_a_valid_file()
    {
        var document = new PdfDocument();
        PdfImage image = NewImage();
        document.AddPage().Content
            .DrawImage(image, 50, 50, 200, 100)
            .SaveState().Translate(300, 300).Rotate(30).DrawImage(image, 0, 0, 100, 50).RestoreState();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("/Resources << /XObject << /Im1 ", pdf);
    }
}
