using PdfOmnibus.Objects;

namespace PdfOmnibus.Annotations;

/// <summary>
/// Draws an annotation's normal appearance into its page's content (ISO 32000-1, 12.5.5): the form XObject's bounding
/// box, turned by its /Matrix, mapped onto the annotation's rectangle, as a viewer places it.
/// </summary>
internal static class Flattening
{
    /// <summary>What became of an annotation flattened.</summary>
    public enum Outcome
    {
        /// <summary>Its appearance was drawn into the page.</summary>
        Drawn,

        /// <summary>Hidden, or not printed: a flattened page shows what prints, so nothing was drawn.</summary>
        LeftOut,

        /// <summary>It has no appearance to draw.</summary>
        NoAppearance,
    }

    /// <summary>Checks a widget before flattening any part of a multi-widget field.</summary>
    public static bool CanFlatten(PdfDocument document, PdfDictionary widget) =>
        Draw(document, null, widget) != Outcome.NoAppearance;

    /// <summary>Draws the annotation or, with no page, checks that its appearance can be drawn.</summary>
    public static Outcome Draw(PdfDocument document, PdfPage? page, PdfDictionary annotation)
    {
        PdfObjectTable objects = document.Objects;
        var flags = (PdfAnnotationFlags)(int)(objects.Resolve<PdfNumber>(annotation["F"])?.ToDouble() ?? 0);
        if (flags.HasFlag(PdfAnnotationFlags.Hidden) || !flags.HasFlag(PdfAnnotationFlags.Print))
        {
            return Outcome.LeftOut;
        }

        // The normal appearance: a stream, or for a check box or radio button, the stream of its state (/AS).
        PdfObject? normal = objects.Resolve<PdfDictionary>(annotation["AP"])?["N"];
        if (objects.Resolve<PdfObject>(normal) is PdfDictionary states)
        {
            normal = objects.Resolve<PdfName>(annotation["AS"]) is { } state ? states[state] : null;
        }

        if (normal is not PdfReference reference || objects.Resolve<PdfStream>(reference) is not { } stream
            || objects.Resolve<PdfArray>(annotation["Rect"]) is not { Count: 4 } rect || Numbers(objects, rect) is not [var x0, var y0, var x1, var y1])
        {
            return Outcome.NoAppearance;
        }

        double[] box = objects.Resolve<PdfArray>(stream.Dictionary["BBox"]) is { Count: 4 } b && Numbers(objects, b) is { Length: 4 } bbox ? bbox : [0, 0, Math.Abs(x1 - x0), Math.Abs(y1 - y0)];
        double[] m = objects.Resolve<PdfArray>(stream.Dictionary["Matrix"]) is { Count: 6 } matrix && Numbers(objects, matrix) is { Length: 6 } given ? given : [1, 0, 0, 1, 0, 0];

        // The box's corners through the matrix, and the rectangle around them.
        (double X, double Y)[] corners = [.. new[] { (box[0], box[1]), (box[2], box[1]), (box[2], box[3]), (box[0], box[3]) }
            .Select(p => ((m[0] * p.Item1) + (m[2] * p.Item2) + m[4], (m[1] * p.Item1) + (m[3] * p.Item2) + m[5]))];
        double left = corners.Min(p => p.X), bottom = corners.Min(p => p.Y), width = corners.Max(p => p.X) - left, height = corners.Max(p => p.Y) - bottom;
        double rectLeft = Math.Min(x0, x1), rectBottom = Math.Min(y0, y1), rectWidth = Math.Abs(x1 - x0), rectHeight = Math.Abs(y1 - y0);
        if (width <= 0 || height <= 0 || rectWidth <= 0 || rectHeight <= 0)
        {
            return Outcome.LeftOut; // nothing to see
        }

        if (page is null)
        {
            return Outcome.Drawn;
        }

        // A form XObject needs its type and box to be drawn with Do; appearance streams may leave them out.
        stream.Dictionary["Type"] = new PdfName("XObject");
        stream.Dictionary["Subtype"] = new PdfName("Form");
        stream.Dictionary["BBox"] = PdfArray.FromNumbers(box);

        double sx = rectWidth / width, sy = rectHeight / height;
        page.Content.DrawForm(new PdfPageForm(document, reference, rectWidth, rectHeight), sx, 0, 0, sy, rectLeft - (left * sx), rectBottom - (bottom * sy));
        return Outcome.Drawn;
    }

    private static double[] Numbers(PdfObjectTable objects, PdfArray array) =>
        array.Select(objects.Resolve<PdfNumber>).All(n => n is not null) ? [.. array.Select(n => objects.Resolve<PdfNumber>(n)!.ToDouble())] : [];
}
