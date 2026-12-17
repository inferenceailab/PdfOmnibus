using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;
using PdfOmnibus.Structure;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Saving as PDF/UA-1 (ISO 14289-1): what PdfOmnibus checks and writes (title shown, language, XMP identification,
/// embedded fonts, tagged and described links, tab order), structure attributes, and the spaces of wrapped lines in
/// tagged text. veraPDF validates the Accessible sample as PDF/UA-1 in CI.
/// </summary>
public class PdfUATests
{
    private static readonly string Liberation = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "liberation");

    private static PdfDocument Document(bool withLink = true)
    {
        var document = new PdfDocument
        {
            PdfUA = PdfUAConformance.PdfUA1,
            Language = "en-GB",
            CompressContent = false,
            FontResolver = new FontRegistry().AddFile("Helvetica", FontStyle.Regular, Path.Combine(Liberation, "LiberationSans-Regular.ttf")),
        };
        document.Info.Title = "Accessible";
        PdfPage page = document.AddPage();
        PdfStructureElement paragraph = document.Structure.Root.Add("P");
        page.Content.BeginTag(paragraph).BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Read more").EndText().EndTag();
        if (withLink)
        {
            PdfStructureElement element = paragraph.Add("Link");
            LinkAnnotation link = page.AddLink(72, 698, 60, 14, "https://example.org/");
            link.Description = "Opens example.org";
            element.AddAnnotation(link);
        }

        return document;
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    [Fact]
    public void The_document_says_what_PDF_UA_needs_said()
    {
        PdfDocument document = Reopened(Document());
        string xmp = Encoding.UTF8.GetString(((PdfStream)document.Objects.Resolve((PdfReference)document.Catalog["Metadata"]!)).Data);

        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp, StringComparison.Ordinal);
        Assert.Equal("en-GB", document.Language);
        Assert.True(document.ViewerPreferences.DisplayDocTitle);
        Assert.False(document.Catalog.ContainsKey("OutputIntents")); // that is PDF/A's
        PdfDictionary font = (PdfDictionary)document.Objects.Resolve((PdfReference)((PdfDictionary)document.Objects.Resolve<PdfDictionary>(document.Pages[0].Dictionary["Resources"])!["Font"]!).Single().Value);
        Assert.True(font.ContainsKey("FontDescriptor")); // embedded (7.21.4.1)
    }

    [Fact]
    public void A_link_is_part_of_its_element_and_the_parent_tree_finds_the_element_from_it()
    {
        PdfDocument document = Reopened(Document());
        var annotation = (PdfDictionary)document.Objects.Resolve((PdfReference)((PdfArray)document.Pages[0].Dictionary["Annots"]!).Single());
        PdfDictionary root = document.Objects.Resolve<PdfDictionary>(document.Catalog["StructTreeRoot"])!;
        var nums = (PdfArray)document.Objects.Resolve<PdfDictionary>(root["ParentTree"])!["Nums"]!;
        long key = ((PdfInteger)annotation["StructParent"]!).Value;
        PdfDictionary link = document.Objects.Resolve<PdfDictionary>(nums[(nums.Select((n, i) => (n, i)).Single(e => e.i % 2 == 0 && ((PdfInteger)e.n).Value == key).i) + 1])!;

        Assert.Equal("Link", ((PdfName)link["S"]!).Value);
        var reference = (PdfDictionary)((PdfArray)link["K"]!).Single();
        Assert.Equal("OBJR", ((PdfName)reference["Type"]!).Value);
        Assert.Same(annotation, document.Objects.Resolve<PdfDictionary>(reference["Obj"]));
        Assert.Equal("Opens example.org", ((PdfString)annotation["Contents"]!).ToText());
        Assert.Equal("S", ((PdfName)document.Pages[0].Dictionary["Tabs"]!).Value); // tab order by structure (7.18.3)
    }

    [Theory]
    [InlineData("structure")]
    [InlineData("title")]
    [InlineData("language")]
    public void Without_a_structure_title_or_language_it_is_refused(string missing)
    {
        PdfDocument document = missing == "structure"
            ? new PdfDocument { PdfUA = PdfUAConformance.PdfUA1, Language = "en" }
            : Document(withLink: false);
        document.Info.Title = missing == "title" ? null : "Title";
        if (missing == "language")
        {
            document.Language = null;
        }

        if (missing == "structure")
        {
            document.AddPage();
        }

        Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream()));
    }

    [Fact]
    public void An_untagged_or_undescribed_link_is_refused()
    {
        PdfDocument untagged = Document(withLink: false);
        untagged.Pages[0].AddLink(72, 600, 50, 12, "https://example.org/").Description = "Opens example.org";
        Assert.Contains("isn't", Assert.Throws<InvalidOperationException>(() => untagged.Save(new MemoryStream())).Message, StringComparison.Ordinal);

        PdfDocument undescribed = Document(withLink: false);
        PdfPage page = undescribed.Pages[0];
        undescribed.Structure.Root.Add("Link").AddAnnotation(page.AddLink(72, 600, 50, 12, "https://example.org/"));
        Assert.Contains("described", Assert.Throws<InvalidOperationException>(() => undescribed.Save(new MemoryStream())).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_link_of_another_document_is_refused()
    {
        PdfDocument document = Document(withLink: false), other = Document(withLink: false);
        LinkAnnotation link = other.Pages[0].AddLink(0, 0, 10, 10, "https://example.org/");

        Assert.Throws<ArgumentException>(() => document.Structure.Root.Add("Link").AddAnnotation(link));
    }

    [Fact]
    public void Attributes_are_kept_per_owner()
    {
        var document = new PdfDocument();
        PdfStructureElement header = document.Structure.Root.Add("TH");

        header.SetAttribute("Table", "Scope", new PdfName("Column"));
        header.SetAttribute("Layout", "TextAlign", new PdfName("Center"));
        header.SetAttribute("Table", "Scope", new PdfName("Row"));

        var attributes = (PdfArray)header.Dictionary["A"]!;
        Assert.Equal(2, attributes.Count);
        Assert.Equal("Row", ((PdfName)((PdfDictionary)attributes[0])["Scope"]!).Value);
        header.SetAttribute("Table", "Scope", null);
        Assert.False(((PdfDictionary)attributes[0]).ContainsKey("Scope"));
    }

    [Fact]
    public void Tagged_wrapped_text_keeps_the_spaces_its_lines_broke_at_and_untagged_text_is_as_before()
    {
        static string Drawn(bool tagged)
        {
            var document = new PdfDocument { CompressContent = false };
            PdfPage page = document.AddPage();
            TextBlock block = TextBlock.Create("one two three four five six seven eight", new TextStyle(StandardFont.Helvetica, 12), 60);
            if (tagged)
            {
                page.Content.BeginTag(document.Structure.Root.Add("P")).DrawText(block, 72, 700).EndTag();
            }
            else
            {
                page.Content.DrawText(block, 72, 700);
            }

            document.Save(new MemoryStream());
            return Encoding.Latin1.GetString(((PdfStream)document.Objects.Resolve((PdfReference)page.Dictionary["Contents"]!)).Data);
        }

        string tagged = Drawn(tagged: true), untagged = Drawn(tagged: false);
        int lines = untagged.Split(" Tm").Length - 1;

        Assert.True(lines > 2);
        Assert.Equal(0, untagged.Split("( ) Tj").Length - 1);
        Assert.Equal(lines - 1, tagged.Split("( ) Tj").Length - 1); // every line but the last
    }
}
