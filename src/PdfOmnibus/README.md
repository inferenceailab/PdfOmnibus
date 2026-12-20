# PdfOmnibus

A PDF library for .NET, written from ISO 32000: create documents, lay them out, open and edit existing files,
extract text, fill and create forms, sign and verify signatures, and write PDF/A and PDF/UA. MIT licensed, with no
native dependencies. The namespaces are `PdfOmnibus.*`.

## A first document

```csharp
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Layout;

var document = new PdfDocument();
document.Compose(PageSize.A4, page =>
{
    page.Margin(56);
    page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignCenter();
    page.Content().Column(column =>
    {
        column.Spacing(12);
        column.Item().Text("Hello, PdfOmnibus").FontSize(24).Bold();
        column.Item().Background(Color.Gray(0.95)).Padding(8).Text("Text wraps, breaks across pages and keeps its styles.");
    });
});
document.Save("hello.pdf");
```

## What it does

- **Creating:** text in the 14 standard fonts or embedded TrueType fonts (subset, copyable), paragraphs broken by
  Unicode's rules, images (JPEG, PNG, BMP and TIFF, with transparency), vector graphics, links, bookmarks, metadata.
- **Layout:** columns, rows, tables with repeated header rows, headers and footers, "Page X of Y", through a fluent API.
- **Opening and editing:** real-world and damaged files, encrypted ones, merging, stamping, incremental saves.
- **Reading:** text in reading order, with positions.
- **Forms and signatures:** fill and create AcroForms; PAdES signatures (B-B, B-T) and certification; verifying what
  each signature covers.
- **Standards:** AES encryption, tagged PDF, PDF/A-2b/u/a and PDF/UA-1 (veraPDF passes them).

Shaping for scripts like Arabic and Devanagari comes in the separate package PdfOmnibus.Shaping.HarfBuzz, so this one
stays free of native libraries.

Guides: <https://github.com/inferenceailab/PdfOmnibus/tree/main/docs/site/guide>. Source, samples and the changelog: <https://github.com/inferenceailab/PdfOmnibus>.
