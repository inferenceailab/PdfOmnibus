using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Barcodes;

/// <summary>
/// A barcode, encoded and ready to draw as vectors (<see cref="ContentBuilder.DrawBarcode"/>): bars and spaces of a
/// linear barcode, or the dark and light modules of a 2D code. A module is the narrowest bar, or one square of a 2D
/// code; everything is drawn in whole modules, so the code stays sharp at any size.
/// </summary>
public abstract class Barcode
{
    private protected Barcode(string data, int quietZone)
    {
        Data = data;
        QuietZone = quietZone;
    }

    /// <summary>What the barcode holds, as given.</summary>
    public string Data { get; }

    /// <summary>The empty space the symbology needs on each side, in modules; drawn as part of the barcode.</summary>
    public int QuietZone { get; }

    /// <summary>How many modules wide the barcode is, its quiet zones included.</summary>
    public abstract int Width { get; }

    /// <summary>How many modules high a 2D code is, its quiet zones included; 1 for a linear barcode, whose height is free.</summary>
    public abstract int Height { get; }
}

/// <summary>How <see cref="ContentBuilder.DrawBarcode"/> draws a barcode.</summary>
public sealed record BarcodeStyle
{
    /// <summary>The bars' color, black by default; spaces are left unpainted.</summary>
    public Color Color { get; init; } = Color.Gray(0);

    /// <summary>
    /// The font of a linear barcode's human-readable text, or null for none; 2D codes have no text. Helvetica by default; PDF/A needs an
    /// embedded font here.
    /// </summary>
    public Font? TextFont { get; init; } = StandardFont.Helvetica;

    /// <summary>The text's size in points; 0 for one that suits the module width.</summary>
    public double TextSize { get; init; }

    /// <summary>
    /// How much narrower to draw each bar of a linear barcode than its modules, in points: bar width reduction, which
    /// makes up for ink spreading on paper. 0 by default.
    /// </summary>
    public double BarWidthReduction { get; init; }
}
