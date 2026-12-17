using PdfOmnibus.Content;
using PdfOmnibus.Text;

namespace PdfOmnibus.Annotations;

/// <summary>
/// What a redaction shows once applied, where the content it removes was (ISO 32000-1, 12.5.6.23), and who marked it.
/// </summary>
public sealed record RedactionOptions
{
    /// <summary>The color the area is filled with once applied (/IC), black by default; null leaves it empty.</summary>
    public Color? Fill { get; init; } = Color.Black;

    /// <summary>Text shown in the area once applied (/OverlayText), such as "Redacted"; null for none.</summary>
    public string? OverlayText { get; init; }

    /// <summary>Whether the overlay text repeats to fill the area (/Repeat).</summary>
    public bool RepeatOverlay { get; init; }

    /// <summary>The overlay text's size in points (/DA, in Helvetica); 0 for one that fits the area.</summary>
    public double FontSize { get; init; }

    /// <summary>The overlay text's color, white by default, to show on the fill.</summary>
    public Color TextColor { get; init; } = Color.White;

    /// <summary>How the overlay text is aligned in the area (/Q).</summary>
    public TextAlignment Alignment { get; init; } = TextAlignment.Start;

    /// <summary>The color of the outline that shows the area while it is only marked; red by default.</summary>
    public Color MarkColor { get; init; } = Color.Rgb(0.9, 0, 0);

    /// <summary>
    /// For <see cref="PdfPage.MarkForRedaction"/>: mark each line the text is on whole, rather than the text alone.
    /// The width of a redacted word, which the text after it and the overlay keep, can tell one name from another
    /// (Bland et al., PoPETs 2023); a whole line's tells little.
    /// </summary>
    public bool WholeLines { get; init; }

    /// <summary>Who marked it (/T).</summary>
    public string? Author { get; init; }

    /// <summary>Why (/Subj), such as the reason the content is withheld.</summary>
    public string? Subject { get; init; }

    /// <summary>When it was marked (/CreationDate, /M); null for now.</summary>
    public DateTimeOffset? Date { get; init; }
}
