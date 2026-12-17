using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Images;
using PdfOmnibus.Images.Jpeg;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Redaction;

namespace PdfOmnibus.Tests;

/// <summary>
/// Redacting part of a JPEG image (issue #156; docs/research/jpeg-redaction.md): every block an area reaches becomes,
/// whole, a block of the paper's color, the others keep their coefficients bit for bit, dummy blocks are made anew, and
/// the result is JPEG again with no marker of the original's but those that say how its samples are coded. Two images
/// that differ only in the areas come out the same. What PdfOmnibus can't decode is removed whole, as before. The images
/// are drawn a point a pixel with their top-left corner at (100, 200).
/// </summary>
public class JpegRedactionTests
{
    private static readonly string Decoding = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg-decode");
    private static readonly string Pairs = Path.Combine(AppContext.BaseDirectory, "Fixtures", "jpeg-redaction");

    // The areas the pairs differ in (tools/fixtures/make_jpeg_fixtures.py): one off the block grid, one reaching the
    // right and bottom edges of the 50 × 37 images. Left, top, right, bottom, in pixels.
    private static readonly (int, int, int, int)[] PairAreas = [(13, 6, 31, 20), (41, 29, 50, 37)];

    private static byte[] Jpeg(string folder, string name) => File.ReadAllBytes(Path.Combine(folder, name + ".jpg"));

    // A page of an opened file showing the JPEG, redacted over the areas (pixels [left, right) × [top, bottom)); the image
    // it then shows.
    private static (RedactionReport Report, PdfStream? Image) Redact(byte[] jpeg, int width, int height, (int Left, int Top, int Right, int Bottom)[] areas,
        Func<byte[], byte[]>? change = null)
    {
        var document = new PdfDocument();
        document.AddPage().Content.DrawImage(PdfImage.FromJpeg(jpeg), 100, 200 - height, width, height);
        PdfDocument opened = PdfDocument.Open((change ?? (file => file))(Save(document)));

        PdfPage page = opened.Pages[0];
        foreach (var (left, top, right, bottom) in areas)
        {
            page.AddRedaction(100 + left, 200 - bottom, right - left, bottom - top, new RedactionOptions { Fill = null });
        }

        RedactionReport report = page.ApplyRedactions();
        PdfDocument saved = PdfDocument.Open(Save(opened), new PdfOpenOptions { Strict = true });
        var recorder = new Images();
        saved.Pages[0].ReadContent(recorder);
        return (report, recorder.Found.SingleOrDefault()?.XObject);
    }

    private static byte[] Save(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    private sealed class Images : IContentListener
    {
        public List<ImageEvent> Found { get; } = [];

        public void DrawImage(ImageEvent image) => Found.Add(image);
    }

    // Whether a component's block holds a sample an area reaches: the area scaled to the component's samples, against
    // the block's 8 × 8 (worked out here, not with PdfOmnibus's geometry).
    private static bool Reached(JpegImage image, JpegComponent component, int row, int column, (int Left, int Top, int Right, int Bottom) area)
    {
        double sx = (double)component.H / image.MaxH, sy = (double)component.V / image.MaxV;
        double left = area.Left * sx, right = area.Right * sx, top = area.Top * sy, bottom = area.Bottom * sy;
        double blockLeft = column * 8, blockTop = row * 8;
        double blockRight = Math.Min(blockLeft + 8, component.Width), blockBottom = Math.Min(blockTop + 8, component.Height);
        return left < blockRight && right > blockLeft && top < blockBottom && bottom > blockTop;
    }

    // An area off the block grid: every block it reaches, whole, a DC-only block of the paper (white; no ink in CMYK,
    // which Adobe's JPEGs store inverted, so /Decode [1 0 ...] reads 255 as none), whose samples are the paper's exactly;
    // every other block of every component as it was.
    [Theory]
    [InlineData("gray")]
    [InlineData("gray-progressive")]
    [InlineData("rgb-444")]
    [InlineData("rgb-420")]
    [InlineData("rgb-420-progressive")]
    [InlineData("rgb-420-restarts")]
    [InlineData("cmyk")]
    public void Blocks_an_area_reaches_become_paper_and_the_others_keep_their_coefficients(string name)
    {
        (int, int, int, int) area = (13, 5, 37, 29);
        var (report, image) = Redact(Jpeg(Decoding, name), 61, 45, [area]);

        Assert.Equal((1, 0), (report.ImagesCleared, report.ImagesRemoved));
        Assert.Empty(report.Warnings);
        Assert.Equal("DCTDecode", Assert.IsType<PdfName>(image!.Dictionary["Filter"]).Value);
        JpegImage before = JpegImage.Read(Jpeg(Decoding, name)), after = JpegImage.Read(image.Data);
        byte[] samples = after.ToSamples(colorTransform: 0);
        int count = after.Components.Count, cleared = 0;
        for (int c = 0; c < count; c++)
        {
            JpegComponent was = before.Components[c], now = after.Components[c];
            for (int row = 0; row < (now.Height + 7) / 8; row++)
            {
                for (int column = 0; column < (now.Width + 7) / 8; column++)
                {
                    Span<short> block = now.Block(row, column);
                    if (!Reached(after, now, row, column, area))
                    {
                        Assert.True(was.Block(row, column).SequenceEqual(block), $"{name}: component {c}, block ({row}, {column}) changed");
                        continue;
                    }

                    cleared++;
                    Assert.True(block[1..].ToArray().All(coefficient => coefficient == 0), $"{name}: component {c}, block ({row}, {column}) has AC left");
                    if (now.H == after.MaxH && now.V == after.MaxV)
                    {
                        // At full resolution, the block's samples are the paper's exactly: white (Y 255, no color), no ink.
                        int paper = c == 0 || count == 4 || !after.Transformed() ? 255 : 128;
                        for (int y = row * 8; y < Math.Min((row * 8) + 8, after.Height); y++)
                        {
                            for (int x = column * 8; x < Math.Min((column * 8) + 8, after.Width); x++)
                            {
                                Assert.Equal(paper, samples[(((y * after.Width) + x) * count) + c]);
                            }
                        }
                    }
                }
            }
        }

        Assert.True(cleared >= 9, $"{cleared} blocks cleared");
    }

    // What was in the areas doesn't reach the result: two images differing only there, one area off the block grid and
    // one reaching the right and bottom edges (padding samples, and color's dummy blocks), give the same file.
    [Theory]
    [InlineData("gray")]
    [InlineData("color")]
    public void Two_images_differing_only_in_the_areas_come_out_the_same(string name)
    {
        byte[] a = Jpeg(Pairs, name + "-a"), b = Jpeg(Pairs, name + "-b");
        Assert.NotEqual(a, b);

        var (_, first) = Redact(a, 50, 37, PairAreas);
        var (_, second) = Redact(b, 50, 37, PairAreas);

        Assert.Equal(first!.Data, second!.Data);
    }

    // Dummy blocks, which complete MCUs, are made anew: AC 0, the DC of the block to the left (or above), never the
    // source's, which keep the DC of the block a redaction cleared.
    [Fact]
    public void Dummy_blocks_are_made_anew_from_the_blocks_beside_them()
    {
        var (_, image) = Redact(Jpeg(Pairs, "color-a"), 50, 37, PairAreas);
        JpegImage after = JpegImage.Read(image!.Data);
        JpegComponent luma = after.Components[0];
        int across = (luma.Width + 7) / 8, down = (luma.Height + 7) / 8;
        Assert.True(luma.BlocksAcross > across && luma.BlocksDown > down); // 50 × 37 in 16 × 16 MCUs

        for (int row = 0; row < luma.BlocksDown; row++)
        {
            for (int column = row < down ? across : 0; column < luma.BlocksAcross; column++)
            {
                Span<short> dummy = luma.Block(row, column);
                short beside = row < down ? luma.Block(row, column - 1)[0] : luma.Block(row - 1, column)[0];
                Assert.Equal(beside, dummy[0]);
                Assert.True(dummy[1..].ToArray().All(coefficient => coefficient == 0));
            }
        }
    }

    // The original's other markers don't come through: an EXIF segment holding a thumbnail, a comment.
    [Fact]
    public void Markers_of_the_original_dont_survive()
    {
        byte[] source = Jpeg(Decoding, "rgb-444");
        byte[] exif = [0xFF, 0xE1, 0x00, 0x11, .. "Exif\0\0thumbnail"u8];
        byte[] comment = [0xFF, 0xFE, 0x00, 0x0B, .. "who it is"u8];
        byte[] jpeg = [.. source[..2], .. exif, .. comment, .. source[2..]];

        var (_, image) = Redact(jpeg, 61, 45, [(16, 8, 32, 24)]);

        Assert.Equal(-1, image!.Data.AsSpan().IndexOf("thumbnail"u8));
        Assert.Equal(-1, image.Data.AsSpan().IndexOf("who it is"u8));
    }

    // JPEG PdfOmnibus doesn't decode (arithmetic coding here: the saved file's frame marker changed) still goes whole, with
    // the reason.
    [Fact]
    public void Jpeg_PdfOmnibus_doesnt_decode_is_removed_whole()
    {
        byte[] jpeg = Jpeg(Decoding, "gray");
        int sof = Enumerable.Range(0, jpeg.Length - 1).First(i => jpeg[i] == 0xFF && jpeg[i + 1] == 0xC0);
        byte[] Arithmetic(byte[] file)
        {
            int at = file.AsSpan().IndexOf(jpeg.AsSpan(0, sof + 2));
            file[at + sof + 1] = 0xC9;
            return file;
        }

        var (report, image) = Redact(jpeg, 61, 45, [(16, 8, 32, 24)], Arithmetic);

        Assert.Null(image);
        Assert.Equal(1, report.ImagesRemoved);
        Assert.Contains(report.Warnings, w => w.Contains("Arithmetic-coded JPEG", StringComparison.Ordinal));
    }
}
