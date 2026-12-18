using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>
/// The XSL-FO front end: XSLT into an FO tree, elements outside the supported part refused by name,
/// and properties computed as XSL 1.1 says: units, inheritance, initial values, shorthands, corresponding properties.
/// </summary>
public class FoDocumentTests
{
    private const string Fo = "http://www.w3.org/1999/XSL/Format";

    private static FoDocument Load(string body, FoOptions? options = null) =>
        FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(
            $"""
            <fo:root xmlns:fo="{Fo}">
              <fo:layout-master-set><fo:simple-page-master master-name="A4" page-width="210mm" page-height="297mm"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="A4"><fo:flow flow-name="xsl-region-body">{body}</fo:flow></fo:page-sequence>
            </fo:root>
            """)), options);

    // The first element with this name, depth first.
    private static FoElement Find(FoElement element, string name) =>
        element.Name == name ? element : element.Elements.Select(child => Find(child, name)).FirstOrDefault(found => found is not null)!;

    private static FoElement Block(string attributes, FoOptions? options = null) => Find(Load($"<fo:block {attributes}>x</fo:block>", options).Root, "block");

    [Fact]
    public void Elements_with_the_same_properties_under_the_same_ones_share_what_is_computed()
    {
        string cells = string.Concat(Enumerable.Repeat("<fo:block padding='2pt' font-size='150%'>x</fo:block>", 40));
        FoElement flow = Find(Load($"<fo:block font-size='10pt'>{cells}</fo:block><fo:block font-size='20pt'>{cells}</fo:block><fo:block id='a'/><fo:block id='b'/>").Root, "flow");
        FoElement[] small = [.. flow.Elements.First().Elements], large = [.. flow.Elements.ElementAt(1).Elements];

        Assert.All(small, block => Assert.Same(small[0].Style, block.Style));
        Assert.Same(FoBox.Of(small[0]), FoBox.Of(small[39]));
        Assert.All(small, block => Assert.Equal(15, block.FontSize));
        Assert.All(large, block => Assert.Equal(30, block.FontSize)); // the same attributes under another size

        Assert.Equal(["a", "b"], flow.Elements.Skip(2).Select(block => block.Get("id")));
        Assert.Equal("/root/page-sequence[1]/flow[1]/block[2]/block[40]", large[39].Path); // each still says where it is
    }

    [Fact]
    public void What_is_not_supported_is_warned_about_for_each_element_that_has_it()
    {
        IReadOnlyList<string> warnings = Load("<fo:block glyph-orientation-horizontal='90'>x</fo:block><fo:block glyph-orientation-horizontal='90'>y</fo:block>").Warnings;

        Assert.Equal(2, warnings.Count);
        Assert.Contains("block[1]", warnings[0], StringComparison.Ordinal);
        Assert.Contains("block[2]", warnings[1], StringComparison.Ordinal);
    }

    [Fact]
    public void A_stylesheet_turns_xml_into_a_tree_of_formatting_objects()
    {
        string folder = Directory.CreateTempSubdirectory("pdfomnibus-xslt").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "page.xsl"), $"""
                <xsl:stylesheet version="1.1" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="{Fo}">
                  <xsl:include href="layout.xsl"/>
                  <xsl:template match="/order">
                    <fo:root>
                      <xsl:call-template name="masters"/>
                      <fo:page-sequence master-reference="A4">
                        <fo:flow flow-name="xsl-region-body">
                          <xsl:for-each select="item"><fo:block font-size="10pt"><xsl:value-of select="@name"/></fo:block></xsl:for-each>
                        </fo:flow>
                      </fo:page-sequence>
                    </fo:root>
                  </xsl:template>
                </xsl:stylesheet>
                """);
            File.WriteAllText(Path.Combine(folder, "layout.xsl"), $"""
                <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform" xmlns:fo="{Fo}">
                  <xsl:template name="masters">
                    <fo:layout-master-set><fo:simple-page-master master-name="A4"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
                  </xsl:template>
                </xsl:stylesheet>
                """);
            using var xml = new MemoryStream("<order><item name='Paper'/><item name='Pens'/></order>"u8.ToArray());

            FoDocument document = FoDocument.Transform(xml, Path.Combine(folder, "page.xsl"));

            Assert.Equal(["layout-master-set", "page-sequence"], document.Root.Elements.Select(e => e.Name));
            FoElement flow = Find(document.Root, "flow");
            Assert.Equal(["Paper", "Pens"], flow.ElementsNamed("block").Select(b => string.Concat(b.Children.OfType<FoText>().Select(t => t.Text))));
            Assert.Equal("/root/page-sequence[1]/flow[1]/block[2]", flow.ElementsNamed("block").Last().Path);
            Assert.Empty(document.Warnings);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("<fo:float><fo:block/></fo:float>", "fo:float isn't supported")]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>", "isn't supported")]
    public void Elements_outside_the_supported_part_are_refused_by_name(string body, string message)
    {
        var error = Assert.Throws<FoException>(() => Load(body));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Contains("/root/page-sequence[1]/flow[1]", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_property_PdfOmnibus_doesnt_know_is_left_out_with_a_warning_once()
    {
        FoDocument document = Load("<fo:block font-variant='small-caps'>a</fo:block><fo:block font-variant='small-caps'>b</fo:block>");

        Assert.Equal(2, document.Warnings.Count); // one per element, each naming where
        Assert.All(document.Warnings, w => Assert.Contains("font-variant isn't supported", w, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("25.4mm", 72)]
    [InlineData("2.54cm", 72)]
    [InlineData("1in", 72)]
    [InlineData("12pc", 144)]
    [InlineData("96px", 72)]
    [InlineData("-3.5pt", -3.5)]
    [InlineData("0", 0)]
    [InlineData("1.5em", 15)] // of the element's own font size
    public void Lengths_are_points_whatever_their_unit(string value, double points)
    {
        FoElement block = Block($"font-size='10pt' margin-left='{value}'");

        Assert.Equal(points, block.Length("margin-left")!.Value.Value, 6);
    }

    [Fact]
    public void A_percentage_stays_one_until_the_layout_knows_of_what()
    {
        FoLength width = Block("width='25%'").Length("width")!.Value;

        Assert.True(width.IsPercent);
        Assert.Equal(50, width.Resolve(200));
        Assert.Null(Block("").Length("width")); // auto
    }

    [Fact]
    public void Font_sizes_inherit_and_relative_sizes_follow_the_parents()
    {
        FoElement outer = Find(Load(
            "<fo:block font-size='10pt'><fo:block font-size='150%'><fo:inline font-size='1.2em'>a</fo:inline><fo:inline font-size='larger'>b</fo:inline></fo:block><fo:block>c</fo:block></fo:block>").Root, "block");
        FoElement[] inner = [.. outer.ElementsNamed("block")];
        FoElement[] inlines = [.. inner[0].ElementsNamed("inline")];

        Assert.Equal(10, outer.FontSize);
        Assert.Equal(15, inner[0].FontSize, 6);
        Assert.Equal(18, inlines[0].FontSize, 6);
        Assert.Equal(18, inlines[1].FontSize, 6);
        Assert.Equal(10, inner[1].FontSize); // inherited
        Assert.Equal(10, Block("").FontSize); // medium, Antenna House's 10pt
        Assert.Equal(9, Block("", new FoOptions { FontSize = 9 }).FontSize);
    }

    [Fact]
    public void Inherited_properties_pass_down_and_others_start_from_their_initial_value()
    {
        FoElement outer = Find(Load("<fo:block color='#cc0000' padding-top='4pt' text-align='center'><fo:block>x</fo:block></fo:block>").Root, "block");
        FoElement inner = outer.ElementsNamed("block").Single();

        Assert.Equal("#cc0000", inner.Get("color"));
        Assert.Equal("center", inner.Get("text-align"));
        Assert.Equal("0pt", inner.Get("padding-top")); // not inherited
        Assert.Equal("start", Block("").Get("text-align"));
        Assert.Equal("serif", Block("").Get("font-family"));
    }

    [Theory]
    [InlineData("padding='1pt'", 1, 1, 1, 1)]
    [InlineData("padding='1pt 2pt'", 1, 2, 1, 2)]
    [InlineData("padding='1pt 2pt 3pt'", 1, 2, 3, 2)]
    [InlineData("padding='1pt 2pt 3pt 4pt'", 1, 2, 3, 4)]
    public void Padding_with_one_to_four_values_sets_top_right_bottom_left(string attribute, double top, double right, double bottom, double left)
    {
        FoElement block = Block(attribute);

        Assert.Equal(new[] { top, right, bottom, left }, new[] { "top", "right", "bottom", "left" }.Select(side => block.Points($"padding-{side}")));
        Assert.Equal(top, block.Points("padding-before")); // and the corresponding relative property
        Assert.Equal(left, block.Points("padding-start"));
    }

    [Fact]
    public void A_border_shorthand_sets_every_side_and_more_precise_properties_win()
    {
        FoElement block = Block("border='0.5pt solid red' border-top='2pt dashed' border-bottom-width='1pt' border-left-color='#0000ff'");

        Assert.Equal(2, block.BorderWidth("top"));
        Assert.Equal("dashed", block.Get("border-top-style"));
        Assert.Equal(1, block.BorderWidth("bottom"));
        Assert.Equal(0.5, block.BorderWidth("right"));
        Assert.Equal(Color.Rgb(0, 0, 1), block.Color("border-left-color"));
        Assert.Equal(Color.Rgb(1, 0, 0), block.Color("border-right-color"));
        Assert.Equal(Color.Rgb(0, 0, 0), block.Color("border-top-color")); // border-top set no color: the color property's
    }

    [Fact]
    public void Absolute_properties_win_over_relative_ones_unless_only_a_shorthand_set_them()
    {
        Assert.Equal(3, Block("padding-top='3pt' padding-before='7pt'").Points("padding-before"));
        Assert.Equal(7, Block("padding='3pt' padding-before='7pt'").Points("padding-top"));
        Assert.Equal(2, Block("padding-start='2pt'").Points("padding-left"));
    }

    [Fact]
    public void Border_widths_follow_their_style_and_the_formatters_keywords()
    {
        var options = new FoOptions { ThinBorder = 0.25 };

        Assert.Equal(0, Block("border-top-width='4pt'").BorderWidth("top")); // style none
        Assert.Equal(3, Block("border-top-style='solid'").BorderWidth("top")); // medium, Antenna House's 3pt
        Assert.Equal(0.25, Block("border-top-style='solid' border-top-width='thin'", options).BorderWidth("top"));
    }

    [Theory]
    [InlineData("#ccc", 0.8, 0.8, 0.8)]
    [InlineData("#cccccc", 0.8, 0.8, 0.8)]
    [InlineData("black", 0, 0, 0)]
    [InlineData("rgb(255, 0, 0)", 1, 0, 0)]
    [InlineData("rgb(0%, 100%, 0%)", 0, 1, 0)]
    public void Colors_are_read_in_every_form(string value, double red, double green, double blue)
    {
        Assert.Equal(Color.Rgb(red, green, blue), Block($"color='{value}'").Color("color"));
    }

    [Fact]
    public void Transparent_is_no_color_and_anything_else_is_refused()
    {
        Assert.Null(Block("background-color='transparent'").Color("background-color"));
        Assert.Throws<FoException>(() => Block("color='cornsilk3'").Color("color"));
    }

    [Fact]
    public void Weights_and_styles_give_the_face_to_use()
    {
        FoElement outer = Find(Load("<fo:block font-weight='300'><fo:block font-weight='bolder' font-style='oblique'>x</fo:block></fo:block>").Root, "block");
        FoElement inner = outer.ElementsNamed("block").Single();

        Assert.Equal(FontStyle.Regular, outer.FontStyle);
        Assert.Equal(400, inner.FontWeight);
        Assert.Equal(FontStyle.Italic, inner.FontStyle);
        Assert.Equal(FontStyle.Bold, Block("font-weight='bold'").FontStyle);
        Assert.Equal(FontStyle.BoldItalic, Block("font-weight='600' font-style='italic'").FontStyle);
    }

    [Fact]
    public void Characters_a_font_lacks_come_from_the_next_family_in_the_list_that_has_them()
    {
        string fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");
        var registry = new FontRegistry()
            .AddFile("Test", FontStyle.Regular, Path.Combine(fonts, "PdfLibTest-Regular.ttf"))
            .AddFile("Noto", FontStyle.Regular, Path.Combine(fonts, "noto", "NotoSans-Regular.ttf"));
        string fo = """
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set><fo:simple-page-master master-name="m" page-width="200pt" page-height="100pt"><fo:region-body/></fo:simple-page-master></fo:layout-master-set>
              <fo:page-sequence master-reference="m"><fo:flow flow-name="xsl-region-body"><fo:block font-family="Test, Noto">AB Жж</fo:block></fo:flow></fo:page-sequence>
            </fo:root>
            """;
        var document = new PdfDocument();
        var formatter = new FoFormatter(FoDocument.Load(new MemoryStream(Encoding.UTF8.GetBytes(fo))), registry);
        formatter.Format(document);
        using var stream = new MemoryStream();
        document.Save(stream);

        var letters = PdfDocument.Open(stream.ToArray()).Pages[0].GetLetters();
        Assert.Contains("PdfLibTest", letters.First(l => l.Text == "A").FontName, StringComparison.Ordinal);
        Assert.Contains("NotoSans", letters.First(l => l.Text == "Ж").FontName, StringComparison.Ordinal);
        Assert.DoesNotContain(formatter.Warnings, w => w.Contains("U+0416", StringComparison.Ordinal));
    }

    [Fact]
    public void Generic_families_are_what_the_options_say_when_a_resolver_has_them()
    {
        var registry = new FontRegistry().AddFile("Noto Sans", FontStyle.Regular, Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto", "NotoSans-Regular.ttf"));
        var selector = new FoFontSelector(new PdfDocument(), registry) { GenericFamilies = new Dictionary<string, string> { ["serif"] = "Noto Sans" } };

        Assert.Equal("NotoSans-Regular", selector.Select("serif", FontStyle.Regular).FontName.Split('+')[^1]);
        Assert.Equal("Courier", selector.Select("monospace", FontStyle.Regular).FontName); // not mapped: the standard font
    }

    [Fact]
    public void Font_families_are_tried_in_order_then_standard_and_generic_ones()
    {
        string fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts", "noto");
        var registry = new FontRegistry().AddFile("Noto Sans", FontStyle.Regular, Path.Combine(fonts, "NotoSans-Regular.ttf"));
        var selector = new FoFontSelector(new PdfDocument(), registry);

        Font noto = selector.Select("'Missing', \"Noto Sans\", serif", FontStyle.Regular);
        Assert.IsType<PdfFont>(noto);
        Assert.Same(noto, selector.Select("Noto Sans", FontStyle.Regular)); // embedded once
        Assert.Same(noto, selector.Select("Noto Sans, serif", FontStyle.Bold)); // no bold Noto: its regular face, as CSS matches faces
        Assert.Contains(selector.Warnings, w => w.Contains("no Bold face", StringComparison.Ordinal));
        Assert.Equal("Courier", selector.Select("monospace", FontStyle.Regular).FontName);
        Assert.Equal("Helvetica-Oblique", selector.Select("Nothing", FontStyle.Italic).FontName);
        Assert.Contains(selector.Warnings, w => w.Contains("Nothing", StringComparison.Ordinal));
    }
}
