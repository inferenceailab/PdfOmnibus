namespace PdfOmnibus.Content;

/// <summary>
/// Color operators for the device color spaces (ISO 32000-1, 8.6.8, Table 74). Each operator sets
/// the color space and the color in one step. Lowercase operators set the fill color, uppercase the stroke color:
/// <code>
/// 0.5 g         fill gray          0.5 G         stroke gray
/// 1 0 0 rg      fill red (RGB)     1 0 0 RG      stroke red (RGB)
/// 0 1 1 0 k     fill red (CMYK)    0 1 1 0 K     stroke red (CMYK)
/// </code>
/// Colors are graphics state: <see cref="RestoreState"/> brings back the previous ones.
/// Text is painted with the fill color.
/// </summary>
public sealed partial class ContentBuilder
{
    /// <summary><c>g</c>, <c>rg</c> or <c>k</c>: the color for Fill() and for text.</summary>
    public ContentBuilder SetFillColor(Color color) =>
        WriteColor(nameof(SetFillColor), color, "g", "rg", "k");

    /// <summary><c>G</c>, <c>RG</c> or <c>K</c>: the color for Stroke().</summary>
    public ContentBuilder SetStrokeColor(Color color) =>
        WriteColor(nameof(SetStrokeColor), color, "G", "RG", "K");

    // Color operators are allowed at page level and in text objects, not inside a path (8.2, Figure 9).
    private ContentBuilder WriteColor(string operation, Color color, string gray, string rgb, string cmyk)
    {
        Require(operation, Level.Page | Level.Text);
        string op = color.Space switch
        {
            DeviceColorSpace.DeviceGray => gray,
            DeviceColorSpace.DeviceRgb => rgb,
            _ => cmyk,
        };
        WriteOperator(op, [.. color.Components]);
        return this;
    }
}
