# Text extraction

PdfOmnibus reads a page's content as a viewer would: it runs the content stream (form XObjects and inline images
included), decodes each character through its font (a ToUnicode map, the encoding and glyph names, the embedded
program), and places it. Then it puts the letters in reading order.

## A page's text

[!code-csharp[](../../snippets/Extraction.cs#text)]

- **Reading order:** lines top to bottom, words left to right; text in columns comes out column by column, not
  line across line.
- **Spaces and line breaks** are inferred from the gaps between letters, as the file seldom says where they are.
- **Hidden text** counts too: invisible OCR layers are text a reader can search.

## Letters and their positions

`GetLetters` gives each letter with its position (in page coordinates, from the bottom-left), its box, size,
angle, font and color, in content order: to find where text is, to redo a layout, to pull a table apart.

[!code-csharp[](../../snippets/Extraction.cs#letters)]

## When text comes out wrong

Some files don't say which characters their glyphs are: fonts without a ToUnicode map whose codes are glyph
numbers, in fonts the file doesn't contain. No reader can get those right; PdfOmnibus gives no text rather than wrong
text. How PdfOmnibus compares with pypdf, poppler and MuPDF on pdf.js's test files, file by file, is in
`docs/research/corpus-text-differences.md` in the repository.
