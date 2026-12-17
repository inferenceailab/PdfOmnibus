using System.IO.Compression;
using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Images.Png;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Image transparency as a soft mask (ISO 32000-1, 11.6.5.3).</summary>
public class TransparencyTests
{
    private static byte[] Png(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "pngsuite", name));

    private static PdfObject Resolve(PdfDocument document, PdfObject reference) =>
        document.Objects.Entries.Single(entry => entry.Reference == (PdfReference)reference).Value;

    // Draws the image and returns the image XObject and its soft mask (or null).
    private static (PdfStream Image, PdfStream? Mask) Draw(PdfImage image, out PdfDocument document)
    {
        document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.DrawImage(image, 0, 0, 100, 100);
        var xobjects = (PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)["XObject"]!;
        var xobject = (PdfStream)Resolve(document, xobjects["Im1"]!);
        PdfObject? mask = xobject.Dictionary["SMask"];
        return (xobject, mask is null ? null : (PdfStream)Resolve(document, mask));
    }

    private static byte[] Inflate(byte[] data)
    {
        using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] DecodedAlpha(string name) => PngPixels.Decode(PngFile.Read(Png(name))).Alpha!;

    // ---------------------------------------------------------------- PNG

    [Theory]
    [InlineData("basn6a08.png")] // RGBA, 8-bit
    [InlineData("basn6a16.png")] // RGBA, 16-bit
    [InlineData("basn4a08.png")] // gray + alpha
    [InlineData("basi6a08.png")] // RGBA, interlaced
    public void Alpha_channel_becomes_a_soft_mask(string name)
    {
        var (image, mask) = Draw(PdfImage.FromPng(Png(name)), out PdfDocument document);

        Assert.NotNull(mask);
        Assert.StartsWith("<< /Type /XObject /Subtype /Image /Width 32 /Height 32 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode",
            mask.Dictionary.ToString());
        Assert.Equal(DecodedAlpha(name), Inflate(mask.Data));
        Assert.Contains("/SMask", PdfAssert.SaveAndCheck(document));
        Assert.Null(image.Dictionary["Mask"]);
    }

    [Theory]
    [InlineData("tbbn3p08.png")] // palette, tRNS alpha per entry
    [InlineData("tp1n3p08.png")] // palette, transparent background
    [InlineData("tm3n3p02.png")] // 2-bit palette, several alpha levels
    public void Palette_transparency_becomes_a_soft_mask(string name)
    {
        var (_, mask) = Draw(PdfImage.FromPng(Png(name)), out _);

        byte[] alpha = Inflate(mask!.Data);
        Assert.Equal(DecodedAlpha(name), alpha);
        Assert.Contains(alpha, a => a != 255);
    }

    [Theory]
    [InlineData("tbbn0g04.png")] // gray, one transparent gray level
    [InlineData("tbrn2c08.png")] // RGB, one transparent color
    public void Color_key_transparency_masks_exactly_the_key_color(string name)
    {
        var (_, mask) = Draw(PdfImage.FromPng(Png(name)), out _);

        byte[] alpha = Inflate(mask!.Data);
        Assert.All(alpha, a => Assert.True(a is 0 or 255));
        Assert.Contains((byte)0, alpha);
        Assert.Equal(DecodedAlpha(name), alpha);
    }

    [Fact]
    public void Opaque_png_has_no_soft_mask()
    {
        PdfImage image = PdfImage.FromPng(Png("basn2c08.png"));
        Assert.False(image.HasTransparency);
        Assert.Null(Draw(image, out _).Mask);
    }

    // ---------------------------------------------------------------- generated images

    [Fact]
    public void Pixels_with_alpha_get_a_soft_mask()
    {
        PdfImage image = PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceRgb, [255, 0, 0, 0, 0, 255], alpha: [255, 64]);
        Assert.True(image.HasTransparency);
        Assert.Equal([255, 64], Inflate(Draw(image, out _).Mask!.Data));
    }

    [Fact]
    public void Fully_opaque_alpha_writes_no_mask()
    {
        PdfImage image = PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, [0, 255], alpha: [255, 255]);
        Assert.False(image.HasTransparency);
        Assert.Null(Draw(image, out _).Mask);
    }

    [Fact]
    public void Alpha_with_the_wrong_length_throws()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, [0, 255], alpha: [255]));
        Assert.Contains("needs 2 alpha bytes", error.Message);
    }

    [Fact]
    public void Alpha_is_copied()
    {
        byte[] alpha = [0, 128];
        PdfImage image = PdfImage.FromPixels(2, 1, DeviceColorSpace.DeviceGray, [0, 255], alpha);
        alpha[0] = 255;
        Assert.Equal([0, 128], Inflate(Draw(image, out _).Mask!.Data));
    }

    // ---------------------------------------------------------------- sharing

    [Fact]
    public void Transparent_image_on_two_pages_stores_image_and_mask_once()
    {
        PdfImage image = PdfImage.FromPng(Png("basn6a08.png"));
        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(image, 0, 0, 10, 10);
        document.AddPage().Content.DrawImage(image, 0, 0, 10, 10);

        int imageStreams = document.Objects.Entries.Select(entry => entry.Value).OfType<PdfStream>()
            .Count(stream => stream.Dictionary["Subtype"] is PdfName { Value: "Image" });
        Assert.Equal(2, imageStreams); // the image and its mask
        PdfAssert.SaveAndCheck(document);
    }
}
