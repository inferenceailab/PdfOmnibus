namespace PdfOmnibus.Content;

public sealed partial class ContentBuilder
{
    /// <summary>
    /// Draws a page of another PDF (see <see cref="PdfDocument.ImportPageAsForm"/>) into the rectangle whose
    /// lower-left corner is (<paramref name="x"/>, <paramref name="y"/>), stretched to its size as an image is: keep
    /// <c>form.Width / form.Height</c> to keep its proportions (8.10).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A width or height of 0.</exception>
    /// <exception cref="ArgumentException">The form belongs to another document.</exception>
    public ContentBuilder DrawPage(PdfPageForm form, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(form);
        if (width == 0 || height == 0)
        {
            throw new ArgumentOutOfRangeException(width == 0 ? nameof(width) : nameof(height), "A page needs a non-zero width and height.");
        }

        Require(nameof(DrawPage), Level.Page);
        SaveState();
        WriteOperator("cm", width / form.Width, 0, 0, height / form.Height, x, y);
        _resources.Form(form).WriteTo(_output);
        _output.Write(" Do\n");
        return RestoreState();
    }

    /// <summary>Draws a form XObject of this document with a transformation of its own: an annotation's appearance, flattened.</summary>
    internal ContentBuilder DrawForm(PdfPageForm form, double a, double b, double c, double d, double e, double f)
    {
        Require(nameof(DrawForm), Level.Page);
        SaveState();
        WriteOperator("cm", a, b, c, d, e, f);
        _resources.Form(form).WriteTo(_output);
        _output.Write(" Do\n");
        return RestoreState();
    }
}
