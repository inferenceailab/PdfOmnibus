# PdfOmnibus.Fo

XSL-FO for [PdfOmnibus](https://github.com/inferenceailab/PdfOmnibus): XML and an XSLT stylesheet in, PDF out.

```csharp
using PdfOmnibus;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;

FoDocument fo = FoDocument.Transform(File.OpenRead("order.xml"), "invoice.xsl");
var pdf = new PdfDocument();
new FoFormatter(fo, new SystemFontResolver()).Format(pdf);
pdf.Save("invoice.pdf");
```

It formats the part of XSL-FO 1.1 that real stylesheets use, and refuses the rest by name, so a document never
comes out with something silently left out. Output is checked against Antenna House Formatter page by page.
