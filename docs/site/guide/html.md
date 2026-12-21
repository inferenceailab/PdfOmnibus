# HTML: templates to PDF

For documents written as HTML and CSS: invoices, reports, letters, labels. PdfOmnibus parses the HTML as browsers do,
styles it with its CSS, and lays it out for paper as CSS's paged media says, the way WeasyPrint lays it out. It is in
the package **PdfOmnibus.Html** (namespace `PdfOmnibus.Html`), on top of the XSL-FO formatter (ADR 0005).

## One call

[!code-csharp[](../../snippets/HtmlGuide.cs#render)]

- **Resources:** a file's stylesheets (`<link>`, `@import`), images and `@font-face` fonts resolve against its
  folder; HTML text's against `BaseUri`, else the current directory. A `<base href>` in the document comes first.
- **What PdfOmnibus reads:** local files and `data:` URLs. It doesn't fetch from the web: give `LoadResource` a function
  that does, or put the files next to the template.
- **Calls may run in parallel.** Installed fonts are indexed once.

## Options

[!code-csharp[](../../snippets/HtmlGuide.cs#options)]

- **`Fonts`:** looked in after the document's `@font-face` fonts; the installed fonts by default. Give an empty list
  to use only the template's own fonts, so the PDF comes out the same on every machine.
- **`PageSize`:** the page when the document's `@page` rules don't give one; A4 otherwise, as WeasyPrint has it.
- **`StyleSheets`:** CSS applied after the document's own, which it overrides.
- **`Formatting`:** the formatter's choices, such as which fonts the generic families (`serif`, `sans-serif`,
  `monospace`) are.

## Where resources come from

Every image, `@font-face` font and stylesheet the document names by URL goes through `LoadResource`, given its absolute
URL; `data:` URLs don't. Return the bytes, or null to leave the resource out: a missing image stops the render, a
missing font or stylesheet doesn't. Without it, PdfOmnibus reads local files.

On a server rendering HTML it didn't write, a local file is the server's own: read none.

[!code-csharp[](../../snippets/HtmlGuide.cs#resources)]

## Pages

The page is CSS's: `@page { size: A4; margin: 2cm }`, with `:first`, `:left`, `:right` and named pages (`page:
wide`). Its 16 margin boxes hold headers and footers:

```css
@page {
  @top-right { content: string(chapter) }
  @bottom-center { content: "Page " counter(page) " of " counter(pages) }
}
h1 { string-set: chapter content(text) }
header { position: running(header) }  /* shown with content: element(header) */
```

- **Running headers:** `string-set` and `string()` for text, `position: running()` and `element()` for whole elements.
- **Margin box widths:** each page's boxes are as wide as what they hold there, as WeasyPrint sizes them:
  `@top-left` and `@top-right` share the row by their content, and `@top-center` stays centred. A box's background is
  as wide as its text and padding, and `width` gives a box a width of its own.
- **Bookmarks:** headings make the PDF's bookmarks (`bookmark-level`, `bookmark-label`).
- **Fixed boxes:** `position: fixed` draws a box on every page, against the page area; negative offsets reach into the
  margins.

## What is laid out

| | |
|---|---|
| Blocks | margins (collapsing as CSS says, kept or truncated at page breaks), padding, borders, backgrounds, widths and heights, `box-sizing`, centering with `auto` margins |
| Text | fonts from `@font-face` (TrueType, OpenType) and installed fonts, weights and styles matched as CSS matches them, fallback per character; `line-height` as CSS stacks lines; white space; `text-align`, `text-transform`, `letter-spacing`, `vertical-align` for `sup` and `sub`; kerning, which `font-kerning` and `font-feature-settings` turn off |
| Inline content | images (PNG, JPEG, BMP, TIFF, SVG; files and `data:` URLs), inline SVG, `display: inline-block`, inline backgrounds and borders, links within the document and out of it |
| Lists | markers from `list-style` and `::marker`, `@counter-style`, `ol start` and `reversed`, `li value` |
| Tables | separate and collapsed borders, `border-spacing`, header and footer groups repeated on each page, column and row spans, columns sized from their content or fixed |
| Generated content | `::before` and `::after`, counters, `attr()`, quotes |
| Breaks | `break-before`, `break-after`, `break-inside`, `orphans`, `widows` |

**Inline SVG** is drawn as [XSL-FO draws it](xsl-fo.md#svg). Its text goes on in the font of the page around it, and the
page's style sheets reach its elements for `font`, `letter-spacing`, `word-spacing`, `visibility`, `display` and `color`,
which `currentColor` stands for. Give `fill`, `stroke` and the other properties in the SVG itself: in a style sheet they
are left out, with a warning.

## What isn't

PdfOmnibus refuses flexbox, grid, floats, absolute positioning, transforms and multi-column layouts. The exception
names the property, value and element. A transform that moves nothing, such as `translateZ(0)`, and a single column
are laid out as usual. Ignored opacity, shadows and rounded corners produce warnings.

[!code-csharp[](../../snippets/HtmlGuide.cs#refused)]

## How close it is to WeasyPrint

`tools/html-compare` renders documents with WeasyPrint 70.0 and with PdfOmnibus and compares them page by page. An invoice,
a report and documents for each part above come out within 0.2% of WeasyPrint's pixels, the median word within 0.01pt
of where WeasyPrint puts it ([what was measured](https://github.com/inferenceailab/PdfOmnibus/blob/main/docs/research/html-to-pdf.md)).
Text is kerned as WeasyPrint kerns it, by the font's GPOS or `kern` table; `font-kerning: none` or
`font-feature-settings: "kern" 0` turns that off. The difference left is whichever fonts the generic families are on
each machine.
