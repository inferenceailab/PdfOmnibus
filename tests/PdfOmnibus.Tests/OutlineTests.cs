using PdfOmnibus.Content;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Bookmarks: the outline tree's links, counts, open state and titles (ISO 32000-1, 12.3.3).</summary>
public class OutlineTests
{
    private static PdfDocument Document()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage();
        document.AddPage();
        return document;
    }

    private static PdfDictionary Root(PdfDocument document) =>
        (PdfDictionary)document.Objects.Resolve((PdfReference)document.Catalog["Outlines"]!);

    private static long Count(PdfDictionary dictionary) => ((PdfInteger)dictionary["Count"]!).Value;

    [Fact]
    public void A_document_without_bookmarks_has_no_outline()
    {
        PdfDocument document = Document();
        Assert.Empty(document.Outline.Items);
        Assert.Null(document.Catalog["Outlines"]);
    }

    [Fact]
    public void Items_are_linked_both_ways()
    {
        PdfDocument document = Document();
        PdfPage page = document.Pages[0];
        OutlineItem a = document.Outline.Add("A", Destination.Fit(page));
        OutlineItem b = document.Outline.Add("B", Destination.Fit(page));
        OutlineItem c = document.Outline.Add("C", Destination.Fit(page));
        PdfDictionary root = Root(document);

        Assert.Equal(a.Reference, root["First"]);
        Assert.Equal(c.Reference, root["Last"]);
        Assert.Equal((null, b.Reference), (a.Dictionary["Prev"], a.Dictionary["Next"]));
        Assert.Equal((a.Reference, c.Reference), (b.Dictionary["Prev"], b.Dictionary["Next"]));
        Assert.Equal((b.Reference, null), (c.Dictionary["Prev"], c.Dictionary["Next"]));
        Assert.All(new[] { a, b, c }, item => Assert.Equal(document.Catalog["Outlines"], item.Dictionary["Parent"]));
        Assert.Equal(["A", "B", "C"], document.Outline.Items.Select(item => item.Title));
    }

    [Fact]
    public void Counts_follow_the_open_and_closed_items()
    {
        PdfDocument document = Document();
        PdfPage page = document.Pages[0];
        OutlineItem chapter1 = document.Outline.Add("1", Destination.Fit(page));
        OutlineItem chapter2 = document.Outline.Add("2", Destination.Fit(page));
        OutlineItem section = chapter1.Add("1.1", Destination.Fit(page));
        chapter1.Add("1.2", Destination.Fit(page));
        section.Add("1.1.1", Destination.Fit(page));

        // All open: 2 chapters + 2 sections + 1 subsection visible.
        Assert.Equal(5, Count(Root(document)));
        Assert.Equal(3, Count(chapter1.Dictionary)); // 1.1, 1.1.1, 1.2
        Assert.Equal(1, Count(section.Dictionary));
        Assert.Null(chapter2.Dictionary["Count"]);    // no children, no count

        section.IsOpen = false;
        Assert.Equal((-1, 2, 4), (Count(section.Dictionary), Count(chapter1.Dictionary), Count(Root(document))));

        chapter1.IsOpen = false;
        Assert.Equal((-2, 2), (Count(chapter1.Dictionary), Count(Root(document)))); // closed: minus what would show if opened

        chapter1.IsOpen = true;
        Assert.Equal((2, 4), (Count(chapter1.Dictionary), Count(Root(document))));
    }

    [Fact]
    public void Only_an_item_with_children_can_be_closed()
    {
        PdfDocument document = Document();
        OutlineItem leaf = document.Outline.Add("A", Destination.Fit(document.Pages[0]));
        Assert.Throws<InvalidOperationException>(() => leaf.IsOpen = false);
    }

    [Fact]
    public void Titles_are_text_strings_in_any_language()
    {
        PdfDocument document = Document();
        OutlineItem item = document.Outline.Add("\x0395\x03B9\x03C3\x03B1\x03B3\x03C9\x03B3\x03AE", Destination.Fit(document.Pages[0])); // Εισαγωγή

        Assert.Equal("\x0395\x03B9\x03C3\x03B1\x03B3\x03C9\x03B3\x03AE", item.Title);
        Assert.Contains("/Title <FEFF039503B903C303B103B303C903B303AE>", PdfAssert.SaveAndCheck(document)); // UTF-16BE with a byte order mark
    }

    [Fact]
    public void Titles_can_be_bold_italic_and_colored()
    {
        PdfDocument document = Document();
        OutlineItem item = document.Outline.Add("Important", Destination.Fit(document.Pages[0]));
        item.IsBold = true;
        item.IsItalic = true;
        item.Color = Color.Rgb(1, 0, 0);

        Assert.Equal((3L, "[1 0 0]"), (((PdfInteger)item.Dictionary["F"]!).Value, item.Dictionary["C"]!.ToString()));
        item.IsItalic = false;
        item.Color = null;
        Assert.Equal((2L, null), (((PdfInteger)item.Dictionary["F"]!).Value, item.Dictionary["C"]));
        Assert.Throws<ArgumentException>(() => item.Color = Color.Gray(0.5));
    }

    [Fact]
    public void Bookmarks_go_to_destinations()
    {
        PdfDocument document = Document();
        document.SetNamedDestination("end", Destination.Fit(document.Pages[1]));
        document.Outline.Add("Start", Destination.At(document.Pages[0], top: 800));
        document.Outline.Add("End", Destination.Named("end"));

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains($"/Dest [{document.Pages[0].Reference.ObjectNumber} 0 R /XYZ null 800 null]", pdf);
        Assert.Contains("/Dest (end)", pdf);
        Assert.Throws<ArgumentException>(() => document.Outline.Add("Other", Destination.Fit(Document().Pages[0])));
    }
}
