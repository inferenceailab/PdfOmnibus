using PdfOmnibus.Fo;
using Xunit;

namespace PdfOmnibus.Tests;

/// <summary>
/// Margin boxes' sizes along a side (CSS Paged Media 3, 5.3.2) against WeasyPrint 70's compute_variable_dimension, run
/// on boxes with these min- and max-content sizes: the expected values are what it gave.
/// </summary>
public class FoMarginBoxesTests
{
    private static readonly FoMarginBox None = default;

    private static FoMarginBox Auto(double insets, double min, double max) => new(true, null, insets, min, max);

    private static readonly (FoMarginBox A, FoMarginBox B, FoMarginBox C, double[] Expected)[] Rows =
    [
        (Auto(0, 40, 210), None, Auto(0, 6, 6), [210, 0, 6]), // both fit: each as wide as its content
        (Auto(0, 40, 300), None, Auto(0, 30, 100), [173.939394, 0, 66.060606]), // min-content fits: shared by max - min
        (Auto(0, 150, 300), None, Auto(0, 130, 140), [150, 0, 130]), // not even min-content fits
        (Auto(10, 40, 60), Auto(10, 30, 50), Auto(0, 20, 20), [70, 60, 20]), // padding counts
        (Auto(0, 40, 150), Auto(0, 30, 120), None, [86.129032, 67.741935, 0]), // B shares with twice A
        (Auto(0, 100, 130), Auto(0, 90, 200), Auto(0, 10, 10), [100, 90, 10]),
        (None, Auto(4, 20, 80), None, [0, 84, 0]),
        (new(true, 50, 0, 10, 100), None, Auto(0, 10, 300), [50, 0, 190]), // a width given: the other takes the rest
        (Auto(0, 0, 0), None, Auto(0, 0, 0), [0, 0, 0]), // empty content, factors summing to 0
        (Auto(0, 10, 20), new(true, 100, 0, 10, 20), Auto(0, 10, 20), [20, 100, 20]),
    ];

    public static TheoryData<int> RowCases => [.. Enumerable.Range(0, Rows.Length)];

    [Theory]
    [MemberData(nameof(RowCases))]
    public void Boxes_across_a_side_are_as_wide_as_weasyprint_makes_them(int index)
    {
        var (a, b, c, expected) = Rows[index];
        var (sizeA, sizeB, sizeC) = FoMarginBoxes.Sizes(240, a, b, c);

        Assert.Equal(expected[0], sizeA, 5);
        Assert.Equal(expected[1], sizeB, 5);
        Assert.Equal(expected[2], sizeC, 5);
    }

    private static FoMarginBox Unmeasured(double insets) => new(true, null, insets, 0, FoMarginBoxes.UnmeasuredHeight);

    private static readonly (FoMarginBox A, FoMarginBox B, FoMarginBox C, double[] Expected)[] Sides =
    [
        (Unmeasured(0), None, Unmeasured(0), [60, 0, 60]),
        (Unmeasured(0), Unmeasured(0), Unmeasured(0), [40, 40, 40]),
        (None, Unmeasured(0), Unmeasured(0), [0, 40, 40]),
        (Unmeasured(0), None, None, [120, 0, 0]),
        (Unmeasured(6), None, Unmeasured(6), [54, 0, 54]),
        (Unmeasured(6), Unmeasured(4), Unmeasured(0), [42.666667, 34.666667, 42.666667]),
    ];

    public static TheoryData<int> SideCases => [.. Enumerable.Range(0, Sides.Length)];

    [Theory]
    [MemberData(nameof(SideCases))]
    public void Boxes_down_a_side_share_its_height_as_weasyprint_shares_it(int index)
    {
        var (a, b, c, expected) = Sides[index];
        var (sizeA, sizeB, sizeC) = FoMarginBoxes.Sizes(120, a, b, c);

        Assert.Equal(expected[0], sizeA, 5);
        Assert.Equal(expected[1], sizeB, 5);
        Assert.Equal(expected[2], sizeC, 5);
    }

    [Fact]
    public void Slots_place_a_at_the_start_b_centred_and_c_at_the_end()
    {
        // B 60 wide, centred in 240: from 90; A 70 before it, C 20 at the end.
        Assert.Equal([70, 20, 60, 70, 20], FoMarginBoxes.Slots(240, Auto(10, 40, 60), Auto(10, 30, 50), Auto(0, 20, 20)));

        // Without B: what A and C leave between them.
        Assert.Equal([210, 24, 0, 0, 6], FoMarginBoxes.Slots(240, Auto(0, 40, 210), None, Auto(0, 6, 6)));
        Assert.Equal([0, 230, 0, 0, 10], FoMarginBoxes.Slots(240, None, None, Auto(0, 10, 10)));
    }

    [Fact]
    public void Slots_take_what_overflows_from_the_boxes()
    {
        // 150 and 130 don't fit 240: squeezed in proportion, rather than drawn over each other.
        double[] slots = FoMarginBoxes.Slots(240, Auto(0, 150, 300), None, Auto(0, 130, 140));
        Assert.Equal(240, slots.Sum(), 6);
        Assert.Equal(150 * 240 / 280.0, slots[0], 6);

        // A at least 100 wide beside a centred B 90 wide: A ends where B starts.
        slots = FoMarginBoxes.Slots(240, Auto(0, 100, 130), Auto(0, 90, 200), Auto(0, 10, 10));
        Assert.Equal([75, 0, 90, 65, 10], slots);
    }
}
