using PdfOmnibus;
using PdfOmnibus.Barcodes;
using PdfOmnibus.Content;
using PdfOmnibus.Layout;

namespace Snippets;

/// <summary>The examples of docs/site/guide/barcodes.md.</summary>
internal static class BarcodesGuide
{
    public static void Run()
    {
        #region draw
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);

        // A linear barcode fills its rectangle (bottom-left corner, width, height), its text under the bars.
        page.Content.DrawBarcode(LinearBarcode.Code128("PDF-2026-0042"), 72, 700, 200, 50);
        page.Content.DrawBarcode(LinearBarcode.Ean13("400638133393"), 320, 690, 140, 70); // the check digit is added

        // A 2D code is drawn square, as large as fits, centred in its rectangle.
        page.Content.DrawBarcode(QrCode.Encode("https://example.org/invoice/2026-0043"), 72, 560, 100, 100);
        page.Content.DrawBarcode(DataMatrix.Encode("PDF-2026-0042 lot 7"), 320, 580, 60, 60);
        document.Save("barcodes.pdf");
        #endregion

        #region options
        // GS1 element strings; a QR code that survives damage; a rectangular DataMatrix for a narrow label.
        LinearBarcode gs1 = LinearBarcode.Gs1128("(01)09501101530003(17)261231(10)AB-123");
        QrCode robust = QrCode.Encode("Grüße — 日本語", QrErrorCorrection.High);
        DataMatrix label = DataMatrix.Encode("LOT-0042", DataMatrixShape.Rectangular);
        Console.WriteLine($"QR version {robust.Version}, mask {robust.Mask}; DataMatrix {label.Rows} × {label.Columns}");

        // Printed in CMYK blue, each bar 0.1 point narrower to make up for ink spread.
        var style = new BarcodeStyle { Color = Color.Cmyk(1, 0.6, 0, 0.2), BarWidthReduction = 0.1 };
        var labels = new PdfDocument();
        PdfPage sheet = labels.AddPage(PageSize.A4);
        sheet.Content.DrawBarcode(gs1, 72, 700, 260, 60, style);
        sheet.Content.DrawBarcode(robust, 72, 560, 110, 110);
        sheet.Content.DrawBarcode(label, 250, 600, 160, 40);
        labels.Save("labels.pdf");
        #endregion

        #region layout
        var parcel = new PdfDocument();
        parcel.Compose(PageSize.A5, page =>
        {
            page.Margin(36).Content().Column(column =>
            {
                column.Spacing(10).Item().Text("Parcel 2026-0042");
                column.Item().Barcode(LinearBarcode.Code128("PARCEL-2026-0042"), 220, 50);
                column.Item().Barcode(QrCode.Encode("https://example.org/track/2026-0042"), 90); // as high as it is wide
            });
        });
        parcel.Save("parcel.pdf");
        #endregion
    }
}
