namespace PdfOmnibus.Barcodes;

/// <summary>
/// A two-dimensional code: a grid of dark and light square modules, drawn by
/// <see cref="Content.ContentBuilder.DrawBarcode"/> as one filled path, square, as large as fits the rectangle.
/// </summary>
public abstract class MatrixBarcode : Barcode
{
    private readonly bool[,] _modules; // [row, column], row 0 at the top

    private protected MatrixBarcode(string data, int quietZone, bool[,] modules)
        : base(data, quietZone) => _modules = modules;

    /// <summary>How many modules wide the symbol is, without its quiet zones.</summary>
    public int Columns => _modules.GetLength(1);

    /// <summary>How many modules high the symbol is, without its quiet zones.</summary>
    public int Rows => _modules.GetLength(0);

    /// <inheritdoc/>
    public override int Width => Columns + (2 * QuietZone);

    /// <inheritdoc/>
    public override int Height => Rows + (2 * QuietZone);

    /// <summary>Whether the module at a column and row, counted from the top left of the symbol, is dark.</summary>
    public bool IsDark(int column, int row) => _modules[row, column];
}
