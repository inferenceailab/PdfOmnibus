using System.Text;
using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>
/// Base class of the PDF object model (ISO 32000-1, 7.3). PDF has eight basic object types:
/// boolean, number (integer and real), string, name, array, dictionary, stream and null.
/// <see cref="PdfReference"/> is the ninth class here: a pointer to an indirect object ("5 0 R").
/// </summary>
/// <remarks>
/// This layer is called COS (Carousel Object System, the original name of PDF).
/// Everything else in the library, pages, fonts and images, is built from these objects.
/// </remarks>
public abstract class PdfObject
{
    /// <summary>Writes this object in PDF syntax.</summary>
    internal abstract void WriteTo(PdfOutput output);

    /// <summary>Returns the object exactly as it appears in a PDF file. Useful for debugging and tests.</summary>
    public override string ToString()
    {
        using var buffer = new MemoryStream();
        WriteTo(new PdfOutput(buffer));
        return Encoding.Latin1.GetString(buffer.ToArray());
    }
}
