using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Content;

/// <summary>
/// What <see cref="ContentBuilder"/> needs from its page: the short resource names that content
/// uses to refer to shared objects (ISO 32000-1, 7.8.3). The content stream says <c>/F1 12 Tf</c>
/// or <c>/GS1 gs</c>; the page's /Resources dictionary maps those names to the actual objects.
/// </summary>
internal interface IPageResources
{
    /// <summary>The name of a font in /Resources /Font, for example /F1.</summary>
    PdfName Font(StandardFont font);

    /// <summary>The name of an embedded font in /Resources /Font. The font must belong to the page's document.</summary>
    PdfName Font(PdfFont font);

    /// <summary>
    /// The name of a graphics state parameter dictionary in /Resources /ExtGState, for example /GS1.
    /// A null alpha leaves that opacity unchanged.
    /// </summary>
    PdfName GraphicsState(double? strokeAlpha, double? fillAlpha);

    /// <summary>The name of an image XObject in /Resources /XObject, for example /Im1.</summary>
    PdfName Image(PdfImage image);

    /// <summary>The name of a page made a form XObject, in /Resources /XObject, for example /Fm1. It must belong to the page's document.</summary>
    PdfName Form(PdfPageForm form);

    /// <summary>The next marked-content ID on the page, now the element's (14.7.4.2).</summary>
    int Tag(Structure.PdfStructureElement element);
}
