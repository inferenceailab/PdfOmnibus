# PdfOmnibus.Html

HTML and CSS to PDF for [PdfOmnibus](https://github.com/inferenceailab/PdfOmnibus): print templates (invoices, reports,
letters) in, PDF out.

```csharp
using PdfOmnibus.Html;

byte[] pdf = HtmlRenderer.RenderFile("invoice.html");
File.WriteAllBytes("invoice.pdf", pdf);
```

The HTML is parsed as browsers parse it and laid out with CSS 2.1 and CSS Paged Media: page sizes and margins, margin
boxes with page numbers and running headers, tables, lists, images, `@font-face` fonts. Flexbox, grid, floats and
absolute positioning are refused by name rather than laid out wrongly. Output is checked against WeasyPrint page by
page.
