using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus.Tests;

/// <summary>
/// Page labels (ISO 32000-1, 12.4.2, 7.9.7), and how the document opens: page layout, page mode,
/// open action and viewer preferences (7.7.2, 12.2).
/// </summary>
public class DocumentOptionsTests
{
    private static PdfDocument Document(int pages = 4)
    {
        var document = new PdfDocument { CompressContent = false };
        for (int i = 0; i < pages; i++)
        {
            document.AddPage();
        }

        return document;
    }

    private static PdfArray Nums(PdfDocument document) => (PdfArray)((PdfDictionary)document.Catalog["PageLabels"]!)["Nums"]!;

    // ---------------------------------------------------------------- page labels

    [Fact]
    public void Without_labels_pages_count_from_one()
    {
        PdfDocument document = Document();
        Assert.Equal(["1", "2", "3", "4"], Enumerable.Range(0, 4).Select(document.GetPageLabel));
        Assert.Null(document.Catalog["PageLabels"]);
    }

    [Fact]
    public void A_preface_in_roman_numbers_then_the_body_from_one()
    {
        PdfDocument document = Document(6);
        document.SetPageLabel(0, PageNumberStyle.LowerRoman);
        document.SetPageLabel(3, PageNumberStyle.Decimal);

        Assert.Equal(["i", "ii", "iii", "1", "2", "3"], Enumerable.Range(0, 6).Select(document.GetPageLabel));
        Assert.Contains("/PageLabels << /Nums [0 << /Type /PageLabel /S /r >> 3 << /Type /PageLabel /S /D >>] >>", PdfAssert.SaveAndCheck(document));
    }

    [Theory]
    [InlineData(PageNumberStyle.UpperRoman, 1, "MCMXCIV")]   // the range starts at 1994
    [InlineData(PageNumberStyle.LowerRoman, 1, "mcmxciv")]
    [InlineData(PageNumberStyle.Decimal, 1, "1994")]
    [InlineData(PageNumberStyle.None, 1, "Annex ")]
    public void Every_style_formats_its_numbers(PageNumberStyle style, int page, string label)
    {
        PdfDocument document = Document(2);
        document.SetPageLabel(0, style, prefix: style == PageNumberStyle.None ? "Annex " : null, start: 1993);
        Assert.Equal(label, document.GetPageLabel(page));
    }

    [Theory]
    [InlineData(1, "A")]
    [InlineData(26, "Z")]
    [InlineData(27, "AA")]  // after Z the letter doubles, it doesn't count like a spreadsheet column
    [InlineData(53, "AAA")]
    [InlineData(1994, "RRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRRR")] // the 18th letter, 77 times
    public void Letters_double_after_z(int start, string label)
    {
        PdfDocument document = Document(1);
        document.SetPageLabel(0, PageNumberStyle.UpperLetters, start: start);
        Assert.Equal(label, document.GetPageLabel(0));
    }

    [Fact]
    public void Prefixes_and_start_numbers()
    {
        PdfDocument document = Document(3);
        document.SetPageLabel(1, PageNumberStyle.Decimal, prefix: "A-", start: 7);

        Assert.Equal(["1", "A-7", "A-8"], Enumerable.Range(0, 3).Select(document.GetPageLabel)); // page 0 gets a decimal range
        Assert.Equal(4, Nums(document).Count);
        Assert.Equal(0, ((PdfInteger)Nums(document)[0]).Value);
    }

    [Fact]
    public void Ranges_stay_sorted_and_setting_one_again_replaces_it()
    {
        PdfDocument document = Document(6);
        document.SetPageLabel(4, PageNumberStyle.UpperRoman);
        document.SetPageLabel(2, PageNumberStyle.LowerLetters);
        document.SetPageLabel(4, PageNumberStyle.Decimal);

        Assert.Equal([0, 2, 4], Nums(document).Where((_, i) => i % 2 == 0).Select(key => ((PdfInteger)key).Value));
        Assert.Equal(["1", "2", "a", "b", "1", "2"], Enumerable.Range(0, 6).Select(document.GetPageLabel));
    }

    [Fact]
    public void A_start_below_one_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Document().SetPageLabel(0, PageNumberStyle.Decimal, start: 0));

    // ---------------------------------------------------------------- how the document opens

    [Fact]
    public void Layout_and_mode_are_catalog_names()
    {
        PdfDocument document = Document();
        document.PageLayout = PageLayout.TwoColumnLeft;
        document.PageMode = PageMode.UseOutlines;

        Assert.Equal((PageLayout.TwoColumnLeft, PageMode.UseOutlines), (document.PageLayout, document.PageMode));
        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("/PageLayout /TwoColumnLeft", pdf);
        Assert.Contains("/PageMode /UseOutlines", pdf);

        document.PageLayout = null;
        Assert.Null(document.Catalog["PageLayout"]);
    }

    [Fact]
    public void The_document_can_open_at_a_page_or_a_name()
    {
        PdfDocument document = Document();
        document.OpenAction = Destination.Fit(document.Pages[2]);
        Assert.Equal($"[{document.Pages[2].Reference.ObjectNumber} 0 R /Fit]", document.Catalog["OpenAction"]!.ToString());
        Assert.Same(document.Catalog["OpenAction"], document.OpenAction!.Value);

        document.SetNamedDestination("start", Destination.Fit(document.Pages[1]));
        document.OpenAction = Destination.Named("start"); // a name needs a GoTo action
        Assert.Contains("/OpenAction << /S /GoTo /D (start) >>", PdfAssert.SaveAndCheck(document));
        Assert.Equal("start", ((PdfString)document.OpenAction!.Value).ToText());

        Assert.Throws<ArgumentException>(() => document.OpenAction = Destination.Fit(Document().Pages[0]));
    }

    [Fact]
    public void Viewer_preferences_go_in_their_own_dictionary()
    {
        PdfDocument document = Document();
        Assert.Null(document.ViewerPreferences.Dictionary);

        document.ViewerPreferences.DisplayDocTitle = true;
        document.ViewerPreferences.HideToolbar = false;
        document.ViewerPreferences.Direction = TextDirection.RightToLeft;

        Assert.Equal((true, false, TextDirection.RightToLeft),
            (document.ViewerPreferences.DisplayDocTitle, document.ViewerPreferences.HideToolbar, document.ViewerPreferences.Direction));
        Assert.Contains("/ViewerPreferences << /DisplayDocTitle true /HideToolbar false /Direction /R2L >>", PdfAssert.SaveAndCheck(document));

        document.ViewerPreferences.HideToolbar = null;
        Assert.Null(document.ViewerPreferences.HideToolbar);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ViewerPreferences.Direction = TextDirection.Auto);
    }
}
