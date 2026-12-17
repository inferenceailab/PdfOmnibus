using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>
/// The guarantees from docs/adr/0001-high-level-classes-wrap-pdf-objects.md:
/// the dictionary is the only copy of the data, and keys PdfOmnibus doesn't know survive a save.
/// </summary>
public class WrapperTests
{
    private static string SaveToText(PdfDocument document) => PdfAssert.SaveAndCheck(document);

    [Fact]
    public void Page_size_is_read_from_the_media_box()
    {
        var page = new PdfDocument().AddPage(PageSize.Letter);
        Assert.Equal("[0 0 612 792]", page.Dictionary["MediaBox"]!.ToString());
        Assert.Equal(612, page.Width);
        Assert.Equal(792, page.Height);
    }

    [Fact]
    public void Changing_the_dictionary_changes_the_property()
    {
        var page = new PdfDocument().AddPage(PageSize.Letter);
        page.Dictionary["MediaBox"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfReal(200.5), new PdfInteger(100));
        page.Dictionary["Rotate"] = new PdfInteger(180);

        Assert.Equal(200.5, page.Width);
        Assert.Equal(100, page.Height);
        Assert.Equal(180, page.Rotation);
    }

    [Theory]
    [InlineData(90, 90)]
    [InlineData(450, 90)]
    [InlineData(-90, 270)]
    public void Rotation_is_written_to_the_dictionary(int value, int stored)
    {
        var page = new PdfDocument().AddPage();
        page.Rotation = value;
        Assert.Equal(stored, page.Rotation);
        Assert.Equal(stored.ToString(), page.Dictionary["Rotate"]!.ToString());
    }

    [Fact]
    public void Rotation_zero_removes_the_entry()
    {
        var page = new PdfDocument().AddPage();
        page.Rotation = 90;
        page.Rotation = 0;
        Assert.False(page.Dictionary.ContainsKey("Rotate"));
    }

    [Fact]
    public void Rotation_must_be_a_multiple_of_90() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PdfDocument().AddPage().Rotation = 45);

    [Fact]
    public void Unknown_keys_are_saved_unchanged()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Dictionary["PieceInfo"] = new PdfDictionary { ["Illustrator"] = PdfBoolean.True };
        document.Info.Dictionary["Department"] = PdfString.FromText("Finance");

        string pdf = SaveToText(document);
        Assert.Contains("/PieceInfo << /Illustrator true >>", pdf);
        Assert.Contains("/Department (Finance)", pdf);
    }

    [Fact]
    public void Set_font_registers_the_font_in_the_page_resources()
    {
        PdfPage page = new PdfDocument().AddPage();
        page.Content.SetFont(StandardFont.Courier, 10).SetFont(StandardFont.Courier, 12);

        var fonts = (PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)["Font"]!;
        Assert.Equal(1, fonts.Count);
        Assert.IsType<PdfReference>(fonts["F1"]);
    }

    [Fact]
    public void New_font_name_skips_names_already_in_use()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        var fonts = new PdfDictionary { ["F1"] = new PdfName("Placeholder") };
        page.Dictionary["Resources"] = new PdfDictionary { ["Font"] = fonts };

        page.Content.SetFont(StandardFont.Helvetica, 12);

        Assert.Equal(new PdfName("Placeholder"), fonts["F1"]);
        Assert.IsType<PdfReference>(fonts["F2"]);
    }

    [Fact]
    public void Saving_twice_writes_the_same_file()
    {
        var document = new PdfDocument();
        document.AddPage().Content.BeginText().SetFont(StandardFont.Helvetica, 12).ShowText("x").EndText();

        Assert.Equal(SaveToText(document), SaveToText(document));
    }

    [Fact]
    public void Document_info_text_round_trips_through_the_dictionary()
    {
        DocumentInfo info = new PdfDocument().Info;
        info.Title = "Café";

        Assert.Equal("Café", info.Title);
        Assert.Equal("<FEFF00430061006600E9>", info.Dictionary["Title"]!.ToString());

        info.Title = null;
        Assert.False(info.Dictionary.ContainsKey("Title"));
    }

    [Fact]
    public void Document_info_date_round_trips_through_the_dictionary()
    {
        DocumentInfo info = new PdfDocument().Info;
        var date = new DateTimeOffset(2026, 11, 29, 14, 30, 5, TimeSpan.FromHours(1));
        info.CreationDate = date;

        Assert.Equal(date, info.CreationDate);
        Assert.Equal("(D:20261129143005+01'00')", info.Dictionary["CreationDate"]!.ToString());
    }

    [Fact]
    public void New_document_sets_producer() =>
        Assert.Equal("PdfOmnibus", new PdfDocument().Info.Producer);
}
