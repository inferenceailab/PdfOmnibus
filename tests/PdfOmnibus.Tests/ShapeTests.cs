using System.Text;
using PdfOmnibus.Content;

namespace PdfOmnibus.Tests;

/// <summary>Line, circle, ellipse and rounded rectangle helpers (ISO 32000-1, 8.5.2).</summary>
public class ShapeTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    [Fact]
    public void Line_is_a_move_and_a_line() =>
        Assert.Equal("10 20 m\n30 40 l\nS\n", Text(NewContent().Line(10, 20, 30, 40).Stroke()));

    [Fact]
    public void Circle_is_four_curves_counterclockwise_from_the_right() =>
        Assert.Equal(
            "100 0 m\n" +
            "100 55.22847 55.22847 100 0 100 c\n" +
            "-55.22847 100 -100 55.22847 -100 0 c\n" +
            "-100 -55.22847 -55.22847 -100 0 -100 c\n" +
            "55.22847 -100 100 -55.22847 100 0 c\n" +
            "h\nf\n",
            Text(NewContent().Circle(0, 0, 100).Fill()));

    [Fact]
    public void Ellipse_around_an_offset_center() =>
        Assert.Equal(
            "250 100 m\n" +
            "250 127.61424 227.61424 150 200 150 c\n" +
            "172.38576 150 150 127.61424 150 100 c\n" +
            "150 72.38576 172.38576 50 200 50 c\n" +
            "227.61424 50 250 72.38576 250 100 c\n" +
            "h\nS\n",
            Text(NewContent().Ellipse(200, 100, 50, 50).Stroke()));

    [Fact]
    public void Ellipse_scales_the_control_points_per_axis() =>
        Assert.StartsWith("40 0 m\n40 11.04569 22.09139 20 0 20 c\n", Text(NewContent().Ellipse(0, 0, 40, 20).Stroke()));

    [Fact]
    public void Kappa_puts_the_curve_midpoint_on_the_circle()
    {
        // Quarter arc from (1, 0) to (0, 1) with control points (1, k) and (k, 1).
        // A cubic Bézier's midpoint is (P0 + 3·P1 + 3·P2 + P3) / 8.
        double mid = (1 + 3 + (3 * ContentBuilder.Kappa)) / 8;
        Assert.Equal(1.0, Math.Sqrt((mid * mid) + (mid * mid)), precision: 12);
    }

    [Fact]
    public void Rounded_rectangle_is_lines_and_quarter_curves() =>
        Assert.Equal(
            "10 0 m\n90 0 l\n95.52285 0 100 4.47715 100 10 c\n" +
            "100 40 l\n100 45.52285 95.52285 50 90 50 c\n" +
            "10 50 l\n4.47715 50 0 45.52285 0 40 c\n" +
            "0 10 l\n0 4.47715 4.47715 0 10 0 c\n" +
            "h\nB\n",
            Text(NewContent().RoundedRectangle(0, 0, 100, 50, 10).FillAndStroke()));

    [Fact]
    public void Rounded_rectangle_with_radius_0_is_a_plain_rectangle() =>
        Assert.Equal("0 0 100 50 re\nS\n", Text(NewContent().RoundedRectangle(0, 0, 100, 50, 0).Stroke()));

    [Fact]
    public void Rounded_rectangle_radius_is_capped_at_half_the_shorter_side() =>
        Assert.Equal(
            Text(NewContent().RoundedRectangle(0, 0, 100, 50, 25).Stroke()),
            Text(NewContent().RoundedRectangle(0, 0, 100, 50, 1000).Stroke()));

    [Fact]
    public void Rounded_rectangle_with_negative_sizes_draws_the_same_shape() =>
        Assert.Equal(
            Text(NewContent().RoundedRectangle(0, 0, 100, 50, 10).Stroke()),
            Text(NewContent().RoundedRectangle(100, 50, -100, -50, 10).Stroke()));

    [Fact]
    public void Negative_radii_throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().Circle(0, 0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().Ellipse(0, 0, 10, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().RoundedRectangle(0, 0, 10, 10, -1));
    }

    [Fact]
    public void Shapes_are_not_allowed_in_text_objects_and_the_error_names_the_helper()
    {
        var error = Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().Circle(0, 0, 10));
        Assert.StartsWith("Circle()", error.Message);
        Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().Line(0, 0, 1, 1));
    }

    [Fact]
    public void Shapes_extend_an_open_path_and_need_painting()
    {
        // Two circles in one path; even-odd leaves a hole between them.
        string ring = Text(NewContent().Circle(0, 0, 100).Circle(0, 0, 50).Fill(FillRule.EvenOdd));
        Assert.Equal(2, ring.Split(" m\n").Length - 1);
        Assert.EndsWith("h\nf*\n", ring);

        var document = new PdfDocument();
        document.AddPage().Content.Circle(0, 0, 10);
        Assert.Throws<InvalidOperationException>(() => PdfAssert.SaveAndCheck(document));
    }

    [Fact]
    public void Shapes_save_as_a_valid_file()
    {
        var document = new PdfDocument();
        document.AddPage().Content
            .SetFillColor(Color.Rgb(0.9, 0.6, 0.1))
            .RoundedRectangle(50, 50, 200, 100, 15).FillAndStroke()
            .Circle(400, 100, 50).Circle(400, 100, 25).Fill(FillRule.EvenOdd)
            .Ellipse(300, 300, 120, 40).Stroke()
            .Line(50, 400, 500, 400).Stroke();

        PdfAssert.SaveAndCheck(document);
    }
}
