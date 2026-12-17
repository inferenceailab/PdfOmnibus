using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>
/// A reference to an indirect object (ISO 32000-1, 7.3.10), written as <c>5 0 R</c>:
/// object number 5, generation 0. References let objects be shared (one font used by
/// many pages) and let objects point at each other (a page's /Parent and the tree's /Kids).
/// </summary>
/// <remarks>Get one from <see cref="PdfObjectTable.Add"/>. Two references are equal when they point at the same object.</remarks>
public sealed class PdfReference : PdfObject, IEquatable<PdfReference>
{
    internal PdfReference(int objectNumber, int generation)
    {
        ObjectNumber = objectNumber;
        Generation = generation;
    }

    /// <summary>The number of the object referred to.</summary>
    public int ObjectNumber { get; }

    /// <summary>Starts at 0. Only increases when an object number is reused after a deletion.</summary>
    public int Generation { get; }

    internal override void WriteTo(PdfOutput output) =>
        output.Write($"{PdfFormat.Integer(ObjectNumber)} {PdfFormat.Integer(Generation)} R");

    /// <inheritdoc/>
    public bool Equals(PdfReference? other) =>
        other is not null && ObjectNumber == other.ObjectNumber && Generation == other.Generation;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is PdfReference other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ObjectNumber, Generation);

    /// <summary>Whether two references are to the same object and generation, or both null.</summary>
    public static bool operator ==(PdfReference? left, PdfReference? right) => left?.Equals(right) ?? right is null;

    /// <summary>Whether two references are to different objects.</summary>
    public static bool operator !=(PdfReference? left, PdfReference? right) => !(left == right);
}
