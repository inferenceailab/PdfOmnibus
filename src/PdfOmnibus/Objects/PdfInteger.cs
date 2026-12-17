using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>An integer (ISO 32000-1, 7.3.3). Written as <c>42</c> or <c>-7</c>.</summary>
public sealed class PdfInteger(long value) : PdfNumber
{
    /// <summary>The integer's value.</summary>
    public long Value { get; } = value;

    /// <inheritdoc/>
    public override double ToDouble() => Value;

    internal override void WriteTo(PdfOutput output) => output.Write(PdfFormat.Integer(Value));
}
