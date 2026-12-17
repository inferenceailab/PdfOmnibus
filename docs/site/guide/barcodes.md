# Barcodes and 2D codes

PdfOmnibus draws barcodes as vectors: filled rectangles, no barcode font and no image, so they stay sharp at any size
and print resolution. Linear barcodes, QR codes and DataMatrix codes are encoded by PdfOmnibus itself.

## Drawing one

[!code-csharp[](../../snippets/BarcodesGuide.cs#draw)]

- **A linear barcode** fills its rectangle: every module (the narrowest bar) is the width divided by
  `barcode.Width`, the quiet zones on both sides included. Its text goes under the bars, EAN and UPC digits under
  their halves, with the guard bars reaching down between them.
- **A 2D code** has square modules, as large as fit; it is centred in the rectangle.
- **One path:** each barcode is one filled path, so no seams show between its modules in any viewer.

## The symbologies

| | Holds | Made with |
|---|---|---|
| Code 128 | Any ASCII text; runs of digits two to a symbol | `LinearBarcode.Code128` |
| GS1-128 | GS1 element strings: `(01)09501101530003(17)261231` | `LinearBarcode.Gs1128` |
| Code 39 | Digits, capitals and `- . space $ / + %`; a check character if you ask | `LinearBarcode.Code39` |
| EAN-13, EAN-8, UPC-A | 12, 7 or 11 digits, the check digit added; or with it, checked | `Ean13`, `Ean8`, `UpcA` |
| ITF, ITF-14 | Digits in pairs; ITF-14 a carton's GTIN-14 | `Itf`, `Itf14` |
| QR code | Text or bytes: versions 1 to 40, error correction L, M, Q, H | `QrCode.Encode` |
| DataMatrix | Text or bytes: 24 square and 6 rectangular sizes | `DataMatrix.Encode` |

Data a symbology can't hold is refused by name: an `ArgumentException` says which character or digit is wrong, or
which version or size the data needs.

## Options

[!code-csharp[](../../snippets/BarcodesGuide.cs#options)]

- **QR codes** take the smallest version that fits, unless you give one, and the mask the standard's penalty rates
  best. Text goes in the shortest mix of numeric, alphanumeric and byte segments.
- **DataMatrix codes** take the smallest symbol of the shape (square by default). Text goes in the shortest mix of
  ASCII (digits two to a codeword), C40, Text and Base 256.
- **Text that isn't ASCII** is announced by an ECI, so readers don't have to guess: UTF-8 in a QR code; ISO 8859-1
  in DataMatrix when it fits, UTF-8 otherwise.
- **`BarcodeStyle`:**
  - `Color`: the bars' color.
  - `TextFont` and `TextSize`: the text under a linear barcode. `TextFont = null` leaves it out; PDF/A needs an
    embedded font here, which a `FontResolver` gives Helvetica.
  - `BarWidthReduction`: how much narrower each bar is drawn, for print.

## In a layout

[!code-csharp[](../../snippets/BarcodesGuide.cs#layout)]

A barcode in a layout is placed whole: it moves to the next page rather than split. Without a height, a 2D code is
as high as its shape makes it, and a linear barcode 15 mm, its text included.

## In XSL-FO

`fo:instream-foreign-object` takes [Barcode4J](http://barcode4j.sourceforge.net/2.1/barcode-xml.html)'s XML, the
vocabulary Apache FOP's barcode extension reads, so stylesheets written for FOP keep their barcodes:

```xml
<fo:block>
  <fo:instream-foreign-object>
    <barcode:barcode xmlns:barcode="http://barcode4j.krysalis.org/ns" message="PDF-2026-0042">
      <barcode:code128><barcode:height>12mm</barcode:height></barcode:code128>
    </barcode:barcode>
  </fo:instream-foreign-object>
</fo:block>
```

- **Symbologies:** `code128`, `ean-128`, `code39`, `ean-13`, `ean-8`, `upc-a`, `intl2of5`, `itf-14`, `datamatrix`
  and `qr`.
- **Defaults:** Barcode4J's own, such as 15 mm bars, a 0.21 mm module for Code 128 and Helvetica 8pt under the bars.
- **Settings:**
  - `height`, `module-width`, `quiet-zone`, `checksum` and `human-readable` (at the bottom, or none);
  - `shape` and one fixed symbol size for DataMatrix; `ec-level` for QR;
  - the barcode's `orientation`.
- **What isn't followed:**
  - Other settings are refused by name.
  - `wide-factor` gets a warning: PdfOmnibus draws wide elements three times the narrow ones.
  - So does ITF-14's bearer box, which PdfOmnibus leaves out.

## How they are checked

The tests write every symbology, all 40 QR versions at all four levels and all 30 DataMatrix sizes. zxing-cpp, a
decoder that shares no code with PdfOmnibus, reads them all back. In CI, poppler renders the
[Barcodes sample](https://github.com/inferenceailab/PdfOmnibus/blob/main/samples/Barcodes/Program.cs) and zxing-cpp
decodes each of its codes.
