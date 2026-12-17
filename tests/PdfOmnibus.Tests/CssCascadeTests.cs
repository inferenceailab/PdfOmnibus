using PdfOmnibus.Html;
using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Tests;

/// <summary>
/// The cascade and computed values (CSS Cascade 4, CSS Values 4): WeasyPrint's user-agent stylesheet,
/// presentational hints, origins, importance, specificity and order, inheritance, shorthands, var() and calc().
/// Lengths are in points: medium is 12pt (16px).
/// </summary>
public class CssCascadeTests
{
    private static (HtmlDocument Document, StyleResolver Styles) Resolve(string html, Func<Uri, string?>? load = null)
    {
        HtmlDocument document = HtmlDocument.Parse(html);
        var warnings = new List<string>();
        var resolver = new StyleResolver(StyleResolver.DocumentSheets(document, new CssMedia(), new Uri("file:///doc/index.html"), load, warnings));
        resolver.Resolve(document);
        resolver.Warnings.AddRange(warnings);
        return (document, resolver);
    }

    private static ComputedStyle Style(StyleResolver styles, HtmlDocument document, string id) => styles.Styles(document.GetElementById(id)!).Element;

    private static double Points(ComputedStyle style, string property) => ((LengthValue)style[property]).Points;

    [Fact]
    public void The_user_agent_stylesheet_gives_html_its_defaults()
    {
        var (document, styles) = Resolve("<!DOCTYPE html><h1 id=h>Title</h1><p id=p>Text <b id=b>bold</b></p><ul><li id=li>One</ul><table id=t><tr><td id=td>x</table>");

        ComputedStyle h1 = Style(styles, document, "h");
        Assert.Equal("block", h1.Display);
        Assert.Equal(24, h1.FontSize, 6); // 2em
        Assert.Equal(700, ((NumberValue)h1["font-weight"]).Number);
        Assert.Equal(16.08, Points(h1, "margin-top"), 6); // .67em of 24pt
        Assert.Equal(12, Points(Style(styles, document, "p"), "margin-bottom"), 6);
        Assert.Equal(700, ((NumberValue)Style(styles, document, "b")["font-weight"]).Number);
        Assert.Equal("list-item", Style(styles, document, "li").Display);
        Assert.Equal("disc", Style(styles, document, "li").Keyword("list-style-type"));
        Assert.True(styles.Styles(document.GetElementById("li")!).PseudoElements.ContainsKey("marker"));
        Assert.Equal(6, Points(styles.Styles(document.Body!).Element, "margin-left"), 6); // 8px
        ComputedStyle table = Style(styles, document, "t");
        Assert.Equal("separate", table.Keyword("border-collapse"));
        Assert.Equal(1.5, ((LengthValue)((ListValue)table["border-spacing"]).Items[0]).Points, 6); // 2px
        Assert.Equal(0.75, Points(Style(styles, document, "td"), "padding-top"), 6); // 1px
        Assert.Equal("none", styles.Styles(document.Head!).Element.Display);
    }

    [Fact]
    public void Importance_then_specificity_then_order_decide_and_the_style_attribute_beats_selectors()
    {
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <style>
              #a { color: red } p.x { color: green } p { color: blue }
              #b { color: red } .imp { color: blue !important }
              p { margin-top: 1px } p { margin-top: 2px }
            </style>
            <p id=a class=x>a</p><p id=b class=imp>b</p><p id=c class=imp style="color: purple; margin-top: 3px">c</p>
            """);

        Assert.Equal("rgb(255, 0, 0)", Style(styles, document, "a").Color("color").ToString());
        Assert.Equal("rgb(0, 0, 255)", Style(styles, document, "b").Color("color").ToString()); // !important wins over the id
        Assert.Equal("rgb(0, 0, 255)", Style(styles, document, "c").Color("color").ToString()); // and over the style attribute
        Assert.Equal(1.5, Points(Style(styles, document, "a"), "margin-top"), 6); // the later of equals
        Assert.Equal(2.25, Points(Style(styles, document, "c"), "margin-top"), 6); // the style attribute
    }

    [Fact]
    public void Inherited_properties_pass_down_computed_values_and_others_start_again()
    {
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <style>
              #o { color: teal; font-size: 20px; line-height: 1.5; padding: 4px; width: 50%; letter-spacing: 1em }
              #i { font-size: 2em }
            </style>
            <div id=o><div id=i>x</div></div>
            """);

        ComputedStyle outer = Style(styles, document, "o"), inner = Style(styles, document, "i");
        Assert.Equal("rgb(0, 128, 128)", inner.Color("color").ToString());
        Assert.Equal(30, inner.FontSize, 6); // 2em of 15pt
        Assert.Equal(1.5, ((NumberValue)inner["line-height"]).Number); // a number inherits as a number
        Assert.Equal(15, Points(inner, "letter-spacing"), 6); // 1em computed on the outer, inherited as a length
        Assert.Equal(0, Points(inner, "padding-top"));
        Assert.Equal(50, ((LengthValue)outer["width"]).Percent); // percentages wait for layout
        Assert.Equal("auto", inner.Keyword("width"));
    }

    [Fact]
    public void Shorthands_set_their_longhands()
    {
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <style>
              #a { margin: 1px 2px 3px; border: 2px dashed red; border-left: none }
              #b { font: italic bold 12px/2 Georgia, "Times New Roman", serif; background: #eee url(bg.png) no-repeat }
              #c { list-style: square inside; text-decoration: underline dotted blue; page-break-before: always; page-break-inside: avoid }
            </style>
            <p id=a>a</p><p id=b>b</p><ul><li id=c>c</ul>
            """);

        ComputedStyle a = Style(styles, document, "a");
        Assert.Equal([0.75, 1.5, 2.25, 1.5], new[] { "top", "right", "bottom", "left" }.Select(side => Points(a, $"margin-{side}")));
        Assert.Equal("dashed", a.Keyword("border-top-style"));
        Assert.Equal(1.5, Points(a, "border-top-width"), 6);
        Assert.Equal("rgb(255, 0, 0)", a.Color("border-top-color").ToString());
        Assert.Equal(0, Points(a, "border-left-width")); // no style, no width
        ComputedStyle b = Style(styles, document, "b");
        Assert.Equal(("italic", 700d, 9d, 2d), (b.Keyword("font-style"), ((NumberValue)b["font-weight"]).Number, b.FontSize, ((NumberValue)b["line-height"]).Number));
        Assert.Equal(["\"Georgia\"", "\"Times New Roman\"", "serif"], ((ListValue)b["font-family"]).Items.Select(i => i.ToString()));
        Assert.Equal("rgb(238, 238, 238)", b.Color("background-color").ToString());
        Assert.Equal("url(bg.png)", b["background-image"].ToString());
        ComputedStyle c = Style(styles, document, "c");
        Assert.Equal(("square", "inside"), (c.Keyword("list-style-type"), c.Keyword("list-style-position")));
        Assert.Equal("underline", c["text-decoration-line"].ToString());
        Assert.Equal(("dotted", "rgb(0, 0, 255)"), (c.Keyword("text-decoration-style"), c.Color("text-decoration-color").ToString()));
        Assert.Equal(("page", "avoid"), (c.Keyword("break-before"), c.Keyword("break-inside")));
    }

    [Fact]
    public void Var_and_calc_compute_as_css_values_says()
    {
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <style>
              :root { --gap: 10px; --brand: #c00; --pad: var(--gap) }
              #a { padding: var(--pad); color: var(--brand); width: calc(100% - 2 * var(--gap)); margin-top: var(--missing, 4px) }
              #b { color: var(--missing); margin: var(--nothing) }
            </style>
            <div id=a>a</div><div id=b>b</div>
            """);

        ComputedStyle a = Style(styles, document, "a");
        Assert.Equal(7.5, Points(a, "padding-left"), 6);
        Assert.Equal("rgb(204, 0, 0)", a.Color("color").ToString());
        Assert.Equal((-15d, 100d), (((LengthValue)a["width"]).Points, ((LengthValue)a["width"]).Percent));
        Assert.Equal(3, Points(a, "margin-top"), 6);
        ComputedStyle b = Style(styles, document, "b");
        Assert.Equal("rgb(0, 0, 0)", b.Color("color").ToString()); // invalid once substituted: inherited
        Assert.Equal(0, Points(b, "margin-left")); // and initial for what doesn't inherit
    }

    [Fact]
    public void Presentational_hints_count_for_little_and_currentcolor_follows_the_color()
    {
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <style>#c2 { padding: 0 } td { color: navy }</style>
            <table id=t width=80% cellspacing=0 cellpadding=5 border=1 bgcolor=#ffe><tr><td id=c1 align=right valign=top width=40>a<td id=c2 nowrap>b</table>
            <font id=f color=red size=+1 face="Arial, sans">x</font>
            """);

        ComputedStyle table = Style(styles, document, "t");
        Assert.Equal(80, ((LengthValue)table["width"]).Percent);
        Assert.Equal(0, ((LengthValue)((ListValue)table["border-spacing"]).Items[0]).Points);
        Assert.Equal("rgb(255, 255, 238)", table.Color("background-color").ToString());
        Assert.Equal(("outset", 0.75), (table.Keyword("border-top-style"), Points(table, "border-top-width")));
        ComputedStyle c1 = Style(styles, document, "c1");
        Assert.Equal(3.75, Points(c1, "padding-left"), 6); // cellpadding 5
        Assert.Equal(("right", "top", 30d), (c1.Keyword("text-align"), c1.Keyword("vertical-align"), Points(c1, "width")));
        Assert.Equal(("inset", "rgb(128, 128, 128)"), (c1.Keyword("border-top-style"), c1.Color("border-top-color").ToString())); // the table's border
        ComputedStyle c2 = Style(styles, document, "c2");
        Assert.Equal(0, Points(c2, "padding-left")); // the author's rule wins over the hint
        Assert.Equal("nowrap", c2.Keyword("white-space"));
        Assert.Equal("rgb(0, 0, 128)", c2.Color("text-decoration-color").ToString()); // currentcolor
        ComputedStyle f = Style(styles, document, "f");
        Assert.Equal(("rgb(255, 0, 0)", 14.4), (f.Color("color").ToString(), f.FontSize)); // size 4: large, 6/5 of 16px, as WeasyPrint has it
        Assert.Equal(["\"Arial\"", "\"sans\""], ((ListValue)f["font-family"]).Items.Select(i => i.ToString()));
    }

    [Fact]
    public void Pseudo_elements_get_styles_of_their_own_and_floats_become_blocks()
    {
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <style>
              #a::before { content: "Note: " counter(n) " " attr(title); color: red }
              #a::after { content: none }
              #b { float: footnote } #c { position: fixed; display: inline } #d { position: running(header) }
            </style>
            <p id=a title=t>a</p><span id=b>b</span><span id=c>c</span><div id=d>d</div>
            """);

        ElementStyles a = styles.Styles(document.GetElementById("a")!);
        Assert.Equal("\"Note: \" counter(n) \" \" attr(title)", a.PseudoElements["before"]["content"].ToString());
        Assert.Equal("rgb(255, 0, 0)", a.PseudoElements["before"].Color("color").ToString());
        Assert.Equal("none", a.PseudoElements["after"].Keyword("content"));
        Assert.Equal("normal", a.Element.Keyword("content"));
        Assert.Equal("footnote", Style(styles, document, "b").Keyword("float"));
        Assert.Equal("block", Style(styles, document, "c").Display);
        Assert.Equal("running(\"header\")", Style(styles, document, "d")["position"].ToString());
    }

    [Fact]
    public void Linked_and_media_specific_sheets_and_what_is_wrong_is_warned_about()
    {
        var files = new Dictionary<string, string> { ["file:///doc/print.css"] = "p { color: green }" };
        var (document, styles) = Resolve("""
            <!DOCTYPE html>
            <link rel=stylesheet href=print.css media=print>
            <link rel=stylesheet href=missing.css>
            <style media=screen>p { color: red }</style>
            <style>p { colour: red; width: 10pxx; display: grid }</style>
            <p id=p>x</p>
            """, uri => files.GetValueOrDefault(uri.AbsoluteUri));

        Assert.Equal("rgb(0, 128, 0)", Style(styles, document, "p").Color("color").ToString());
        Assert.Equal("grid", Style(styles, document, "p").Display); // refused later, by layout
        Assert.Contains(styles.Warnings, w => w.Contains("colour", StringComparison.Ordinal));
        Assert.Contains(styles.Warnings, w => w.Contains("width: 10pxx", StringComparison.Ordinal));
        Assert.Contains(styles.Warnings, w => w.Contains("missing.css", StringComparison.Ordinal));
    }
}
