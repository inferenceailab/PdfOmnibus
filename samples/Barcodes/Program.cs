// Every barcode PdfOmnibus draws, on one page of the layout API: linear barcodes, QR codes and DataMatrix codes, all as
// vectors. `dotnet run --project samples/Barcodes` writes barcodes.pdf, and barcodes.expected-barcodes.txt with the text
// each code holds: CI renders the page with poppler and decodes it with zxing-cpp (tools/validate/validate.py).
// Every number and address is made up.
using PdfOmnibus;
using PdfOmnibus.Barcodes;
using PdfOmnibus.Layout;

(string Caption, Barcode Code, double Width, double? Height, string Decoded)[] codes =
[
    ("Code 128", LinearBarcode.Code128("PDF-2026-0042"), 200, 50, "PDF-2026-0042"),
    ("GS1-128: GTIN, expiry date, batch", LinearBarcode.Gs1128("(01)09501101530003(17)261231(10)AB-123"), 230, 50, "(01)09501101530003(17)261231(10)AB-123"),
    ("Code 39 with its check character", LinearBarcode.Code39("OMNIBUS-39", checkDigit: true), 200, 50, LinearBarcode.Code39("OMNIBUS-39", checkDigit: true).Text),
    ("EAN-13", LinearBarcode.Ean13("400638133393"), 140, 70, "4006381333931"),
    ("EAN-8", LinearBarcode.Ean8("9638507"), 100, 60, "96385074"),
    ("UPC-A", LinearBarcode.UpcA("03600029145"), 140, 70, "036000291452"),
    ("ITF-14, a carton's GTIN", LinearBarcode.Itf14("1001234567890"), 230, 50, "10012345678902"),
    ("QR code, error correction M", QrCode.Encode("https://example.org/invoice/2026-0043"), 110, null, "https://example.org/invoice/2026-0043"),
    ("QR code, level H, UTF-8", QrCode.Encode("Grüße aus PdfOmnibus — 日本語", QrErrorCorrection.High), 110, null, "Grüße aus PdfOmnibus — 日本語"),
    ("DataMatrix, square", DataMatrix.Encode("PDF-2026-0042 lot 7"), 80, null, "PDF-2026-0042 lot 7"),
    ("DataMatrix, rectangular", DataMatrix.Encode("LOT-0042", DataMatrixShape.Rectangular), 160, null, "LOT-0042"),
];

var document = new PdfDocument { Info = { Title = "Barcodes", Author = "PdfOmnibus samples" } };
document.Compose(PageSize.A4, page =>
{
    page.Margin(50).DefaultTextStyle(text => text with { Size = 9 });
    page.Content().Column(column =>
    {
        column.Spacing(14).Item().Text(t => t.Span("Barcodes and 2D codes, drawn as vectors").FontSize(16).Bold());
        foreach (var pair in codes.Chunk(2))
        {
            column.Item().Row(row =>
            {
                foreach (var (caption, code, width, height, _) in pair)
                {
                    row.RelativeItem().Column(cell =>
                    {
                        cell.Spacing(4).Item().Text(caption);
                        cell.Item().Barcode(code, width, height);
                    });
                }

                if (pair.Length == 1)
                {
                    row.RelativeItem().Spacer(0);
                }
            });
        }
    });
});

string path = Path.GetFullPath("barcodes.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("barcodes.expected-barcodes.txt"), codes.Select(code => code.Decoded));
File.WriteAllLines(Path.GetFullPath("barcodes.expected-text.txt"), ["Barcodes and 2D codes, drawn as vectors", "4006381333931"]);
Console.WriteLine($"Wrote {path}: {codes.Length} codes");
