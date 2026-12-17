# Getting started

From installing PdfOmnibus to a first PDF, and the few ideas everything else builds on. Each example here is compiled
and run in CI (`docs/snippets`), so it works with the version it documents.

## Install

The packages are on nuget.org:

```
dotnet add package PdfOmnibus
```

The namespaces are `PdfOmnibus` and below. Text shaping for scripts such as Arabic or
Devanagari is in a second package, `PdfOmnibus.Shaping.HarfBuzz`.

## A first document

A document has pages; a page has content, which you draw with a builder whose methods follow PDF's own operators:
begin a text object, choose a font and size, move to a position, show text, end the text object.

[!code-csharp[](../../snippets/GettingStarted.cs#first-document)]

Open `hello.pdf` in any viewer. With `CompressContent = false` on the document, you can also open it in a text
editor and read every object.

## Pages, points and coordinates

- **Units are points:** 72 to the inch, about 2.83 to the millimetre.
- **The origin is the bottom-left corner of the page,** and y grows upwards. "72 points from the top" is
  `page.Height - 72`.
- **Page sizes** come ready-made (A3 to A5, Letter, Legal), turned with `Landscape`, or from millimetres.

[!code-csharp[](../../snippets/GettingStarted.cs#pages)]

## Drawing

Shapes are paths: move, draw lines and curves, then fill or stroke them. `SaveState` and `RestoreState` keep a
color or line width from leaking into what you draw next.

[!code-csharp[](../../snippets/GettingStarted.cs#drawing)]

Colors are gray (`Color.Gray`), RGB (`Color.Rgb`) or CMYK (`Color.Cmyk`), each component from 0 to 1.

## Fonts

- **The 14 standard fonts** (Helvetica, Times, Courier with their bold and italic faces, Symbol and ZapfDingbats)
  need nothing embedded: every viewer has them. They cover Western European text (WinAnsi).
- **Any TrueType font** can be embedded: PdfOmnibus keeps only the glyphs the document uses, and adds the mapping that
  lets readers copy and search the text.

[!code-csharp[](../../snippets/GettingStarted.cs#fonts)]

## A paragraph

`ShowText` draws one line where you put it. For text that has to fit a width, `TextBlock` breaks it into lines by
Unicode's rules, aligned or justified, and `DrawText` draws them.

[!code-csharp[](../../snippets/GettingStarted.cs#paragraph)]

## A layout over several pages

For reports, invoices and anything that flows onto more pages than one, the layout engine measures text, columns,
rows and tables and breaks them across pages, with headers, footers and page numbers.

[!code-csharp[](../../snippets/GettingStarted.cs#layout)]

## Opening a file

`PdfDocument.Open` reads files other programs wrote, damaged ones too. Pages, metadata and content can be read,
changed and added to, then saved as a new file.

[!code-csharp[](../../snippets/GettingStarted.cs#opening)]

## Where next

- **The [API reference](../api/PdfOmnibus.yml):** every type and member.
- **The samples** in the repository's `samples` folder: a program for each area (fonts, images, forms, signatures,
  PDF/A, layout), each writing a PDF you can open.
