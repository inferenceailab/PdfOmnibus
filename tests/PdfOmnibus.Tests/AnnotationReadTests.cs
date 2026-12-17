using PdfOmnibus.Annotations;
using PdfOmnibus.Content;

namespace PdfOmnibus.Tests;

/// <summary>
/// Reading a page's annotations (ISO 32000-1, 12.5) from a file pypdf wrote
/// (tools/fixtures/make_annotation_fixtures.py): types, rectangles, text, authors, dates, colors, flags, opacity, quad
/// points, replies and popups; entries that aren't annotations are skipped.
/// </summary>
public class AnnotationReadTests
{
    private static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "annotations", "pypdf.pdf");

    private static IReadOnlyList<PdfAnnotation> FirstPage() => PdfDocument.Open(Fixture).Pages[0].Annotations;

    [Fact]
    public void Every_annotation_is_read_in_the_pages_order_with_its_type()
    {
        Assert.Equal(
            ["Text", "Popup", "Text", "Highlight", "FreeText", "Line", "Square", "Circle", "Polygon", "Link", "Ink", "StrikeOut", "Stamp"],
            FirstPage().Select(a => a.Subtype));
        Assert.Equal([true, false, true, true, true, true, true, true, true, false, true, true, true], FirstPage().Select(a => a.IsMarkup));
    }

    [Fact]
    public void A_note_has_its_text_author_subject_name_dates_color_and_flags()
    {
        PdfAnnotation note = FirstPage()[0];

        Assert.Equal((20, 340, 40, 360), note.Rectangle);
        Assert.Equal("Check this figure", note.Contents);
        Assert.Equal("Reviewer A", note.Author);
        Assert.Equal("Question", note.Subject);
        Assert.Equal("note-1", note.Name);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.FromHours(1)), note.Modified);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), note.Created);
        Assert.Equal(Color.Rgb(1, 0.8, 0), note.Color);
        Assert.Equal(PdfAnnotationFlags.Print, note.Flags);
        Assert.Equal(1, note.Opacity);
    }

    [Fact]
    public void A_reply_and_a_popup_are_tied_to_their_note()
    {
        IReadOnlyList<PdfAnnotation> annotations = FirstPage();
        PdfAnnotation note = annotations[0], popup = annotations[1], reply = annotations[2];

        Assert.Same(note, reply.InReplyTo);
        Assert.True(reply.IsReply);
        Assert.Equal([reply], note.Replies);
        Assert.Equal("Author B", reply.Author);
        Assert.Null(note.InReplyTo);

        Assert.Same(popup, note.Popup);
        Assert.Same(note, popup.Popup); // a popup's /Parent
        Assert.Null(popup.Author); // a popup isn't markup
    }

    [Fact]
    public void Text_markup_covers_its_quadrilaterals_one_per_line()
    {
        PdfAnnotation highlight = FirstPage()[3];
        PdfAnnotation strikeout = FirstPage()[11];

        Assert.Equal(2, highlight.QuadPoints.Count);
        Assert.Equal(((60, 275), (260, 275), (260, 290), (60, 290)), (highlight.QuadPoints[0].BottomLeft, highlight.QuadPoints[0].BottomRight, highlight.QuadPoints[0].TopRight, highlight.QuadPoints[0].TopLeft));
        Assert.Equal((180, 252), highlight.QuadPoints[1].BottomRight);
        Assert.Equal(0.5, highlight.Opacity);
        Assert.Equal(Color.Rgb(1, 1, 0), highlight.Color);

        Assert.Equal(((60, 60), (200, 80)), (Assert.Single(strikeout.QuadPoints).BottomLeft, strikeout.QuadPoints[0].TopRight));
        Assert.Equal(Color.Rgb(1, 0, 0), strikeout.Color);
        Assert.Empty(FirstPage()[0].QuadPoints);
    }

    [Fact]
    public void Shapes_links_and_stamps_keep_their_place_and_flags()
    {
        IReadOnlyList<PdfAnnotation> annotations = FirstPage();

        Assert.Equal((200, 180, 260, 230), annotations[6].Rectangle);
        Assert.Equal("Draft", annotations[4].Contents);
        Assert.Equal((120, 120, 220, 140), annotations[9].Rectangle);
        Assert.Equal("https://example.org/annotations", ((Objects.PdfString)((Objects.PdfDictionary)annotations[9].Dictionary["A"]!)["URI"]!).ToText());
        Assert.Equal(PdfAnnotationFlags.Hidden, annotations[12].Flags);
        Assert.Equal(Color.Rgb(0, 0, 1), annotations[10].Color);
    }

    [Fact]
    public void Pages_without_annotations_or_with_broken_entries_read_as_empty()
    {
        PdfDocument document = PdfDocument.Open(Fixture);

        Assert.Empty(document.Pages[1].Annotations);
        Assert.Empty(document.Pages[2].Annotations); // an indirect array of a null and a reference to nothing
    }

    [Fact]
    public void Links_and_form_widgets_pdfomnibus_makes_are_annotations_too()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.AddLink(72, 700, 100, 14, "https://example.org/");
        document.Form.AddTextField("name", page, 72, 600, 200, 20);
        using var stream = new MemoryStream();
        document.Save(stream);

        Assert.Equal(["Link", "Widget"], PdfDocument.Open(stream.ToArray()).Pages[0].Annotations.Select(a => a.Subtype));
        Assert.Equal(["Link", "Widget"], page.Annotations.Select(a => a.Subtype)); // and before saving
    }
}
