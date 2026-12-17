using System.Text;
using PdfOmnibus.Content;

namespace PdfOmnibus.Tests;

/// <summary>Line width, cap, join, miter limit and dash: w J j M d (ISO 32000-1, 8.4.3).</summary>
public class LineStyleTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    // ---------------------------------------------------------------- w

    [Theory]
    [InlineData(2.5, "2.5 w\n")]
    [InlineData(0, "0 w\n")]
    public void Line_width_writes_w(double width, string expected) =>
        Assert.Equal(expected, Text(NewContent().SetLineWidth(width)));

    [Fact]
    public void Negative_line_width_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().SetLineWidth(-1));

    // ---------------------------------------------------------------- J and j

    [Theory]
    [InlineData(LineCap.Butt, "0 J\n")]
    [InlineData(LineCap.Round, "1 J\n")]
    [InlineData(LineCap.ProjectingSquare, "2 J\n")]
    public void Line_cap_writes_J(LineCap cap, string expected) =>
        Assert.Equal(expected, Text(NewContent().SetLineCap(cap)));

    [Theory]
    [InlineData(LineJoin.Miter, "0 j\n")]
    [InlineData(LineJoin.Round, "1 j\n")]
    [InlineData(LineJoin.Bevel, "2 j\n")]
    public void Line_join_writes_j(LineJoin join, string expected) =>
        Assert.Equal(expected, Text(NewContent().SetLineJoin(join)));

    [Fact]
    public void Undefined_cap_or_join_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().SetLineCap((LineCap)3));
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().SetLineJoin((LineJoin)(-1)));
    }

    // ---------------------------------------------------------------- M

    [Fact]
    public void Miter_limit_writes_M() =>
        Assert.Equal("4 M\n1 M\n", Text(NewContent().SetMiterLimit(4).SetMiterLimit(1)));

    [Fact]
    public void Miter_limit_below_1_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().SetMiterLimit(0.5));

    // ---------------------------------------------------------------- d

    [Fact]
    public void Dash_writes_the_pattern_array_and_phase() =>
        Assert.Equal("[6 3] 0 d\n[2 1 0.5 1] 1.5 d\n",
            Text(NewContent().SetLineDash([6, 3]).SetLineDash([2, 1, 0.5, 1], phase: 1.5)));

    [Fact]
    public void Solid_line_writes_an_empty_pattern() =>
        Assert.Equal("[] 0 d\n", Text(NewContent().SetSolidLine()));

    [Fact]
    public void Dash_pattern_with_zeros_is_allowed_when_not_all_zero() =>
        Assert.Equal("[0 4] 0 d\n", Text(NewContent().SetLineDash([0, 4])));

    [Fact]
    public void Invalid_dash_patterns_throw()
    {
        Assert.Throws<ArgumentException>(() => NewContent().SetLineDash([3, -1]));
        Assert.Throws<ArgumentException>(() => NewContent().SetLineDash([0, 0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().SetLineDash([3, 1], phase: -1));
    }

    // ---------------------------------------------------------------- where line style is allowed

    [Fact]
    public void Line_style_is_allowed_in_text_objects() =>
        Assert.Equal("BT\n2 w\n[1 1] 0 d\nET\n",
            Text(NewContent().BeginText().SetLineWidth(2).SetLineDash([1, 1]).EndText()));

    [Fact]
    public void Line_style_is_not_allowed_inside_a_path()
    {
        ContentBuilder Open() => NewContent().MoveTo(0, 0);

        Assert.Throws<InvalidOperationException>(() => Open().SetLineWidth(2));
        Assert.Throws<InvalidOperationException>(() => Open().SetLineCap(LineCap.Round));
        Assert.Throws<InvalidOperationException>(() => Open().SetLineJoin(LineJoin.Round));
        Assert.Throws<InvalidOperationException>(() => Open().SetMiterLimit(2));
        Assert.Throws<InvalidOperationException>(() => Open().SetLineDash([1, 1]));
    }

    [Fact]
    public void Styled_lines_save_as_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content
            .SaveState()
            .SetLineWidth(8).SetLineCap(LineCap.Round).SetLineJoin(LineJoin.Bevel).SetMiterLimit(4)
            .SetLineDash([12, 6], phase: 3)
            .MoveTo(50, 50).LineTo(150, 100).LineTo(250, 50).Stroke()
            .RestoreState();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("q\n8 w\n1 J\n2 j\n4 M\n[12 6] 3 d\n50 50 m\n", pdf);
    }
}
