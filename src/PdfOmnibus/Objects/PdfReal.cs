using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>A real number (ISO 32000-1, 7.3.3). Written as <c>3.14</c>, never with an exponent.</summary>
/// <remarks>
/// PdfOmnibus writes reals with 5 decimals, plenty for coordinates. A real read from a file is written back
/// exactly as it was, so saving an opened file changes none of its numbers.
/// </remarks>
public sealed class PdfReal(double value) : PdfNumber
{
    /// <summary>The real number's value.</summary>
    public double Value { get; } = value;

    /// <summary>The digits as a parsed file had them, such as <c>595.303937007874</c> or <c>-.5</c>.</summary>
    internal string? Source { get; init; }

    /// <inheritdoc/>
    public override double ToDouble() => Value;

    internal override void WriteTo(PdfOutput output) => output.Write(Source ?? PdfFormat.Real(Value));
}
