using PdfOmnibus.IO;

namespace PdfOmnibus.Objects;

/// <summary>The null object (ISO 32000-1, 7.3.9). Written as <c>null</c>.</summary>
public sealed class PdfNull : PdfObject
{
    /// <summary>The PDF object <c>null</c>.</summary>
    public static readonly PdfNull Instance = new();

    private PdfNull()
    {
    }

    internal override void WriteTo(PdfOutput output) => output.Write("null");
}
