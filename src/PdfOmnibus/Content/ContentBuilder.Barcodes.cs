using PdfOmnibus.Barcodes;
using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Content;

public sealed partial class ContentBuilder
{
    /// <summary>
    /// Draws a barcode as vectors into the rectangle at (x, y), its lower left corner, quiet zones included: filled
    /// rectangles, never an image or a barcode font, so it stays sharp at any size and print resolution.
    /// <code>
    /// content.DrawBarcode(LinearBarcode.Code128("PDF-2026-0042"), 72, 600, 200, 50);
    /// </code>
    /// A linear barcode fills the width, its modules all the same size, with its text under the bars unless
    /// <see cref="BarcodeStyle.TextFont"/> is null. The graphics state is left as it was.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A rectangle without area, or a bar width reduction not smaller than a module.
    /// </exception>
    public ContentBuilder DrawBarcode(Barcode barcode, double x, double y, double width, double height, BarcodeStyle? style = null)
    {
        ArgumentNullException.ThrowIfNull(barcode);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        style ??= new BarcodeStyle();
        Require(nameof(DrawBarcode), Level.Page);
        return barcode switch
        {
            LinearBarcode linear => DrawLinear(linear, x, y, width, height, style),
            MatrixBarcode matrix => DrawMatrix(matrix, x, y, width, height, style),
            _ => throw new ArgumentException($"PdfOmnibus doesn't draw {barcode.GetType().Name}.", nameof(barcode)),
        };
    }

    // Everything is checked before anything is written, so a refused barcode leaves the content as it was.
    private ContentBuilder DrawLinear(LinearBarcode barcode, double x, double y, double width, double height, BarcodeStyle style)
    {
        double module = width / barcode.Width;
        if (style.BarWidthReduction < 0 || style.BarWidthReduction >= module)
        {
            throw new ArgumentOutOfRangeException(nameof(style), style.BarWidthReduction, $"A bar width reduction must be at least 0 and less than a module, {module:0.###} points here.");
        }

        bool ean = barcode.Symbology is LinearSymbology.Ean13 or LinearSymbology.Ean8 or LinearSymbology.UpcA;
        string text = new([.. barcode.Text.Where(c => !char.IsControl(c))]);
        Font? font = style.TextFont;
        double size = 0;
        if (font is not null && text.Length > 0)
        {
            // Nine modules suit EAN at its nominal size; a long text shrinks to fit under the bars.
            size = style.TextSize > 0 ? style.TextSize : Math.Min(module * 9, width * 0.9 / Math.Max(font.MeasureText(text, 1), 1e-9));
        }

        // The text band under the bars: baseline a little above the bottom, the digits' tops below the bars.
        double band = size * 1.1, barBottom = y + band, guardBottom = y + (band * 0.45);
        if (barBottom >= y + height)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, $"The barcode's text needs {band:0.##} points of the height and leaves none for the bars; make it taller, the text smaller, or set TextFont to null.");
        }

        SaveState().SetFillColor(style.Color);
        double at = x + (barcode.QuietZone * module);
        var guards = new HashSet<int>(barcode.Guards);
        for (int i = 0; i < barcode.Widths.Count; i++)
        {
            double w = barcode.Widths[i] * module;
            if (i % 2 == 0)
            {
                double bottom = ean && guards.Contains(i) ? guardBottom : barBottom;
                Rectangle(at + (style.BarWidthReduction / 2), bottom, w - style.BarWidthReduction, y + height - bottom);
            }

            at += w;
        }

        Fill();
        if (size == 0)
        {
            return RestoreState();
        }

        double baseline = y + (size * 0.15);
        double start = x + (barcode.QuietZone * module);
        BeginText().SetFont(font!, size);
        if (!ean)
        {
            ShowAt(text, x + ((width - font!.MeasureText(text, size)) / 2), baseline);
        }
        else
        {
            // Each digit centred under its own seven modules; the first digit of EAN-13 and UPC-A, and UPC-A's last,
            // outside the guards (GS1 General Specifications, 5.2.5).
            var (left, right, outside) = barcode.Symbology switch
            {
                LinearSymbology.Ean13 => (text[1..7], text[7..], (First: text[..1], Last: "")),
                LinearSymbology.Ean8 => (text[..4], text[4..], (First: "", Last: "")),
                _ => (text[1..6], text[6..11], (First: text[..1], Last: text[11..])),
            };
            // In reading order, and marked with the whole number as /ActualText (14.9.4): the digits stand apart in
            // groups, which extractors would split with spaces. UPC-A's outer digits are smaller.
            _output.Write("/Span << /ActualText ");
            PdfString.FromText(text).WriteTo(_output);
            _output.Write(" >> BDC\n");
            double small = barcode.Symbology == LinearSymbology.UpcA ? size * 0.75 : size;
            if (outside.First.Length > 0)
            {
                SetFont(font!, small);
                ShowAt(outside.First, start - module - font!.MeasureText(outside.First, small), baseline);
                SetFont(font, size);
            }

            int firstModule = barcode.Symbology == LinearSymbology.UpcA ? 10 : 3;
            for (int d = 0; d < left.Length; d++)
            {
                ShowCentred(font!, size, left[d..(d + 1)], start + ((firstModule + (d * 7) + 3.5) * module), baseline);
            }

            int rightModule = firstModule + (left.Length * 7) + 5;
            for (int d = 0; d < right.Length; d++)
            {
                ShowCentred(font!, size, right[d..(d + 1)], start + ((rightModule + (d * 7) + 3.5) * module), baseline);
            }

            if (outside.Last.Length > 0)
            {
                SetFont(font!, small);
                ShowAt(outside.Last, start + ((barcode.Widths.Sum() + 1) * module), baseline);
            }

            _output.Write("EMC\n");
        }

        return EndText().RestoreState();
    }

    // Square modules as large as fit, the symbol centred in the rectangle; each row's runs of dark modules one
    // rectangle, all in one path, so no seams show between them.
    private ContentBuilder DrawMatrix(MatrixBarcode barcode, double x, double y, double width, double height, BarcodeStyle style)
    {
        double module = Math.Min(width / barcode.Width, height / barcode.Height);
        double left = x + ((width - (module * barcode.Width)) / 2) + (barcode.QuietZone * module);
        double top = y + ((height + (module * barcode.Height)) / 2) - (barcode.QuietZone * module);
        SaveState().SetFillColor(style.Color);
        bool any = false;
        for (int row = 0; row < barcode.Rows; row++)
        {
            for (int column = 0; column < barcode.Columns;)
            {
                if (!barcode.IsDark(column, row))
                {
                    column++;
                    continue;
                }

                int start = column;
                while (column < barcode.Columns && barcode.IsDark(column, row))
                {
                    column++;
                }

                Rectangle(left + (start * module), top - ((row + 1) * module), (column - start) * module, module);
                any = true;
            }
        }

        if (any)
        {
            Fill();
        }

        return RestoreState();
    }

    private void ShowCentred(Font font, double size, string text, double centre, double baseline) =>
        ShowAt(text, centre - (font.MeasureText(text, size) / 2), baseline);

    private void ShowAt(string text, double x, double baseline) => SetTextMatrix(1, 0, 0, 1, x, baseline).ShowText(text);
}
