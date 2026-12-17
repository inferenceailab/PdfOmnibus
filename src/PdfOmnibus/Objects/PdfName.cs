using System.Text;
using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>
/// A name (ISO 32000-1, 7.3.5): an identifier such as <c>/Type</c> or <c>/FlateDecode</c>.
/// Dictionary keys are always names.
/// </summary>
/// <remarks>
/// Pass the name without the slash: <c>new PdfName("Type")</c>. A string converts implicitly,
/// so <c>dictionary["Type"]</c> works.
/// </remarks>
public sealed class PdfName : PdfObject, IEquatable<PdfName>
{
    /// <summary>A name with this value, without its slash: <c>new PdfName("Type")</c> is <c>/Type</c>.</summary>
    public PdfName(string value) => Value = value ?? throw new ArgumentNullException(nameof(value));

    /// <summary>The name without its slash: <c>Type</c> for <c>/Type</c>.</summary>
    public string Value { get; }

    /// <summary>A name from a string, so <c>dictionary["Type"]</c> works.</summary>
    public static implicit operator PdfName(string value) => new(value);

    internal override void WriteTo(PdfOutput output)
    {
        output.Write((byte)'/');
        foreach (byte b in Encoding.UTF8.GetBytes(Value))
        {
            // Bytes outside printable ASCII, '#' itself and delimiters are written as #XX (two hex digits).
            if (b is < 0x21 or > 0x7E || b == '#' || IsDelimiter(b))
            {
                output.Write((byte)'#');
                output.Write(b.ToString("X2"));
            }
            else
            {
                output.Write(b);
            }
        }
    }

    // ISO 32000-1, 7.2.2, Table 2: delimiter characters.
    private static bool IsDelimiter(byte b) =>
        b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
            or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    /// <inheritdoc/>
    public bool Equals(PdfName? other) => other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PdfName other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    /// <summary>Whether two names are the same, or both null.</summary>
    public static bool operator ==(PdfName? left, PdfName? right) => left?.Equals(right) ?? right is null;

    /// <summary>Whether two names differ.</summary>
    public static bool operator !=(PdfName? left, PdfName? right) => !(left == right);
}
