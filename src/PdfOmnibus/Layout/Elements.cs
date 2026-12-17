using PdfOmnibus.Barcodes;
using PdfOmnibus.Content;

namespace PdfOmnibus.Layout;

/// <summary>Empty vertical space of a fixed height: drawn once, all of it, or moved to the next page whole.</summary>
public sealed class Spacer(double height) : LayoutElement
{
    private bool _drawn;

    /// <summary>The space's height in points.</summary>
    public double Height { get; } = height >= 0 && double.IsFinite(height) ? height : throw new ArgumentOutOfRangeException(nameof(height));

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) =>
        _drawn ? SpacePlan.Empty
        : Height <= available.Height + Tolerance ? SpacePlan.Full(0, Height)
        : SpacePlan.Wrap;

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available) => _drawn = true;

    /// <inheritdoc/>
    public override void Reset() => _drawn = false;
}

/// <summary>A rectangle of a fixed size, filled with a color: the simplest element that draws.</summary>
public sealed class Box(double width, double height, Color color) : LayoutElement
{
    private bool _drawn;

    /// <summary>The rectangle's width in points.</summary>
    public double Width { get; } = width >= 0 && double.IsFinite(width) ? width : throw new ArgumentOutOfRangeException(nameof(width));

    /// <summary>The rectangle's height in points.</summary>
    public double Height { get; } = height >= 0 && double.IsFinite(height) ? height : throw new ArgumentOutOfRangeException(nameof(height));

    /// <summary>The fill color.</summary>
    public Color Color { get; } = color;

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) =>
        _drawn ? SpacePlan.Empty
        : Width <= available.Width + Tolerance && Height <= available.Height + Tolerance ? SpacePlan.Full(Width, Height)
        : SpacePlan.Wrap;

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        canvas.Content?.SaveState().SetFillColor(Color).Rectangle(canvas.Left, canvas.Top - Height, Width, Height).Fill().RestoreState();
        _drawn = true;
    }

    /// <inheritdoc/>
    public override void Reset() => _drawn = false;
}

/// <summary>
/// A barcode or 2D code of a fixed size (<see cref="ContentBuilder.DrawBarcode"/>): drawn once, whole, or moved to the
/// next page whole.
/// </summary>
public sealed class BarcodeElement : LayoutElement
{
    private bool _drawn;

    /// <summary>
    /// A barcode <paramref name="width"/> points wide, quiet zones included. Without a height, a 2D code is as high as
    /// its shape makes it and a linear barcode 15 mm, its text included.
    /// </summary>
    public BarcodeElement(Barcode barcode, double width, double? height = null, BarcodeStyle? style = null)
    {
        Barcode = barcode ?? throw new ArgumentNullException(nameof(barcode));
        Width = width > 0 && double.IsFinite(width) ? width : throw new ArgumentOutOfRangeException(nameof(width));
        Height = height ?? (barcode is MatrixBarcode ? width * barcode.Height / barcode.Width : 15 * 72 / 25.4);
        if (!(Height > 0 && double.IsFinite(Height)))
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        Style = style;
    }

    /// <summary>The barcode.</summary>
    public Barcode Barcode { get; }

    /// <summary>The width in points.</summary>
    public double Width { get; }

    /// <summary>The height in points.</summary>
    public double Height { get; }

    /// <summary>How it is drawn, or null for the defaults.</summary>
    public BarcodeStyle? Style { get; }

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) =>
        _drawn ? SpacePlan.Empty
        : Width <= available.Width + Tolerance && Height <= available.Height + Tolerance ? SpacePlan.Full(Width, Height)
        : SpacePlan.Wrap;

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        canvas.Content?.DrawBarcode(Barcode, canvas.Left, canvas.Top - Height, Width, Height, Style);
        _drawn = true;
    }

    /// <inheritdoc/>
    public override void Reset() => _drawn = false;
}

/// <summary>A horizontal line across the full width: under a heading, between a header and the page's content.</summary>
public sealed class HorizontalRule(double thickness, Color color) : LayoutElement
{
    private bool _drawn;

    /// <summary>The line's thickness in points.</summary>
    public double Thickness { get; } = thickness > 0 && double.IsFinite(thickness) ? thickness : throw new ArgumentOutOfRangeException(nameof(thickness));

    /// <summary>The line's color.</summary>
    public Color Color { get; } = color;

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available) =>
        _drawn ? SpacePlan.Empty
        : Thickness <= available.Height + Tolerance ? SpacePlan.Full(available.Width, Thickness)
        : SpacePlan.Wrap;

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        canvas.Content?.SaveState().SetFillColor(Color).Rectangle(canvas.Left, canvas.Top - Thickness, available.Width, Thickness).Fill().RestoreState();
        _drawn = true;
    }

    /// <inheritdoc/>
    public override void Reset() => _drawn = false;
}
