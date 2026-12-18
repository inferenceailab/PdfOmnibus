using PdfOmnibus.Fonts;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Content;

/// <summary>A shift of one character in <see cref="ContentBuilder.ShowTextWithAdjustments"/>.</summary>
/// <param name="Index">The UTF-16 index of the character to move; the text's length moves whatever is shown next.</param>
/// <param name="Amount">
/// How far, in thousandths of the font size (glyph space units, like <see cref="Font.GetKerning(char, char)"/>):
/// negative pulls the character closer to the one before, positive pushes it away.
/// </param>
public readonly record struct TextAdjustment(int Index, double Amount);

/// <summary>
/// Text objects, positioning and showing operators (ISO 32000-1, 9.4, Tables 107–109). They are
/// only allowed between <see cref="BeginText"/> and <see cref="EndText"/>. The text state (font,
/// spacing, leading) lives in <c>ContentBuilder.TextState.cs</c>.
/// </summary>
/// <remarks>
/// Inside a text object, two matrices track position: the text matrix (where the next glyph goes,
/// moved along by every glyph shown) and the line matrix (the start of the current line, which
/// Td, T*, ' and " move from). BT resets both to the identity, so each text object starts at the origin.
/// </remarks>
public sealed partial class ContentBuilder
{
    /// <summary><c>BT</c>: starts a text object (9.4.1). Text can only be shown inside one.</summary>
    public ContentBuilder BeginText()
    {
        if (_level == Level.Text)
        {
            throw new InvalidOperationException("Text objects cannot be nested. Call EndText() first.");
        }

        Require(nameof(BeginText), Level.Page);
        _level = Level.Text;
        WriteOperator("BT");
        StartText();
        return this;
    }

    /// <summary><c>ET</c>: ends the current text object (9.4.1).</summary>
    public ContentBuilder EndText()
    {
        Require(nameof(EndText), Level.Text);
        RequireTagClosedInText();
        _level = Level.Page;
        WriteOperator("ET");
        return this;
    }

    // ---------------------------------------------------------------- Positioning (9.4.2)

    /// <summary>
    /// <c>Td</c>: moves to the start of the next line, offset by (tx, ty) from the start
    /// of the current line. The first Td in a text object is relative to (0, 0),
    /// so it works as an absolute position.
    /// </summary>
    public ContentBuilder MoveTextPosition(double tx, double ty)
    {
        Require(nameof(MoveTextPosition), Level.Text);
        WriteTextMove(tx, ty);
        return this;
    }

    /// <summary>
    /// <c>Tm</c>: replaces the text matrix and the line matrix with [a b c d e f]. Unlike Td it is
    /// absolute: <c>1 0 0 1 x y Tm</c> puts the next line at (x, y), and other values scale,
    /// rotate or skew the text like <see cref="Transform"/> does for everything else.
    /// </summary>
    public ContentBuilder SetTextMatrix(double a, double b, double c, double d, double e, double f)
    {
        Require(nameof(SetTextMatrix), Level.Text);
        WriteTextMatrix(a, b, c, d, e, f);
        return this;
    }

    /// <summary>
    /// <c>T*</c>: moves to the start of the next line, <see cref="SetLeading">leading</see> points down.
    /// The same as <c>0 -leading Td</c>.
    /// </summary>
    public ContentBuilder NextLine()
    {
        Require(nameof(NextLine), Level.Text);
        PlaceText();
        WriteOperator("T*");
        _lineKnown = false;
        return this;
    }

    // ---------------------------------------------------------------- Showing (9.4.3)

    /// <summary><c>Tj</c>: shows text at the current position.</summary>
    public ContentBuilder ShowText(string text) =>
        WriteShowText(nameof(ShowText), "Tj", text);

    /// <summary><c>'</c>: moves to the next line and shows text, like <see cref="NextLine"/> then <see cref="ShowText"/>.</summary>
    public ContentBuilder NextLineAndShowText(string text) =>
        WriteShowText(nameof(NextLineAndShowText), "'", text);

    /// <summary>
    /// <c>"</c>: sets word and character spacing, moves to the next line and shows text.
    /// The spacing stays in effect afterwards, as if set with <see cref="SetWordSpacing"/>
    /// and <see cref="SetCharacterSpacing"/>.
    /// </summary>
    public ContentBuilder NextLineAndShowText(string text, double wordSpacing, double characterSpacing) =>
        WriteShowText(nameof(NextLineAndShowText), "\"", text, wordSpacing, characterSpacing);

    /// <summary>
    /// <c>TJ</c>: shows text with some characters moved closer together or further apart (9.4.3), for
    /// kerning, or to justify text set in an embedded font, where word spacing doesn't apply:
    /// <code>
    /// content.ShowTextWithAdjustments("AVATAR", [new(1, -70), new(3, -70)]); // [(A) 70 (VA) 70 (TAR)] TJ
    /// </code>
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An index outside the text, or inside a surrogate pair.</exception>
    public ContentBuilder ShowTextWithAdjustments(string text, IEnumerable<TextAdjustment> adjustments)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(adjustments);
        RequireFont(nameof(ShowTextWithAdjustments));

        // Adjustments at the same index add up; the text is cut before each one.
        var shifts = new SortedDictionary<int, double>();
        foreach (var (index, amount) in adjustments)
        {
            if (index < 0 || index > text.Length || (index > 0 && index < text.Length && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1])))
            {
                throw new ArgumentOutOfRangeException(nameof(adjustments), index, "An adjustment's index must be inside the text, and not between the two halves of a surrogate pair.");
            }

            shifts[index] = shifts.GetValueOrDefault(index) + amount;
        }

        // Encode everything first, so a character the font can't show leaves nothing half written.
        Encode(text);

        // Cut the text before each adjustment: [shift] piece [shift] piece ... [shift at the end]
        var parts = new List<(double Shift, PdfString Codes)>();
        int start = 0;
        double shift = 0;
        foreach (var (index, amount) in shifts)
        {
            if (index > start)
            {
                parts.Add((Adjustment(shift), Encode(text[start..index])));
                (start, shift) = (index, 0);
            }

            shift += amount;
        }

        if (start < text.Length || parts.Count == 0)
        {
            parts.Add((Adjustment(shift), Encode(text[start..])));
            shift = 0;
        }

        // A TJ number is subtracted from the position, in thousandths of the font size: the opposite of the shift.
        _output.Write((byte)'[');
        for (int i = 0; i < parts.Count; i++)
        {
            if (parts[i].Shift != 0)
            {
                _output.Write(PdfFormat.Real(-parts[i].Shift));
                _output.Write((byte)' ');
            }

            parts[i].Codes.WriteTo(_output);
            if (i < parts.Count - 1)
            {
                _output.Write((byte)' ');
            }
        }

        if (Adjustment(shift) is var last && last != 0)
        {
            _output.Write($" {PdfFormat.Real(-last)}");
        }

        _output.Write("] TJ\n");
        return this;
    }

    // Writes: [operands] (string) operator
    private ContentBuilder WriteShowText(string operation, string op, string text, params ReadOnlySpan<double> operands)
    {
        ArgumentNullException.ThrowIfNull(text);
        RequireFont(operation);

        // Encode first: a character the font can't show must not leave half an operator in the stream.
        PdfString codes = Encode(text);
        _lineKnown &= op == "Tj"; // the others start a line of their own
        foreach (double operand in operands)
        {
            WriteNumber(operand);
        }

        codes.WriteTo(_output);
        _output.Write($" {op}\n");
        return this;
    }

    private void RequireFont(string operation)
    {
        Require(operation, Level.Text);
        if (!_state.FontSelected)
        {
            throw new InvalidOperationException($"Call SetFont() before {operation}().");
        }

        PlaceText();
    }

    // A PDF string holds character codes for the font, not Unicode. Standard fonts use one byte per
    // character (WinAnsiEncoding, or Symbol's and ZapfDingbats' own encodings); embedded fonts use
    // 2-byte glyph IDs (Identity-H), written as hex.
    private PdfString Encode(string text) => _state.EmbeddedFont is { } font
        ? new PdfString(font.Encode(text), PdfStringFormat.Hexadecimal)
        : new PdfString(StandardFontEncoding.Encode(_state.StandardFont, text));
}
