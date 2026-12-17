using PdfOmnibus.Fo;
using static PdfOmnibus.Tests.FoBlockTests;

namespace PdfOmnibus.Tests;

/// <summary>
/// XSL-FO lists (XSL 1.1, 6.8) and the indents they rest on (5.3.2): labels and bodies where
/// label-end() and body-start() put them, nested lists, page breaks and keeps; blocks whose border and padding go
/// outside when no margin is given, and specified start-indents, as Antenna House places them. Pages are 200 points
/// wide with no margins; text is Helvetica 10pt in 12-point lines.
/// </summary>
public class FoListTests
{
    private static string Item(string label, string body, string labelAttributes = "end-indent=\"label-end()\"", string bodyAttributes = "start-indent=\"body-start()\"", string item = "") =>
        $"<fo:list-item{item}><fo:list-item-label {labelAttributes}><fo:block>{label}</fo:block></fo:list-item-label><fo:list-item-body {bodyAttributes}><fo:block>{body}</fo:block></fo:list-item-body></fo:list-item>";

    [Fact]
    public void A_label_and_its_body_sit_side_by_side_where_body_start_puts_the_body()
    {
        var page = Format($"<fo:list-block>{Item("•", "First")}{Item("•", "Second")}</fo:list-block>").Pages[0];

        var lines = Lines(page);
        Assert.Equal(["•First", "•Second"], lines.Select(l => l.Text));
        var letters = page.GetLetters();
        Assert.Equal(0, letters.First(l => l.Text == "•").X, 3);
        Assert.Equal(24, letters.First(l => l.Text == "F").X, 3); // provisional-distance-between-starts, 24pt by default
        Assert.Equal(12, lines[0].Baseline - lines[1].Baseline, 3);
    }

    [Fact]
    public void A_label_ends_the_label_separation_before_the_body()
    {
        var page = Format($"""
            <fo:list-block provisional-distance-between-starts="40pt" provisional-label-separation="10pt">
              {Item("(10)", "Body").Replace("<fo:block>(", "<fo:block text-align=\"end\">(", StringComparison.Ordinal)}
            </fo:list-block>
            """).Pages[0];

        var letters = page.GetLetters();
        var close = letters.First(l => l.Text == ")");
        Assert.Equal(30, close.X + close.Width, 3); // label-end(): 40 - 10
        Assert.Equal(40, letters.First(l => l.Text == "B").X, 3);
    }

    [Fact]
    public void Without_label_end_and_body_start_label_and_body_overlap_as_antenna_house_draws_them()
    {
        var page = Format($"<fo:list-block>{Item("1.", "Body", labelAttributes: "", bodyAttributes: "")}</fo:list-block>").Pages[0];

        var letters = page.GetLetters();
        Assert.Equal(0, letters.First(l => l.Text == "1").X, 3);
        Assert.Equal(0, letters.First(l => l.Text == "B").X, 3);
    }

    [Fact]
    public void An_item_is_as_high_as_its_taller_side_and_nested_lists_start_at_their_body()
    {
        var page = Format($"""
            <fo:list-block>
              <fo:list-item><fo:list-item-label end-indent="label-end()"><fo:block>1.</fo:block></fo:list-item-label>
                <fo:list-item-body start-indent="body-start()"><fo:block>Outer</fo:block>
                  <fo:list-block provisional-distance-between-starts="18pt">{Item("a)", "Inner")}</fo:list-block>
                </fo:list-item-body></fo:list-item>
              {Item("2.", "Next")}
            </fo:list-block>
            """).Pages[0];

        var lines = Lines(page);
        Assert.Equal(["1.Outer", "a)Inner", "2.Next"], lines.Select(l => l.Text));
        var letters = page.GetLetters();
        Assert.Equal(24, letters.First(l => l.Text == "a").X, 3); // the inner list starts where the outer body does
        Assert.Equal(24 + 18, letters.First(l => l.Text == "I").X, 3);
        Assert.Equal(24, lines[0].Baseline - lines[2].Baseline, 3); // the first item takes two lines
    }

    [Fact]
    public void A_long_item_goes_on_on_the_next_page_and_a_kept_one_moves_there_whole()
    {
        string words = string.Join(" ", Enumerable.Repeat("words", 80));
        var split = Format($"<fo:block space-after=\"150pt\">Top</fo:block><fo:list-block>{Item("1.", words)}</fo:list-block>");
        var kept = Format($"<fo:block space-after=\"150pt\">Top</fo:block><fo:list-block>{Item("1.", words, item: " keep-together.within-page=\"always\"")}</fo:list-block>");

        Assert.Equal(2, split.Pages.Count);
        Assert.StartsWith("1.", Lines(split.Pages[0])[1].Text, StringComparison.Ordinal); // the item's first line, after "Top"
        Assert.DoesNotContain(Lines(split.Pages[1]), l => l.Text.StartsWith("1.", StringComparison.Ordinal)); // the label on the first part only
        Assert.Equal(["Top"], Lines(kept.Pages[0]).Select(l => l.Text));
        Assert.StartsWith("1.", Lines(kept.Pages[1])[0].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<fo:list-block><fo:block>x</fo:block></fo:list-block>", "holds fo:list-item elements")]
    [InlineData("<fo:list-block><fo:list-item><fo:list-item-body><fo:block>x</fo:block></fo:list-item-body></fo:list-item></fo:list-block>", "an fo:list-item-label, then an fo:list-item-body")]
    [InlineData("<fo:block start-indent=\"10%\">x</fo:block>", "start-indent=\"10%\" is not formatted yet")]
    [InlineData("<fo:block start-indent=\"body-start()\">x</fo:block>", "body-start() is used outside an fo:list-block")]
    public void What_isnt_a_list_or_an_indent_pdfomnibus_resolves_is_refused_by_name(string body, string error) =>
        Assert.Contains(error, Assert.Throws<FoException>(() => Format(body)).Message);

    [Fact]
    public void A_blocks_border_and_padding_go_outside_its_content_on_a_side_without_a_margin()
    {
        var page = Format("""
            <fo:block border="1pt solid black" padding="4pt">A</fo:block>
            <fo:block border="1pt solid black" padding="4pt" margin-left="20pt">B</fo:block>
            <fo:block border="1pt solid black" padding="4pt" margin="0pt">C</fo:block>
            <fo:block margin-left="30pt"><fo:block border="1pt solid black" padding="4pt">D</fo:block></fo:block>
            """).Pages[0];

        var letters = page.GetLetters();
        Assert.Equal(0, letters.First(l => l.Text == "A").X, 3); // the content where the parent's is
        Assert.Equal(20 + 5, letters.First(l => l.Text == "B").X, 3); // a margin given: border and padding inside it
        Assert.Equal(5, letters.First(l => l.Text == "C").X, 3);
        Assert.Equal(30, letters.First(l => l.Text == "D").X, 3);
    }

    [Fact]
    public void A_specified_start_indent_places_the_content_whatever_the_parents_margins()
    {
        var page = Format("""
            <fo:block start-indent="40pt">Forty<fo:block start-indent="0pt">Zero</fo:block><fo:block>Inherited</fo:block></fo:block>
            <fo:block margin-left="30pt"><fo:block start-indent="10pt">Ten</fo:block></fo:block>
            """).Pages[0];

        var letters = page.GetLetters();
        Assert.Equal(40, letters.First(l => l.Text == "F").X, 3);
        Assert.Equal(0, letters.First(l => l.Text == "Z").X, 3);
        Assert.Equal(40, letters.First(l => l.Text == "I").X, 3);
        Assert.Equal(10, letters.First(l => l.Text == "T").X, 3); // measured from the reference area, not the parent
    }

    [Fact]
    public void An_explicit_space_wins_over_the_margin_the_shorthand_sets()
    {
        var lines = Lines(Format("<fo:block margin=\"0pt\" space-after=\"20pt\">One</fo:block><fo:block>Two</fo:block>").Pages[0]);

        Assert.Equal(12 + 20, lines[0].Baseline - lines[1].Baseline, 3);
    }
}
