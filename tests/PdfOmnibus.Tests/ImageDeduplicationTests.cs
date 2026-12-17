using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Identical images are stored once, however they were created (ISO 32000-1, 8.8).</summary>
public class ImageDeduplicationTests
{
    private static byte[] Fixture(params string[] path) =>
        File.ReadAllBytes(Path.Combine([AppContext.BaseDirectory, "Fixtures", .. path]));

    private static int ImageStreams(PdfDocument document) =>
        document.Objects.Entries.Select(entry => entry.Value).OfType<PdfStream>()
            .Count(stream => stream.Dictionary["Subtype"] is PdfName { Value: "Image" });

    private static PdfObject Im1(PdfPage page) =>
        ((PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)["XObject"]!)["Im1"]!;

    [Fact]
    public void Same_file_loaded_on_three_pages_is_one_xobject()
    {
        byte[] png = Fixture("pngsuite", "basn2c08.png");
        var document = new PdfDocument();
        var pages = Enumerable.Range(0, 3).Select(_ => document.AddPage()).ToList();
        foreach (PdfPage page in pages)
        {
            // A new PdfImage each time, as code that loads the file per page would do.
            page.Content.DrawImage(PdfImage.FromPng(png), 0, 0, 100, 100);
        }

        Assert.Equal(1, ImageStreams(document));
        Assert.All(pages, page => Assert.Equal(Im1(pages[0]), Im1(page)));
        PdfAssert.SaveAndCheck(document);
    }

    [Fact]
    public void Same_file_twice_on_one_page_uses_one_name()
    {
        byte[] jpeg = Fixture("jpeg", "rgb.jpg");
        PdfPage page = new PdfDocument().AddPage();
        page.Content.DrawImage(PdfImage.FromJpeg(jpeg), 0, 0, 10, 10).DrawImage(PdfImage.FromJpeg(jpeg), 20, 0, 10, 10);

        Assert.Equal(1, ((PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)["XObject"]!).Count);
    }

    [Fact]
    public void Transparent_image_and_its_mask_are_stored_once()
    {
        byte[] png = Fixture("pngsuite", "basn6a08.png");
        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(PdfImage.FromPng(png), 0, 0, 10, 10);
        document.AddPage().Content.DrawImage(PdfImage.FromPng(png), 0, 0, 10, 10);

        Assert.Equal(2, ImageStreams(document)); // one image, one soft mask
    }

    [Fact]
    public void Same_pixels_from_pixels_and_from_two_calls_are_one_xobject()
    {
        var document = new PdfDocument();
        document.AddPage().Content
            .DrawImage(PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, [0, 255]), 0, 0, 10, 10)
            .DrawImage(PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, [0, 255]), 20, 0, 10, 10);

        Assert.Equal(1, ImageStreams(document));
    }

    [Theory]
    [InlineData("pixels")]
    [InlineData("size")]
    [InlineData("colorSpace")]
    [InlineData("alpha")]
    public void Any_difference_makes_a_separate_xobject(string difference)
    {
        // Each pair has the same data bytes and differs in one thing only.
        var (first, second) = difference switch
        {
            "pixels" => (Gray(2, 1, [0, 255]), Gray(2, 1, [0, 254])),
            "size" => (Gray(2, 1, [0, 255]), Gray(1, 2, [0, 255])),
            "colorSpace" => (Gray(4, 1, [1, 2, 3, 4]), PdfImage.FromPixels(1, 1, DeviceColorSpace.DeviceCmyk, [1, 2, 3, 4])),
            _ => (Gray(2, 1, [0, 255]), PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, [0, 255], alpha: [255, 0])),
        };

        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(first, 0, 0, 10, 10).DrawImage(second, 20, 0, 10, 10);

        Assert.NotEqual(first.ContentKey, second.ContentKey);
        Assert.Equal(difference == "alpha" ? 3 : 2, ImageStreams(document)); // the alpha one adds a soft mask
    }

    private static PdfImage Gray(int width, int height, byte[] samples) =>
        PdfImage.FromPixels(width, height, DeviceColorSpace.DeviceGray, samples);

    [Fact]
    public void Same_bytes_as_jpeg_and_as_raw_pixels_are_different_images()
    {
        byte[] jpeg = Fixture("jpeg", "gray.jpg");
        PdfImage asJpeg = PdfImage.FromJpeg(jpeg);
        PdfImage asPixels = PdfImage.FromPixels(jpeg.Length, 1, DeviceColorSpace.DeviceGray, jpeg);

        Assert.NotEqual(asJpeg.ContentKey, asPixels.ContentKey);
    }
}
