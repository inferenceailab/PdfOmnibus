using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Redacting part of a JPEG 2000 image (docs/research/jpx-redaction.md): decoded, every pixel an area
/// reaches cleared, every other pixel kept as OpenJPEG decodes it, written with Flate and PNG predictors; a lossily
/// coded image loses a margin around each area too, and the report says why; two lossless images that differ only in
/// the areas come out the same; nothing of the codestream or its boxes stays. What viewers draw differently is removed
/// whole. The images are the fixtures of tools/fixtures/make_jpx_fixtures.py, some wrapped here in the JP2 boxes a case
/// needs, drawn a point a pixel with their top-left corner at (100, 200).
/// </summary>
public class JpxRedactionTests
{
    private static readonly (int, int, int, int)[] Areas = [(3, 4, 21, 12), (30, 20, 34, 29)];

    private static JpxDecoderTests.Picture Picture(string name) => JpxDecoderTests.Manifest.Pictures.Single(p => p.Name == name);

    private static int[][] Samples(string name)
    {
        var fixture = JpxDecoderTests.Manifest.Cases.Single(c => c.Name == name);
        return JpxDecoderTests.Samples(Picture(fixture.Picture), fixture.Expected ?? fixture.Picture + ".bin");
    }

    // The codestream of a fixture, out of its JP2 file if it is one.
    private static byte[] Codestream(string name)
    {
        byte[] data = JpxDecoderTests.Data(name);
        int at = data.AsSpan().IndexOf("jp2c"u8);
        return at < 0 ? data : data[(at + 4)..];
    }

    // A JP2 file (T.800, Annex I): signature, file type, a header of the image header and `boxes`, the codestream.
    internal static byte[] Jp2(byte[] codestream, int width, int height, int components, int bits, params byte[][] boxes)
    {
        byte[] ihdr = new byte[14];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)height);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)width);
        BinaryPrimitives.WriteUInt16BigEndian(ihdr.AsSpan(8), (ushort)components);
        ihdr[10] = (byte)(bits - 1);
        ihdr[11] = 7;
        return [.. Box("jP  ", [0x0D, 0x0A, 0x87, 0x0A]), .. Box("ftyp", [.. "jp2 "u8, 0, 0, 0, 0, .. "jp2 "u8]),
            .. Box("jp2h", [.. Box("ihdr", ihdr), .. boxes.SelectMany(b => b)]), .. Box("jp2c", codestream)];
    }

    internal static byte[] Box(string type, byte[] content)
    {
        byte[] box = new byte[8 + content.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        content.CopyTo(box, 8);
        return box;
    }

    private static byte[] Enumerated(int space) => Box("colr", [1, 0, 0, 0, 0, 0, (byte)space]);

    // Channel definitions (I.5.3.6): (channel, type, association) each.
    private static byte[] Definitions(params (int Channel, int Type, int Association)[] channels) =>
        Box("cdef", [0, (byte)channels.Length, .. channels.SelectMany(c => new byte[] { 0, (byte)c.Channel, 0, (byte)c.Type, (byte)(c.Association >> 8), (byte)c.Association })]);

    // Four RGB entries, 8 bits a column: red, green, blue, white.
    private static readonly byte[][] Colors = [[255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 255]];

    private static byte[] Palette() => Box("pclr", [0, 4, 3, 7, 7, 7, .. Colors.SelectMany(c => c)]);

    private static byte[] Mapping() => Box("cmap", [0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 2]);

    // A page drawing the image (its dictionary's other keys), redacted over the areas (pixels [left, right) × [top,
    // bottom)); the report, the image the saved file then shows, and the saved file.
    private static (RedactionReport Report, PdfStream? Image, PdfDocument Saved, byte[] Bytes) Redact(byte[] data, int width, int height, string keys,
        (int Left, int Top, int Right, int Bottom)[] areas, RedactionCleanup? cleanup = null, string filter = "/JPXDecode")
    {
        string content = $"q {width} 0 0 {height} 100 {200 - height} cm /Im1 Do Q";
        string samples = Encoding.Latin1.GetString(data);
        PdfDocument document = PdfDocument.Open(OpenTests.Pdf(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 400] /Contents 4 0 R /Resources << /XObject << /Im1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} {keys} /Filter {filter} /Length {samples.Length} >>\nstream\n{samples}\nendstream"));

        PdfPage page = document.Pages[0];
        foreach (var (left, top, right, bottom) in areas)
        {
            page.AddRedaction(100 + left, 200 - bottom, right - left, bottom - top, new RedactionOptions { Fill = null });
        }

        RedactionReport report = document.ApplyRedactions(cleanup);
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument saved = PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
        var recorder = new Images();
        saved.Pages[0].ReadContent(recorder);
        return (report, recorder.Found.SingleOrDefault()?.XObject, saved, stream.ToArray());
    }

    private sealed class Images : IContentListener
    {
        public List<ImageEvent> Found { get; } = [];

        public void DrawImage(ImageEvent image) => Found.Add(image);
    }

    // Each pixel's components in turn, as written: 8 bits, or 16 big-endian.
    private static int[] Written(PdfStream image, int bits)
    {
        Assert.Equal("FlateDecode", Assert.IsType<PdfName>(image.Dictionary["Filter"]).Value);
        Assert.Equal(15, ((PdfInteger)((PdfDictionary)image.Dictionary["DecodeParms"]!)["Predictor"]!).Value);
        Assert.Equal(bits, ((PdfInteger)image.Dictionary["BitsPerComponent"]!).Value);
        Assert.False(image.Dictionary.ContainsKey("SMaskInData"));
        byte[] data = image.GetDecodedData();
        return bits == 8 ? [.. data.Select(b => (int)b)] : [.. Enumerable.Range(0, data.Length / 2).Select(i => (data[2 * i] << 8) | data[(2 * i) + 1])];
    }

    // The planes interleaved pixel by pixel, each sample shifted, the pixels `cleared` holds set to `paper`.
    private static int[] Expected(int[][] planes, int width, int shift, Func<int, int, bool> cleared, int[] paper)
    {
        int count = planes.Length, pixels = planes[0].Length;
        int[] expected = new int[pixels * count];
        for (int i = 0; i < pixels; i++)
        {
            for (int c = 0; c < count; c++)
            {
                expected[(i * count) + c] = cleared(i % width, i / width) ? paper[c] : planes[c][i] << shift;
            }
        }

        return expected;
    }

    private static Func<int, int, bool> Inside((int Left, int Top, int Right, int Bottom)[] areas, int margin = 0) =>
        (x, y) => areas.Any(a => x >= a.Left - margin && x < a.Right + margin && y >= a.Top - margin && y < a.Bottom + margin);

    // Lossless images of each kind: the pixels in the areas show the paper, the others are as they were, in the
    // dictionary's color space or the JPEG 2000 data's, 12 bits as 16.
    [Theory]
    [InlineData("gray-default", "", "DeviceGray", 8)]
    [InlineData("gray-ppm", "/ColorSpace /DeviceGray", null, 8)]
    [InlineData("rgb-jp2", "", "DeviceRGB", 8)]
    [InlineData("rgb-lrcp", "/ColorSpace /DeviceRGB /BitsPerComponent 8", null, 8)]
    [InlineData("rgb-rct", "", "DeviceRGB", 8)]
    [InlineData("deep", "", "DeviceGray", 16)]
    [InlineData("wide", "/ColorSpace /DeviceGray", null, 16)]
    public void Pixels_an_area_reaches_are_cleared_and_the_others_kept(string name, string keys, string? space, int bits)
    {
        JpxDecoderTests.Picture picture = Picture(JpxDecoderTests.Manifest.Cases.Single(c => c.Name == name).Picture);
        int width = picture.Planes[0].Width, height = picture.Planes[0].Height;

        var (report, image, _, _) = Redact(JpxDecoderTests.Data(name), width, height, keys, Areas);

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        Assert.DoesNotContain(report.Warnings, w => w.Contains("JPEG 2000", StringComparison.Ordinal));
        int[] paper = [.. Enumerable.Repeat((1 << bits) - 1, picture.Planes.Count)];
        Assert.Equal(Expected(Samples(name), width, bits - picture.Precision, Inside(Areas), paper), Written(image!, bits));
        Assert.Equal(space ?? keys.Split(' ')[1][1..], Assert.IsType<PdfName>(image!.Dictionary["ColorSpace"]).Value);
    }

    // What was in the area doesn't reach the result: two lossless images whose pixels differ only there give the same
    // stream.
    [Fact]
    public void Two_lossless_images_differing_only_in_the_area_come_out_the_same()
    {
        (int, int, int, int)[] area = [(10, 8, 30, 20)]; // PAIR_AREA

        var (_, first, _, _) = Redact(JpxDecoderTests.Data("pair-a"), 48, 32, "", area);
        var (_, second, _, _) = Redact(JpxDecoderTests.Data("pair-b"), 48, 32, "", area);

        Assert.NotEqual(JpxDecoderTests.Data("pair-a"), JpxDecoderTests.Data("pair-b"));
        Assert.Equal(first!.Data, second!.Data);
    }

    // A lossily coded image keeps traces of an area's content around it (docs/research/jpx-redaction.md, 3.2): the 8
    // pixels around each area are cleared too, and the report says so; the margin is a setting, and removing such
    // images whole another.
    [Theory]
    [InlineData("gray-lossy", 8)]
    [InlineData("gray-lossy", 0)]
    [InlineData("gray-lossy", 3)]
    [InlineData("rgb-ict", 8)]
    [InlineData("gray-roi", 8)] // lossless, but shifted for a region of interest: counted as lossy
    public void A_lossy_image_loses_a_margin_around_each_area(string name, int margin)
    {
        JpxDecoderTests.Picture picture = Picture(JpxDecoderTests.Manifest.Cases.Single(c => c.Name == name).Picture);
        int width = picture.Planes[0].Width, height = picture.Planes[0].Height;

        var (report, image, _, _) = Redact(JpxDecoderTests.Data(name), width, height, "", Areas, new RedactionCleanup { LossyJpeg2000Margin = margin });

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        Assert.Contains(report.Warnings, w => w.Contains($"the {margin} pixels around each area", StringComparison.Ordinal));
        int[] paper = [.. Enumerable.Repeat(255, picture.Planes.Count)];
        Assert.Equal(Expected(Samples(name), width, 0, Inside(Areas, margin), paper), Written(image!, 8));
    }

    [Fact]
    public void Lossy_images_can_be_removed_whole_instead()
    {
        var (report, image, _, _) = Redact(JpxDecoderTests.Data("gray-lossy"), 61, 43, "", Areas, new RedactionCleanup { RemoveLossyJpeg2000Images = true });

        Assert.Null(image);
        Assert.Equal((0, 1), (report.ImagesCleared, report.ImagesRemoved));
        Assert.Contains(report.Warnings, w => w.Contains("RemoveLossyJpeg2000Images", StringComparison.Ordinal));

        // A lossless image is cleared still.
        Assert.Equal(1, Redact(JpxDecoderTests.Data("gray-default"), 61, 43, "", Areas, new RedactionCleanup { RemoveLossyJpeg2000Images = true }).Report.ImagesCleared);
    }

    // An opacity channel for the whole image, which /SMaskInData 1 uses (ISO 32000-1, 7.4.9), becomes an /SMask:
    // transparent where cleared, and drawn alike by every viewer.
    [Fact]
    public void An_opacity_channel_becomes_a_soft_mask_transparent_where_cleared()
    {
        byte[] data = Jp2(Codestream("rgba"), 40, 30, 4, 8, Enumerated(16), Definitions((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0)));

        var (report, image, saved, _) = Redact(data, 40, 30, "/SMaskInData 1", Areas);

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        int[][] planes = Samples("rgba");
        Assert.Equal(Expected(planes[..3], 40, 0, Inside(Areas), [255, 255, 255]), Written(image!, 8));
        PdfStream mask = saved.Objects.Resolve<PdfStream>(image!.Dictionary["SMask"])!;
        Assert.Equal("DeviceGray", Assert.IsType<PdfName>(mask.Dictionary["ColorSpace"]).Value);
        Assert.Equal(Expected([planes[3]], 40, 0, Inside(Areas), [0]), Written(mask, 8));
    }

    // Channel definitions order the colors by what they are for: here blue, green and red.
    [Fact]
    public void Channel_definitions_order_the_colors()
    {
        byte[] data = Jp2(Codestream("rgb-lrcp"), 50, 37, 3, 8, Enumerated(16), Definitions((0, 0, 3), (1, 0, 2), (2, 0, 1)));

        var (_, image, _, _) = Redact(data, 50, 37, "", Areas);

        int[][] planes = Samples("rgb-lrcp");
        Assert.Equal(Expected([planes[2], planes[1], planes[0]], 50, 0, Inside(Areas), [255, 255, 255]), Written(image!, 8));
    }

    // A palette, without a color space of the dictionary's or under one with as many components, is applied, as every
    // viewer applies it.
    [Theory]
    [InlineData("")]
    [InlineData("/ColorSpace /DeviceRGB")]
    public void A_palette_is_applied(string keys)
    {
        byte[] data = Jp2(Codestream("index"), 40, 24, 1, 8, Enumerated(16), Palette(), Mapping());

        var (report, image, _, _) = Redact(data, 40, 24, keys, Areas);

        Assert.Equal(1, report.ImagesCleared);
        int[] indices = Samples("index")[0];
        int[][] planes = [.. Enumerable.Range(0, 3).Select(c => indices.Select(i => (int)Colors[i][c]).ToArray())];
        Assert.Equal(Expected(planes, 40, 0, Inside(Areas), [255, 255, 255]), Written(image!, 8));
        Assert.Equal("DeviceRGB", Assert.IsType<PdfName>(image!.Dictionary["ColorSpace"]).Value);
    }

    // /Decode under a color space of the dictionary's, in a JP2 file, every viewer applies: kept, and the paper is then
    // the other end of the range.
    [Fact]
    public void Decode_under_a_color_space_is_kept()
    {
        byte[] data = Jp2(Codestream("gray-default"), 61, 43, 1, 8, Enumerated(17));

        var (report, image, _, _) = Redact(data, 61, 43, "/ColorSpace /DeviceGray /Decode [1 0]", Areas);

        Assert.Equal(1, report.ImagesCleared);
        Assert.Equal(Expected(Samples("gray-default"), 61, 0, Inside(Areas), [0]), Written(image!, 8));
        Assert.IsType<PdfArray>(image!.Dictionary["Decode"]);
    }

    // What viewers draw differently (docs/research/jpx-redaction.md, 2.3 and 9.3) is removed whole, with the reason.
    [Theory]
    [InlineData("yuv", "", 0, "sub-sampled")]
    [InlineData("signed", "", 0, "signed")]
    [InlineData("bilevel", "", 0, "1 bit(s) deep")]
    [InlineData("gray-lossy-cut", "", 0, "cut short")]
    [InlineData("gray-default", "/ImageMask true", 0, "image mask")]
    [InlineData("gray-default", "/ColorSpace /DeviceGray /Decode [1 0]", 0, "/Decode")] // on a codestream alone
    [InlineData("gray-default", "/Decode [1 0]", 1, "/Decode")] // without a color space of the dictionary's
    [InlineData("gray-default", "", 2, "ICC profile")]
    [InlineData("gray-default", "", 3, "enumerated 18")]
    [InlineData("gray-default", "/Width 60", 0, "/Width and /Height")]
    [InlineData("rgb-lrcp", "/ColorSpace /DeviceGray", 0, "color space doesn't have")]
    [InlineData("rgb-lrcp", "/ColorSpace /DeviceCMYK", 0, "color space doesn't have")]
    [InlineData("rgba", "", 4, "/SMaskInData leaves out")]
    [InlineData("rgba", "/SMaskInData 2", 4, "premultiplied")]
    [InlineData("rgba", "/SMaskInData 1 /SMask 4 0 R", 4, "both /SMaskInData and /SMask")]
    [InlineData("rgba", "/SMaskInData 1", 5, "premultiplied")]
    [InlineData("index", "/ColorSpace [/Indexed /DeviceRGB 3 <FF000000FF000000FFFFFFFF>]", 6, "pdfium draws black")]
    [InlineData("index", "/ColorSpace /DeviceGray", 6, "color space doesn't have")]
    public void What_viewers_draw_differently_is_removed_whole(string name, string keys, int wrapping, string reason)
    {
        JpxDecoderTests.Picture picture = Picture(JpxDecoderTests.Manifest.Cases.Single(c => c.Name == name).Picture);
        int width = picture.Planes[0].Width, height = picture.Planes[0].Height, count = picture.Planes.Count;
        byte[] data = wrapping switch
        {
            1 => Jp2(Codestream(name), width, height, count, 8, Enumerated(17)),
            2 => Jp2(Codestream(name), width, height, count, 8, Box("colr", [2, 0, 0, .. new byte[128]])),
            3 => Jp2(Codestream(name), width, height, count, 8, Enumerated(18)),
            4 => Jp2(Codestream(name), width, height, count, 8, Enumerated(16), Definitions((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 1, 0))),
            5 => Jp2(Codestream(name), width, height, count, 8, Enumerated(16), Definitions((0, 0, 1), (1, 0, 2), (2, 0, 3), (3, 2, 0))),
            6 => Jp2(Codestream(name), width, height, count, 8, Enumerated(16), Palette(), Mapping()),
            _ => JpxDecoderTests.Data(name),
        };
        int drawnWidth = keys.Contains("/Width 60", StringComparison.Ordinal) ? 60 : width;
        keys = keys.Replace("/Width 60", "", StringComparison.Ordinal);

        var (report, image, _, _) = Redact(data, drawnWidth, height, keys, Areas);

        Assert.Null(image);
        Assert.Equal((0, 1), (report.ImagesCleared, report.ImagesRemoved));
        Assert.Contains(report.Warnings, w => w.Contains(reason, StringComparison.Ordinal));
    }

    // Filters before JPXDecode are decoded first; one after it isn't something viewers agree on.
    [Fact]
    public void Filters_before_jpxdecode_are_decoded_and_after_it_refused()
    {
        byte[] deflated;
        using (var buffer = new MemoryStream())
        {
            using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(JpxDecoderTests.Data("gray-default"));
            }

            deflated = buffer.ToArray();
        }

        var (report, image, _, _) = Redact(deflated, 61, 43, "", Areas, filter: "[/FlateDecode /JPXDecode]");
        Assert.Equal(1, report.ImagesCleared);
        Assert.Equal(Expected(Samples("gray-default"), 61, 0, Inside(Areas), [255]), Written(image!, 8));

        var (after, _, _, _) = Redact(JpxDecoderTests.Data("gray-default"), 61, 43, "", Areas, filter: "[/JPXDecode /FlateDecode]");
        Assert.Equal(1, after.ImagesRemoved);
        Assert.Contains(after.Warnings, w => w.Contains("coded again by another filter", StringComparison.Ordinal));
    }

    // No byte of the codestream or its boxes is written again: not an XML box, a UUID box (EXIF, XMP), a comment, or
    // what follows the codestream's end, all of which viewers ignore.
    [Fact]
    public void Nothing_of_the_boxes_or_past_the_end_stays()
    {
        byte[] codestream = [.. Codestream("gray-default"), .. "AFTER-THE-END"u8];
        byte[] data = [.. Jp2(codestream, 61, 43, 1, 8, Enumerated(17)), .. Box("xml ", [.. "<x>SECRET-XML</x>"u8]), .. Box("uuid", [.. new byte[16], .. "SECRET-EXIF"u8])];

        var (report, _, _, bytes) = Redact(data, 61, 43, "", Areas);

        Assert.Equal(1, report.ImagesCleared);
        string saved = Encoding.Latin1.GetString(bytes);
        Assert.DoesNotContain("AFTER-THE-END", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", saved, StringComparison.Ordinal);
    }
}
