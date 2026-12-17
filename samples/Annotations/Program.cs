// A reviewed document: a page of text marked up as a reviewer would (highlights, a strikeout, an underline, notes
// with a reply, free text, shapes, an arrow, ink and a stamp), and a filled form on a second page. Then the same
// document flattened, every appearance drawn into its page, and a PDF/A-2b copy of the reviewed page.
// `dotnet run --project samples/Annotations` writes annotations.pdf, annotations-flattened.pdf and
// annotations-pdfa.pdf. CI checks them: pypdf reads every annotation, poppler draws each one, the flattened file
// renders like the original, and veraPDF passes the PDF/A copy (tools/validate).
using PdfOmnibus;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Forms;
using PdfOmnibus.Layout;

string fonts = Path.Combine(AppContext.BaseDirectory, "assets", "liberation");
var reviewer = new MarkupOptions { Author = "Reviewer", Subject = "Review", Date = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.Zero) };

// The reviewed page: text laid out by the layout API, then marked up where the text is.
void Review(PdfDocument document)
{
    PdfPage page = document.Compose(PageSize.A4, layout =>
    {
        layout.Margin(72).DefaultTextStyle(text => text with { Size = 11 });
        layout.Content().Column(column =>
        {
            column.Spacing(10).Item().Text(t => t.Span("Quarterly report, draft 2").FontSize(18).Bold());
            column.Item().Text("Sales rose by twelve percent in the third quarter, led by the paper and office supplies lines. " +
                "The toner line fell short of its target and will be reviewed in January.");
            column.Item().Text("Shipping costs went up by four percent. The new carrier contract starts in February " +
                "and should bring them back to last year's level.");
            column.Item().Text("Figure 1 shows the sales by line.");
        });
    })[0];

    page.MarkText(PdfTextMarkupType.Highlight, "twelve percent in the third quarter", reviewer);
    page.MarkText(PdfTextMarkupType.StrikeOut, "and will be reviewed in January", reviewer);
    page.MarkText(PdfTextMarkupType.Underline, "back to last year's level", reviewer with { Color = Color.Rgb(0, 0.45, 0) });
    page.MarkText(PdfTextMarkupType.Squiggly, "Figure 1", reviewer);
    PdfAnnotation question = page.AddNote(520, 700, "Which months does the quarter cover?", reviewer);
    page.AddReply(question, "July to September.", reviewer with { Author = "Author" });
    page.AddFreeText(330, 560, 190, 44, "Add the target for comparison.", reviewer with { Color = Color.Rgb(0.7, 0, 0) },
        fontSize: 10, background: Color.Rgb(1, 1, 0.85));
    page.AddSquare(72, 380, 250, 120, reviewer with { Color = Color.Rgb(0, 0.3, 0.8) }, borderWidth: 1.5, dash: [5, 3]);
    page.AddLine(420, 555, 325, 470, reviewer with { Color = Color.Rgb(0.7, 0, 0) }, end: PdfLineEnding.ClosedArrow, interior: Color.Rgb(0.7, 0, 0), width: 1.5);
    page.AddCircle(360, 380, 90, 60, reviewer with { Color = Color.Rgb(0.6, 0, 0.6) }, borderWidth: 2);
    page.AddInk([[(470, 420), (480, 440), (490, 418), (500, 444), (510, 420)]], reviewer with { Color = Color.Rgb(0.6, 0, 0.6) }, width: 2);
    page.AddStamp(400, 260, 140, 44, PdfStampName.Draft, reviewer);
}

// The reviewed page and a filled form.
var document = new PdfDocument { Info = { Title = "Quarterly report, reviewed", Author = "PdfOmnibus samples" } };
Review(document);
PdfPage form = document.AddPage(PageSize.A4);
form.Content.BeginText().SetFont(StandardFont.HelveticaBold, 14).MoveTextPosition(72, 770).ShowText("Order form").EndText();
form.Content.BeginText().SetFont(StandardFont.Helvetica, 10)
    .MoveTextPosition(72, 705).ShowText("Name").MoveTextPosition(0, -40).ShowText("Paper")
    .MoveTextPosition(0, -40).ShowText("Size").MoveTextPosition(0, -40).ShowText("Country").EndText();
document.Form.AddTextField("name", form, 150, 700, 200, 20).Value = "Ada Lovelace";
document.Form.AddCheckBox("recycled", form, 150, 662, 14).IsChecked = true;
PdfRadioGroup size = document.Form.AddRadioGroup("size");
size.AddButton(form, 150, 622, 14, "A4");
size.AddButton(form, 200, 622, 14, "A5");
size.Value = "A4";
document.Form.AddComboBox("country", form, 150, 580, 200, 20, [new PdfChoiceOption("BE", "Belgium"), new PdfChoiceOption("MA", "Morocco")]).Value = "MA";
string reviewed = Path.GetFullPath("annotations.pdf");
document.Save(reviewed);

// The same document flattened: what shows, prints, and can no longer be changed.
PdfDocument flattened = PdfDocument.Open(reviewed);
int drawn = flattened.Flatten();
flattened.Save(Path.GetFullPath("annotations-flattened.pdf"));

// The reviewed page as PDF/A-2b: Liberation Sans embedded for Helvetica.
var archive = new PdfDocument
{
    PdfA = PdfAConformance.PdfA2b,
    FontResolver = new FontRegistry()
        .AddFile("Helvetica", FontStyle.Regular, Path.Combine(fonts, "LiberationSans-Regular.ttf"))
        .AddFile("Helvetica", FontStyle.Bold, Path.Combine(fonts, "LiberationSans-Bold.ttf")),
    Info = { Title = "Quarterly report, reviewed (PDF/A-2b)" },
};
Review(archive);
archive.Save(Path.GetFullPath("annotations-pdfa.pdf"));

// What CI checks: the annotations each page has, in order; that the flattened file has none and looks the same.
File.WriteAllLines(Path.GetFullPath("annotations.expected-annotations.txt"),
    document.Pages.SelectMany((page, i) => page.Annotations.Select(a => $"{i + 1} {a.Subtype}")));
File.WriteAllText(Path.GetFullPath("annotations-flattened.expected-annotations.txt"), "");
File.WriteAllText(Path.GetFullPath("annotations-flattened.renders-like.txt"), "annotations.pdf\n");
File.WriteAllLines(Path.GetFullPath("annotations-flattened.expected-text.txt"), ["Ada Lovelace", "Morocco", "Add the target for comparison.", "DRAFT"]);
Console.WriteLine($"Wrote {reviewed}: {document.Pages.Sum(p => p.Annotations.Count)} annotations; flattened, {drawn} drawn into the pages");
