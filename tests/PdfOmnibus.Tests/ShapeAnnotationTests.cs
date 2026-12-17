using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Squares, circles, lines with their endings, polygons, polylines, ink and stamps (ISO 32000-1, 12.5.6.7 to
/// 12.5.6.13): each with its appearance, border style and interior color; the files written at the end
/// are checked by pdfium, pypdf and veraPDF.
/// </summary>
public class ShapeAnnotationTests
{
    private static readonly MarkupOptions Reviewer = new() { Author = "Reviewer", Date = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero) };

    private sealed class Recorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public List<string> Text { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);

        public void ShowText(TextEvent text) => Text.Add(text.Text);
    }

    // The annotation, read back from the saved file, and what its appearance draws.
    private static (PdfAnnotation Annotation, Recorder Drawn) Saved(Func<PdfPage, PdfAnnotation> add)
    {
        var document = new PdfDocument();
        add(document.AddPage(PageSize.A4));
        using var stream = new MemoryStream();
        document.Save(stream);
        PdfDocument read = PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
        PdfAnnotation annotation = Assert.Single(read.Pages[0].Annotations);
        var appearance = read.Objects.Resolve<PdfStream>(((PdfDictionary)read.Objects.Resolve<PdfObject>(annotation.Dictionary["AP"])!)["N"])!;
        var recorder = new Recorder();
        new ContentInterpreter(read.Objects, recorder).Run(appearance.GetDecodedData(), read.Objects.Resolve<PdfDictionary>(appearance.Dictionary["Resources"])!, Reading.Matrix.Identity);
        return (annotation, recorder);
    }

    private static double[] Numbers(PdfObject? array) => [.. ((PdfArray)array!).Select(n => ((PdfNumber)n).ToDouble())];

    [Fact]
    public void A_square_has_its_border_inside_its_rectangle_and_its_interior_color()
    {
        var (square, drawn) = Saved(page => page.AddSquare(100, 500, 80, 40, Reviewer with { Color = Color.Rgb(0, 0, 1) }, interior: Color.Rgb(1, 1, 0.5), borderWidth: 2, dash: [4, 2]));

        Assert.Equal("Square", square.Subtype);
        Assert.Equal((100, 500, 180, 540), square.Rectangle);
        Assert.Equal([1, 1, 0.5], Numbers(square.Dictionary["IC"]));
        var border = (PdfDictionary)square.Dictionary["BS"]!;
        Assert.Equal(("D", 2.0), (((PdfName)border["S"]!).Value, ((PdfNumber)border["W"]!).ToDouble()));
        Assert.Equal([4, 2], Numbers(border["D"]));

        PathEvent path = Assert.Single(drawn.Paths);
        Assert.True(path.Fill && path.Stroke);
        Assert.Equal((1, 1), path.Segments[0].Points[0]); // half the border in
    }

    [Fact]
    public void A_circle_is_an_ellipse_in_its_rectangle()
    {
        var (circle, drawn) = Saved(page => page.AddCircle(100, 500, 80, 40, Reviewer));

        Assert.Equal("Circle", circle.Subtype);
        PathEvent path = Assert.Single(drawn.Paths);
        Assert.Contains(path.Segments, s => s.Kind == PathSegmentKind.CurveTo);
        Assert.False(path.Fill);
        Assert.InRange(path.Segments.SelectMany(s => s.Points).Max(p => p.X), 79.4, 79.6); // 80 less half the border
    }

    [Fact]
    public void A_line_has_its_points_and_endings_and_its_rectangle_takes_them_in()
    {
        var (line, drawn) = Saved(page => page.AddLine(100, 500, 200, 500, Reviewer with { Color = Color.Rgb(0.8, 0, 0) },
            start: PdfLineEnding.Circle, end: PdfLineEnding.ClosedArrow, interior: Color.Rgb(0.8, 0, 0), width: 2));

        Assert.Equal("Line", line.Subtype);
        Assert.Equal([100, 500, 200, 500], Numbers(line.Dictionary["L"]));
        Assert.Equal(["Circle", "ClosedArrow"], ((PdfArray)line.Dictionary["LE"]!).Select(n => ((PdfName)n).Value));
        var (left, bottom, right, top) = line.Rectangle;
        Assert.True(left < 100 - 4 && bottom < 500 - 4 && right >= 201 && top > 500 + 3); // the circle and the arrow head inside

        Assert.Equal(3, drawn.Paths.Count); // the line, the circle, the arrow head
        PathEvent head = drawn.Paths[2];
        Assert.True(head.Fill && head.Stroke);
        Assert.Contains((200.0, 500.0), head.Segments.SelectMany(s => s.Points)); // its tip on the end point
    }

    [Theory]
    [InlineData(PdfLineEnding.OpenArrow, 3)]
    [InlineData(PdfLineEnding.ROpenArrow, 3)]
    [InlineData(PdfLineEnding.Butt, 2)]
    [InlineData(PdfLineEnding.Slash, 2)]
    [InlineData(PdfLineEnding.Square, 4)]
    [InlineData(PdfLineEnding.Diamond, 4)]
    public void Every_ending_is_drawn_at_its_end(PdfLineEnding ending, int corners)
    {
        var (_, drawn) = Saved(page => page.AddLine(100, 500, 200, 520, Reviewer, end: ending));

        PathEvent shape = drawn.Paths[^1];
        Assert.Equal(corners, shape.Segments.Count(s => s.Kind is PathSegmentKind.MoveTo or PathSegmentKind.LineTo));
        // Within an ending's reach of the end point: 6 points along the line, an arrow's arms √(6² + 2.4²) = 6.46.
        Assert.All(shape.Segments.SelectMany(s => s.Points), p => Assert.InRange(Math.Sqrt(((p.X - 200) * (p.X - 200)) + ((p.Y - 520) * (p.Y - 520))), 0, 6.5));
    }

    [Fact]
    public void Polygons_and_polylines_list_their_vertices()
    {
        var (polygon, closed) = Saved(page => page.AddPolygon([(100, 500), (150, 560), (200, 500)], Reviewer, interior: Color.Gray(0.8)));
        var (polyline, open) = Saved(page => page.AddPolyline([(100, 500), (150, 560), (200, 500), (250, 560)], Reviewer, end: PdfLineEnding.OpenArrow));

        Assert.Equal("Polygon", polygon.Subtype);
        Assert.Equal([100, 500, 150, 560, 200, 500], Numbers(polygon.Dictionary["Vertices"]));
        Assert.Contains(closed.Paths[0].Segments, s => s.Kind == PathSegmentKind.Close);
        Assert.True(closed.Paths[0].Fill);

        Assert.Equal("PolyLine", polyline.Subtype);
        Assert.Equal(8, Numbers(polyline.Dictionary["Vertices"]).Length);
        Assert.DoesNotContain(open.Paths[0].Segments, s => s.Kind == PathSegmentKind.Close);
        Assert.Equal(2, open.Paths.Count); // the line and its arrow head
        Assert.Throws<ArgumentException>(() => new PdfDocument().AddPage().AddPolygon([(0, 0), (1, 1)]));
    }

    [Fact]
    public void Ink_keeps_each_stroke_and_draws_it_round()
    {
        var (ink, drawn) = Saved(page => page.AddInk([[(100, 500), (120, 530), (140, 500)], [(160, 500), (180, 520)]], Reviewer with { Color = Color.Rgb(0, 0.4, 0) }, width: 2));

        Assert.Equal("Ink", ink.Subtype);
        PdfArray strokes = (PdfArray)ink.Dictionary["InkList"]!;
        Assert.Equal([[100, 500, 120, 530, 140, 500], [160, 500, 180, 520]], strokes.Select(s => Numbers(s)));
        PathEvent path = Assert.Single(drawn.Paths);
        Assert.Equal(2, path.Segments.Count(s => s.Kind == PathSegmentKind.MoveTo));
        Assert.Equal(2, path.LineWidth);
        Assert.Throws<ArgumentException>(() => new PdfDocument().AddPage().AddInk([]));
    }

    [Theory]
    [InlineData(PdfStampName.Draft, "DRAFT")]
    [InlineData(PdfStampName.NotForPublicRelease, "NOT FOR PUBLIC RELEASE")]
    [InlineData(PdfStampName.Approved, "APPROVED")]
    public void A_standard_stamp_shows_its_words_in_a_frame(PdfStampName name, string words)
    {
        var (stamp, drawn) = Saved(page => page.AddStamp(300, 700, 160, 50, name, Reviewer));

        Assert.Equal("Stamp", stamp.Subtype);
        Assert.Equal(name.ToString(), ((PdfName)stamp.Dictionary["Name"]!).Value);
        Assert.Equal([words], drawn.Text);
        Assert.Single(drawn.Paths, p => p.Stroke && p.Segments.Any(s => s.Kind == PathSegmentKind.CurveTo)); // the rounded frame
    }

    [Fact]
    public void A_stamp_of_ones_own_is_drawn_by_the_caller()
    {
        var (stamp, drawn) = Saved(page => page.AddStamp(300, 700, 60, 60, content => content.Circle(30, 30, 25).Fill(), "Seal", Reviewer));

        Assert.Equal("Seal", ((PdfName)stamp.Dictionary["Name"]!).Value);
        Assert.Equal((300, 700, 360, 760), stamp.Rectangle);
        Assert.True(Assert.Single(drawn.Paths).Fill);
    }

    /// <summary>Writes every shape, plain and as PDF/A-2b, for pdfium, pypdf and veraPDF.</summary>
    [Fact]
    public void Shape_files_are_written_for_external_checks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "MarkupOutput");
        System.IO.Directory.CreateDirectory(folder);
        foreach (bool archive in new[] { false, true })
        {
            var document = new PdfDocument();
            if (archive)
            {
                string liberation = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "liberation");
                document.PdfA = PdfAConformance.PdfA2b;
                document.FontResolver = new FontRegistry()
                    .AddFile("Helvetica", FontStyle.Regular, Path.Combine(liberation, "LiberationSans-Regular.ttf"))
                    .AddFile("Helvetica", FontStyle.Bold, Path.Combine(liberation, "LiberationSans-Bold.ttf"));
            }

            PdfPage page = document.AddPage(PageSize.A4);
            page.AddSquare(72, 680, 120, 70, Reviewer with { Color = Color.Rgb(0, 0, 0.8) }, interior: Color.Rgb(0.85, 0.9, 1), borderWidth: 2);
            page.AddCircle(220, 680, 120, 70, Reviewer with { Color = Color.Rgb(0.8, 0, 0) }, borderWidth: 2, dash: [6, 3]);
            page.AddLine(380, 690, 520, 740, Reviewer with { Color = Color.Rgb(0.8, 0, 0) }, start: PdfLineEnding.Circle, end: PdfLineEnding.ClosedArrow, interior: Color.Rgb(0.8, 0, 0), width: 2);
            page.AddPolygon([(72, 560), (130, 640), (190, 560), (130, 590)], Reviewer, interior: Color.Gray(0.85));
            page.AddPolyline([(220, 560), (260, 640), (300, 560), (340, 640)], Reviewer with { Color = Color.Rgb(0, 0.5, 0) }, start: PdfLineEnding.Butt, end: PdfLineEnding.OpenArrow, width: 1.5);
            page.AddInk([[(380, 570), (400, 620), (420, 580), (440, 630), (460, 575)], [(480, 600), (520, 600)]], Reviewer with { Color = Color.Rgb(0.4, 0, 0.6) }, width: 2.5);
            page.AddStamp(72, 460, 180, 56, PdfStampName.Approved, Reviewer);
            page.AddStamp(280, 460, 230, 56, PdfStampName.NotForPublicRelease, Reviewer);
            page.AddStamp(72, 380, 60, 60, content => content.SetFillColor(Color.Rgb(0.1, 0.3, 0.7)).Circle(30, 30, 28).Fill(), "Seal", Reviewer);
            document.Save(Path.Combine(folder, archive ? "shapes-pdfa-2b.pdf" : "shapes.pdf"));
        }

        Assert.True(File.Exists(Path.Combine(folder, "shapes-pdfa-2b.pdf")));
    }
}
