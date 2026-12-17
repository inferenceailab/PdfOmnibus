using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Notes, replies, free text and text markup (ISO 32000-1, 12.5.6.4 to 12.5.6.10): each with its own
/// normal appearance, read back after saving; the files written at the end are checked by pdfium, pypdf and veraPDF.
/// </summary>
public class MarkupTests
{
    private static readonly DateTimeOffset When = new(2026, 12, 2, 9, 30, 0, TimeSpan.Zero);
    private static readonly MarkupOptions Reviewer = new() { Author = "Reviewer", Subject = "Review", Date = When };

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static PdfStream Appearance(PdfDocument document, PdfAnnotation annotation) =>
        document.Objects.Resolve<PdfStream>(((PdfDictionary)document.Objects.Resolve<PdfObject>(annotation.Dictionary["AP"])!)["N"])!;

    private sealed class Recorder : IContentListener
    {
        public StringBuilder Text { get; } = new();

        public List<PathEvent> Paths { get; } = [];

        public void ShowText(TextEvent text) => Text.Append(text.Text).Append('|');

        public void PaintPath(PathEvent path) => Paths.Add(path);
    }

    private static Recorder Drawn(PdfDocument document, PdfStream appearance)
    {
        var recorder = new Recorder();
        new ContentInterpreter(document.Objects, recorder).Run(appearance.GetDecodedData(), document.Objects.Resolve<PdfDictionary>(appearance.Dictionary["Resources"])!, Reading.Matrix.Identity);
        return recorder;
    }

    // A page of text: two lines in Helvetica 12, "The quick brown fox" above "jumps over the lazy dog".
    private static (PdfDocument Document, PdfPage Page) Text()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).SetLeading(16).MoveTextPosition(72, 700)
            .ShowText("The quick brown fox").NextLineAndShowText("jumps over the lazy dog, the fox").EndText();
        return (document, page);
    }

    [Fact]
    public void A_note_has_its_icon_text_author_dates_and_flags()
    {
        var (document, page) = Text();
        page.AddNote(500, 700, "Is this right?", Reviewer with { Color = Color.Rgb(1, 0.5, 0) }, PdfNoteIcon.Comment);

        PdfDocument read = Reopened(document);
        PdfAnnotation note = Assert.Single(read.Pages[0].Annotations);
        Assert.Equal("Text", note.Subtype);
        Assert.Equal((500, 700, 520, 720), note.Rectangle);
        Assert.Equal("Is this right?", note.Contents);
        Assert.Equal(("Reviewer", "Review"), (note.Author, note.Subject));
        Assert.Equal((When, When), (note.Modified, note.Created));
        Assert.Equal(Color.Rgb(1, 0.5, 0), note.Color);
        Assert.Equal(PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate, note.Flags);
        Assert.Equal("Comment", ((PdfName)note.Dictionary["Name"]!).Value);

        PdfStream icon = Appearance(read, note);
        Assert.Equal([0, 0, 20, 20], ((PdfArray)icon.Dictionary["BBox"]!).Select(n => ((PdfNumber)n).ToDouble()));
        Assert.Contains(Drawn(read, icon).Paths, p => p.Fill && p.Stroke);
    }

    [Fact]
    public void A_reply_answers_its_note_and_reads_back_as_one()
    {
        var (document, page) = Text();
        PdfAnnotation note = page.AddNote(500, 700, "Is this right?", Reviewer);
        PdfAnnotation reply = page.AddReply(note, "Yes, checked.", Reviewer with { Author = "Author" });

        Assert.Same(note, reply.InReplyTo);
        Assert.Equal([reply], note.Replies);
        IReadOnlyList<PdfAnnotation> read = Reopened(document).Pages[0].Annotations;
        Assert.Equal("Yes, checked.", Assert.Single(read[0].Replies).Contents);
        Assert.Equal("Author", read[1].Author);

        PdfPage other = document.AddPage();
        Assert.Throws<ArgumentException>(() => other.AddReply(note, "Elsewhere"));
    }

    [Fact]
    public void Free_text_is_drawn_wrapped_in_its_box_with_its_border_and_background()
    {
        var (document, page) = Text();
        page.AddFreeText(72, 500, 120, 60, "Approved for print after the second review", Reviewer with { Color = Color.Rgb(0, 0, 0.6) },
            fontSize: 10, background: Color.Rgb(1, 1, 0.8), borderWidth: 1.5);

        PdfDocument read = Reopened(document);
        PdfAnnotation free = Assert.Single(read.Pages[0].Annotations);
        Assert.Equal("FreeText", free.Subtype);
        Assert.Equal("/Helv 10 Tf 0 0 0.6 rg", ((PdfString)free.Dictionary["DA"]!).ToText());
        Assert.Equal(Color.Rgb(1, 1, 0.8), free.Color); // free text's /C: its background
        Assert.Equal(1.5, ((PdfNumber)((PdfDictionary)free.Dictionary["BS"]!)["W"]!).ToDouble());

        Recorder drawn = Drawn(read, Appearance(read, free));
        Assert.Equal("Approved for print after|the second review|", drawn.Text.ToString()); // 102.3 points of 113 (120 - 2 · 3.5) fit
        Assert.Contains(drawn.Paths, p => p.Fill && !p.Stroke); // the background
        Assert.Contains(drawn.Paths, p => p.Stroke && p.LineWidth == 1.5); // the border
    }

    [Fact]
    public void A_highlight_multiplies_its_color_over_its_quadrilaterals()
    {
        var (document, page) = Text();
        page.AddTextMarkup(PdfTextMarkupType.Highlight, 72, 696, 110, 14, Reviewer with { Opacity = 0.6 });

        PdfDocument read = Reopened(document);
        PdfAnnotation highlight = Assert.Single(read.Pages[0].Annotations);
        Assert.Equal("Highlight", highlight.Subtype);
        Assert.Equal(((72, 696), (182, 710)), (Assert.Single(highlight.QuadPoints).BottomLeft, highlight.QuadPoints[0].TopRight));
        Assert.Equal([72, 710, 182, 710, 72, 696, 182, 696], ((PdfArray)highlight.Dictionary["QuadPoints"]!).Select(n => ((PdfNumber)n).ToDouble()));
        Assert.Equal((72, 696, 182, 710), highlight.Rectangle);
        Assert.Equal(0.6, highlight.Opacity, 5);
        Assert.Equal(Color.Rgb(1, 0.9, 0), highlight.Color);

        PdfStream appearance = Appearance(read, highlight);
        PdfDictionary states = read.Objects.Resolve<PdfDictionary>(read.Objects.Resolve<PdfDictionary>(appearance.Dictionary["Resources"])!["ExtGState"])!;
        Assert.Equal("Multiply", ((PdfName)read.Objects.Resolve<PdfDictionary>(states.Single().Value)!["BM"]!).Value);
        Assert.Single(Drawn(read, appearance).Paths, p => p.Fill);
    }

    [Theory]
    [InlineData(PdfTextMarkupType.Underline, 696 + (14 * 0.06), 696 + (14 * 0.06) + 1)]
    [InlineData(PdfTextMarkupType.StrikeOut, 696 + (14 * 0.42), 696 + (14 * 0.42))]
    public void Underline_and_strikeout_draw_a_line_where_they_belong(PdfTextMarkupType type, double low, double high)
    {
        var (document, page) = Text();
        page.AddTextMarkup(type, 72, 696, 110, 14, Reviewer);

        PdfDocument read = Reopened(document);
        PdfAnnotation markup = Assert.Single(read.Pages[0].Annotations);
        PathEvent line = Assert.Single(Drawn(read, Appearance(read, markup)).Paths);
        Assert.True(line.Stroke);
        Assert.All(line.Segments.SelectMany(s => s.Points), p => Assert.InRange(p.Y, low - 1e-6, high + 1e-6));
        Assert.Equal(type.ToString(), markup.Subtype);
    }

    [Fact]
    public void A_squiggly_line_waves_under_the_text()
    {
        var (document, page) = Text();
        page.AddTextMarkup(PdfTextMarkupType.Squiggly, 72, 696, 110, 14, Reviewer);

        PdfDocument read = Reopened(document);
        PathEvent wave = Assert.Single(Drawn(read, Appearance(read, Assert.Single(read.Pages[0].Annotations))).Paths);
        Assert.True(wave.Segments.Count > 20);
        Assert.Equal(2, wave.Segments.SelectMany(s => s.Points).Select(p => Math.Round(p.Y, 3)).Distinct().Count()); // up and down
    }

    [Fact]
    public void Found_text_is_marked_line_by_line_wherever_it_is()
    {
        var (_, page) = Text();

        PdfAnnotation fox = page.MarkText(PdfTextMarkupType.Highlight, "brown fox", Reviewer).Single();
        PdfAnnotation across = page.MarkText(PdfTextMarkupType.Underline, "brown fox jumps", Reviewer).Single();
        IReadOnlyList<PdfAnnotation> foxes = page.MarkText(PdfTextMarkupType.StrikeOut, "fox", Reviewer);

        Quad line = Assert.Single(fox.QuadPoints);
        Letter b = page.GetLetters().First(l => l.Text == "b");
        Assert.Equal(b.Box.BottomLeft, line.BottomLeft);
        Assert.Equal(2, across.QuadPoints.Count); // "brown fox" on the first line, "jumps" on the second
        Assert.True(across.QuadPoints[1].TopLeft.Y < across.QuadPoints[0].BottomLeft.Y);
        Assert.Equal(2, foxes.Count); // "fox" on both lines
        Assert.Empty(page.MarkText(PdfTextMarkupType.Highlight, "wolf"));
        Assert.Single(page.MarkText(PdfTextMarkupType.Highlight, "LAZY DOG", comparison: StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Options_are_checked()
    {
        var (_, page) = Text();

        Assert.Throws<ArgumentOutOfRangeException>(() => page.AddNote(0, 0, "x", new MarkupOptions { Opacity = 2 }));
        Assert.Throws<ArgumentException>(() => page.AddTextMarkup(PdfTextMarkupType.Highlight, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => page.AddFreeText(0, 0, 0, 10, "x"));
        Assert.Equal("NM-1", page.AddNote(0, 0, "x", new MarkupOptions { Name = "NM-1" }).Name);
    }

    /// <summary>Writes a reviewed page, plain and as PDF/A-2b, for pdfium, pypdf and veraPDF.</summary>
    [Fact]
    public void Markup_files_are_written_for_external_checks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "MarkupOutput");
        System.IO.Directory.CreateDirectory(folder);
        foreach (bool archive in new[] { false, true })
        {
            var document = new PdfDocument();
            if (archive)
            {
                document.PdfA = PdfAConformance.PdfA2b;
                document.FontResolver = new FontRegistry().AddFile("Helvetica", FontStyle.Regular,
                    Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "liberation", "LiberationSans-Regular.ttf"));
            }

            PdfPage page = document.AddPage(PageSize.A4);
            page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).SetLeading(16).MoveTextPosition(72, 700)
                .ShowText("The quick brown fox").NextLineAndShowText("jumps over the lazy dog.").NextLineAndShowText("A line to strike out.")
                .NextLineAndShowText("A line to underline, and one to squiggle.").EndText();
            page.MarkText(PdfTextMarkupType.Highlight, "brown fox jumps", Reviewer);
            page.MarkText(PdfTextMarkupType.StrikeOut, "A line to strike out.", Reviewer);
            page.MarkText(PdfTextMarkupType.Underline, "A line to underline,", Reviewer);
            page.MarkText(PdfTextMarkupType.Squiggly, "one to squiggle", Reviewer);
            PdfAnnotation note = page.AddNote(400, 700, "Is the fox brown?", Reviewer);
            page.AddReply(note, "Yes.", Reviewer with { Author = "Author" });
            page.AddNote(440, 700, "A comment", Reviewer, PdfNoteIcon.Comment);
            page.AddFreeText(72, 560, 200, 50, "Free text: approved for print after the second review.", Reviewer with { Color = Color.Rgb(0.6, 0, 0) },
                background: Color.Rgb(1, 1, 0.85));
            document.Save(Path.Combine(folder, archive ? "markup-pdfa-2b.pdf" : "markup.pdf"));
        }

        Assert.Equal(2, System.IO.Directory.GetFiles(folder, "markup*.pdf").Length);
    }
}
