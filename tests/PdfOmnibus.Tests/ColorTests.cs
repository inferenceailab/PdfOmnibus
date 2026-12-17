using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>Device colors and the g G rg RG k K operators (ISO 32000-1, 8.6.4, 8.6.8).</summary>
public class ColorTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    // ---------------------------------------------------------------- one test per operator

    [Fact]
    public void Gray_writes_g_and_G() =>
        Assert.Equal("0.5 g\n0 G\n", Text(NewContent().SetFillColor(Color.Gray(0.5)).SetStrokeColor(Color.Black)));

    [Fact]
    public void Rgb_writes_rg_and_RG() =>
        Assert.Equal("1 0 0 rg\n0 0.5 1 RG\n",
            Text(NewContent().SetFillColor(Color.Rgb(1, 0, 0)).SetStrokeColor(Color.Rgb(0, 0.5, 1))));

    [Fact]
    public void Cmyk_writes_k_and_K() =>
        Assert.Equal("0 1 1 0 k\n0.1 0.2 0.3 0.4 K\n",
            Text(NewContent().SetFillColor(Color.Cmyk(0, 1, 1, 0)).SetStrokeColor(Color.Cmyk(0.1, 0.2, 0.3, 0.4))));

    // ---------------------------------------------------------------- the Color type

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Components_outside_0_to_1_throw(double bad)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Color.Gray(bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => Color.Rgb(0, bad, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Color.Cmyk(0, 0, 0, bad));
    }

    [Fact]
    public void Range_error_names_the_component()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => Color.Rgb(0, 2, 0));
        Assert.Equal("green", error.ParamName);
    }

    [Fact]
    public void Hex_codes_become_rgb()
    {
        Assert.Equal(Color.Rgb(1, 128 / 255.0, 0), Color.FromHex("#FF8000"));
        Assert.Equal(Color.Rgb(0, 0, 1), Color.FromHex("0000ff"));
    }

    [Theory]
    [InlineData("#FF80")]
    [InlineData("#GG8000")]
    [InlineData("")]
    public void Invalid_hex_codes_throw(string hex) =>
        Assert.Throws<ArgumentException>(() => Color.FromHex(hex));

    [Fact]
    public void Default_color_is_black()
    {
        Assert.Equal(Color.Black, default);
        Assert.Equal([0.0], default(Color).Components);
    }

    [Fact]
    public void Components_follow_the_operator_order() =>
        Assert.Equal([0.1, 0.2, 0.3, 0.4], Color.Cmyk(0.1, 0.2, 0.3, 0.4).Components);

    // ---------------------------------------------------------------- where colors are allowed

    [Fact]
    public void Colors_are_allowed_in_text_objects() =>
        Assert.Equal("BT\n1 0 0 rg\nET\n", Text(NewContent().BeginText().SetFillColor(Color.Rgb(1, 0, 0)).EndText()));

    [Fact]
    public void Colors_are_not_allowed_inside_a_path()
    {
        Assert.Throws<InvalidOperationException>(() => NewContent().MoveTo(0, 0).SetFillColor(Color.Black));
        Assert.Throws<InvalidOperationException>(() => NewContent().MoveTo(0, 0).SetStrokeColor(Color.Black));
    }

    [Fact]
    public void Colored_shapes_and_text_save_as_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content
            .SetFillColor(Color.Cmyk(0, 0.2, 1, 0)).SetStrokeColor(Color.FromHex("#003366"))
            .Rectangle(50, 50, 100, 50).FillAndStroke()
            .BeginText().SetFillColor(Color.Gray(0.25)).SetFont(StandardFont.Helvetica, 12).ShowText("Gray").EndText();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("0 0.2 1 0 k\n0 0.2 0.4 RG\n50 50 100 50 re\nB\n", pdf);
    }
}
