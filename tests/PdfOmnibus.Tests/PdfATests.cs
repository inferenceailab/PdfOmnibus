using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Objects;
using PdfOmnibus.Security;

namespace PdfOmnibus.Tests;

/// <summary>
/// Saving as PDF/A-2b (ISO 19005-2): the standard fonts embedded from the font resolver as simple TrueType fonts with
/// widths from their own programs, the sRGB output intent, the PDF/A identification in XMP, and what PDF/A forbids
/// refused. veraPDF validates the Document sample's PDF/A copy in CI.
/// </summary>
public class PdfATests
{
    private static readonly string Liberation = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "liberation");

    private static FontRegistry Fonts() => new FontRegistry()
        .AddFile("Helvetica", FontStyle.Regular, Path.Combine(Liberation, "LiberationSans-Regular.ttf"))
        .AddFile("Helvetica", FontStyle.Bold, Path.Combine(Liberation, "LiberationSans-Bold.ttf"))
        .AddFile("Times", FontStyle.Regular, Path.Combine(Liberation, "LiberationSerif-Regular.ttf"));

    private static PdfDocument Document(StandardFont font = StandardFont.Helvetica)
    {
        var document = new PdfDocument { PdfA = PdfAConformance.PdfA2b, FontResolver = Fonts() };
        document.Info.Title = "Archived";
        document.AddPage().Content.BeginText().SetFont(font, 12).MoveTextPosition(72, 700).ShowText("Archived: Café € 5").EndText();
        return document;
    }

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static PdfDictionary PageFont(PdfDocument document) =>
        (PdfDictionary)document.Objects.Resolve((PdfReference)((PdfDictionary)document.Objects.Resolve<PdfDictionary>(document.Pages[0].Dictionary["Resources"])!["Font"]!).Single().Value);

    [Fact]
    public void A_standard_font_becomes_an_embedded_TrueType_font_with_its_widths()
    {
        PdfDocument document = Reopened(Document());
        PdfDictionary font = PageFont(document);
        var descriptor = document.Objects.Resolve<PdfDictionary>(font["FontDescriptor"])!;
        byte[] program = ((PdfStream)document.Objects.Resolve((PdfReference)descriptor["FontFile2"]!)).GetDecodedData();
        TrueTypeFont embedded = TrueTypeFont.Parse(program);

        Assert.Equal("TrueType", ((PdfName)font["Subtype"]!).Value);
        Assert.Equal("WinAnsiEncoding", ((PdfName)font["Encoding"]!).Value);
        Assert.Matches("^[A-Z]{6}\\+LiberationSans$", ((PdfName)font["BaseFont"]!).Value);
        Assert.Equal(32, ((PdfInteger)descriptor["Flags"]!).Value & 32); // nonsymbolic
        var widths = (PdfArray)font["Widths"]!;
        foreach (char c in "Aa €é")
        {
            Assert.True(WinAnsiEncoding.TryEncode(c, out byte code));
            double expected = Math.Round(embedded.GetAdvanceWidth(embedded.GetGlyphId(c)) * 1000.0 / embedded.UnitsPerEm);
            Assert.Equal(expected, ((PdfNumber)widths[code - 32]).ToDouble()); // the program's own width (6.2.11.5)
        }
    }

    [Fact]
    public void The_text_reads_as_before()
    {
        Assert.Equal("Archived: Café € 5", Reopened(Document()).Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void The_catalog_gets_the_sRGB_output_intent()
    {
        PdfDocument document = Reopened(Document());
        var intent = (PdfDictionary)document.Objects.Resolve((PdfReference)((PdfArray)document.Catalog["OutputIntents"]!).Single());
        var profile = (PdfStream)document.Objects.Resolve((PdfReference)intent["DestOutputProfile"]!);
        byte[] icc = profile.GetDecodedData();

        Assert.Equal("GTS_PDFA1", ((PdfName)intent["S"]!).Value);
        Assert.Equal("sRGB IEC61966-2.1", ((PdfString)intent["OutputConditionIdentifier"]!).ToText());
        Assert.Equal(3, ((PdfInteger)profile.Dictionary["N"]!).Value);
        Assert.Equal("acsp", Encoding.ASCII.GetString(icc, 36, 4)); // an ICC profile
        Assert.Equal("RGB ", Encoding.ASCII.GetString(icc, 16, 4));
    }

    [Fact]
    public void The_XMP_metadata_names_the_level()
    {
        PdfDocument document = Reopened(Document());
        string xmp = Encoding.UTF8.GetString(((PdfStream)document.Objects.Resolve((PdfReference)document.Catalog["Metadata"]!)).Data);

        Assert.Contains("<pdfaid:part>2</pdfaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", xmp, StringComparison.Ordinal);
        Assert.False(((PdfStream)document.Objects.Resolve((PdfReference)document.Catalog["Metadata"]!)).Dictionary.ContainsKey("Filter"));
    }

    [Fact]
    public void Saving_again_embeds_nothing_twice()
    {
        PdfDocument document = Document();
        using var first = new MemoryStream();
        document.Save(first);
        int count = document.Objects.Count;
        using var second = new MemoryStream();
        document.Save(second);

        Assert.Equal(count, document.Objects.Count);
    }

    [Fact]
    public void Links_are_printed_as_PDF_A_requires_of_annotations()
    {
        PdfDocument document = Document();
        document.Pages[0].AddLink(72, 700, 100, 12, "https://example.org/");

        var link = (PdfDictionary)document.Objects.Resolve((PdfReference)((PdfArray)document.Pages[0].Dictionary["Annots"]!).Single());

        Assert.Equal(4, ((PdfInteger)link["F"]!).Value);
    }

    [Fact]
    public void A_standard_font_without_a_replacement_is_refused_naming_one()
    {
        PdfDocument document = Document(StandardFont.Courier);

        var e = Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream()));

        Assert.Contains("Courier", e.Message, StringComparison.Ordinal);
        Assert.Contains("Liberation Mono", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Symbol_and_ZapfDingbats_can_not_be_PDF_A()
    {
        var document = new PdfDocument { PdfA = PdfAConformance.PdfA2b, FontResolver = Fonts() };
        document.AddPage().Content.BeginText().SetFont(StandardFont.ZapfDingbats, 12).ShowText("✓").EndText();

        Assert.Throws<NotSupportedException>(() => document.Save(new MemoryStream()));
    }

    [Fact]
    public void A_replacement_without_every_WinAnsi_character_is_refused()
    {
        var document = Document();
        document.FontResolver = new FontRegistry().AddFile("Helvetica", FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "PdfLibTest-Regular.ttf"));

        var e = Assert.Throws<InvalidOperationException>(() => document.Save(new MemoryStream()));

        Assert.Contains("no glyph", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Encryption_and_opened_files_are_refused()
    {
        PdfDocument encrypted = Document();
        encrypted.Encryption = new PdfEncryption("", "owner");
        Assert.Throws<InvalidOperationException>(() => encrypted.Save(new MemoryStream()));

        using var stream = new MemoryStream();
        new PdfDocument { CompressContent = false }.AddPage().Document.Save(stream);
        PdfDocument opened = PdfDocument.Open(stream.ToArray());
        opened.PdfA = PdfAConformance.PdfA2b;
        Assert.Throws<InvalidOperationException>(() => opened.Save(new MemoryStream()));
    }

    [Fact]
    public void A_replacement_font_maps_each_code_to_its_character_for_PDF_A_2u()
    {
        PdfDocument document = Document();
        document.PdfA = PdfAConformance.PdfA2u;
        PdfDocument reopened = Reopened(document);
        PdfDictionary font = PageFont(reopened);
        string cmap = Encoding.ASCII.GetString(((PdfStream)reopened.Objects.Resolve((PdfReference)font["ToUnicode"]!)).GetDecodedData());
        Reading.CMap parsed = Reading.CMap.Parse(Encoding.ASCII.GetBytes(cmap));

        Assert.Contains("<00> <FF>", cmap, StringComparison.Ordinal); // one-byte codes
        Assert.Equal("A", parsed.Text(0x41, 1));
        Assert.Equal("€", parsed.Text(0x80, 1));
        Assert.Equal("é", parsed.Text(0xE9, 1));
        string xmp = Encoding.UTF8.GetString(((PdfStream)reopened.Objects.Resolve((PdfReference)reopened.Catalog["Metadata"]!)).Data);
        Assert.Contains("<pdfaid:conformance>U</pdfaid:conformance>", xmp, StringComparison.Ordinal);
    }

    [Fact]
    public void PDF_A_2a_needs_tagged_content_and_a_language()
    {
        PdfDocument untagged = Document();
        untagged.PdfA = PdfAConformance.PdfA2a;
        Assert.Throws<InvalidOperationException>(() => untagged.Save(new MemoryStream()));

        var tagged = new PdfDocument { PdfA = PdfAConformance.PdfA2a, FontResolver = Fonts(), Language = "en" };
        PdfPage page = tagged.AddPage();
        page.Content.BeginTag(tagged.Structure.Root.Add("P")).BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Tagged").EndText().EndTag();
        string xmp = Encoding.UTF8.GetString(((PdfStream)Reopened(tagged).Objects.Resolve((PdfReference)Reopened(tagged).Catalog["Metadata"]!)).Data);
        Assert.Contains("<pdfaid:conformance>A</pdfaid:conformance>", xmp, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_both_PDF_A_and_PDF_UA_describes_the_PDF_UA_schema_as_PDF_A_requires()
    {
        var document = new PdfDocument { PdfA = PdfAConformance.PdfA2a, PdfUA = PdfUAConformance.PdfUA1, FontResolver = Fonts(), Language = "en" };
        document.Info.Title = "Both";
        PdfPage page = document.AddPage();
        page.Content.BeginTag(document.Structure.Root.Add("P")).BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 700).ShowText("Both").EndText().EndTag();
        PdfDocument reopened = Reopened(document);
        string xmp = Encoding.UTF8.GetString(((PdfStream)reopened.Objects.Resolve((PdfReference)reopened.Catalog["Metadata"]!)).Data);

        Assert.Contains("<pdfuaid:part>1</pdfuaid:part>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaSchema:namespaceURI>http://www.aiim.org/pdfua/ns/id/</pdfaSchema:namespaceURI>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaProperty:name>part</pdfaProperty:name>", xmp, StringComparison.Ordinal);
        Assert.Contains("<pdfaProperty:valueType>Integer</pdfaProperty:valueType>", xmp, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_PDF_A_the_standard_fonts_stay_unembedded()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("Plain").EndText();

        PdfDictionary font = PageFont(Reopened(document));

        Assert.Equal("Type1", ((PdfName)font["Subtype"]!).Value);
        Assert.False(font.ContainsKey("FontDescriptor"));
    }

    [Fact]
    public void Imported_page_fonts_are_embedded_before_declaring_pdfa()
    {
        var source = new PdfDocument();
        source.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 500).ShowText("Imported").EndText();
        var archive = new PdfDocument { PdfA = PdfAConformance.PdfA2b };
        archive.ImportPage(source.Pages[0]);
        Assert.Throws<InvalidOperationException>(() => archive.Save(new MemoryStream()));

        archive.FontResolver = Fonts();
        PdfDocument read = Reopened(archive);
        var descriptor = read.Objects.Resolve<PdfDictionary>(PageFont(read)["FontDescriptor"])!;
        Assert.NotNull(read.Objects.Resolve<PdfStream>(descriptor["FontFile2"]));
        Assert.Equal("Imported", read.Pages[0].ExtractText().Trim());
        Assert.Null(PageFont(source)["FontDescriptor"]);
    }

    [Fact]
    public void An_imported_font_with_a_custom_encoding_is_not_silently_reencoded()
    {
        var source = new PdfDocument();
        source.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("Sample").EndText();
        PageFont(source)["Encoding"] = new PdfName("MacRomanEncoding");
        var archive = new PdfDocument { PdfA = PdfAConformance.PdfA2b, FontResolver = Fonts() };
        var form = archive.ImportPageAsForm(source.Pages[0]);
        archive.AddPage().Content.DrawPage(form, 0, 0, form.Width, form.Height);

        using var output = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => archive.Save(output));
        Assert.Equal(0, output.Length);
    }

    // A page that lists an unembedded font, as files do whose pages share resources.
    private static PdfDocument ListsArial(string content, string more = "") => PdfDocument.Open(OpenTests.Pdf(
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> /XObject << /Fm 6 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /TrueType /BaseFont /Arial /Encoding /WinAnsiEncoding >>",
            $"<< /Type /XObject /Subtype /Form /BBox [0 0 99 99] {more} /Length 27 >>\nstream\nBT /F1 9 Tf (Inside) Tj ET \nendstream",
        ]));

    [Fact]
    public void A_font_an_imported_page_lists_and_never_uses_does_not_stop_PdfA()
    {
        var archive = new PdfDocument { PdfA = PdfAConformance.PdfA2b };
        archive.ImportPage(ListsArial("0 0 20 20 re f").Pages[0]);
        Assert.Single(Reopened(archive).Pages);
    }

    [Theory]
    [InlineData("BT /F1 12 Tf 20 200 Td (Shown) Tj ET", "")]
    [InlineData("/Fm Do", "")] // a form that draws with the page's resources
    [InlineData("/Fm Do", "/Resources << /Font << /F1 5 0 R >> >>")]
    [InlineData("0 0 20 20 re f BT /F1 12 Tf [(Sho", "")] // can't be read to the end
    public void A_font_that_is_used_still_must_be_embedded(string content, string formKeys)
    {
        var archive = new PdfDocument { PdfA = PdfAConformance.PdfA2b };
        archive.ImportPage(ListsArial(content, formKeys).Pages[0]);
        Assert.Throws<InvalidOperationException>(() => archive.Save(new MemoryStream()));
    }
}
