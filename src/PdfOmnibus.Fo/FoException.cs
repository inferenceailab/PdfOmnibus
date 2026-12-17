namespace PdfOmnibus.Fo;

/// <summary>
/// An XSL-FO document PdfOmnibus can't format: an element outside the supported part of XSL-FO, a value that isn't
/// valid, or a structure the specification doesn't allow. The message says which, and where.
/// </summary>
/// <remarks>
/// PdfOmnibus refuses what it can't format rather than leave it out: a document that comes out with a table missing
/// is worse than one that doesn't come out.
/// </remarks>
public sealed class FoException : Exception
{
    /// <summary>The error, with where it is in the FO tree when known.</summary>
    public FoException(string message)
        : base(message)
    {
    }

    /// <summary>The error and what caused it.</summary>
    public FoException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
