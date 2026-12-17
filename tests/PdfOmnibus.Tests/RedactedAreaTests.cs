using PdfOmnibus.Redaction;

namespace PdfOmnibus.Tests;

/// <summary>
/// The geometry of a redacted area: a convex polygon, what of a glyph's box lies inside it, and the parts
/// of filled shapes and stroked lines outside it, which is what stays of a path the area cuts.
/// </summary>
public class RedactedAreaTests
{
    // A 10 by 10 square from (10, 10) to (20, 20), its corners in /QuadPoints' Z order rather than around.
    private static RedactedArea Square() => new([(10, 20), (20, 20), (10, 10), (20, 10)]);

    [Fact]
    public void Corners_in_any_order_make_a_convex_counterclockwise_polygon()
    {
        RedactedArea area = Square();

        Assert.Equal([(10, 10), (20, 10), (20, 20), (10, 20)], area.Points);
        Assert.Equal((10, 10, 20, 20), (area.Left, area.Bottom, area.Right, area.Top));
        Assert.True(area.Contains((15, 15)));
        Assert.True(area.Contains((10, 15))); // on the edge
        Assert.False(area.Contains((9.9, 15)));
        Assert.Throws<ArgumentException>(() => new RedactedArea([(0, 0), (1, 1), (2, 2)]));
    }

    [Fact]
    public void The_overlap_is_the_area_of_a_box_inside_it()
    {
        RedactedArea area = Square();

        Assert.Equal(100, area.Overlap([(0, 0), (30, 0), (30, 30), (0, 30)]), 9); // all of it
        Assert.Equal(25, area.Overlap([(15, 15), (25, 15), (25, 25), (15, 25)]), 9); // a quarter
        Assert.Equal(0, area.Overlap([(20, 10), (30, 10), (30, 20), (20, 20)]), 9); // touches an edge only
        Assert.Equal(50, new RedactedArea([(0, 0), (10, 0), (10, 10)]).Overlap([(0, 0), (10, 0), (10, 10), (0, 10)]), 9);
    }

    [Fact]
    public void A_filled_shape_keeps_its_parts_outside_and_loses_the_area()
    {
        RedactedArea area = Square();

        // A 30 by 30 square around the area: what stays is a frame of 900 - 100.
        List<List<(double X, double Y)>> frame = area.FillOutside([(0, 0), (30, 0), (30, 30), (0, 30)]);
        Assert.Equal(800, frame.Sum(RedactedArea.Size), 9);
        Assert.All(frame, part => Assert.DoesNotContain(part, p => p.X is > 10 and < 20 && p.Y is > 10 and < 20));

        // A square half in it keeps its other half; one inside it, nothing; one away from it, all.
        Assert.Equal(50, area.FillOutside([(15, 10), (25, 10), (25, 20), (15, 20)]).Sum(RedactedArea.Size), 9);
        Assert.Empty(area.FillOutside([(12, 12), (18, 12), (18, 18), (12, 18)]));
        Assert.Equal(4, Assert.Single(area.FillOutside([(40, 40), (50, 40), (50, 50), (40, 50)])).Count);
    }

    [Fact]
    public void A_concave_shape_is_cut_without_filling_its_notch()
    {
        // A U from x 0 to 30, its notch from x 10 to 20 down to y 10; the area takes the bottom of the notch's floor.
        (double, double)[] u = [(0, 0), (30, 0), (30, 30), (20, 30), (20, 10), (10, 10), (10, 30), (0, 30)];
        RedactedArea area = new([(5, 5), (25, 5), (25, 15), (5, 15)]);

        double before = RedactedArea.Size(u);
        double after = area.FillOutside(u).Sum(RedactedArea.Size);
        Assert.Equal(before - (200 - 50), after, 9); // the area's 200 less the 50 of it in the notch
    }

    [Fact]
    public void A_line_loses_the_stretch_inside_the_area_and_keeps_both_ends()
    {
        RedactedArea area = Square();

        List<List<(double X, double Y)>> parts = area.LineOutside([(0, 15), (30, 15)]);
        Assert.Equal([[(0, 15), (10, 15)], [(20, 15), (30, 15)]], parts);

        // A polyline that goes around the area stays one line; one ending inside it ends at its edge.
        Assert.Single(area.LineOutside([(0, 0), (30, 0), (30, 30)]));
        Assert.Equal([[(0, 15), (10, 15)]], area.LineOutside([(0, 15), (15, 15)]));
        Assert.Empty(area.LineOutside([(12, 12), (18, 18)]));
    }
}
