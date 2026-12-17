namespace PdfOmnibus.Annotations;

/// <summary>
/// What else to take out of a document when its redactions are applied (<see cref="PdfDocument.ApplyRedactions"/>):
/// places outside the pages that may name or hold what was redacted. Whatever stays is searched for the removed
/// text, and the report says where it still is.
/// </summary>
public sealed record RedactionCleanup
{
    /// <summary>
    /// Remove the document information (Title, Author, Subject, Keywords and the rest) and the XMP metadata, which
    /// may name what was redacted (14.3). A PDF/A document keeps an XMP packet, built from the emptied information.
    /// </summary>
    public bool RemoveMetadata { get; init; }

    /// <summary>Remove the embedded files and file attachment annotations (7.11.4, 12.5.6.15): their content isn't searched.</summary>
    public bool RemoveAttachments { get; init; }

    /// <summary>
    /// Remove JavaScript (12.6.4.16): the document's named scripts and every action that runs one, with the
    /// additional actions (/AA) of the document, its pages, annotations and fields.
    /// </summary>
    public bool RemoveJavaScript { get; init; }

    /// <summary>Retitle as "Redacted" the bookmarks whose titles hold removed text (12.3.3). On by default.</summary>
    public bool RedactBookmarkTitles { get; init; } = true;

    /// <summary>
    /// Remove whole the JPEG 2000 images an area partly covers that were coded lossily, rather than clear their pixels
    /// there. Lossy coding leaves faint traces of an area's content in the pixels around it, out to the image's edge,
    /// which no rewrite takes away; only removing the image does (docs/research/jpx-redaction.md, section 3.2).
    /// </summary>
    public bool RemoveLossyJpeg2000Images { get; init; }

    /// <summary>
    /// The pixels around each area also cleared in a lossily coded JPEG 2000 image an area partly covers, where its
    /// coding left the strongest traces of what was in the area; 8 by default.
    /// </summary>
    public int LossyJpeg2000Margin { get; init; } = 8;
}
