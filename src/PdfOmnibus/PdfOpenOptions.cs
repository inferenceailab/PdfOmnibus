namespace PdfOmnibus;

/// <summary>How <see cref="PdfDocument.Open(string, PdfOpenOptions?)"/> reads a file.</summary>
public sealed class PdfOpenOptions
{
    /// <summary>
    /// Throw a <see cref="Parsing.PdfParseException"/> at the first broken structure. Off by default: like
    /// viewers, PdfOmnibus then repairs what it can and lists what was wrong in <see cref="PdfDocument.Warnings"/>.
    /// </summary>
    /// <remarks>
    /// What gets repaired: a cross-reference that can't be read is rebuilt by scanning the file for objects;
    /// objects that aren't where the cross-reference says are found by scanning; a trailer without a usable
    /// /Root gets the last catalog in the file; an object that can't be parsed counts as null.
    /// </remarks>
    public bool Strict { get; init; }

    /// <summary>
    /// The password of an encrypted file: the user password, which opens it with the permissions it states,
    /// or the owner password, which allows everything (<see cref="PdfDocument.Permissions"/>). Null tries the
    /// empty password, which opens files that only restrict what readers may do.
    /// </summary>
    public string? Password { get; init; }
}
