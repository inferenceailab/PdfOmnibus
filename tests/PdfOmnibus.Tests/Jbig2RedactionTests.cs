using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Images.Ccitt;
using PdfOmnibus.Images.Jbig2;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Redaction;

namespace PdfOmnibus.Tests;

/// <summary>
/// Redacting part of a JBIG2 image: its page decoded with /JBIG2Globals, every pixel an area reaches
/// cleared, every other pixel kept, the image written as CCITT Group 4 without the shared dictionaries. Two images
/// that differ only in the areas come out the same. What viewers show differently, and what PdfOmnibus can't decode, is
/// removed whole. The images are the fixtures of tools/fixtures/make_jbig2_fixtures.py, drawn a point a pixel with
/// their top-left corner at (100, 200).
/// </summary>
public class Jbig2RedactionTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jbig2");

    private static byte[] Picture(string name) => File.ReadAllBytes(Path.Combine(Folder, name + ".raw"));

    // A page drawing the image (its dictionary's other keys), with its globals as object 6, redacted over the areas
    // (pixels [left, right) × [top, bottom)); the report and the image the saved file then shows.
    internal static (RedactionReport Report, PdfStream? Image) Redact(byte[] data, byte[]? globals, int width, int height, string keys,
        (int Left, int Top, int Right, int Bottom)[] areas)
    {
        string content = $"q {width} 0 0 {height} 100 {200 - height} cm /Im1 Do Q";
        string samples = Encoding.Latin1.GetString(data);
        string parms = globals is null ? "" : "/DecodeParms << /JBIG2Globals 6 0 R >>";
        string shared = globals is null ? "<< >>" : $"<< /Length {globals.Length} >>\nstream\n{Encoding.Latin1.GetString(globals)}\nendstream";
        PdfDocument document = PdfDocument.Open(OpenTests.Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 400] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} {keys} /Filter /JBIG2Decode {parms} /Length {samples.Length} >>\nstream\n{samples}\nendstream",
            shared));

        PdfPage page = document.Pages[0];
        foreach (var (left, top, right, bottom) in areas)
        {
            page.AddRedaction(100 + left, 200 - bottom, right - left, bottom - top, new RedactionOptions { Fill = null });
        }

        RedactionReport report = page.ApplyRedactions();
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument saved = PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
        var recorder = new Images();
        saved.Pages[0].ReadContent(recorder);
        return (report, recorder.Found.SingleOrDefault()?.XObject);
    }

    private sealed class Images : IContentListener
    {
        public List<ImageEvent> Found { get; } = [];

        public void DrawImage(ImageEvent image) => Found.Add(image);
    }

    // The redacted image's samples, read as its new /DecodeParms say: Group 4, nothing of /JBIG2Globals left.
    internal static byte[] Decoded(PdfStream image)
    {
        Assert.Equal("CCITTFaxDecode", Assert.IsType<PdfName>(image.Dictionary["Filter"]).Value);
        var parameters = Assert.IsType<PdfDictionary>(image.Dictionary["DecodeParms"]);
        Assert.False(parameters.ContainsKey("JBIG2Globals"));
        return CcittFaxDecoder.Decode(image.Data, CcittFaxParameters.From(parameters, new PdfObjectTable()), out int _);
    }

    // The samples with every pixel in the areas set to `value`.
    internal static byte[] Cleared(byte[] samples, int width, (int Left, int Top, int Right, int Bottom)[] areas, int value)
    {
        byte[] expected = (byte[])samples.Clone();
        int stride = (width + 7) / 8;
        foreach (var (left, top, right, bottom) in areas)
        {
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    int index = (y * stride) + (x >> 3), mask = 0x80 >> (x & 7);
                    expected[index] = (byte)(value == 1 ? expected[index] | mask : expected[index] & ~mask);
                }
            }
        }

        return expected;
    }

    // Each kind of JBIG2 coding: the pixels in the areas cleared (white paper, or not painted for a stencil), every
    // other pixel as it was.
    [Theory]
    [InlineData("page-t0", "/ColorSpace /DeviceGray /BitsPerComponent 1")]
    [InlineData("page-mmr", "/ColorSpace /DeviceGray /BitsPerComponent 1")]
    [InlineData("text-globals", "/ColorSpace /DeviceGray /BitsPerComponent 1")]
    [InlineData("text-huffman", "/ImageMask true")]
    [InlineData("text-refined-symbols", "/ColorSpace /DeviceGray /BitsPerComponent 1")]
    [InlineData("halftone", "/ColorSpace /DeviceGray /BitsPerComponent 1")]
    [InlineData("combined", "/ColorSpace /DeviceGray /BitsPerComponent 1 /Decode [1 0]")]
    public void Pixels_an_area_reaches_are_cleared_and_the_others_kept(string name, string keys)
    {
        Jbig2DecoderTests.Case coded = Jbig2DecoderTests.Manifest[name];
        (int, int, int, int)[] areas = [(2, 3, 21, 11), (coded.Width - 9, coded.Height - 6, coded.Width, coded.Height)];

        var (report, image) = Redact(Jbig2DecoderTests.Data(name), Jbig2DecoderTests.Globals(name), coded.Width, coded.Height, keys, areas);

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        int value = keys.Contains("/Decode [1 0]", StringComparison.Ordinal) ? 0 : 1;
        Assert.Equal(Cleared(Picture(name), coded.Width, areas, value), Decoded(image!));
    }

    // What was in the areas doesn't reach the result: two images whose pixels differ only there, coded differently (a
    // generic region in templates 0 and 2; text from symbol dictionaries in /JBIG2Globals, one with a letter more),
    // give the same image (tools/fixtures/make_jbig2_fixtures.py, PAIR_AREAS).
    [Theory]
    [InlineData("generic", 301, 97, 13, 6, 31, 20, 290, 80, 301, 97)]
    [InlineData("text", 120, 40, 2, 4, 31, 13, 110, 30, 120, 40)]
    public void Two_images_differing_only_in_the_areas_come_out_the_same(string name, int width, int height, params int[] corners)
    {
        string pairs = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jbig2-redaction");
        (int, int, int, int)[] areas = [(corners[0], corners[1], corners[2], corners[3]), (corners[4], corners[5], corners[6], corners[7])];
        byte[]? Globals(string side) => File.Exists(Path.Combine(pairs, $"{name}-{side}.globals.jb2")) ? File.ReadAllBytes(Path.Combine(pairs, $"{name}-{side}.globals.jb2")) : null;
        byte[] Data(string side) => File.ReadAllBytes(Path.Combine(pairs, $"{name}-{side}.jb2"));
        Assert.NotEqual(Jbig2Decoder.Samples(Jbig2Decoder.Decode(Globals("a"), Data("a"))), Jbig2Decoder.Samples(Jbig2Decoder.Decode(Globals("b"), Data("b"))));

        var (_, first) = Redact(Data("a"), Globals("a"), width, height, "/ColorSpace /DeviceGray /BitsPerComponent 1", areas);
        var (_, second) = Redact(Data("b"), Globals("b"), width, height, "/ColorSpace /DeviceGray /BitsPerComponent 1", areas);

        Assert.Equal(first!.Data, second!.Data);
    }

    // Two pages whose JBIG2 images share one /JBIG2Globals, page 1's redacted: page 2's image is coded anew as Group 4,
    // every pixel as it was, so the shared dictionary, which holds the shapes of what was redacted, goes with the save.
    // When page 2's image can't be (here, a file header viewers read differently), it stays, and so does the
    // dictionary, which the report says.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Images_sharing_a_redacted_images_symbols_are_coded_anew_without_them(bool refused)
    {
        Jbig2DecoderTests.Case coded = Jbig2DecoderTests.Manifest["text-globals"];
        byte[] data = Jbig2DecoderTests.Data("text-globals"), globals = Jbig2DecoderTests.Globals("text-globals")!;
        byte[] other = refused ? [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 1, 0, 0, 0, 1, .. data] : data;
        string Image(byte[] bytes) =>
            $"<< /Type /XObject /Subtype /Image /Width {coded.Width} /Height {coded.Height} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /JBIG2Decode /DecodeParms << /JBIG2Globals 9 0 R >> /Length {bytes.Length} >>\nstream\n{Encoding.Latin1.GetString(bytes)}\nendstream";
        string content = $"q {coded.Width} 0 0 {coded.Height} 100 160 cm /Im1 Do Q";
        PdfDocument document = PdfDocument.Open(OpenTests.Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 400] /Contents 5 0 R /Resources << /XObject << /Im1 6 0 R >> >> >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 400] /Contents 7 0 R /Resources << /XObject << /Im1 8 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            Image(data),
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            Image(other),
            $"<< /Length {globals.Length} >>\nstream\n{Encoding.Latin1.GetString(globals)}\nendstream"));

        document.Pages[0].AddRedaction(102, 188, 30, 10, new RedactionOptions { Fill = null });
        RedactionReport report = document.Pages[0].ApplyRedactions();
        using var stream = new MemoryStream();
        document.Save(stream);
        byte[] file = stream.ToArray();
        PdfDocument saved = PdfDocument.Open(file, new PdfOpenOptions { Strict = true });
        var recorder = new Images();
        saved.Pages[1].ReadContent(recorder);
        PdfStream second = recorder.Found.Single().XObject!;

        bool globalsKept = file.AsSpan().IndexOf(globals) >= 0;
        if (refused)
        {
            Assert.Equal("JBIG2Decode", Assert.IsType<PdfName>(second.Dictionary["Filter"]).Value);
            Assert.True(globalsKept);
            Assert.Contains(report.Warnings, w => w.Contains("shares symbol dictionaries", StringComparison.Ordinal) && w.Contains("file header", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(Picture("text-globals"), Decoded(second));
            Assert.False(globalsKept);
            Assert.DoesNotContain(report.Warnings, w => w.Contains("shares symbol dictionaries", StringComparison.Ordinal));
        }
    }

    // What PdfOmnibus can't decode, or viewers show differently, goes whole, with the reason.
    [Theory]
    [InlineData("damaged", "can't be decoded")]
    [InlineData("file header", "file header")]
    [InlineData("size", "the image 62 by 40")]
    [InlineData("bits", "one bit a pixel")]
    [InlineData("another filter", "JBIG2 data coded again by another filter")]
    [InlineData("intermediate", "intermediate regions")]
    public void Data_PdfOmnibus_cant_decode_or_viewers_show_differently_is_removed_whole(string what, string reason)
    {
        Jbig2DecoderTests.Case coded = Jbig2DecoderTests.Manifest["noise-t0"];
        byte[] data = Jbig2DecoderTests.Data("noise-t0");
        int width = coded.Width, height = coded.Height;
        string keys = "/ColorSpace /DeviceGray /BitsPerComponent 1";
        switch (what)
        {
            case "damaged":
                data = data[..(data.Length - 30)];
                break;
            case "file header":
                data = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 1, 0, 0, 0, 1, .. data];
                break;
            case "size":
                width -= 2;
                break;
            case "bits":
                keys = "/ColorSpace /DeviceGray /BitsPerComponent 8";
                break;
            case "intermediate":
                data = Jbig2DecoderTests.Data("refinement"); // a refinement of an intermediate region, which jbig2dec mishandles
                (width, height) = (Jbig2DecoderTests.Manifest["refinement"].Width, Jbig2DecoderTests.Manifest["refinement"].Height);
                break;
        }

        var (report, image) = what == "another filter"
            ? RedactWithFilters(data, width, height, [(5, 5, 20, 15)])
            : Redact(data, null, width, height, keys, [(5, 5, 20, 15)]);

        Assert.Null(image);
        Assert.Equal(1, report.ImagesRemoved);
        Assert.Contains(report.Warnings, w => w.Contains(reason, StringComparison.Ordinal));
    }

    // The JBIG2 filter followed by another, which PDF doesn't make sense of: redacted as data PdfOmnibus doesn't decode.
    private static (RedactionReport, PdfStream?) RedactWithFilters(byte[] data, int width, int height, (int, int, int, int)[] areas)
    {
        string content = $"q {width} 0 0 {height} 100 {200 - height} cm /Im1 Do Q";
        string samples = Encoding.Latin1.GetString(data);
        PdfDocument document = PdfDocument.Open(OpenTests.Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 400] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter [/JBIG2Decode /FlateDecode] /Length {samples.Length} >>\nstream\n{samples}\nendstream"));
        PdfPage page = document.Pages[0];
        foreach (var (left, top, right, bottom) in areas)
        {
            page.AddRedaction(100 + left, 200 - bottom, right - left, bottom - top, new RedactionOptions { Fill = null });
        }

        return (page.ApplyRedactions(), null);
    }
}
