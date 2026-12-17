using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Tests;

/// <summary>Opacity through ExtGState resources and the gs operator (ISO 32000-1, 8.4.5, 11.6.4.4).</summary>
public class OpacityTests
{
    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    private static PdfDictionary Category(PdfPage page, string name) =>
        (PdfDictionary)((PdfDictionary)page.Dictionary["Resources"]!)[name]!;

    private static int Count(string pdf, string text) => pdf.Split(text).Length - 1;

    // ---------------------------------------------------------------- the operator and the resource

    [Fact]
    public void Opacity_writes_gs_with_a_resource_name()
    {
        PdfPage page = new PdfDocument().AddPage();
        page.Content.SetOpacity(0.5);

        Assert.Equal("/GS1 gs\n", Text(page.Content));
        Assert.IsType<PdfReference>(Category(page, "ExtGState")["GS1"]);
    }

    [Theory]
    [InlineData("both", "/CA 0.5 /ca 0.5")]
    [InlineData("fill", "<< /Type /ExtGState /ca 0.5 >>")]
    [InlineData("stroke", "<< /Type /ExtGState /CA 0.5 >>")]
    public void Each_method_sets_its_own_keys(string which, string expected)
    {
        var document = new PdfDocument();
        ContentBuilder content = document.AddPage().Content;
        _ = which switch
        {
            "both" => content.SetOpacity(0.5),
            "fill" => content.SetFillOpacity(0.5),
            _ => content.SetStrokeOpacity(0.5),
        };

        Assert.Contains(expected, PdfAssert.SaveAndCheck(document));
    }

    // ---------------------------------------------------------------- reuse

    [Fact]
    public void Same_opacity_on_one_page_reuses_one_name_and_one_object()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        page.Content.SetOpacity(0.5).SetOpacity(1).SetOpacity(0.5);

        Assert.Equal("/GS1 gs\n/GS2 gs\n/GS1 gs\n", Text(page.Content));
        Assert.Equal(2, Category(page, "ExtGState").Count);
        Assert.Equal(2, Count(PdfAssert.SaveAndCheck(document), "/Type /ExtGState"));
    }

    [Fact]
    public void Same_opacity_on_two_pages_shares_one_object()
    {
        var document = new PdfDocument();
        PdfPage first = document.AddPage();
        PdfPage second = document.AddPage();
        first.Content.SetFillOpacity(0.3);
        second.Content.SetFillOpacity(0.3);

        Assert.Equal(Category(first, "ExtGState")["GS1"], Category(second, "ExtGState")["GS1"]);
        Assert.Equal(1, Count(PdfAssert.SaveAndCheck(document), "/Type /ExtGState"));
    }

    [Fact]
    public void Fill_only_and_both_are_different_objects()
    {
        PdfPage page = new PdfDocument().AddPage();
        page.Content.SetFillOpacity(0.5).SetOpacity(0.5);

        Assert.Equal("/GS1 gs\n/GS2 gs\n", Text(page.Content));
    }

    [Fact]
    public void Values_that_print_the_same_share_one_object() =>
        Assert.Equal("/GS1 gs\n/GS1 gs\n", Text(new PdfDocument().AddPage().Content.SetOpacity(0.5).SetOpacity(0.5000000001)));

    // ---------------------------------------------------------------- one resource helper for every category

    [Fact]
    public void Fonts_and_graphics_states_are_numbered_per_category()
    {
        PdfPage page = new PdfDocument().AddPage();
        page.Content.SetFont(StandardFont.Helvetica, 12).SetOpacity(0.5).SetFont(StandardFont.Courier, 12);

        Assert.Equal("/F1 12 Tf\n/GS1 gs\n/F2 12 Tf\n", Text(page.Content));
        Assert.Equal(2, Category(page, "Font").Count);
        Assert.Equal(1, Category(page, "ExtGState").Count);
    }

    [Fact]
    public void New_names_skip_names_already_in_use()
    {
        PdfPage page = new PdfDocument().AddPage();
        var states = new PdfDictionary { ["GS1"] = new PdfName("Placeholder") };
        page.Dictionary["Resources"] = new PdfDictionary { ["ExtGState"] = states };

        page.Content.SetOpacity(0.5);

        Assert.Equal("/GS2 gs\n", Text(page.Content));
    }

    // ---------------------------------------------------------------- errors and levels

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    public void Opacity_outside_0_to_1_throws(double bad)
    {
        ContentBuilder content = new PdfDocument().AddPage().Content;
        Assert.Throws<ArgumentOutOfRangeException>(() => content.SetOpacity(bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => content.SetFillOpacity(bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => content.SetStrokeOpacity(bad));
    }

    [Fact]
    public void Opacity_is_allowed_in_text_objects_but_not_in_a_path()
    {
        Assert.Equal("BT\n/GS1 gs\nET\n", Text(new PdfDocument().AddPage().Content.BeginText().SetFillOpacity(0.5).EndText()));
        Assert.Throws<InvalidOperationException>(() => new PdfDocument().AddPage().Content.MoveTo(0, 0).SetOpacity(0.5));
    }

    [Fact]
    public void Transparent_shapes_save_as_a_valid_file()
    {
        var document = new PdfDocument();
        document.AddPage().Content
            .SaveState().SetFillOpacity(0.5)
            .SetFillColor(Color.Rgb(1, 0, 0)).Circle(100, 100, 50).Fill()
            .SetFillColor(Color.Rgb(0, 0, 1)).Circle(150, 100, 50).Fill()
            .RestoreState();

        Assert.Contains("/Resources << /ExtGState << /GS1 ", PdfAssert.SaveAndCheck(document));
    }
}
