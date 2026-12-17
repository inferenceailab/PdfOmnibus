using System.Text.Json;
using PdfOmnibus.Html;
using PdfOmnibus.Html.Css;

namespace PdfOmnibus.Tests;

/// <summary>
/// Selectors (Selectors 4): what they match in a document, their specificity, and the An+B microsyntax
/// against css-parsing-tests (CC0).
/// </summary>
public class CssSelectorTests
{
    private static readonly HtmlDocument Document = HtmlDocument.Parse("""
        <!DOCTYPE html>
        <html lang="en-GB"><body>
          <div id="invoice" class="sheet print">
            <h1 id="title">Invoice</h1>
            <p id="intro" class="lead">Dear customer,</p>
            <table id="lines" data-kind="Items">
              <tr id="r1"><td id="c1">A</td><td id="c2" class="amount">10</td></tr>
              <tr id="r2"><td id="c3">B</td><td id="c4" class="amount total">20</td></tr>
              <tr id="r3"><td id="c5"></td><td id="c6" class="amount"><!-- none --></td></tr>
            </table>
            <p id="note" lang="fr">Merci</p>
            <a id="link" href="https://example.org/">site</a><a id="anchor" name="top"></a>
            <input id="box" type="CHECKBOX" checked disabled>
          </div>
          <footer id="footer" dir="rtl"><span id="pay">Pay by</span><img id="logo" alt="logo"></footer>
        </body></html>
        """);

    private static string[] Matches(string selector) =>
        CssSelectorParser.Parse(selector) is { } list
            ? [.. Document.Descendants().Where(e => list.Exists(s => s.Matches(e))).Select(e => e.Id ?? e.Name)]
            : ["invalid"];

    [Theory]
    [InlineData("td.amount", "c2 c4 c6")]
    [InlineData("#invoice > p", "intro note")]
    [InlineData("div p", "intro note")]
    [InlineData("h1 + p", "intro")]
    [InlineData("h1 ~ p", "intro note")]
    [InlineData(".sheet.print h1", "title")]
    [InlineData("TD.amount.total", "c4")]
    [InlineData("[data-kind]", "lines")]
    [InlineData("[data-kind=Items]", "lines")]
    [InlineData("[data-kind=items]", "")]
    [InlineData("[data-kind=items i]", "lines")]
    [InlineData("[type=checkbox]", "box")] // type matches whatever its case in HTML
    [InlineData("[href^='https:'][href$='/']", "link")]
    [InlineData("[class~=lead]", "intro")]
    [InlineData("[lang|=en]", "html")]
    [InlineData("tr:first-child", "r1")]
    [InlineData("tr:last-child > td:first-child", "c5")]
    [InlineData("td:nth-child(2n)", "c2 c4 c6")]
    [InlineData("tr:nth-of-type(odd)", "r1 r3")]
    [InlineData("tr:nth-last-child(-n+2)", "r2 r3")]
    [InlineData(":nth-child(2 of .amount)", "")]
    [InlineData("td:empty", "c5 c6")]
    [InlineData("p:not(.lead)", "note")]
    [InlineData("td:not(.amount, :first-child)", "")]
    [InlineData(":is(h1, footer) span, h1", "title pay")]
    [InlineData("tr:has(> td.total)", "r2")]
    [InlineData("div:has(+ footer)", "invoice")]
    [InlineData("p:lang(fr)", "note")]
    [InlineData("p:lang(en)", "intro")]
    [InlineData("span:dir(rtl)", "pay")]
    [InlineData(":root", "html")]
    [InlineData("a:link", "link")]
    [InlineData("input:checked:disabled", "box")]
    [InlineData("p:hover", "")]
    [InlineData("p::before", "intro note")]
    [InlineData("p:after", "intro note")]
    [InlineData("p:unknown", "invalid")]
    [InlineData("p,", "invalid")]
    [InlineData("p::before span", "invalid")]
    [InlineData(":is(p, :unknown)", "intro note")] // :is() forgives
    public void A_selector_matches_the_elements_browsers_match(string selector, string expected) =>
        Assert.Equal(expected.Length == 0 ? [] : expected.Split(' '), Matches(selector));

    [Theory]
    [InlineData("*", 0, 0, 0)]
    [InlineData("li", 0, 0, 1)]
    [InlineData("ul li", 0, 0, 2)]
    [InlineData("ul ol+li", 0, 0, 3)]
    [InlineData("h1 + *[rel=up]", 0, 1, 1)]
    [InlineData("ul ol li.red", 0, 1, 3)]
    [InlineData("li.red.level", 0, 2, 1)]
    [InlineData("#x34y", 1, 0, 0)]
    [InlineData("#s12:not(FOO)", 1, 0, 1)]
    [InlineData(".foo :is(.bar, #baz)", 1, 1, 0)]
    [InlineData(":where(#a, .b) p", 0, 0, 1)]
    [InlineData("p::before", 0, 0, 2)]
    [InlineData(":nth-child(2 of #a, .b)", 1, 1, 0)]
    public void Specificity_is_counted_as_selectors_4_says(string selector, int a, int b, int c) =>
        Assert.Equal(new Specificity(a, b, c), Assert.Single(CssSelectorParser.Parse(selector)!).Specificity);

    [Fact]
    public void An_plus_b_matches_css_parsing_tests()
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "css-parsing-tests", "An+B.json")));
        JsonElement[] items = [.. json.RootElement.EnumerateArray()];
        var failures = new List<string>();
        for (int i = 0; i + 1 < items.Length; i += 2)
        {
            string input = items[i].GetString()!;
            string expected = items[i + 1].ValueKind == JsonValueKind.Null ? "null" : $"{items[i + 1][0].GetInt32()},{items[i + 1][1].GetInt32()}";
            string actual = CssAnB.Parse(CssParser.ComponentValues(input)) is var (a, b) ? $"{a},{b}" : "null";
            if (actual != expected)
            {
                failures.Add($"{input}: expected {expected}, got {actual}");
            }
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
