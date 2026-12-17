using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Tests;

/// <summary>
/// Stylesheets as the cascade needs them: media queries for print on an A4 page (794 by 1123 CSS
/// pixels), @import, @media, CSS nesting, @page with its margin boxes, @font-face.
/// </summary>
public class CssStyleSheetTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("print", true)]
    [InlineData("screen", false)]
    [InlineData("all", true)]
    [InlineData("print, screen", true)]
    [InlineData("not screen", true)]
    [InlineData("not print", false)]
    [InlineData("only print and (orientation: portrait)", true)]
    [InlineData("print and (orientation: landscape)", false)]
    [InlineData("all and (min-width: 500px)", true)]
    [InlineData("(max-width: 500px)", false)]
    [InlineData("(min-width: 20cm)", true)] // 756 pixels
    [InlineData("(400px <= width <= 800px)", true)]
    [InlineData("(width > 800px)", false)]
    [InlineData("(min-width: 500px) and (max-width: 700px)", false)]
    [InlineData("(max-width: 500px) or (color)", true)]
    [InlineData("screen and (color)", false)]
    [InlineData("(min-resolution: 2dppx)", true)]
    [InlineData("(hover: hover)", false)]
    [InlineData("(unknown-feature: 1)", false)]
    [InlineData("print and", false)]
    [InlineData("print,", true)] // the empty query is "not all", print still matches
    public void A_media_query_matches_print_on_an_a4_page(string query, bool matches) =>
        Assert.Equal(matches, new CssMedia().Matches(query));

    [Fact]
    public void Imports_media_and_nesting_flatten_into_rules_in_order()
    {
        var files = new Dictionary<string, string>
        {
            ["file:///css/base.css"] = "@import 'base.css'; p { margin: 0 }",
            ["file:///css/print.css"] = "h1 { color: black }",
            ["file:///css/screen.css"] = "h1 { color: blue }",
        };
        CssStyleSheet sheet = CssStyleSheet.Parse("""
            @charset "utf-8";
            @import url(base.css);
            @import "print.css" print;
            @import "screen.css" screen;
            .card { padding: 1em; & > h2 { margin: 0 } .title { font-weight: bold } @media print { border: none } }
            @media screen { p { color: red } }
            @media print { p { color: black } }
            @import "late.css";
            @keyframes spin { from { color: red } }
            p:frobnicate { color: green }
            """, location: new Uri("file:///css/main.css"), load: uri => files.GetValueOrDefault(uri.AbsoluteUri));

        Assert.Equal(
            ["p", "h1", ".card", ":is(.card) > h2", ":is(.card) .title", ".card", "p"],
            sheet.Rules.Select(r => Selector(r)));
        Assert.Equal("border", sheet.Rules[5].Declarations.Single().Name); // @media print inside .card: its declarations are .card's
        Assert.Contains(sheet.Warnings, w => w.Contains("imports itself", StringComparison.Ordinal)); // base.css imports base.css
        Assert.Contains(sheet.Warnings, w => w.Contains("after other rules", StringComparison.Ordinal));
        Assert.Contains(sheet.Warnings, w => w.Contains("@keyframes", StringComparison.Ordinal));
        Assert.Contains(sheet.Warnings, w => w.Contains("p:frobnicate", StringComparison.Ordinal));
    }

    private static string Selector(CssStyleRule rule) => string.Join(", ", rule.Selectors.Select(s => string.Join(" ", Describe(s))));

    // A selector back as text, close enough to tell the rules apart.
    private static IEnumerable<string> Describe(CssSelector selector)
    {
        for (int i = 0; i < selector.Compounds.Count; i++)
        {
            CssCompound compound = selector.Compounds[i];
            string text = (compound.Type ?? "") + string.Concat(compound.Conditions.Select(c => c switch
            {
                ClassCondition => "." + ClassName(c),
                LogicalCondition => ":is(.card)",
                _ => c.GetType().Name,
            }));
            yield return text;
            if (i < selector.Combinators.Count && selector.Combinators[i] != ' ')
            {
                yield return selector.Combinators[i].ToString();
            }
        }
    }

    private static string ClassName(CssCondition condition) =>
        (string)typeof(ClassCondition).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)[0].GetValue(condition)!;

    [Fact]
    public void Page_rules_keep_their_selectors_and_margin_boxes()
    {
        CssStyleSheet sheet = CssStyleSheet.Parse("""
            @page { size: A4; margin: 2cm; @bottom-center { content: counter(page) " of " counter(pages) } }
            @page :first { margin-top: 4cm; @top-left { content: none } }
            @page chapter:left, chapter:right { margin-left: 3cm }
            @page :nope { color: red }
            @font-face { font-family: Brand; src: url(fonts/brand.ttf) format("truetype") }
            """, location: new Uri("file:///site/style.css"));

        Assert.Equal(3, sheet.PageRules.Count);
        CssPageRule first = sheet.PageRules[0];
        Assert.Equal(["size", "margin"], first.Declarations.Select(d => d.Name));
        Assert.Equal("bottom-center", Assert.Single(first.MarginBoxes).Box);
        Assert.Equal(new Specificity(0, 1, 0), Assert.Single(sheet.PageRules[1].Selectors).Specificity);
        Assert.Equal([new Specificity(1, 0, 1), new Specificity(1, 0, 1)], sheet.PageRules[2].Selectors.Select(s => s.Specificity));
        CssFontFaceRule font = Assert.Single(sheet.FontFaces);
        Assert.Equal(["font-family", "src"], font.Descriptors.Select(d => d.Name));
        Assert.Equal(new Uri("file:///site/style.css"), font.Location);
        Assert.Contains(sheet.Warnings, w => w.Contains("@page", StringComparison.Ordinal));
    }
}
