using System.Text;
using PdfOmnibus.Fonts;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Fallback fonts for form fields (<see cref="PdfForm.FallbackFonts"/>): a value neither the field's own font nor
/// Helvetica can show, such as Chinese or Greek text, is drawn in the first fallback font that has every character,
/// embedded and subset. The script font comes from tools/fixtures/make_script_font.py.
/// </summary>
public class FormFallbackFontTests
{
    private static readonly string Fonts = Path.Combine(AppContext.BaseDirectory, "Fixtures", "fonts");

    private static FontSource Scripts() => new(File.ReadAllBytes(Path.Combine(Fonts, "PdfOmnibusTestScripts-Regular.ttf")));

    private static FontSource Noto() => new(File.ReadAllBytes(Path.Combine(Fonts, "noto", "NotoSans-Regular.ttf")));

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    // A new document with one text field, the fallback fonts given, and the value set.
    private static PdfDocument Filled(string value, params FontSource[] fallbacks)
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        foreach (FontSource font in fallbacks)
        {
            document.Form.FallbackFonts.Add(font);
        }

        document.Form.AddTextField("name", page, 20, 40, 200, 20).Value = value;
        return document;
    }

    private static PdfStream Appearance(PdfDocument document, PdfDictionary widget) =>
        (PdfStream)document.Objects.Resolve((PdfReference)((PdfDictionary)widget["AP"]!)["N"]!);

    // The text an appearance stream draws, through the content interpreter and the font's ToUnicode map.
    private static string AppearanceText(PdfDocument document, PdfDictionary widget)
    {
        PdfStream appearance = Appearance(document, widget);
        var collector = new TextCollector();
        new ContentInterpreter(document.Objects, collector).Run(appearance.GetDecodedData(), (PdfDictionary)appearance.Dictionary["Resources"]!, Matrix.Identity);
        return collector.Text.ToString();
    }

    // The /BaseFont of the one font an appearance draws with.
    private static string AppearanceFont(PdfDocument document, PdfDictionary widget)
    {
        var fonts = (PdfDictionary)((PdfDictionary)Appearance(document, widget).Dictionary["Resources"]!)["Font"]!;
        var font = document.Objects.Resolve<PdfDictionary>(Assert.Single(fonts).Value)!;
        return document.Objects.Resolve<PdfName>(font["BaseFont"])!.Value;
    }

    private sealed class TextCollector : IContentListener
    {
        public StringBuilder Text { get; } = new();

        public void ShowText(TextEvent text) => Text.Append(text.Text);
    }

    [Fact]
    public void Chinese_text_is_drawn_in_a_fallback_font_embedded_as_a_subset()
    {
        PdfDocument read = Reopened(Filled("李雷 A", Scripts()));

        PdfDictionary widget = read.Form["name"]!.Widgets[0];
        Assert.False(read.Form.NeedAppearances);
        Assert.Equal("李雷 A", AppearanceText(read, widget));
        Assert.Matches("^[A-Z]{6}\\+PdfOmnibusTestScripts-Regular$", AppearanceFont(read, widget));
    }

    [Fact]
    public void The_first_fallback_font_with_every_character_draws_the_value()
    {
        PdfDocument document = Filled("Ωμέγα", Noto(), Scripts());
        PdfPage page = document.Pages[0];
        document.Form.AddTextField("chinese", page, 20, 80, 200, 20).Value = "李雷";
        document.Form.AddTextField("cyrillic", page, 20, 120, 200, 20).Value = "Ж";
        PdfDocument read = Reopened(document);

        Assert.False(read.Form.NeedAppearances);
        Assert.EndsWith("+NotoSans-Regular", AppearanceFont(read, read.Form["name"]!.Widgets[0]), StringComparison.Ordinal);
        Assert.EndsWith("+PdfOmnibusTestScripts-Regular", AppearanceFont(read, read.Form["chinese"]!.Widgets[0]), StringComparison.Ordinal);
        Assert.EndsWith("+NotoSans-Regular", AppearanceFont(read, read.Form["cyrillic"]!.Widgets[0]), StringComparison.Ordinal); // both have it: the first wins
        Assert.Equal("Ωμέγα", AppearanceText(read, read.Form["name"]!.Widgets[0]));
    }

    [Fact]
    public void Text_the_fields_own_font_shows_is_not_drawn_in_a_fallback_font()
    {
        PdfDocument read = Reopened(Filled("Café A", Scripts()));

        Assert.Equal("Helvetica", AppearanceFont(read, read.Form["name"]!.Widgets[0]));
    }

    [Theory]
    [InlineData("\u05D0")] // Hebrew: right to left
    [InlineData("\u0628")] // Arabic: right to left, and letters join
    [InlineData("\u0915")] // Devanagari: needs shaping
    [InlineData("\u0E01")] // Thai: marks need placing
    [InlineData("李\u200D雷")] // a zero width joiner asks for shaping
    public void Text_that_needs_shaping_or_runs_right_to_left_is_left_to_viewers(string value)
    {
        PdfDocument read = Reopened(Filled(value, Scripts())); // the font has these letters

        Assert.True(read.Form.NeedAppearances);
        Assert.False(((PdfDictionary)read.Form["name"]!.Widgets[0]["AP"]!).ContainsKey("N"));
        Assert.Equal(value, Assert.IsType<PdfTextField>(read.Form["name"]).Value);
    }

    [Fact]
    public void A_value_no_one_fallback_font_can_show_whole_is_left_to_viewers()
    {
        PdfDocument read = Reopened(Filled("李 Ω", Noto(), Scripts())); // Noto has no Chinese, the script font no Greek

        Assert.True(read.Form.NeedAppearances);
    }

    [Fact]
    public void A_fallback_font_is_embedded_only_once_a_value_needs_it()
    {
        PdfDocument document = Filled("Ada", Scripts());

        Assert.DoesNotContain(document.Objects.Entries, entry =>
            entry.Value is PdfDictionary { } font && font["Subtype"] is PdfName { Value: "Type0" });
    }

    [Fact]
    public void Each_value_of_an_opened_form_can_use_a_fallback_font()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "forms", "reportlab.pdf"));
        document.Form.FallbackFonts.Add(Noto());
        Assert.IsType<PdfTextField>(document.Form["name"]).Value = "Ωμέγα";
        PdfDocument read = Reopened(document);

        Assert.False(read.Form.NeedAppearances);
        Assert.Equal("Ωμέγα", AppearanceText(read, read.Form["name"]!.Widgets[0]));
    }

    [Fact]
    public void A_value_in_a_fallback_font_is_flattened_into_the_page()
    {
        PdfDocument document = Reopened(Filled("李雷", Scripts()));

        Assert.Equal(1, document.Form.Flatten());
        PdfDocument read = Reopened(document);

        Assert.Empty(read.Form.Fields);
        Assert.Equal("李雷", read.Pages[0].ExtractText().Trim());
    }

    [Fact]
    public void Only_OpenType_fonts_can_be_fallback_fonts()
    {
        var document = new PdfDocument();

        Assert.Throws<ArgumentNullException>(() => document.Form.FallbackFonts.Add(null!));
        Assert.Throws<FormatException>(() => document.Form.FallbackFonts.Add(new FontSource([1, 2, 3, 4])));
        Assert.Empty(document.Form.FallbackFonts);
    }
}
