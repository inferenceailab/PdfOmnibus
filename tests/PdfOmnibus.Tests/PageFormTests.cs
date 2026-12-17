using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// A page of another PDF drawn as a form XObject (issue #108; ISO 32000-1, 8.10): copied with what it uses, shown as a
/// viewer shows it (crop box, /Rotate), drawn at any size, its text still extractable.
/// </summary>
public class PageFormTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    // A 200 by 100 page with "Hello" at (10, 80) and a filled square at its lower-left corner.
    private static PdfDocument Source(int rotate = 0, double[]? cropBox = null)
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(new PageSize(200, 100));
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(10, 80).ShowText("Hello").EndText();
        page.Content.Rectangle(0, 0, 10, 10).Fill();
        if (rotate != 0)
        {
            page.Dictionary["Rotate"] = new PdfInteger(rotate);
        }

        if (cropBox is not null)
        {
            page.Dictionary["CropBox"] = PdfArray.FromNumbers(cropBox);
        }

        return document;
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    private static PdfStream FormOf(PdfDocument document, PdfPage page)
    {
        var resources = document.Objects.Resolve<PdfDictionary>(page.Dictionary["Resources"])!;
        var xobjects = document.Objects.Resolve<PdfDictionary>(resources["XObject"])!;
        return document.Objects.Resolve<PdfStream>(xobjects["Fm1"])!;
    }

    [Fact]
    public void A_page_is_drawn_where_and_as_large_as_asked_with_its_text()
    {
        var target = new PdfDocument();
        PdfPageForm form = target.ImportPageAsForm(Source().Pages[0]);
        target.AddPage(new PageSize(400, 400)).Content.DrawPage(form, 50, 100, 100, 50); // half size

        PdfDocument opened = Reopened(target);
        PdfPage page = opened.Pages[0];
        Letter h = page.GetLetters().First(l => l.Text == "H");

        Assert.Equal((200.0, 100.0), (form.Width, form.Height));
        Assert.Equal("Hello", page.ExtractText().Trim());
        Assert.Equal(50 + 5, h.X, 3);                        // 10 points in, at half size
        Assert.Equal(100 + 40, h.Y, 3);
        Assert.Equal(5, h.FontSize, 3);
        PdfStream fm = FormOf(opened, page);
        Assert.Equal("/Form", fm.Dictionary["Subtype"]!.ToString());
        Assert.Equal("[0 0 200 100]", fm.Dictionary["BBox"]!.ToString());
    }

    [Theory]
    [InlineData(90, 100, 200)]
    [InlineData(180, 200, 100)]
    [InlineData(270, 100, 200)]
    [InlineData(-90, 100, 200)]
    public void A_turned_page_is_drawn_as_a_viewer_shows_it(int rotate, double width, double height)
    {
        var target = new PdfDocument();
        PdfPageForm form = target.ImportPageAsForm(Source(rotate).Pages[0]);
        Assert.Equal((width, height), (form.Width, form.Height));

        target.AddPage(new PageSize(400, 400)).Content.DrawPage(form, 0, 0, width, height);
        PdfPage page = Reopened(target).Pages[0];

        // The square at the page's lower-left corner lands where the viewer shows that corner.
        var recorder = new PathRecorder();
        page.ReadContent(recorder);
        var corners = recorder.Paths.Single(p => p.Fill).Segments.SelectMany(s => s.Points).ToList();
        (double x, double y) = (corners.Average(p => p.X), corners.Average(p => p.Y));
        (double ex, double ey) = (((rotate % 360) + 360) % 360) switch
        {
            90 => (5, height - 5),        // turned clockwise: the lower-left corner goes to the top-left
            180 => (width - 5, height - 5),
            270 => (width - 5, 5),
            _ => (5, 5),
        };
        Assert.Equal(ex, x, 3);
        Assert.Equal(ey, y, 3);
    }

    [Fact]
    public void The_crop_box_is_what_is_shown()
    {
        var target = new PdfDocument();
        PdfPageForm form = target.ImportPageAsForm(Source(cropBox: [5, 5, 105, 95]).Pages[0]);
        target.AddPage(new PageSize(400, 400)).Content.DrawPage(form, 0, 0, form.Width, form.Height);
        PdfDocument opened = Reopened(target);

        Assert.Equal((100.0, 90.0), (form.Width, form.Height));
        Assert.Equal(10 - 5, opened.Pages[0].GetLetters().First(l => l.Text == "H").X, 3);
        Assert.Equal("[5 5 105 95]", FormOf(opened, opened.Pages[0]).Dictionary["BBox"]!.ToString());
    }

    [Fact]
    public void The_same_page_is_copied_once_and_drawn_as_often_as_wanted()
    {
        var target = new PdfDocument();
        PdfDocument source = Source();
        PdfPageForm form = target.ImportPageAsForm(source.Pages[0]);
        Assert.Same(form, target.ImportPageAsForm(source.Pages[0]));

        PdfPage page = target.AddPage(new PageSize(400, 400));
        page.Content.DrawPage(form, 0, 0, 200, 100).DrawPage(form, 0, 200, 200, 100);
        Assert.Equal(2, Reopened(target).Pages[0].GetLetters().Count(l => l.Text == "H"));
    }

    [Fact]
    public void A_page_of_an_opened_file_brings_its_fonts()
    {
        PdfDocument word = PdfDocument.Open(File.ReadAllBytes(Path.Combine(Fixtures, "producers", "word.pdf")));
        var target = new PdfDocument();
        PdfPageForm form = target.ImportPageAsForm(word.Pages[0]);
        target.AddPage(new PageSize(form.Width, form.Height)).Content.DrawPage(form, 0, 0, form.Width, form.Height);

        string original = word.Pages[0].ExtractText(), shown = Reopened(target).Pages[0].ExtractText();
        Assert.Equal(original.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries), shown.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public void Forms_belong_to_the_document_they_were_imported_into()
    {
        PdfPageForm form = new PdfDocument().ImportPageAsForm(Source().Pages[0]);
        var other = new PdfDocument();

        Assert.Throws<ArgumentException>(() => other.AddPage().Content.DrawPage(form, 0, 0, 10, 10));
        PdfDocument self = Source();
        Assert.Throws<ArgumentException>(() => self.ImportPageAsForm(self.Pages[0]));
    }

    private sealed class PathRecorder : IContentListener
    {
        public List<PathEvent> Paths { get; } = [];

        public void PaintPath(PathEvent path) => Paths.Add(path);
    }

    [Fact]
    public void A_changed_source_page_gets_a_new_form_and_leaves_earlier_copies_alone()
    {
        var source = new PdfDocument();
        PdfPage page = source.AddPage();
        page.Content.BeginText().SetFont(PdfOmnibus.Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("First").EndText();
        var target = new PdfDocument();
        var first = target.ImportPageAsForm(page);
        page.Content.BeginText().SetFont(PdfOmnibus.Fonts.StandardFont.Helvetica, 12).MoveTextPosition(72, 600).ShowText("Second").EndText();
        var second = target.ImportPageAsForm(page);
        Assert.Same(second, target.ImportPageAsForm(page));
        target.AddPage().Content.DrawPage(first, 0, 0, first.Width, first.Height);
        target.AddPage().Content.DrawPage(second, 0, 0, second.Width, second.Height);

        PdfDocument read = Reopened(target);
        Assert.Equal("First", read.Pages[0].ExtractText().Trim());
        Assert.Contains("Second", read.Pages[1].ExtractText(), StringComparison.Ordinal);
    }
}
