using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// The fluent API: builders over the layout elements. Each builds the same layout the elements make by
/// hand, so most tests compare the two pages' content.
/// </summary>
public class LayoutFluentTests
{
    private static readonly PageSize Page = new(300, 400);

    private static (List<string> Content, PdfDocument Opened) Composed(Action<PageBuilder> page)
    {
        var document = new PdfDocument { CompressContent = false };
        IReadOnlyList<PdfPage> pages = document.Compose(Page, page);
        return Read(document, pages);
    }

    private static (List<string> Content, PdfDocument Opened) Rendered(LayoutElement content, PageTemplate template)
    {
        var document = new PdfDocument { CompressContent = false };
        IReadOnlyList<PdfPage> pages = LayoutRenderer.Render(document, content, template);
        return Read(document, pages);
    }

    private static (List<string> Content, PdfDocument Opened) Read(PdfDocument document, IReadOnlyList<PdfPage> pages)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        List<string> texts = [.. pages.Select(page => Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data))];
        return (texts, PdfDocument.Open(stream.ToArray()));
    }

    private static TextStyle Helvetica(double size, bool bold = false) => new(bold ? StandardFont.HelveticaBold : StandardFont.Helvetica, size);

    [Fact]
    public void Wrappers_and_text_build_the_same_page_as_the_elements()
    {
        var accent = Color.Rgb(0.2, 0.4, 0.6);
        List<string> fluent = Composed(page =>
        {
            page.Margin(40);
            page.Content().Padding(5, 6, 7, 8).Background(accent).Border(1, Color.Black).AlignCenter().Text("Centered").FontSize(14).Bold().FontColor(Color.White);
        }).Content;

        var element = new Padding(new Background(new Border(new Align(
            new TextElement([new TextSpan("Centered", Helvetica(14, bold: true)) { Color = Color.White }]), HorizontalAlignment.Center), 1, Color.Black), accent), 5, 6, 7, 8);
        List<string> byHand = Rendered(element, new PageTemplate(Page, 40)).Content;

        Assert.Equal(byHand, fluent);
    }

    [Fact]
    public void A_column_a_row_and_a_table_build_the_same_page_as_the_elements()
    {
        List<string> fluent = Composed(page => page.Content().Column(column =>
        {
            column.Spacing(8);
            column.Item().Row(row =>
            {
                row.Spacing(4);
                row.ConstantItem(50).Text("Left");
                row.RelativeItem(2).Text("Middle").AlignRight();
                row.AutoItem().Text("Right");
            });
            column.Item().HorizontalRule(1, Color.Gray(0.5));
            column.Item().Table(table =>
            {
                table.Columns(RowWidth.Auto, RowWidth.Relative()).CellPadding(3).Border(0.5, Color.Black);
                table.HeaderCell(background: Color.Gray(0.9)).Text("No.").Bold();
                table.HeaderCell(background: Color.Gray(0.9)).Text("Item").Bold();
                table.Cell(rowSpan: 2, verticalAlignment: VerticalAlignment.Middle).Text("1");
                table.Cell().Text("First");
                table.Cell().Text("Second");
                table.Cell(columnSpan: 2).Text("Spanning both");
            });
        })).Content;

        TextElement Plain(string text) => new([new TextSpan(text, Helvetica(10))]);
        var table = new Table([RowWidth.Auto, RowWidth.Relative()]) { CellPadding = 3, BorderWidth = 0.5, BorderColor = Color.Black }
            .AddHeader(new TableCell(new TextElement([new TextSpan("No.", Helvetica(10, bold: true))])) { Background = Color.Gray(0.9) })
            .AddHeader(new TableCell(new TextElement([new TextSpan("Item", Helvetica(10, bold: true))])) { Background = Color.Gray(0.9) })
            .Add(new TableCell(Plain("1")) { RowSpan = 2, VerticalAlignment = VerticalAlignment.Middle })
            .Add(Plain("First")).Add(Plain("Second"))
            .Add(new TableCell(Plain("Spanning both")) { ColumnSpan = 2 });
        var element = new Column(
        [
            new Row([(RowWidth.Constant(50), Plain("Left")), (RowWidth.Relative(2), new TextElement([new TextSpan("Middle", Helvetica(10))], TextAlignment.Right)), (RowWidth.Auto, Plain("Right"))], spacing: 4),
            new HorizontalRule(1, Color.Gray(0.5)),
            table,
        ], spacing: 8);
        List<string> byHand = Rendered(element, new PageTemplate(Page)).Content;

        Assert.Equal(byHand, fluent);
    }

    [Fact]
    public void Spans_take_the_texts_style_and_change_their_own()
    {
        PdfDocument opened = Composed(page => page.Content().Text(text =>
        {
            text.FontSize(12);
            text.Span("Plain, ");
            text.Span("bold, ").Bold();
            text.Span("italic.").Italic().Underline();
        })).Opened;

        Assert.Equal("Plain, bold, italic.", opened.Pages[0].ExtractText().Trim());
        string fonts = string.Join(",", ((PdfDictionary)((PdfDictionary)opened.Pages[0].Dictionary["Resources"]!)["Font"]!).Select(entry => entry.Value)
            .Select(font => ((PdfDictionary)opened.Objects.Resolve((PdfReference)font)!)["BaseFont"]!.ToString()).Order());
        Assert.Equal("/Helvetica,/Helvetica-Bold,/Helvetica-Oblique", fonts);
    }

    [Fact]
    public void A_default_text_style_reaches_everything_inside_until_changed_again()
    {
        List<string> fluent = Composed(page =>
        {
            page.DefaultTextStyle(text => text with { Family = FontFamily.Times, Size = 9 });
            page.Content().Column(column =>
            {
                column.Item().Text("Times 9");
                column.Item().DefaultTextStyle(text => text with { Size = 20 }).Text("Times 20");
            });
        }).Content;

        Assert.Contains(" 9 Tf", fluent[0], StringComparison.Ordinal);
        Assert.Contains(" 20 Tf", fluent[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Headers_footers_and_text_made_per_page_count_the_pages()
    {
        PdfDocument opened = Composed(page =>
        {
            page.Header().PerPage((p, slot) =>
            {
                if (p.PageNumber > 1)
                {
                    slot.Text("Continued");
                }
            });
            page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignRight();
            page.Content().Column(column =>
            {
                column.Item().Text("First page");
                column.Item().PageBreak();
                column.Item().Text("Second page");
            });
        }).Opened;

        Assert.Equal(2, opened.Pages.Count);
        Assert.Equal("First page\nPage 1 of 2", opened.Pages[0].ExtractText().Trim());
        Assert.Equal("Continued\nSecond page\nPage 2 of 2", opened.Pages[1].ExtractText().Trim());
    }

    [Fact]
    public void A_slot_takes_one_element()
    {
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().Compose(Page, page =>
        {
            page.Content().Text("One");
            page.Content().Text("Two");
        }));
    }

    [Fact]
    public void A_style_the_family_has_no_face_for_is_refused()
    {
        var regularOnly = new FontFamily(StandardFont.Helvetica);

        Assert.Throws<InvalidOperationException>(() => new PdfDocument().Compose(Page, page => page.Content().Text("Bold").FontFamily(regularOnly).Bold()));
    }

    [Fact]
    public void A_font_family_gives_each_style_its_face()
    {
        Assert.Equal("Times-BoldItalic", FontFamily.Times[FontStyle.BoldItalic].FontName);
        Assert.Equal("Courier-Oblique", FontFamily.Courier[FontStyle.Italic].FontName);
        Assert.Equal("Helvetica", FontFamily.Helvetica[FontStyle.Regular].FontName);
    }
}
