using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Tests;

/// <summary>Text state, positioning and the ' and " operators (ISO 32000-1, 9.3, 9.4.2, 9.4.3).</summary>
public class TextStateTests
{
    private static ContentBuilder NewContent() => new PdfDocument().AddPage().Content;

    private static ContentBuilder InText() => NewContent().BeginText().SetFont(StandardFont.Helvetica, 10);

    private static string Text(ContentBuilder content) => Encoding.ASCII.GetString(content.ToArray());

    // ---------------------------------------------------------------- text state (9.3)

    [Fact]
    public void Text_state_operators_write_their_value() =>
        Assert.Equal("0.5 Tc\n2 Tw\n50 Tz\n14 TL\n-3 Ts\n",
            Text(NewContent()
                .SetCharacterSpacing(0.5).SetWordSpacing(2).SetHorizontalScaling(50).SetLeading(14).SetTextRise(-3)));

    [Theory]
    [InlineData(TextRenderingMode.Fill, "0 Tr\n")]
    [InlineData(TextRenderingMode.Stroke, "1 Tr\n")]
    [InlineData(TextRenderingMode.FillAndStroke, "2 Tr\n")]
    [InlineData(TextRenderingMode.Invisible, "3 Tr\n")]
    [InlineData(TextRenderingMode.FillAndClip, "4 Tr\n")]
    [InlineData(TextRenderingMode.StrokeAndClip, "5 Tr\n")]
    [InlineData(TextRenderingMode.FillStrokeAndClip, "6 Tr\n")]
    [InlineData(TextRenderingMode.Clip, "7 Tr\n")]
    public void Rendering_mode_writes_Tr(TextRenderingMode mode, string expected) =>
        Assert.Equal(expected, Text(NewContent().SetTextRenderingMode(mode)));

    [Fact]
    public void Undefined_rendering_mode_throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NewContent().SetTextRenderingMode((TextRenderingMode)8));

    [Fact]
    public void Text_state_is_allowed_in_text_objects_but_not_in_a_path()
    {
        Assert.Equal("BT\n12 TL\n1 Tr\nET\n",
            Text(NewContent().BeginText().SetLeading(12).SetTextRenderingMode(TextRenderingMode.Stroke).EndText()));
        Assert.Throws<InvalidOperationException>(() => NewContent().MoveTo(0, 0).SetLeading(12));
        Assert.Throws<InvalidOperationException>(() => NewContent().MoveTo(0, 0).SetCharacterSpacing(1));
    }

    // ---------------------------------------------------------------- positioning (9.4.2)

    [Fact]
    public void Text_matrix_writes_Tm() =>
        Assert.Equal("BT\n1 0 0 1 72 700 Tm\nET\n", Text(NewContent().BeginText().SetTextMatrix(1, 0, 0, 1, 72, 700).EndText()));

    [Fact]
    public void Next_line_writes_T_star() =>
        Assert.Equal("BT\nT*\nET\n", Text(NewContent().BeginText().NextLine().EndText()));

    [Fact]
    public void Positioning_needs_a_text_object()
    {
        Assert.Throws<InvalidOperationException>(() => NewContent().SetTextMatrix(1, 0, 0, 1, 0, 0));
        Assert.Throws<InvalidOperationException>(() => NewContent().NextLine());
    }

    // ---------------------------------------------------------------- showing (9.4.3)

    [Fact]
    public void Quote_moves_to_the_next_line_and_shows_text() =>
        Assert.EndsWith("(Line 2) '\nET\n", Text(InText().NextLineAndShowText("Line 2").EndText()));

    [Fact]
    public void Double_quote_sets_spacing_first() =>
        Assert.EndsWith("2 0.5 (Line 3) \"\nET\n",
            Text(InText().NextLineAndShowText("Line 3", wordSpacing: 2, characterSpacing: 0.5).EndText()));

    [Fact]
    public void Showing_text_needs_a_font_and_a_text_object()
    {
        var error = Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().NextLineAndShowText("x"));
        Assert.Contains("SetFont() before NextLineAndShowText()", error.Message);
        Assert.Throws<InvalidOperationException>(() => NewContent().SetFont(StandardFont.Helvetica, 10).NextLineAndShowText("x"));
        Assert.Throws<InvalidOperationException>(() => NewContent().BeginText().NextLineAndShowText("x", 1, 1));
    }

    [Fact]
    public void Quote_operators_escape_text_like_ShowText() =>
        Assert.EndsWith("(a\\(b\\)) '\nET\n", Text(InText().NextLineAndShowText("a(b)").EndText()));

    // ---------------------------------------------------------------- whole files

    [Fact]
    public void Multi_line_text_saves_as_a_valid_file()
    {
        var document = new PdfDocument { CompressContent = false };
        document.AddPage().Content
            .BeginText()
            .SetFont(StandardFont.Helvetica, 12).SetLeading(16)
            .SetTextMatrix(1, 0, 0, 1, 72, 700)
            .ShowText("First line")
            .NextLineAndShowText("Second line")
            .NextLineAndShowText("Third line", wordSpacing: 4, characterSpacing: 1)
            .SetTextRise(4).ShowText("up")
            .EndText();

        string pdf = PdfAssert.SaveAndCheck(document);
        Assert.Contains("16 TL\n1 0 0 1 72 700 Tm\n(First line) Tj\n(Second line) '\n4 1 (Third line) \"\n4 Ts\n(up) Tj\n", pdf);
    }
}
