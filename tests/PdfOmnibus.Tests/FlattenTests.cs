using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Flattening form fields and annotations into their pages (ISO 32000-1, 12.5.5): each appearance drawn
/// where it showed, through its matrix; the fields, widgets and annotations removed, the form with the last field;
/// hidden and non-printing ones left out, ones without an appearance kept.
/// </summary>
public class FlattenTests
{
    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    // A filled form on one page, saved and opened again, as a form to flatten arrives.
    private static PdfDocument FilledForm()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        PdfForm form = document.Form;
        form.AddTextField("name", page, 150, 700, 200, 20).Value = "Ada Lovelace";
        form.AddCheckBox("agree", page, 150, 660, 14).IsChecked = true;
        PdfRadioGroup size = form.AddRadioGroup("size");
        size.AddButton(page, 150, 620, 14, "small");
        size.AddButton(page, 200, 620, 14, "large");
        size.Value = "large";
        form.AddComboBox("country", page, 150, 580, 200, 20, [new PdfChoiceOption("BE", "Belgium"), new PdfChoiceOption("MA", "Morocco")]).Value = "MA";
        form.AddTextField("address.city", page, 150, 540, 200, 20).Value = "London";
        return Reopened(document);
    }

    private sealed class Paths : IContentListener
    {
        public List<PathEvent> All { get; } = [];

        public void PaintPath(PathEvent path) => All.Add(path);
    }

    [Fact]
    public void A_flattened_form_shows_its_values_as_page_content_and_has_no_fields_left()
    {
        PdfDocument document = FilledForm();

        int drawn = document.Form.Flatten();

        PdfDocument read = Reopened(document);
        Assert.True(drawn >= 5);
        Assert.False(read.Catalog.ContainsKey("AcroForm"));
        Assert.Empty(read.Form.Fields);
        Assert.Empty(read.Pages[0].Annotations);
        string text = read.Pages[0].ExtractText();
        Assert.Contains("Ada Lovelace", text, StringComparison.Ordinal);
        Assert.Contains("Morocco", text, StringComparison.Ordinal);
        Assert.Contains("London", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Some_fields_are_flattened_by_name_and_a_parent_left_without_kids_goes()
    {
        PdfDocument document = FilledForm();

        document.Form.Flatten("name", "address.city");

        PdfDocument read = Reopened(document);
        Assert.Equal(["agree", "size", "country"], read.Form.Fields.Select(f => f.Name));
        Assert.Equal(3, ((PdfArray)read.Objects.Resolve<PdfObject>(read.Form.Dictionary!["Fields"])!).Count); // "address" is gone with its kid
        Assert.Contains("Ada Lovelace", read.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.Equal(4, read.Pages[0].Annotations.Count(a => a.Subtype == "Widget")); // the check box, two radio buttons, the combo box
        Assert.Throws<ArgumentException>(() => read.Form.Flatten("nowhere"));
    }

    [Fact]
    public void Signature_fields_stay_unless_named()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        document.Form.AddTextField("name", page, 72, 700, 200, 20).Value = "Ada";
        document.Form.AddSignatureField("signature", page, 72, 600, 200, 50);

        document.Form.Flatten();

        Assert.Equal(["signature"], document.Form.Fields.Select(f => f.Name));
        Assert.Equal("Widget", Assert.Single(page.Annotations).Subtype);
    }

    [Fact]
    public void Annotations_are_drawn_where_they_showed_except_links_hidden_ones_and_ones_without_an_appearance()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.AddTextMarkup(PdfTextMarkupType.Highlight, 72, 700, 100, 14);
        page.AddNote(300, 700, "A note");
        page.AddFreeText(72, 600, 200, 40, "Approved for print");
        page.AddLink(72, 500, 100, 14, "https://example.org/");
        page.AddStamp(300, 500, 120, 40, PdfStampName.Draft).Dictionary["F"] = new PdfInteger((int)(PdfAnnotationFlags.Print | PdfAnnotationFlags.Hidden));
        page.AddAnnotation(document.Objects.Add(new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Square"),
            ["Rect"] = PdfArray.FromNumbers(72, 400, 172, 450),
            ["F"] = new PdfInteger(4),
        }));

        int drawn = page.FlattenAnnotations();

        Assert.Equal(3, drawn); // the highlight, the note, the free text
        PdfDocument read = Reopened(document);
        Assert.Equal(["Link", "Square"], read.Pages[0].Annotations.Select(a => a.Subtype));
        Assert.Contains("Approved for print", read.Pages[0].ExtractText(), StringComparison.Ordinal);
        Assert.DoesNotContain("DRAFT", read.Pages[0].ExtractText(), StringComparison.Ordinal); // hidden: left out
    }

    [Fact]
    public void Annotations_of_some_types_are_flattened_and_widgets_are_the_forms()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        page.AddTextMarkup(PdfTextMarkupType.Highlight, 72, 700, 100, 14);
        page.AddNote(300, 700, "A note");

        Assert.Equal(1, page.FlattenAnnotations("Highlight"));
        Assert.Equal(["Text"], page.Annotations.Select(a => a.Subtype));
        Assert.Throws<ArgumentException>(() => page.FlattenAnnotations("Widget"));
    }

    [Fact]
    public void An_appearance_is_placed_through_its_matrix_onto_its_rectangle()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);

        // A 10 × 20 box turned a quarter by its /Matrix covers x -20 to 0 and y 0 to 10; the rectangle is 40 × 20 at (100, 100).
        PdfReference appearance = document.Objects.Add(new PdfStream("0 0 10 20 re f"u8.ToArray(), new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = PdfArray.FromNumbers(0, 0, 10, 20),
            ["Matrix"] = PdfArray.FromNumbers(0, 1, -1, 0, 0, 0),
        }));
        page.AddAnnotation(document.Objects.Add(new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Square"),
            ["Rect"] = PdfArray.FromNumbers(100, 100, 140, 120),
            ["F"] = new PdfInteger(4),
            ["AP"] = new PdfDictionary { ["N"] = appearance },
        }));

        page.FlattenAnnotations();

        var paths = new Paths();
        Reopened(document).Pages[0].ReadContent(paths);
        var points = Assert.Single(paths.All).Segments.SelectMany(s => s.Points).ToList();
        Assert.Equal((100, 140), (points.Min(p => Math.Round(p.X, 6)), points.Max(p => Math.Round(p.X, 6))));
        Assert.Equal((100, 120), (points.Min(p => Math.Round(p.Y, 6)), points.Max(p => Math.Round(p.Y, 6))));
    }

    [Fact]
    public void The_whole_document_flattens_at_once_and_annotations_without_print_go_unseen()
    {
        PdfDocument document = FilledForm();
        document.Pages[0].AddNote(400, 700, "Checked");

        int drawn = document.Flatten();

        PdfDocument read = Reopened(document);
        Assert.True(drawn >= 6);
        Assert.Empty(read.Pages[0].Annotations);
        Assert.False(read.Catalog.ContainsKey("AcroForm"));

        // pypdf's annotations: those that print and have no appearance stay; those that don't print go.
        PdfDocument fixture = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "annotations", "pypdf.pdf"));
        int before = fixture.Pages[0].Annotations.Count;
        Assert.Equal(0, fixture.Pages[0].FlattenAnnotations());
        Assert.All(fixture.Pages[0].Annotations.Where(a => a.Subtype is not ("Popup" or "Link")), a => Assert.True(a.Flags.HasFlag(PdfAnnotationFlags.Print)));
        Assert.True(fixture.Pages[0].Annotations.Count < before);
    }

    /// <summary>Writes a filled, reviewed page before and after flattening, for pdfium to compare.</summary>
    [Fact]
    public void Flattened_files_are_written_for_external_checks()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "FlattenOutput");
        System.IO.Directory.CreateDirectory(folder);
        PdfDocument document = FilledForm();
        PdfPage page = document.Pages[0];
        page.AddTextMarkup(PdfTextMarkupType.Highlight, 148, 698, 120, 24, new MarkupOptions { Opacity = 0.5 });
        page.AddNote(420, 700, "Checked");
        page.AddStamp(380, 600, 160, 50, PdfStampName.Approved);
        page.AddLine(380, 560, 520, 520, end: PdfLineEnding.ClosedArrow, interior: Color.Black);
        document.Save(Path.Combine(folder, "before.pdf"));
        document.Flatten();
        document.Save(Path.Combine(folder, "after.pdf"));

        Assert.Empty(PdfDocument.Open(Path.Combine(folder, "after.pdf")).Pages[0].Annotations);
    }

    [Fact]
    public void Flatten_keeps_a_printable_field_when_its_value_needs_viewer_rendering()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        document.Form.AddTextField("name", page, 20, 40, 150, 20).Value = "Ωμέγα";
        document.Form.AddTextField("other", page, 20, 80, 150, 20).Value = "Alpha";
        Assert.True(document.Form.NeedAppearances);

        Assert.Equal(1, document.Form.Flatten());
        PdfDocument read = Reopened(document);

        Assert.Equal("Ωμέγα", Assert.IsType<PdfTextField>(read.Form["name"]).Value);
        Assert.True(read.Form.NeedAppearances);
        Assert.Single(read.Pages[0].Annotations);
        Assert.Null(read.Form["other"]);
        Assert.Equal("Alpha", read.Pages[0].ExtractText().Trim());
    }

    // Two buttons or one text field, written by hand; object 5 draws a square.
    private static PdfDocument Fields(string fields, params string[] objects) => PdfDocument.Open(OpenTests.Pdf(
        [
            $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [{fields}] >> >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots 4 0 R >>",
            "[6 0 R 7 0 R]",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Length 14 >>\nstream\n0 0 20 20 re f\nendstream",
            .. objects,
        ]));

    [Fact]
    public void Fields_that_show_nothing_are_flattened_without_an_appearance()
    {
        PdfDocument document = Fields("6 0 R 7 0 R",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /F 4 /Rect [10 10 30 30] /V /Off /AS /Off /AP << /N << /Yes 5 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /F 4 /Rect [10 40 130 60] >>");

        Assert.Equal(0, document.Form.Flatten());

        PdfDocument read = Reopened(document);
        Assert.Empty(read.Form.Fields);
        Assert.Empty(read.Pages[0].Annotations);
    }

    [Fact]
    public void A_radio_group_is_flattened_when_only_its_chosen_button_has_an_appearance()
    {
        PdfDocument document = Fields("8 0 R",
            "<< /Type /Annot /Subtype /Widget /Parent 8 0 R /F 4 /Rect [10 10 30 30] /AS /A /AP << /N << /A 5 0 R >> >> >>",
            "<< /Type /Annot /Subtype /Widget /Parent 8 0 R /F 4 /Rect [40 10 60 30] /AS /Off /AP << /N << /B 5 0 R >> >> >>",
            "<< /FT /Btn /Ff 32768 /T (size) /V /A /Kids [6 0 R 7 0 R] >>");

        Assert.Equal(1, document.Form.Flatten());
        Assert.Empty(Reopened(document).Form.Fields);
    }

    [Fact]
    public void A_checked_box_without_an_appearance_for_its_state_stays_a_field()
    {
        PdfDocument document = Fields("6 0 R 7 0 R",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (agree) /F 4 /Rect [10 10 30 30] /V /Yes /AS /Yes >>",
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (other) /F 4 /Rect [40 10 60 30] /V /Yes /AS /Yes /AP << /N << /Yes 5 0 R >> >> >>");

        Assert.Equal(1, document.Form.Flatten());
        Assert.Equal("agree", Assert.Single(Reopened(document).Form.Fields).Name);
    }
}
