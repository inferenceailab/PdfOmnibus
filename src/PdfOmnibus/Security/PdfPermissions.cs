namespace PdfOmnibus.Security;

/// <summary>
/// What an encrypted file lets a reader do without the owner password: the /P bits of its encryption
/// dictionary (ISO 32000-1, 7.6.3.2, Table 22). Opened with the owner password, everything is allowed.
/// </summary>
/// <remarks>The file only states these; honoring them is up to the application.</remarks>
[Flags]
public enum PdfPermissions
{
    /// <summary>None of the permissions below: the document can be opened and read, and nothing more.</summary>
    None = 0,

    /// <summary>Print the document (bit 3), possibly only at low quality: see <see cref="PrintHighQuality"/>.</summary>
    Print = 1 << 2,

    /// <summary>Change the document in ways other than the ones below (bit 4).</summary>
    Modify = 1 << 3,

    /// <summary>Copy or extract text and graphics (bit 5).</summary>
    CopyContent = 1 << 4,

    /// <summary>Add or change annotations, and fill in forms (bit 6).</summary>
    Annotate = 1 << 5,

    /// <summary>Fill in existing form fields, even without <see cref="Annotate"/> (bit 9).</summary>
    FillForms = 1 << 8,

    /// <summary>Extract text and graphics for accessibility (bit 10).</summary>
    ExtractForAccessibility = 1 << 9,

    /// <summary>Insert, rotate or delete pages and add bookmarks, even without <see cref="Modify"/> (bit 11).</summary>
    Assemble = 1 << 10,

    /// <summary>Print at full quality (bit 12); without it, printing may be degraded.</summary>
    PrintHighQuality = 1 << 11,

    /// <summary>All the permissions.</summary>
    All = Print | Modify | CopyContent | Annotate | FillForms | ExtractForAccessibility | Assemble | PrintHighQuality,
}

/// <summary>The file is encrypted, and no password was given or the one given is neither its user nor its owner password.</summary>
public sealed class PdfPasswordException(string message) : Exception(message);
