using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// A page of another PDF, made a form XObject of this document (ISO 32000-1, 8.10), to draw like an image at any size
/// and as often as wanted (<see cref="Content.ContentBuilder.DrawPage"/>): a letterhead, a stationery background, a
/// page shown small on another.
/// <code>
/// PdfPageForm letterhead = document.ImportPageAsForm(PdfDocument.Open("letterhead.pdf").Pages[0]);
/// page.Content.DrawPage(letterhead, 0, 0, page.Width, page.Height);
/// </code>
/// </summary>
/// <remarks>
/// It shows what a viewer shows of the page: its crop box (or media box), turned as its /Rotate says. Its content and
/// everything that uses (fonts, images) are copied; its text can still be selected and extracted. Annotations, such as
/// links and form fields, are not part of a page's content and are left out.
/// </remarks>
public sealed class PdfPageForm
{
    internal PdfPageForm(PdfDocument document, PdfReference reference, double width, double height)
    {
        Document = document;
        Reference = reference;
        Width = width;
        Height = height;
    }

    /// <summary>The page's width in points as a viewer shows it: its crop box's, or its height when the page is turned a quarter.</summary>
    public double Width { get; }

    /// <summary>The page's height in points as a viewer shows it.</summary>
    public double Height { get; }

    internal PdfDocument Document { get; }

    internal PdfReference Reference { get; }
}
