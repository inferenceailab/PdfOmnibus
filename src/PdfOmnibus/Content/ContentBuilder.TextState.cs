using PdfOmnibus.Fonts;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Content;

/// <summary>
/// Text state operators (ISO 32000-1, 9.3, Table 105): font, spacing, scaling, leading, rise and
/// rendering mode. They are allowed at page level and inside text objects, they stay in effect
/// across text objects, and they are part of the graphics state, so <see cref="RestoreState"/>
/// brings back the previous values. Spacing values are in unscaled text space units: points,
/// before the font size and horizontal scaling are applied.
/// </summary>
public sealed partial class ContentBuilder
{
    /// <summary>
    /// <c>Tf</c>: selects a font and size in points (9.3.1). The font is part of the graphics
    /// state, so RestoreState() brings back the font that was selected before SaveState().
    /// </summary>
    public ContentBuilder SetFont(StandardFont font, double size) =>
        WriteFont(_resources.Font(font), size, embedded: null, standard: font);

    /// <summary>
    /// <c>Tf</c> with an embedded TrueType font (see <see cref="PdfDocument.EmbedFont(FontSource)"/>).
    /// Text shown with it can use any character the font has.
    /// </summary>
    public ContentBuilder SetFont(PdfFont font, double size)
    {
        ArgumentNullException.ThrowIfNull(font);
        return WriteFont(_resources.Font(font), size, font, standard: default);
    }

    /// <summary>
    /// <c>Tf</c> with either kind of font, for code that works with any <see cref="Font"/>, such as
    /// text layout: a standard font's metrics select that standard font.
    /// </summary>
    public ContentBuilder SetFont(Font font, double size) => font switch
    {
        StandardFontMetrics standard => SetFont(standard.Font, size),
        PdfFont embedded => SetFont(embedded, size),
        null => throw new ArgumentNullException(nameof(font)),
        _ => throw new ArgumentException($"Unknown kind of font: {font.GetType().Name}.", nameof(font)),
    };

    private ContentBuilder WriteFont(PdfName resource, double size, PdfFont? embedded, StandardFont standard)
    {
        Require("SetFont", Level.Page | Level.Text);
        if (size <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size), size, "Font size must be positive.");
        }

        resource.WriteTo(_output);
        _output.Write($" {PdfFormat.Real(size)} Tf\n");
        _state = _state with { FontSelected = true, EmbeddedFont = embedded, StandardFont = standard, FontSize = size };
        return this;
    }

    /// <summary><c>Tc</c>: extra space after every glyph (9.3.2). Negative values pull letters together. Default 0.</summary>
    public ContentBuilder SetCharacterSpacing(double spacing) =>
        WriteTextState(nameof(SetCharacterSpacing), "Tc", spacing);

    /// <summary>
    /// <c>Tw</c>: extra space after every space character (9.3.3). Default 0.
    /// It only applies to the single-byte code 32, so it works with the standard fonts but not
    /// with embedded fonts, whose codes are two bytes; those need TJ adjustments instead (Phase 5).
    /// </summary>
    public ContentBuilder SetWordSpacing(double spacing) =>
        WriteTextState(nameof(SetWordSpacing), "Tw", spacing);

    /// <summary><c>Tz</c>: stretches (above 100) or squeezes (below 100) glyphs horizontally, in percent (9.3.4). Default 100.</summary>
    public ContentBuilder SetHorizontalScaling(double percent) =>
        WriteTextState(nameof(SetHorizontalScaling), "Tz", percent);

    /// <summary>
    /// <c>TL</c>: the distance between baselines that <see cref="NextLine"/> and
    /// <see cref="NextLineAndShowText(string)"/> move down by (9.3.5). Default 0, so set it before using them.
    /// </summary>
    public ContentBuilder SetLeading(double leading) =>
        WriteTextState(nameof(SetLeading), "TL", leading);

    /// <summary><c>Ts</c>: moves the baseline up (positive) or down (negative), for superscripts and subscripts (9.3.7). Default 0.</summary>
    public ContentBuilder SetTextRise(double rise)
    {
        WriteTextState(nameof(SetTextRise), "Ts", rise);
        _state = _state with { TextRise = rise }; // ShowGlyphs raises glyphs from here
        return this;
    }

    /// <summary><c>Tr</c>: how glyphs are painted: filled, outlined, invisible or used for clipping (9.3.6).</summary>
    public ContentBuilder SetTextRenderingMode(TextRenderingMode mode) =>
        WriteTextState(nameof(SetTextRenderingMode), "Tr", (int)CheckDefined(mode, nameof(mode)));

    private ContentBuilder WriteTextState(string operation, string op, double operand)
    {
        Require(operation, Level.Page | Level.Text);
        WriteOperator(op, operand);
        return this;
    }
}
