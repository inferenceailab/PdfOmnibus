using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Tests;

/// <summary>
/// Extracting, splitting, removing and moving pages (ISO 32000-1, 7.7.3). Each test page is as wide as
/// 200 + 10 × its original index, so the widths show the order.
/// </summary>
public class PageOrderTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    // Five pages, widths 200, 210 ... 240, each with its own text; pages 1 and 3 also show an image only they use.
    private static PdfDocument Five()
    {
        var document = new PdfDocument();
        PdfImage image = PdfImage.FromPixels(2, 2, DeviceColorSpace.DeviceGray, [0, 255, 255, 0]);
        for (int i = 0; i < 5; i++)
        {
            PdfPage page = document.AddPage(new PageSize(200 + (10 * i), 300));
            page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(20, 250).ShowText($"Page {i}").EndText();
            if (i is 1 or 3)
            {
                page.Content.DrawImage(image, 20, 20, 50, 50);
            }
        }

        return document;
    }

    private static int[] Order(PdfDocument document) => [.. document.Pages.Select(p => (int)((p.Width - 200) / 10))];

    private static PdfDocument Reopen(PdfDocument document, out byte[] bytes)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        bytes = stream.ToArray();
        return PdfDocument.Open(bytes, new PdfOpenOptions { Strict = true });
    }

    [Fact]
    public void Extracted_pages_come_in_the_order_given()
    {
        PdfDocument five = Five();

        PdfDocument extracted = five.ExtractPages(3, 1, 3);

        Assert.Equal([3, 1, 3], Order(Reopen(extracted, out _)));
        Assert.Equal([0, 1, 2, 3, 4], Order(five)); // the source doesn't change
    }

    [Fact]
    public void Split_cuts_into_equal_parts_and_a_rest()
    {
        IReadOnlyList<PdfDocument> parts = Five().Split(2);

        Assert.Equal([[0, 1], [2, 3], [4]], parts.Select(part => Order(Reopen(part, out _))));
        Assert.Throws<ArgumentOutOfRangeException>(() => Five().Split(0));
    }

    [Fact]
    public void Removed_pages_go_with_what_only_they_used()
    {
        PdfDocument document = Five();
        document.RemovePages(3, 1);

        PdfDocument reopened = Reopen(document, out byte[] bytes);
        var xref = CrossReference.Read(bytes);

        Assert.Equal([0, 2, 4], Order(document));
        Assert.Equal([0, 2, 4], Order(reopened));
        Assert.Equal(3, ((PdfInteger)((PdfDictionary)reopened.Objects.Resolve((PdfReference)reopened.Catalog["Pages"]!))["Count"]!).Value);
        Assert.Equal(0, reopened.Objects.Entries.Count(e => e.Value is PdfStream { Dictionary: var d } && d["Subtype"] is PdfName { Value: "Image" })); // only pages 1 and 3 showed it
        Assert.Equal(1, reopened.Objects.Entries.Count(e => e.Value is PdfDictionary { } d && d["Type"] is PdfName { Value: "Font" })); // the rest still use the font
        Assert.Equal(3 + 3 + 5, xref.Entries.Count(e => e.Value.Kind == XrefKind.Offset)); // 3 pages, their contents, catalog, tree, font, info, XMP
    }

    [Fact]
    public void A_moved_page_lands_where_asked()
    {
        PdfDocument document = Five();

        document.MovePage(4, 0);
        document.MovePage(1, 3);

        Assert.Equal([4, 1, 2, 0, 3], Order(document));
        Assert.Equal([4, 1, 2, 0, 3], Order(Reopen(document, out _)));
    }

    [Fact]
    public void Links_names_bookmarks_and_the_open_action_to_a_removed_page_go()
    {
        PdfDocument document = Five();
        PdfPage first = document.Pages[0], second = document.Pages[1];
        document.SetNamedDestination("second", Destination.Fit(second));
        document.SetNamedDestination("third", Destination.Fit(document.Pages[2]));
        first.AddLink(0, 0, 10, 10, Destination.Fit(second));
        first.AddLink(0, 20, 10, 10, Destination.Named("second"));
        first.AddLink(0, 40, 10, 10, Destination.Named("third"));
        first.AddLink(0, 60, 10, 10, "https://example.com/");
        document.Outline.Add("Second", Destination.Fit(second));
        document.Outline.Add("Third", Destination.Fit(document.Pages[2]));
        document.OpenAction = Destination.Fit(second);

        document.RemovePage(1);
        PdfDocument reopened = Reopen(document, out byte[] bytes);

        var links = ((PdfArray)reopened.Pages[0].Dictionary["Annots"]!).Select(a => (PdfDictionary)reopened.Objects.Resolve((PdfReference)a)).ToList();
        Assert.Equal(2, links.Count); // the link by name to the third page, and the web link
        Assert.Equal(new[] { "Second", "Third" }, reopened.Outline.Items.Select(i => i.Title));
        Assert.Null(reopened.Outline.Items[0].Dictionary["Dest"]); // a heading now
        Assert.NotNull(reopened.Outline.Items[1].Dictionary["Dest"]);
        Assert.Null(reopened.OpenAction);
        var names = (PdfArray)((PdfDictionary)((PdfDictionary)reopened.Catalog["Names"]!)["Dests"]!)["Names"]!;
        Assert.Equal(["third"], names.Where((_, i) => i % 2 == 0).Select(n => ((PdfString)n).ToText()));
        Assert.DoesNotContain("Page 1", System.Text.Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, new[] { "i", "1", "2", "3" })]      // the second roman page: the decimal range moves up
    [InlineData(2, new[] { "i", "ii", "1", "2" })]     // the first decimal page: its range starts at the next one
    [InlineData(0, new[] { "i", "1", "2", "3" })]
    public void Page_label_ranges_move_with_their_pages(int removed, string[] labels)
    {
        PdfDocument document = Five();
        document.SetPageLabel(0, PageNumberStyle.LowerRoman);
        document.SetPageLabel(2, PageNumberStyle.Decimal);

        document.RemovePage(removed);

        Assert.Equal(labels, Enumerable.Range(0, 4).Select(Reopen(document, out _).GetPageLabel));
    }

    [Fact]
    public void A_range_that_held_only_the_removed_page_goes()
    {
        PdfDocument document = Five();
        document.SetPageLabel(0, PageNumberStyle.Decimal);
        document.SetPageLabel(2, PageNumberStyle.None, prefix: "Cover");
        document.SetPageLabel(3, PageNumberStyle.Decimal, start: 3);

        document.RemovePage(2);

        Assert.Equal(["1", "2", "3", "4"], Enumerable.Range(0, 4).Select(document.GetPageLabel));
    }

    [Fact]
    public void Pages_of_an_opened_tree_keep_what_they_inherited()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "pages", "page-tree.pdf"));
        var expected = document.Pages.Select(p => (p.Width, p.Height, p.Rotation)).ToList();
        expected.RemoveAt(4);
        expected.Insert(0, expected[3]);
        expected.RemoveAt(4);

        document.RemovePage(4);
        document.MovePage(3, 0);

        Assert.Equal(expected, Reopen(document, out _).Pages.Select(p => (p.Width, p.Height, p.Rotation)));
    }

    [Fact]
    public void Bad_indices_are_refused()
    {
        PdfDocument document = Five();

        Assert.Throws<ArgumentOutOfRangeException>(() => document.RemovePage(5));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.MovePage(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ExtractPages(7));
        Assert.Throws<ArgumentException>(() => document.RemovePages(1, 1));
        Assert.Equal(5, document.Pages.Count);
    }

    [Theory]
    [InlineData(false, "large")]
    [InlineData(true, "large")]
    [InlineData(false, "small")]
    public void Removing_a_page_drops_its_widgets_and_values_without_removing_other_pages_fields(bool prune, string selected)
    {
        PdfDocument document = Five();
        document.Form.AddTextField("person.name", document.Pages[1], 20, 20, 100, 20).Value = "PrivateValue";
        document.Form.AddTextField("person.city", document.Pages[2], 20, 20, 100, 20).Value = "Zurich";
        var group = document.Form.AddRadioGroup("size");
        group.AddButton(document.Pages[1], 40, 60, 14, "small");
        group.AddButton(document.Pages[2], 40, 60, 14, "large");
        group.Value = selected;
        document = Reopen(document, out _);
        var removedPage = document.Pages[1].Reference;
        document.RemoveUnusedObjects = prune;
        document.RemovePage(1);

        PdfDocument read = Reopen(document, out byte[] bytes);
        Assert.Null(read.Form["person.name"]);
        Assert.NotNull(read.Form["person.city"]);
        var surviving = Assert.IsType<Forms.PdfRadioGroup>(read.Form["size"]);
        Assert.Single(surviving.Widgets);
        Assert.Equal(["large"], surviving.Options);
        Assert.Equal(selected == "large" ? "large" : null, surviving.Value);
        Assert.IsType<PdfNull>(read.Objects.Resolve(removedPage));
        Assert.DoesNotContain("PrivateValue", System.Text.Encoding.Latin1.GetString(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Indirect_page_label_trees_can_be_edited_and_their_ranges_follow_removals()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(Fixtures, "pages", "page-tree.pdf"));
        document.RemovePage(0);
        document = Reopen(document, out _);
        Assert.Equal(["i", "A-1", "A-2", "C", "D"], Enumerable.Range(0, 5).Select(document.GetPageLabel));

        document = PdfDocument.Open(Path.Combine(Fixtures, "pages", "page-tree.pdf"));
        document.SetPageLabel(0, PageNumberStyle.UpperRoman);
        document = Reopen(document, out _);
        Assert.Equal(["I", "II", "A-1", "A-2", "C", "D"], Enumerable.Range(0, 6).Select(document.GetPageLabel));
    }

    [Fact]
    public void Removing_the_last_page_of_a_range_drops_its_label_before_appending_a_page()
    {
        PdfDocument document = Five();
        document.SetPageLabel(4, PageNumberStyle.None, "Last");
        document.RemovePage(4);
        document.AddPage();
        Assert.Equal("5", Reopen(document, out _).GetPageLabel(4));
    }

    // Two pages with the annotations given, and a form with object 5 as its field.
    private static PdfDocument TwoPages(string first, string second, params string[] objects) => PdfDocument.Open(OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [5 0 R] >> >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [{first}] >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Annots [{second}] >>",
            .. objects,
        ]));

    [Theory]
    [InlineData("")] // its /P is out of date
    [InlineData("5 0 R")] // both pages list it
    public void Removing_a_page_keeps_a_field_that_shows_on_a_page_that_stays(string first)
    {
        PdfDocument document = TwoPages(first, "5 0 R", "<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /V (Ada) /F 4 /Rect [10 10 99 30] /P 3 0 R >>");
        document.RemovePage(0);

        PdfDocument read = Reopen(document, out _);
        Assert.Equal("Ada", Assert.IsType<Forms.PdfTextField>(Assert.Single(read.Form.Fields)).Value);
        Assert.Single(read.Pages[0].Annotations);
    }

    [Fact]
    public void Removing_a_page_with_a_fields_own_widget_keeps_the_fields_below_it()
    {
        PdfDocument document = TwoPages("6 0 R", "7 0 R",
            "<< /FT /Tx /T (person) /Kids [6 0 R 7 0 R] >>",
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /F 4 /Rect [10 10 99 30] /P 3 0 R >>",
            "<< /Type /Annot /Subtype /Widget /Parent 5 0 R /FT /Tx /T (city) /V (London) /F 4 /Rect [10 10 99 30] /P 4 0 R >>");
        document.RemovePage(0);

        PdfDocument read = Reopen(document, out _);
        Assert.Equal("London", Assert.IsType<Forms.PdfTextField>(read.Form["person.city"]).Value);
        Assert.Single(read.Form.Fields);
    }
}
