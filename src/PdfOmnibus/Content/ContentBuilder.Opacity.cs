namespace PdfOmnibus.Content;

/// <summary>
/// Constant opacity (ISO 32000-1, 11.6.4.4). There is no operator that sets opacity directly:
/// it lives in a graphics state parameter dictionary, an <c>ExtGState</c> resource (8.4.5),
/// and the <c>gs</c> operator applies it by name:
/// <code>
/// /GS1 gs                          content stream
/// /GS1 &lt;&lt; /Type /ExtGState /CA 0.5 /ca 0.5 &gt;&gt;   page resources → document object
/// </code>
/// <c>CA</c> is the stroke opacity, <c>ca</c> the fill opacity (also used for text). 1 is opaque, 0 is invisible.
/// Each distinct opacity becomes one ExtGState object, shared by every page that uses it.
/// Opacity is graphics state: <see cref="RestoreState"/> brings back the previous value.
/// </summary>
public sealed partial class ContentBuilder
{
    /// <summary><c>gs</c> with <c>/CA</c> and <c>/ca</c>: the same opacity for strokes, fills and text.</summary>
    public ContentBuilder SetOpacity(double alpha) =>
        WriteOpacity(nameof(SetOpacity), CheckAlpha(alpha), CheckAlpha(alpha));

    /// <summary><c>gs</c> with <c>/ca</c>: opacity for fills and text.</summary>
    public ContentBuilder SetFillOpacity(double alpha) =>
        WriteOpacity(nameof(SetFillOpacity), null, CheckAlpha(alpha));

    /// <summary><c>gs</c> with <c>/CA</c>: opacity for strokes.</summary>
    public ContentBuilder SetStrokeOpacity(double alpha) =>
        WriteOpacity(nameof(SetStrokeOpacity), CheckAlpha(alpha), null);

    /// <summary><c>gs</c> with a graphics state the resources already name, such as an annotation appearance's blend mode.</summary>
    internal ContentBuilder ApplyGraphicsState(Objects.PdfName name)
    {
        Require(nameof(ApplyGraphicsState), Level.Page | Level.Text);
        name.WriteTo(_output);
        _output.Write(" gs\n");
        return this;
    }

    // gs is a general graphics state operator: allowed at page level and in text objects (8.2, Figure 9).
    private ContentBuilder WriteOpacity(string operation, double? strokeAlpha, double? fillAlpha)
    {
        Require(operation, Level.Page | Level.Text);
        _resources.GraphicsState(strokeAlpha, fillAlpha).WriteTo(_output);
        _output.Write(" gs\n");
        return this;
    }

    // Rounded to the 5 decimals PDF output keeps, so 0.5 and 0.5000000001 share one ExtGState.
    private static double CheckAlpha(double alpha) =>
        alpha is >= 0 and <= 1
            ? Math.Round(alpha, 5)
            : throw new ArgumentOutOfRangeException(nameof(alpha), alpha, "Opacity must be between 0 and 1.");
}
