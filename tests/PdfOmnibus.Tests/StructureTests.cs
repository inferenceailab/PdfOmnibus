using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Structure;

namespace PdfOmnibus.Tests;

/// <summary>
/// Tagged PDF (ISO 32000-1, 14.6 to 14.8): the structure tree and its elements, marked content with MCIDs tying
/// page content to them, artifacts, the parent tree, and /MarkInfo. poppler reads the Accessible sample's tree in CI.
/// </summary>
public class StructureTests
{
    private static (PdfDocument Document, PdfStructureElement Heading, PdfStructureElement Paragraph) Tagged()
    {
        var document = new PdfDocument { CompressContent = false };
        PdfPage first = document.AddPage(), second = document.AddPage();
        PdfStructureElement heading = document.Structure.Root.Add("H1"), paragraph = document.Structure.Root.Add("P");
        first.Content.BeginTag(heading).BeginText().SetFont(StandardFont.HelveticaBold, 18).MoveTextPosition(72, 750).ShowText("Title").EndText().EndTag();
        first.Content.BeginText().SetFont(StandardFont.Helvetica, 11).MoveTextPosition(72, 720).BeginTag(paragraph).ShowText("Starts here, ").EndTag().EndText();
        first.Content.BeginArtifact().BeginText().SetFont(StandardFont.Helvetica, 9).MoveTextPosition(300, 40).ShowText("1").EndText().EndTag();
        second.Content.BeginTag(paragraph).BeginText().SetFont(StandardFont.Helvetica, 11).MoveTextPosition(72, 750).ShowText("ends here.").EndText().EndTag();
        return (document, heading, paragraph);
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static PdfDictionary Resolve(PdfDocument document, PdfObject? value) => document.Objects.Resolve<PdfDictionary>(value)!;

    private static string Content(PdfDocument document, int page) =>
        Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)document.Pages[page].Dictionary["Contents"]!)).GetDecodedData());

    [Fact]
    public void The_catalog_points_at_the_structure_tree_and_says_the_document_is_tagged()
    {
        PdfDocument document = Reopened(Tagged().Document);
        PdfDictionary root = Resolve(document, document.Catalog["StructTreeRoot"]);

        Assert.Equal("StructTreeRoot", ((PdfName)root["Type"]!).Value);
        Assert.True(((PdfBoolean)Resolve(document, document.Catalog["MarkInfo"])["Marked"]!).Value);
        PdfDictionary top = Resolve(document, ((PdfArray)root["K"]!).Single());
        Assert.Equal("Document", ((PdfName)top["S"]!).Value);
        Assert.Equal(["H1", "P"], ((PdfArray)top["K"]!).Select(k => ((PdfName)Resolve(document, k)["S"]!).Value));
    }

    [Fact]
    public void Tagged_content_is_marked_with_MCIDs_counted_per_page_and_artifacts_are_marked_too()
    {
        PdfDocument document = Tagged().Document;
        using var stream = new MemoryStream();
        document.Save(stream);

        string first = Content(document, 0), second = Content(document, 1);
        Assert.Contains("/H1 <</MCID 0>> BDC\nBT", first, StringComparison.Ordinal);
        Assert.Contains("/P <</MCID 1>> BDC\n", first, StringComparison.Ordinal);
        Assert.Contains("/Artifact BMC\nBT", first, StringComparison.Ordinal);
        Assert.Contains("/P <</MCID 0>> BDC\n", second, StringComparison.Ordinal);
        Assert.Equal(3, first.Split("EMC").Length - 1);
    }

    [Fact]
    public void Elements_own_their_content_and_a_paragraph_continues_on_the_next_page()
    {
        PdfDocument document = Reopened(Tagged().Document);
        PdfDictionary top = Resolve(document, ((PdfArray)Resolve(document, document.Catalog["StructTreeRoot"])["K"]!).Single());
        PdfDictionary heading = Resolve(document, ((PdfArray)top["K"]!)[0]), paragraph = Resolve(document, ((PdfArray)top["K"]!)[1]);

        Assert.Equal([0L], ((PdfArray)heading["K"]!).Select(k => ((PdfInteger)k).Value));
        Assert.Equal(document.Pages[0].Dictionary, Resolve(document, heading["Pg"]));
        var kids = (PdfArray)paragraph["K"]!;
        Assert.Equal(1, ((PdfInteger)kids[0]).Value); // MCID 1 on its own page
        var reference = (PdfDictionary)kids[1]; // and MCID 0 on the next, through a marked-content reference
        Assert.Equal("MCR", ((PdfName)reference["Type"]!).Value);
        Assert.Equal(0, ((PdfInteger)reference["MCID"]!).Value);
        Assert.Equal(document.Pages[1].Dictionary, Resolve(document, reference["Pg"]));
        Assert.Equal(top, Resolve(document, paragraph["P"]));
    }

    [Fact]
    public void The_parent_tree_maps_each_pages_MCIDs_back_to_their_elements()
    {
        PdfDocument document = Reopened(Tagged().Document);
        PdfDictionary root = Resolve(document, document.Catalog["StructTreeRoot"]);
        var nums = (PdfArray)Resolve(document, root["ParentTree"])["Nums"]!;
        PdfDictionary top = Resolve(document, ((PdfArray)root["K"]!).Single());
        PdfObject heading = ((PdfArray)top["K"]!)[0], paragraph = ((PdfArray)top["K"]!)[1];

        Assert.Equal(0, ((PdfInteger)document.Pages[0].Dictionary["StructParents"]!).Value);
        Assert.Equal(1, ((PdfInteger)document.Pages[1].Dictionary["StructParents"]!).Value);
        Assert.Equal(2, ((PdfInteger)root["ParentTreeNextKey"]!).Value);
        Assert.Equal([heading, paragraph], document.Objects.Resolve<PdfArray>(nums[1])!);
        Assert.Equal([paragraph], document.Objects.Resolve<PdfArray>(nums[3])!);
    }

    private sealed class MarkedText : IContentListener
    {
        public List<(string Text, int? Mcid)> Runs { get; } = [];

        public void ShowText(TextEvent text) => Runs.Add((text.Text, Letter.From(text).FirstOrDefault()?.Mcid));
    }

    [Fact]
    public void A_reader_finds_each_text_with_its_MCID()
    {
        PdfDocument document = Reopened(Tagged().Document);
        var marked = new MarkedText();
        document.Pages[0].ReadContent(marked);

        Assert.Equal([("Title", 0), ("Starts here, ", 1), ("1", null)], marked.Runs);
    }

    [Fact]
    public void Elements_carry_alternate_text_language_and_title()
    {
        var document = new PdfDocument();
        PdfStructureElement figure = document.Structure.Root.Add("Figure");
        figure.AlternateText = "A chart of sales";
        figure.Language = "en-GB";
        figure.Title = "Sales";
        figure.ActualText = "Sales chart";

        Assert.Equal(("A chart of sales", "en-GB", "Sales", "Sales chart"), (figure.AlternateText, figure.Language, figure.Title, figure.ActualText));
        Assert.Equal("A chart of sales", ((PdfString)figure.Dictionary["Alt"]!).ToText());
        figure.AlternateText = null;
        Assert.False(figure.Dictionary.ContainsKey("Alt"));
    }

    [Fact]
    public void Saving_again_keeps_one_parent_tree_entry_per_page()
    {
        PdfDocument document = Tagged().Document;
        document.Save(new MemoryStream());
        int count = document.Objects.Count;
        document.Save(new MemoryStream());

        Assert.Equal(count, document.Objects.Count);
    }

    [Fact]
    public void Tags_do_not_nest_and_must_be_closed()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        PdfStructureElement p = document.Structure.Root.Add("P");

        page.Content.BeginTag(p);
        Assert.Throws<InvalidOperationException>(() => page.Content.BeginTag(p));
        Assert.Throws<InvalidOperationException>(() => page.Content.BeginArtifact());
        Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream())); // still open
        page.Content.EndTag();
        Assert.Throws<InvalidOperationException>(() => page.Content.EndTag());

        page.Content.BeginText().BeginTag(p);
        Assert.Throws<InvalidOperationException>(() => page.Content.EndText()); // began in the text object
        page.Content.EndTag().EndText();
        document.Save(new MemoryStream());
    }

    [Fact]
    public void Elements_of_another_document_and_opened_files_are_refused()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        PdfStructureElement foreign = new PdfDocument().Structure.Root.Add("P");

        Assert.Throws<ArgumentException>(() => page.Content.BeginTag(foreign));
        using var stream = new MemoryStream();
        document.Save(stream);
        Assert.Throws<InvalidOperationException>(() => PdfDocument.Open(stream.ToArray()).Structure);
    }
}
