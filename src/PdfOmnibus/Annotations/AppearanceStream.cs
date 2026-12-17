using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Annotations;

/// <summary>
/// An annotation's normal appearance (ISO 32000-1, 12.5.5): a form XObject drawn with a <see cref="ContentBuilder"/>,
/// with its own /Resources. Fonts, opacities and images are the document's shared objects, so PDF/A embeds a standard
/// font here as it does on pages.
/// </summary>
internal sealed class AppearanceStream : IPageResources
{
    private readonly PdfDocument _document;
    private readonly PdfDictionary _resources = [];

    public AppearanceStream(PdfDocument document)
    {
        _document = document;
        Content = new ContentBuilder(this);
    }

    public ContentBuilder Content { get; }

    /// <summary>The name of a graphics state with a blend mode, such as Multiply, which a highlight draws with (11.3.5).</summary>
    public PdfName BlendMode(string mode) =>
        Name("ExtGState", "BM", _document.Objects.Add(new PdfDictionary { ["Type"] = new PdfName("ExtGState"), ["BM"] = new PdfName(mode) }));

    /// <summary>The form XObject, its bounding box in the annotation's space; the annotation's /AP /N.</summary>
    public PdfReference Finish(double left, double bottom, double right, double top)
    {
        var stream = new PdfStream(Content.ToArray(), new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["BBox"] = PdfArray.FromNumbers(left, bottom, right, top),
            ["Resources"] = _resources,
        });
        if (_document.CompressContent)
        {
            stream.CompressFlate();
        }

        return _document.Objects.Add(stream);
    }

    private PdfName Name(PdfName category, string prefix, PdfReference reference)
    {
        if (_resources[category] is not PdfDictionary entries)
        {
            _resources[category] = entries = [];
        }

        foreach (var (name, value) in entries)
        {
            if (value is PdfReference existing && existing == reference)
            {
                return name;
            }
        }

        var added = new PdfName(prefix + (entries.Count + 1));
        entries[added] = reference;
        return added;
    }

    PdfName IPageResources.Font(StandardFont font) => Name("Font", "F", _document.GetFontReference(font));

    PdfName IPageResources.Font(PdfFont font) => font.Document == _document
        ? Name("Font", "F", font.Reference)
        : throw new ArgumentException("This font was embedded in another document. Embed it in this one with EmbedFont.", nameof(font));

    PdfName IPageResources.GraphicsState(double? strokeAlpha, double? fillAlpha) =>
        Name("ExtGState", "GS", _document.GetGraphicsStateReference(strokeAlpha, fillAlpha));

    PdfName IPageResources.Image(PdfImage image) => Name("XObject", "Im", _document.GetImageReference(image));

    PdfName IPageResources.Form(PdfPageForm form) => form.Document == _document
        ? Name("XObject", "Fm", form.Reference)
        : throw new ArgumentException("The page form was imported into another document; import it into this one.", nameof(form));

    int IPageResources.Tag(Structure.PdfStructureElement element) =>
        throw new InvalidOperationException("An annotation's appearance can't be tagged.");
}
