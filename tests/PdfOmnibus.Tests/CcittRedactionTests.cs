using System.Globalization;
using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Images.Ccitt;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Redaction;

namespace PdfOmnibus.Tests;

/// <summary>
/// Redacting part of a CCITT fax image: every pixel an area reaches is cleared (the paper, or not painted
/// for a stencil), every other pixel stays as it was, and the image is coded again as Group 4 from its samples alone,
/// so two images that differ only in the areas come out the same. What PdfOmnibus can't decode is removed whole, as
/// before. The images are the fixtures of tools/fixtures/make_ccitt_fixtures.py, drawn a point a pixel with their
/// top-left corner at (100, 200).
/// </summary>
public class CcittRedactionTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ccitt");

    // Left, top, right, bottom, in pixels: one off any byte, one reaching the page picture's right and bottom edges.
    private static readonly (int Left, int Top, int Right, int Bottom)[] Areas = [(13, 6, 31, 20), (290, 80, 301, 97)];

    private static byte[] Data(string file) => File.ReadAllBytes(Path.Combine(Folder, file));

    // /DecodeParms as the manifest gives them.
    private static string DecodeParms(CcittFaxDecoderTests.Coded coded) => string.Create(CultureInfo.InvariantCulture,
        $"/K {coded.K} /Columns {coded.Width} /Rows {coded.Rows} /EndOfLine {Flag(coded.EndOfLine)} /EncodedByteAlign {Flag(coded.EncodedByteAlign)} /EndOfBlock {Flag(coded.EndOfBlock)}");

    private static string Flag(bool value) => value ? "true" : "false";

    // A page drawing the image (its dictionary's other keys), redacted over the areas; the report and the image the
    // saved file then shows.
    private static (RedactionReport Report, PdfStream? Image) Redact(byte[] data, int width, int height, string keys, (int Left, int Top, int Right, int Bottom)[] areas)
    {
        string samples = Encoding.Latin1.GetString(data);
        return Redact($"q {width} 0 0 {height} 100 {200 - height} cm /Im1 Do Q",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} {keys} /Length {samples.Length} >>\nstream\n{samples}\nendstream", areas);
    }

    // A page with the content, and the image object it names /Im1 if any, redacted over the areas.
    private static (RedactionReport Report, PdfStream? Image) Redact(string content, string? image, (int Left, int Top, int Right, int Bottom)[] areas)
    {
        PdfDocument document = PdfDocument.Open(OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 400] /Contents 4 0 R /Resources << {(image is null ? "" : "/XObject << /Im1 5 0 R >>")} >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            .. image is null ? Array.Empty<string>() : [image],
        ]));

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

    // The samples the redacted image decodes to, read as its new /DecodeParms say: Group 4.
    private static byte[] Decoded(PdfStream image, out CcittFaxParameters parameters)
    {
        Assert.Equal("CCITTFaxDecode", Assert.IsType<PdfName>(image.Dictionary["Filter"]).Value);
        parameters = CcittFaxParameters.From(Assert.IsType<PdfDictionary>(image.Dictionary["DecodeParms"]), new PdfObjectTable());
        Assert.Equal(-1, parameters.K);
        return CcittFaxDecoder.Decode(image.Data, parameters, out int _);
    }

    // The picture's samples with every pixel in the areas set to `value`.
    private static byte[] Cleared(byte[] samples, int width, (int Left, int Top, int Right, int Bottom)[] areas, int value)
    {
        byte[] expected = (byte[])samples.Clone();
        int stride = (width + 7) / 8;
        foreach (var (left, top, right, bottom) in areas)
        {
            for (int y = top; y < bottom; y++)
            {
                for (int x = left; x < right; x++)
                {
                    int mask = 0x80 >> (x & 7);
                    expected[(y * stride) + (x >> 3)] = (byte)(value == 1 ? expected[(y * stride) + (x >> 3)] | mask : expected[(y * stride) + (x >> 3)] & ~mask);
                }
            }
        }

        return expected;
    }

    private static byte[] Inverted(byte[] samples, int width)
    {
        int stride = (width + 7) / 8;
        byte padding = (byte)(width % 8 == 0 ? 0xFF : 0xFF << (8 - (width % 8)));
        return [.. samples.Select((b, i) => (byte)(i % stride == stride - 1 ? ~b & padding : ~b))];
    }

    // Every coding the decoder reads; gray and stencil; 1 bits white and black; /Decode turning samples round. The
    // cleared value is white paper, or not painted, as 1; 0 where /Decode turns it round.
    [Theory]
    [InlineData("page-libtiff-g4.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", false)]
    [InlineData("page-libtiff-mh.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", false)]
    [InlineData("page-libtiff-g3.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", false)]
    [InlineData("page-g3-2d-k4.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", false)]
    [InlineData("page-g4-aligned.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", false)]
    [InlineData("page-g3-2d-k3-no-eol.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", false)]
    [InlineData("page-libtiff-g4.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1", true)]
    [InlineData("page-libtiff-g4.bin", "/ImageMask true", false)]
    [InlineData("page-libtiff-g4.bin", "/ImageMask true /Decode [1 0]", true)]
    [InlineData("page-libtiff-g4.bin", "/ColorSpace /DeviceGray /BitsPerComponent 1 /Decode [1 0]", false)]
    public void Pixels_an_area_reaches_are_cleared_and_the_others_kept(string file, string keys, bool blackIs1)
    {
        CcittFaxDecoderTests.Coded coded = CcittFaxDecoderTests.Manifest[file];
        byte[] picture = File.ReadAllBytes(Path.Combine(Folder, coded.Picture + ".raw"));
        if (blackIs1)
        {
            picture = Inverted(picture, coded.Width); // the same data read with 1 bits black
        }

        var (report, image) = Redact(Data(file), coded.Width, coded.Height,
            $"{keys} /Filter /CCITTFaxDecode /DecodeParms << {DecodeParms(coded)} /BlackIs1 {Flag(blackIs1)} >>", Areas);

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        Assert.Empty(report.Warnings);
        byte[] samples = Decoded(image!, out CcittFaxParameters parameters);
        Assert.Equal((coded.Width, coded.Height, blackIs1), (parameters.Columns, parameters.Rows, parameters.BlackIs1));
        int value = keys.Contains("/Decode [1 0]", StringComparison.Ordinal) ? 0 : 1;
        Assert.Equal(Cleared(picture, coded.Width, Areas, value), samples);
    }

    // What was in the areas doesn't reach the result: two pictures differing only there, coded differently (libtiff's
    // Group 4, and PdfOmnibus's Group 4 of the changed picture), give the same image.
    [Fact]
    public void Two_images_differing_only_in_the_areas_come_out_the_same()
    {
        CcittFaxDecoderTests.Coded coded = CcittFaxDecoderTests.Manifest["page-libtiff-g4.bin"];
        byte[] picture = File.ReadAllBytes(Path.Combine(Folder, "page.raw"));
        byte[] other = Cleared(Cleared(picture, coded.Width, [Areas[0]], 0), coded.Width, [Areas[1]], 0);
        Assert.NotEqual(picture, other);
        string keys = $"/ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns {coded.Width} /Rows {coded.Height} >>";

        var (_, first) = Redact(Data(coded.File), coded.Width, coded.Height, keys, Areas);
        var (_, second) = Redact(CcittFaxEncoder.Encode(other, coded.Width, coded.Height, blackIs1: false), coded.Width, coded.Height, keys, Areas);

        Assert.Equal(first!.Data, second!.Data);
    }

    // The usual CCITT image is a stencil, often inline (/CCF): it becomes an image XObject without the cleared pixels.
    [Fact]
    public void An_inline_stencil_is_cleared_too()
    {
        CcittFaxDecoderTests.Coded coded = CcittFaxDecoderTests.Manifest["noise-libtiff-g4.bin"];
        (int, int, int, int)[] area = [(10, 5, 30, 20)];
        string data = Encoding.Latin1.GetString(Data(coded.File));
        Assert.DoesNotContain("EI", data, StringComparison.Ordinal);

        var (report, image) = Redact(
            $"q {coded.Width} 0 0 {coded.Height} 100 {200 - coded.Height} cm BI /W {coded.Width} /H {coded.Height} /IM true /F /CCF /DP << /K -1 /Columns {coded.Width} >> ID {data} EI Q",
            null, area);

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        Assert.Equal(Cleared(File.ReadAllBytes(Path.Combine(Folder, "noise.raw")), coded.Width, area, 1), Decoded(image!, out _));
    }

    // Data PdfOmnibus can't decode goes whole, with the reason; so does data viewers show differently
    // (docs/research/ccitt-redaction.md, section 9.2), since clearing it would change some viewer's picture outside the
    // areas: fewer rows than /Height, a damaged row /DamagedRowsBeforeError allows, missing EOLs, Ghostscript's
    // alignment of K > 0 rows, sizes past pdfium's.
    [Theory]
    [InlineData("damaged", "can't be decoded")]
    [InlineData("uncompressed", "uncompressed mode")]
    [InlineData("columns", "isn't its /Width")]
    [InlineData("bits", "one bit a pixel")]
    [InlineData("another filter", "CCITT fax data coded again by another filter")]
    [InlineData("taller", "holds 97 of its 100 rows")]
    [InlineData("rows", "holds 50 of its 97 rows")]
    [InlineData("damaged row", "can't be decoded")]
    [InlineData("no EOLs", "lack the EOLs /EndOfLine says")]
    [InlineData("tag on byte", "aligned on bytes in a way viewers read differently")]
    [InlineData("too wide", "wider or taller than the 65535 pixels")]
    public void Data_PdfOmnibus_cant_decode_or_viewers_show_differently_is_removed_whole(string what, string reason)
    {
        CcittFaxDecoderTests.Coded coded = CcittFaxDecoderTests.Manifest[what switch
        {
            "damaged row" => "page-libtiff-g3.bin",
            "tag on byte" => "page-g3-2d-k2-tag-on-byte.bin",
            _ => "page-libtiff-g4.bin",
        }];
        byte[] data = Data(coded.File);
        int width = coded.Width, height = coded.Height;
        string parms = $"<< {DecodeParms(coded)} >>", keys = "/ColorSpace /DeviceGray /BitsPerComponent 1", filter = "/CCITTFaxDecode";
        switch (what)
        {
            case "damaged":
                data.AsSpan(data.Length / 2, 3).Clear();
                break;
            case "uncompressed":
                data = [0x03, 0xC0, 0x00, .. data]; // the extension code before the first row
                break;
            case "columns":
                parms = $"<< /K -1 /Columns {width + 8} >>";
                break;
            case "bits":
                keys = "/ColorSpace /DeviceGray /BitsPerComponent 8";
                break;
            case "another filter":
                filter = "[/CCITTFaxDecode /FlateDecode]";
                parms = $"[{parms} null]";
                break;
            case "taller":
                height += 3;
                break;
            case "rows":
                parms = $"<< /K -1 /Columns {width} /Rows 50 /EndOfBlock false >>";
                break;
            case "damaged row":
                CcittFaxDecoderTests.Damage(data, row: 12);
                parms = $"<< {DecodeParms(coded)} /DamagedRowsBeforeError 1 >>";
                break;
            case "no EOLs":
                parms = $"<< /K -1 /Columns {width} /EndOfLine true >>";
                break;
            case "too wide":
                (width, parms) = (70000, "<< /K -1 /Columns 70000 >>");
                break;
        }

        var (report, image) = Redact(data, width, height, $"{keys} /Filter {filter} /DecodeParms {parms}", [Areas[0]]);

        Assert.Null(image);
        Assert.Equal(1, report.ImagesRemoved);
        Assert.Contains(report.Warnings, w => w.Contains(reason, StringComparison.Ordinal));
    }
}
