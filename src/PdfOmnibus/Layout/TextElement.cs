using PdfOmnibus.Text;

namespace PdfOmnibus.Layout;

/// <summary>
/// Text in a layout: one style or mixed spans, broken into lines of the width it is given, as many lines on each page
/// as fit (<see cref="RichTextBlock"/>). Aligned to the start, it takes the width of its longest line; otherwise the
/// full width.
/// </summary>
/// <example><code>
/// new TextElement([new TextSpan("Total: ", body), new TextSpan("€ 1,250.00", bold) { Color = Color.Rgb(0, 0.4, 0) }])
/// </code></example>
public sealed class TextElement : LayoutElement
{
    private readonly IReadOnlyList<TextSpan> _spans;
    private readonly TextAlignment _alignment;
    private readonly double _lineSpacing, _paragraphSpacing;
    private int _position; // where the text not yet drawn starts
    private (double Width, int Position, RichTextBlock Block)? _layout;

    /// <summary>Text in mixed styles.</summary>
    public TextElement(IEnumerable<TextSpan> spans, TextAlignment alignment = TextAlignment.Start, double lineSpacing = 1, double paragraphSpacing = 0)
    {
        _spans = [.. spans ?? throw new ArgumentNullException(nameof(spans))];
        _alignment = alignment;
        _lineSpacing = lineSpacing;
        _paragraphSpacing = paragraphSpacing;
    }

    /// <summary>Text in one style, aligned and spaced as the style says.</summary>
    public TextElement(string text, TextStyle style)
        : this([new TextSpan(text, style)], style.Alignment, style.LineSpacing, style.ParagraphSpacing)
    {
    }

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        if (Layout(available.Width) is not { } block)
        {
            return SpacePlan.Empty;
        }

        int fit = Fit(block, available.Height);
        double width = _alignment is TextAlignment.Start or TextAlignment.Left
            ? block.Lines.Take(Math.Max(fit, 1)).Max(line => line.Width)
            : available.Width;
        return fit == 0 ? SpacePlan.Wrap
            : fit == block.Lines.Count ? SpacePlan.Full(width, block.Height)
            : SpacePlan.Partial(width, Bottom(block, fit));
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        if (Layout(available.Width) is not { } block)
        {
            return;
        }

        int fit = Fit(block, available.Height);
        canvas.Content?.DrawText(block, 0, fit, canvas.Left, canvas.Top);
        _position += fit == block.Lines.Count ? block.Spans.Sum(span => span.Text.Length) : block.Lines[fit].Start;
        _layout = null;
    }

    /// <inheritdoc/>
    public override void Reset()
    {
        _position = 0;
        _layout = null;
    }

    // The rest of the text broken into lines of this width; null when all of it is drawn.
    private RichTextBlock? Layout(double width)
    {
        if (_layout is { } cached && cached.Width == width && cached.Position == _position)
        {
            return cached.Block;
        }

        IReadOnlyList<TextSpan> rest = RichTextBlock.From(_spans, _position);
        if (rest.All(span => span.Text.Length == 0) || width <= 0)
        {
            return null;
        }

        RichTextBlock block = RichTextBlock.Create(rest, width, _alignment, _lineSpacing, _paragraphSpacing);
        _layout = (width, _position, block);
        return block.Lines.Count == 0 ? null : block;
    }

    // How many lines fit in the height: those whose bottom is within it.
    private static int Fit(RichTextBlock block, double height)
    {
        int fit = 0;
        while (fit < block.Lines.Count && block.Lines[fit].Top + block.Lines[fit].Height <= height + Tolerance)
        {
            fit++;
        }

        return fit;
    }

    private static double Bottom(RichTextBlock block, int lines) => block.Lines[lines - 1].Top + block.Lines[lines - 1].Height;
}
