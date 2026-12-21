using System.Globalization;
using System.Text.RegularExpressions;
using PdfOmnibus.Reading;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// overflow="condense" with axf:overflow-condense="font-stretch": text that doesn't fit its block-container is squeezed
/// sideways until it does, as far as Antenna House 7.0 squeezes it. Helvetica's n is 5.56 points wide at 10 and its space
/// 2.78, and no pair of n and space is kerned; lines are 12 points high.
/// </summary>
public partial class FoCondenseTests
{
    private const double N = 5.56, Space = 2.78;

    private static string Words(int count, int letters) => string.Join(' ', Enumerable.Repeat(new string('n', letters), count));

    private static string Box(double width, double height, string content, string attributes = "overflow='condense' axf:overflow-condense='font-stretch'") =>
        string.Create(CultureInfo.InvariantCulture,
            $"<fo:block-container xmlns:axf='http://www.antennahouse.com/names/XSL/Extensions' width='{width}pt' height='{height}pt' {attributes}>{content}</fo:block-container>");

    // The scalings text is drawn at, in percent: one for each line that isn't at 100; none when it is never set.
    private static List<double> Scalings(Formatted formatted) =>
        [.. ScalingPattern().Matches(formatted.Content[0]).Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];

    [GeneratedRegex(@"(-?[\d.]+) Tz\b")]
    private static partial Regex ScalingPattern();

    private static Formatted Squeezed(double percent, string body)
    {
        Formatted formatted = Format(body);
        Assert.Equal(percent, Assert.Single(Scalings(formatted).Distinct()), 0.001);
        Assert.Empty(formatted.Formatter.Warnings);
        return formatted;
    }

    [Fact]
    public void One_line_is_squeezed_exactly_to_the_width()
    {
        double text = (12 * N) + (2 * Space); // 72.28

        Formatted formatted = Squeezed(5000 / text, Box(50, 12, $"<fo:block>{Words(3, 4)}</fo:block>"));

        var line = Assert.Single(Lines(formatted.Pages[0]));
        Letter last = formatted.Pages[0].GetLetters().Last(l => l.Text == "n");
        Assert.Equal(0, line.Left, Hundredth);
        Assert.Equal(50, last.X + last.Width, Hundredth);
        Assert.Equal(200 - FirstBaseline, line.Baseline, Hundredth); // as high as before, where it was
    }

    [Theory]
    [InlineData(60, 24, 3, 10, 2, 51.9529)] // 120 for the text's 172.36, then by 1.05 six times: two words need 113.98
    [InlineData(100, 24, 3, 10, 2, 86.3838)] // from its own width, by 1.05 three times
    [InlineData(100, 36, 7, 6, 3, 90.7029)] // twice: three words need 105.64
    public void Several_lines_are_squeezed_by_steps_until_they_fit(double width, double height, int words, int letters, int lines, double percent)
    {
        Formatted formatted = Squeezed(percent, Box(width, height, $"<fo:block>{Words(words, letters)}</fo:block>"));

        Assert.Equal(lines, Lines(formatted.Pages[0]).Count);
    }

    [Theory]
    [InlineData("overflow='condense'")] // Antenna House needs to be told what to condense
    [InlineData("axf:overflow-condense='font-stretch'")]
    [InlineData("overflow='condense' axf:overflow-condense='none'")]
    [InlineData("overflow='condense' axf:overflow-condense='auto'")]
    [InlineData("overflow='hidden' axf:overflow-condense='font-stretch'")]
    public void Without_both_properties_text_keeps_its_width(string attributes)
    {
        Formatted formatted = Format(Box(50, 12, $"<fo:block>{Words(3, 4)}</fo:block>", attributes));

        Assert.Empty(Scalings(formatted));
        Assert.Empty(formatted.Formatter.Warnings);
    }

    [Fact]
    public void Text_that_fits_keeps_its_width() =>
        Assert.Empty(Scalings(Format(Box(50, 24, $"<fo:block>{Words(3, 4)}</fo:block>") + Box(80, 12, $"<fo:block>{Words(3, 4)}</fo:block>"))));

    [Fact]
    public void Other_ways_to_condense_are_left_out_with_a_warning()
    {
        Formatted formatted = Format(Box(50, 12, $"<fo:block>{Words(3, 4)}</fo:block>", "overflow='condense' axf:overflow-condense='font-size'"));

        Assert.Empty(Scalings(formatted));
        Assert.Contains("axf:overflow-condense=\"font-size\"", Assert.Single(formatted.Formatter.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_higher_than_the_box_on_one_line_is_squeezed_to_one_line()
    {
        double text = (12 * N) + (2 * Space);

        Squeezed(5000 / text, Box(50, 5, $"<fo:block>{Words(3, 4)}</fo:block>"));
        Assert.Empty(Scalings(Format(Box(80, 5, $"<fo:block>{Words(3, 4)}</fo:block>")))); // it is on one already
    }

    [Fact]
    public void Text_that_isnt_wrapped_is_squeezed_to_the_width_in_a_box_of_any_height()
    {
        double text = (12 * N) + (2 * Space);

        Assert.Single(Lines(Squeezed(5000 / text, Box(50, 100, $"<fo:block wrap-option='no-wrap'>{Words(3, 4)}</fo:block>")).Pages[0]));
    }

    [Fact]
    public void Text_is_squeezed_from_line_feed_to_line_feed()
    {
        double text = (12 * N) + (2 * Space);

        Formatted formatted = Squeezed(5000 / text, Box(50, 24, $"<fo:block linefeed-treatment='preserve'>{Words(3, 4)}\nnn</fo:block>"));

        Assert.Equal(2, Lines(formatted.Pages[0]).Count);
    }

    [Fact]
    public void All_blocks_in_the_box_are_squeezed_by_the_same_factor()
    {
        Formatted formatted = Format(Box(50, 24, $"<fo:block>{Words(3, 4)}</fo:block><fo:block font-size='5pt' line-height='12pt'>nn</fo:block>"));

        Assert.Equal(2, Scalings(formatted).Count); // each block sets it for itself
        Assert.Single(Scalings(formatted).Distinct());
        Assert.Equal(2, Lines(formatted.Pages[0]).Count);
    }

    [Fact]
    public void An_image_in_the_text_keeps_its_width()
    {
        const string Svg = "<fo:instream-foreign-object><svg width='20pt' height='5pt'><rect width='20pt' height='5pt'/></svg></fo:instream-foreign-object>";
        double text = (8 * N) + (2 * Space); // and the drawing between the spaces

        Squeezed(100 * (50 - 20) / text, Box(50, 12, $"<fo:block>nnnn {Svg} nnnn</fo:block>"));
    }

    [Fact]
    public void A_box_inside_with_a_height_of_its_own_is_left_alone_and_what_follows_isnt()
    {
        string inner = "<fo:block-container height='12pt' width='20pt'><fo:block>nn</fo:block></fo:block-container>";
        double text = (12 * N) + (2 * Space);

        Formatted formatted = Format(Box(50, 24, $"{inner}<fo:block>{Words(3, 4)}</fo:block>"));

        Assert.Equal(5000 / text, Assert.Single(Scalings(formatted)), 0.01);
        Assert.Equal(2 * N, formatted.Pages[0].GetLetters().Take(2).Sum(l => l.Width), Hundredth);
    }

    [Fact]
    public void What_comes_after_the_box_has_its_own_width()
    {
        Formatted formatted = Format(Box(50, 12, $"<fo:block>{Words(3, 4)}</fo:block>") + "<fo:block>mm</fo:block>");

        Assert.Single(Scalings(formatted));
        Assert.All(formatted.Pages[0].GetLetters().Where(l => l.Text == "m"), m => Assert.Equal(8.33, m.Width, Hundredth));
    }

    [Fact]
    public void The_property_is_inherited_by_boxes_that_condense()
    {
        double text = (12 * N) + (2 * Space);

        Squeezed(5000 / text, "<fo:block xmlns:axf='http://www.antennahouse.com/names/XSL/Extensions' axf:overflow-condense='font-stretch'>"
            + Box(50, 12, $"<fo:block>{Words(3, 4)}</fo:block>", "overflow='condense'") + "</fo:block>");
    }

    [Theory]
    [InlineData("start", 0, 40)]
    [InlineData("center", 5, 45)]
    [InlineData("end", 10, 50)]
    public void Squeezed_text_is_aligned_by_the_width_it_then_has(string alignment, double left, double right)
    {
        // Two paragraphs: the longer is squeezed to the width, 50; the other is four fifths of it.
        Formatted formatted = Format(Box(50, 24, $"<fo:block text-align='{alignment}'>{new string('n', 20)}</fo:block><fo:block text-align='{alignment}'>{new string('m', 1)}{new string('n', 16)}</fo:block>"
            .Replace("m", "", StringComparison.Ordinal)));

        List<Letter> second = [.. formatted.Pages[0].GetLetters().Skip(20)];
        Assert.Equal(16, second.Count);
        Assert.Equal(left, second[0].X, 0.02);
        Assert.Equal(right, second[^1].X + second[^1].Width, 0.02);
    }

    [Fact]
    public void Absolute_boxes_condense_too()
    {
        double text = (12 * N) + (2 * Space);

        Formatted formatted = Squeezed(5000 / text, Box(50, 12, $"<fo:block>{Words(3, 4)}</fo:block>",
            "position='absolute' left='30pt' top='40pt' overflow='condense' axf:overflow-condense='font-stretch'"));

        Assert.Equal(30, Assert.Single(Lines(formatted.Pages[0])).Left, Hundredth);
    }
}
