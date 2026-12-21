# Changelog

What changed in each release of PdfOmnibus. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html): from 1.0 on, the public API changes
incompatibly only in a major version.

## [Unreleased]

## [2.3.0] - 2026-12-21

### Added
- **TIFF images:** `PdfImage.FromTiff` and `PdfImage.Load` read gray, palette, RGB and CMYK TIFF files, with or without
  alpha, uncompressed or compressed with LZW, Deflate or PackBits. CMYK stays CMYK, every ink as the file has it. Fax and
  JPEG compression, tiles and 16 bits a color are refused by name.
- **SVG files in `fo:external-graphic`,** and so in HTML's `img`. A file without a width and height takes them from the
  area it is in, as Antenna House has it; in HTML from its `viewBox` and the width there is, as CSS has it.
- **`overflow="condense"` with Antenna House's `axf:overflow-condense="font-stretch"`:** text that doesn't fit its
  `block-container` is squeezed sideways until it does, as far as Antenna House squeezes it. Its other values, such as
  `font-size`, give a warning.
- **`rgb-icc()` as Antenna House reads it:** its values may be percentages, the sRGB fallback may be left out
  (`rgb-icc(#CMYK, 0, 0, 0, 1)`), and `#Grayscale` is DeviceGray. It works in SVG too.
- **`TextSpan.HorizontalScaling`** sets the width of a span's letters in text of mixed styles, in percent.

### Changed
- **The border and padding of a positioned `block-container` go outside the box that `left`, `top`, `right`, `bottom`,
  `width` and `height` describe,** as XSL-FO says and Antenna House does. PdfOmnibus drew them inside, so the content
  was off by their width. HTML, which places the border's box, is drawn as before.
- **`reference-orientation` turns only a container's content.** Its left border stays on the page's left. Containers with
  the same border and padding on every side look as before.
- **The border and background of an `fo:inline` enclose a box one font size high,** where Antenna House draws it, not
  the font's ascent and descent. Inline boxes in HTML are drawn as before.

## [2.2.0] - 2026-12-19

### Added
- **`PdfImage.ToGrayscale`** turns an image gray. A color JPEG keeps its brightness exactly as it was compressed, without
  its color components; a palette PNG gets a gray palette; others become gray samples, compressed without loss.
- **`ContentBuilder.Compact`** writes a page's content in fewer bytes, looking the same: coordinates to a hundredth of a
  point, and text placed from the text before it.
- **`ContentBuilder.SaveStateAndClip`** clips what is drawn next to a rectangle. A clip nothing is drawn in isn't written.
- **SVG with text, images and patterns:** SVG in XSL-FO and HTML is drawn with its `text` (positions and angles per
  character, anchors, `baseline-shift`, letter and word spacing, outlined text, fallback per character), nested `svg`
  elements, `use` and `symbol`, embedded images, `pattern` on fills and strokes, `stroke-dashoffset` and
  `preserveAspectRatio`. Positions and sizes may be percentages, and colors `currentColor`. What still isn't drawn, such
  as gradients and text on a path, is refused by name as before; a font property on a shape never is.
- **Inline SVG in HTML follows the page's CSS** for its text: the font, spacing and visibility around it, and the rules
  that match its elements, `display` included. `currentColor` is the page's color. Other properties of shapes, such as
  `fill`, still have to be in the SVG, and a rule that sets them gives a warning.
- **`SvgDrawing`** draws an SVG file straight onto a page, at its own size or scaled into a box, without XSL-FO.

### Changed
- **PDFs from XSL-FO and HTML are smaller,** most of all documents of tables: their page content takes about two thirds
  of the bytes it took. Empty cells write nothing, coordinates have two decimals instead of five, and what is in a
  cell is written from the cell's corner, so cells alike compress to little. Nothing moves by more than about a
  hundredth of a point.
- **`FoOptions.Grayscale` makes images and CMYK colors gray too,** as Antenna House does, and as
  `FoRenderOptions.AntennaHouseService` asks for; they kept their colors before. `cmyk(0, 0.3, 1, 0)` is gray 0.714. An
  image whose data can't be decoded still keeps its colors.
- **An embedded font nothing is drawn with isn't written to the file,** such as one that only measured text. A TrueType
  font that shows only spaces is written without outlines and hinting. The samples' XSL-FO invoice goes from 51 to 8 KB.
- In SVG, shapes in a row share the clip paths they have in common, so a clipped group is written once, not once per
  shape. Elements of other namespaces in an SVG are left out, as browsers leave them out.

### Fixed
- **An inline `svg` in HTML with `display: none` is left out,** whether an attribute, a style attribute or a style sheet
  says so. It was drawn, or took its room.
- In SVG, a path or polyline all on one straight line has no fill, which viewers drew as a thin line.

## [2.1.1] - 2026-12-18

### Fixed
- **Large XSL-FO documents take much less memory:** a table's cells have their content built as the layout reaches them
  and given up once drawn, and elements with the same properties share what is computed from them. A 111-page
  table that took 800 MB to format takes 170 MB, in less time, and fits in a 32-bit process. The PDFs are the same.

## [2.1.0] - 2026-12-18

### Added
- **Fallback fonts for form fields:** `PdfForm.FallbackFonts` draws values that neither the field's font nor
  Helvetica can show, such as Chinese, Japanese, Korean, Greek or Cyrillic text, in the first font with every
  character. The font is embedded once a value needs it, with only the glyphs used. Text that runs right to left or
  needs shaping (Arabic, Hebrew, Devanagari, Thai) is still left to viewers.
- **`PdfDocument.Sanitize`** removes what a `RedactionCleanup` names (metadata, attachments, JavaScript) without
  applying redactions, and saving then leaves out what went, as after redaction.
- **One loader for HTML and XSL-FO resources:** `HtmlRenderOptions.LoadResource` and `FoOptions.LoadResource` read
  every image, `@font-face` font and stylesheet a document names by URL, so resources can come from anywhere, and a
  server rendering documents it doesn't trust can read no file at all (`_ => null`). Without one, local files are read
  as before.

### Fixed
- `ApplyRedactions` runs the cleanup it is given even when no page has redaction marks, as its documentation says.

## [2.0.0] - 2026-12-18

The first public release.

### Changed
- **The library is called PdfOmnibus now;** it was PdfLib, in private packages named Mypaas.PdfLib. The packages are
  `PdfOmnibus`, `PdfOmnibus.Fo`, `PdfOmnibus.Html` and `PdfOmnibus.Shaping.HarfBuzz`, on nuget.org, and each has the
  namespace of its name. To upgrade, change the package references and `using PdfLib` to `using PdfOmnibus`. The entries
  below use the new name for the earlier releases too.
- New documents say "PdfOmnibus" in their Producer entry.

### Fixed
- Redaction resolves indirect stream filters and stops when it cannot read page or form content. Attachment cleanup
  includes associated files such as PDF/A-3 invoices. JavaScript cleanup handles arrays of follow-up actions.
- Removing pages prunes their form widgets and updates page labels in nested number trees. Flattening keeps a field
  editable if a printable widget has a value but no appearance that shows it.
- Importing a page again picks up edits to its content and resources, including embedded font subsets. PDF/A and
  PDF/UA saves check the fonts imported content uses and refuse unsafe substitutions.
- HTML rendering reports unsupported transforms and multi-column layouts, warns about ignored opacity, shadows
  and rounded corners, and initializes CSS defaults safely for concurrent renders.
- XSL-FO rendering checks included and imported stylesheets before reusing a compiled transform.

### Security
- `System.Security.Cryptography.Pkcs` 10.0.16, for the denial-of-service advisory GHSA-jhxf-6qff-p2jg in a package it
  brings along.

## [1.1.0] - 2026-12-06

### Added
- A netstandard2.0 build in each of the four packages, next to the .NET 10 one: .NET Framework 4.6.2 and later, and
  the .NET versions before 10, reference PdfOmnibus directly. The same API and the same PDFs, apart from dates and IDs;
  the caller needs C# 9 or later for the options' init-only properties. Where .NET Framework lacks something, the
  build has its own: CMS signatures and RFC 3161 timestamps are PdfOmnibus's code there (RSA signatures come out byte for
  byte as .NET's `SignedCms` writes them), `IContentListener` has no default members, and `PdfSignatureReport.Kinds`
  is missing. Sample `samples/NetFramework/DirectApp`, and the package check installs the packages into .NET 10, .NET 8
  and .NET Framework 4.8 projects.
- `Font.GetWidth(int)` and `Font.GetKerning(int, int)`: widths and kerning by code point, in both builds.
- Sample `samples/NetFramework` and the guide page "From .NET Framework": an application that can't reference
  PdfOmnibus runs PdfWorker, a .NET 10 program published self-contained, that writes PDFs from HTML,
  XSL-FO (XML and a stylesheet too) or other PDFs, as a JSON request on its standard input lists them.
  `PdfWorkerClient`, one C# 7.3 file for the application, sends the request as UTF-8, reads both outputs while the
  worker runs, stops it after a timeout, and throws the worker's message. A call with one page takes 0.45 s.

### Fixed
- Tables whose columns size to their content (table-layout="auto", and so every HTML table) no longer take time
  that grows with the square of their rows. Each page of such a table measured every cell of the whole table again,
  twice with separate borders; now a table measures its cells once and keeps their widths, except for cells showing a
  page number, a citation or a marker, which it measures again on each page as before. An XSL-FO table of 400 rows
  with separate borders (61 pages) took 57.7 s and now takes 1.2 s; an HTML table of 240 rows (6 pages), 4.8 s and
  now 0.5 s. The pages come out the same.

## [1.0.1] - 2026-12-05

### Fixed
- Layout no longer slows down page by page as a document grows. A 317-page XSL-FO document that is mostly one long
  table took 54.9 s to lay out; it now takes 5.1 s, 16 ms a page from 21 pages to 317, where each page had cost more
  than the one before. Every page told every element of the document its number, though only those on the page can
  show it; now `FoStack`, `FoTable`, `Column` and `Table` pass the page on to each child as they reach it, before
  measuring it (`LayoutElement.BeginPage`). Tables found a row's cells spanning rows, and a band's cells, by looking
  through all rows above; now they find them once. The pages come out the same.

## [1.0.0] - 2026-12-05

The first stable release: from here on, the public API of the four packages changes incompatibly only in a major
version. Since 0.1.0, two new packages: PdfOmnibus.Fo formats XSL-FO, with XSLT 1.0, as Antenna House lays out the
same documents, and PdfOmnibus.Html renders HTML and CSS written for print as WeasyPrint does. PdfOmnibus itself gained
redaction (images included: JPEG, CCITT fax, JBIG2 and JPEG 2000 are cleared where the areas reach, not removed),
attachments, PDF/A-3 and ZUGFeRD/Factur-X e-invoices, barcodes (linear, QR, DataMatrix), annotations and flattening,
kerning from GPOS, drawing under a page's content, links to other files, and an API reference with guides.

### Added
- A new package, PdfOmnibus.Html, begins with an HTML parser to the WHATWG standard: `HtmlDocument.Parse` builds
  the tree a browser builds from the same text, whatever was left out or misnested (implied elements, the adoption
  agency, foster parenting, inline SVG and MathML, quirks mode, select content as the 2025 standard parses it). It
  passes html5lib-tests' tokenizer and tree-construction cases, but four that test the DOM's selectedcontent mirroring.
- CSS for the HTML package: a parser to CSS Syntax 3 as tinycss2 (WeasyPrint's) reads it, passing css-parsing-tests;
  selectors (Selectors 3, and level 4's `:not()`, `:is()`, `:where()`, `:has()`, `:nth-child(of S)`, `:lang()`, `:dir()`)
  with their specificity; media queries for print (types, features, ranges); stylesheets with `@import`, `@media`,
  CSS nesting, `@page` and its 16 margin boxes, and `@font-face`, what can't be used warned about.
- The cascade for the HTML package: WeasyPrint's user-agent stylesheet (BSD-3), HTML's presentational hints
  (`cellspacing`, `cellpadding`, `bgcolor`, `width`, `align`, `<font>`, ...), author stylesheets from `<style>` and
  `<link>`, and style attributes, ordered by origin, importance, specificity and order; inheritance; shorthands; `var()`
  and `calc()`; colors to CSS Color 4 (names, hex, `rgb()`, `hsl()`, `hwb()`, passing css-parsing-tests); the
  computed values of about 90 properties, for elements and their `::before`, `::after` and `::marker`.
- Layout for the HTML package: styled boxes become formatting objects, which the XSL-FO formatter lays out. Blocks
  with CSS's box model (margins, `auto` centering, borders, padding, `box-sizing`, sized blocks), inline text with white
  space collapsed as CSS Text says, text properties, lists with their markers (`list-style`, `::marker`, `ol start`,
  `reversed`, `li value`, `@counter-style`), counters and generated content (`counter()`, `counters()`, `attr()`,
  quotes), tables with header, footer and body groups, column and row spans, images from files and `data:` URLs,
  inline SVG, links within the document and out of it, page breaks, `orphans` and `widows`, the page size and margins
  from `@page`, and the title and `<meta>` as document information. Flexbox, grid, floats and positioning are refused
  by name.
- XSL-FO lines as CSS stacks them: with `line-stacking-strategy="line-height"`, each inline box takes its own
  `line-height`, half the leading above and below its font's ascent and descent, and a line reaches from the highest
  of them to the lowest; `line-height="normal"` is then the font's ascent and descent, as in WeasyPrint, whose
  baselines these match to a thousandth of a point. The HTML package lays every block out so. `Font.UseTypoMetrics`
  says whether a font asks for its typographic metrics to place lines by.
- `FoOptions.CssMargins`: block margins meet page and column breaks as CSS says, kept at the flow's start and after a
  forced break and truncated at an unforced one, nested blocks' too, and adjoining ones collapse as CSS collapses
  margins, negative ones included. The HTML package turns it on. XSL-FO warns about `text-indent`,
  `text-align-last`, `visibility` and `hyphenate`, which it accepts but doesn't apply yet.
- XSL-FO within lines: `fo:external-graphic` and `fo:instream-foreign-object` among text, on the baseline;
  `fo:inline-container`, its blocks laid out at its width or as wide as their content, its last line's baseline on
  the line's; `baseline-shift` (`super`, `sub`, lengths) raising text and graphics; inline backgrounds, borders and
  padding, drawn behind the text on each line the inline is on; and leaders with text after them filling the line
  between, as dots, a rule or space. `TextSpan.Object` puts an object of a given size in a line of rich text, and
  `TextSpan.Rise` raises text above the baseline. In the HTML package, `display: inline-block` is an inline
  container, `sup` and `sub` shift by half their font size as in WeasyPrint, and images given a width and a height
  are stretched to them.
- XSL-FO tables with separate borders: with `border-collapse="separate"`, each cell keeps its own borders and padding,
  `border-separation` apart, inside the table's own border, padding and background. Where `table-layout="auto"` is
  said, columns are sized from their cells' content, as CSS Tables 3 and WeasyPrint share the width: each column
  between its narrowest and widest content, percentages of the table's width, widths on columns and cells, cells
  spanning columns; a table without a width as wide as its content wants, within its container. Where
  `table-layout="fixed"` is said, a column without a width takes its first row's cell's. `FoOptions.CssTables` holds
  half a collapsed table's outer borders inside it, as CSS does. HTML tables are laid out so, their columns and cells
  where WeasyPrint puts them.
- Paged media for the HTML package: `@page` rules by name, `:first`, `:left` and `:right`, in cascade order, give
  each page its size, margins and margin boxes; the 16 margin boxes show strings, `counter(page)`, `counter(pages)`,
  named strings (`string-set`, `string()`) and running elements (`position: running()`, `element()`), styled as the
  page context and their rules say; named pages (`page`) start page sequences of their own; headings'
  `bookmark-level`, `bookmark-label` and `bookmark-state` make the bookmarks. Headers and footers are where WeasyPrint
  draws them. In XSL-FO, a `retrieve-marker` directly in a table cell retrieves blocks as well as text.
- `position: fixed` in the HTML package: the box drawn on every page where its offsets put it against the page
  area, into the margins with negative ones, as WeasyPrint draws it; absolute positioning and relative offsets are
  still refused by name. `FoOptions.CssPositions` sizes an absolutely positioned or fixed `fo:block-container`
  without a width or height to its content, as CSS does.
- Fonts for the HTML package: `@font-face` rules give their faces by weight and style, from TrueType, OpenType and
  collection files relative to their stylesheet, `data:` URLs and installed fonts (`local()`); WOFF and web fonts are
  warned about. `FontRegistry` takes faces by weight (100 to 900) and, as `IWeightedFontResolver`, finds the nearest
  one as CSS matches fonts. XSL-FO picks a family's nearest face where it lacks the one asked for, as CSS and
  WeasyPrint do, instead of the next family, with a warning; takes characters a font lacks from the next family in
  the list that has them; and maps the generic families as `FoOptions.GenericFamilies` says.
- Kerning in the HTML package as CSS Fonts 4 says: `font-kerning` (`auto`, `normal`, `none`) and
  `font-feature-settings`, whose `"kern"` decides over it. XSL-FO reads Antenna House's `axf:kerning-mode` (`none`,
  `pair`, `auto`) for the text of a formatting object, which the HTML package sets. With GPOS kerning, the comparison
  documents' median word is where WeasyPrint puts it, to 0.01pt (was 0.2pt).
- `HtmlRenderer`: HTML to PDF in one call, from text, a stream or a file (its relative URLs resolving against its
  folder), or into a `PdfDocument` being built; `HtmlRenderOptions` give the base URI, fonts after the document's
  `@font-face` ones, a default page size, stylesheets after the document's, how linked stylesheets are read (local files
  by default), the formatter's options and warnings.
- `tools/html-compare` measures the HTML package against WeasyPrint 70.0 (pinned in a Docker image) as
  `tools/fo-compare` measures XSL-FO against Antenna House: eight documents written for it, an invoice and a report
  among them, all within 0.2% of WeasyPrint's pixels but one, whose `pre` font differs (docs/research/html-to-pdf.md).
  Measuring it brought WeasyPrint's page sizes (A0 to A10, B, C and JIS B), font-size keywords and `smaller`/`larger`
  steps, fallback to the generic families' fonts for characters no listed family has, borders around a sized box's
  whole height, and separate-borders tables as wide as their columns.
- The `Html` sample renders an invoice and a report from HTML templates; CI checks their text, the report's bookmarks
  and its link (`<name>.expected-outline.txt` and `<name>.expected-links.txt`, new in `tools/validate`). The guide has
  a page on HTML to PDF.
- Redaction marks: `PdfPage.AddRedaction` over rectangles or quadrilaterals and `MarkForRedaction` of found text add
  redaction annotations, outlined until applied, with the fill, overlay text, alignment and repetition they show once
  applied (`RedactionOptions`). Marking removes nothing; flattening leaves the marks.
- Applying redactions: `PdfPage.ApplyRedactions` and `PdfDocument.ApplyRedactions` remove what lies in the marks'
  areas from page content and the forms it draws, then fill the areas and draw their overlay text, and the marks go
  (`RedactionReport` says what went). A glyph goes when an area reaches the inner 80% of its box, as in MuPDF; it
  leaves its string with its advance kept, so the rest of the line stays where it was, and the numbers between the
  glyphs that stay are summed into one; invisible text goes too. Paths lose their parts inside the areas; images their pixels there, which show the paper, their masks with them; forms that draw
  there are replaced by redacted copies, others that use them keep them. Marked content that lost something loses its
  `/ActualText`. Images PdfOmnibus can't decode yet (JPEG, JPEG 2000, JBIG2, CCITT) go whole when an area reaches them.
- Redaction beyond the page content: annotations in the areas go with their popups and replies; a form field with a
  widget in an area goes whole, with its value; a redacted page loses its thumbnail and `/PieceInfo`; structure elements
  around removed content lose `/ActualText`, `/E` and `/T`, their `/Alt` becomes "Redacted", and references to removed
  annotations leave the tree. A redacted page's resources keep only what its content still uses; a font still set but
  showing nothing is replaced by a stub without its program.
- `PdfDocument.ApplyRedactions(RedactionCleanup)`: options to remove the metadata, attachments and JavaScript; bookmarks
  whose titles hold removed text are retitled. Then everything that stays is searched for the removed text, and the
  report says where it still is (page text, annotation contents, metadata, scripts), which fonts still hold removed
  glyphs, which signatures no longer match, and that each gap keeps the removed width.
- `RedactionOptions.WholeLines` marks the whole lines found text is on.
- Once redactions were applied, `Save` leaves out every object nothing uses, and `SaveIncremental` refuses.
- A Redaction sample (a letter with a name, an account number and a signature, marked and redacted) and a guide page.
  CI's `validate.py` checks a redacted file: the lines of `<name>.redacted-text.txt` come out of neither pypdf, poppler
  nor MuPDF, nor stand in the decompressed file, and the areas of `<name>.redacted-areas.txt` render dark.
- Vertical writing (`Identity-V` and other `-V` CMaps, `/WMode 1`): glyphs stand on their position vector and move
  down by their vertical width (`/W2`, `/DW2`), so letters, text extraction and redaction find them where they are.
- XSL-FO lists: `fo:list-block`, `fo:list-item`, `fo:list-item-label` and `fo:list-item-body`, with
  `provisional-distance-between-starts`, `provisional-label-separation`, `label-end()` and `body-start()`; nested lists,
  items across pages and kept together, as Antenna House formats them. `start-indent` and `end-indent` on blocks.
- XSL-FO links and bookmarks: `fo:basic-link` to an id or a web address, a link annotation over each line of its text;
  `fo:bookmark-tree` as the document outline, nested, open or closed as `starting-state` says.
- XSL-FO running headers: `fo:marker` on blocks, list items, containers and tables, and `fo:retrieve-marker` in static
  content at every `retrieve-position` and `retrieve-boundary`, the retrieved content inheriting from where it is
  retrieved, as Antenna House shows them.
- XSL-FO footnotes: `fo:footnote`, its citation where it stands and its `fo:footnote-body` at the foot of the body on
  the citation's page, under `xsl-footnote-separator`; the body's room shrinks by them, and a line goes to the next
  page with its footnote when they don't fit together.
- XSL-FO tables: cells spanning rows (`number-rows-spanned`), the last row they span made higher when they need it, a
  span going on across a page break; `fo:table-footer`, repeated at breaks unless `table-omit-footer-at-break`.
- The XslFo sample writes a report too, `report-fo.pdf`, with bookmarks, a linked table of contents, running headers,
  footnotes, lists, and a table whose groups span rows, with a footer.
- `PdfPage.Annotations`: every annotation of a page, whoever made it, as `PdfAnnotation`: its type, rectangle,
  contents, author, subject, name, dates, color, flags and opacity, text markup's quad points, the annotation it
  replies to and its replies, its popup.
- Markup annotations, each with its own appearance, so every viewer shows it the same and PDF/A accepts it:
  `PdfPage.AddNote` (a note or comment icon), `AddReply`, `AddFreeText` (wrapped in its box, with a border and
  background), `AddTextMarkup` (highlight, underline, strikeout, squiggly over rectangles or quadrilaterals) and
  `MarkText`, which marks every place the page shows a text, line by line; `MarkupOptions` for author, subject,
  color, opacity, date, name and free text's font.
- Shape annotations with their appearances: `AddSquare`, `AddCircle` (interior color, border width, dashes),
  `AddLine` and `AddPolyline` with line endings (arrows, circles, squares, diamonds, butts, slashes), `AddPolygon`,
  `AddInk` (freehand strokes, round), and `AddStamp`: the 14 standard stamps as their words in a frame, or a stamp
  drawn by your own code.
- Flattening: `PdfForm.Flatten` (every field but signatures, or some by name), `PdfPage.FlattenAnnotations` (every
  type but links, or some types) and `PdfDocument.Flatten` draw each appearance into its page where it showed,
  through its matrix, and remove the fields, widgets and annotations, the form with its last field. Hidden and
  non-printing ones are left out; annotations without an appearance stay. pdfium draws a flattened page as it drew
  the page before.
- The Annotations sample and a guide page on annotations; validate.py checks the annotations a sample lists in
  `<name>.expected-annotations.txt` (pypdf reads them, poppler draws each) and that a file renders like the one its
  `<name>.renders-like.txt` names.
- Linear barcodes drawn as vectors: `LinearBarcode` for Code 128 (the shortest mix of code sets), GS1-128, Code 39,
  EAN-13, EAN-8, UPC-A, Interleaved 2 of 5 and ITF-14, with their check digits; `ContentBuilder.DrawBarcode` draws one
  into a rectangle as one filled path, with its text under the bars and bar width reduction for print. zxing-cpp
  decodes every symbology back.
- QR codes (ISO/IEC 18004): `QrCode.Encode` for text or bytes, versions 1 to 40, error correction L, M, Q and H, the
  text in the shortest mix of numeric, alphanumeric and byte segments, UTF-8 behind an ECI, the mask with the lowest
  penalty; `DrawBarcode` draws it square as one filled path. zxing-cpp decodes every version at every level.
- DataMatrix codes, ECC 200 (ISO/IEC 16022): `DataMatrix.Encode` for text or bytes, the 24 square and 6 rectangular
  symbols, the smallest that fits or one given, the data in the shortest mix of ASCII, C40, Text and Base 256; text
  that isn't ASCII announced by an ECI. zxing-cpp decodes every size.
- Barcodes in layouts (`slot.Barcode`, `BarcodeElement`) and in XSL-FO: Barcode4J's XML in
  `fo:instream-foreign-object`, as Apache FOP reads it, with Barcode4J's defaults; settings PdfOmnibus can't follow are
  refused by name. EAN and UPC digits carry the whole number as `/ActualText`.
- The Barcodes sample and a guide page on barcodes; validate.py decodes the barcodes a sample lists in
  `<name>.expected-barcodes.txt` with zxing-cpp, from pages poppler renders.
- `SystemFontResolver`: installed fonts (.ttf, .otf, .ttc) by family and style, read from their own name and OS/2
  tables; of a face installed with both outlines, the TrueType one.
- `PdfOmnibus.Fo`: XSL-FO from XML and an XSLT 1.0 stylesheet, its formatting objects and computed
  properties; anything outside the supported part is refused by name (ADR 0004).
- `FoFormatter`: pages from XSL-FO page masters, page-sequence-masters choosing a master per page
  (first, last, rest, odd, even), static content in the regions around the body, page numbers.
- `LayoutCanvas.For`: a canvas for an area of a page, for renderers of your own.
- XSL-FO blocks and inline text: line heights (`normal` 1.2, Antenna House's), white space, alignment, `no-wrap` lines,
  `overflow="hidden"` clipping, margins as spaces resolved between blocks, borders, padding and backgrounds that leave
  out the side at a page break, keeps, widows and orphans, leaders as rules. `FoOptions.FontSize` (10pt, was
  `MediumFontSize` at 12) and `FoOptions.NormalLineHeight`.
- XSL-FO tables in the fixed layout: column widths in lengths, percentages and `proportional-column-width()`, column
  spans, headers repeated after breaks, borders collapsed onto the grid lines, cell heights and `display-align`, rows
  that break or keep with their neighbors, tables kept together.
- `ContentBuilder.DrawText(block, first, count, x, top)`: some of a rich text block's lines.
- XSL-FO block-containers placed absolutely against their reference area (or the page, for fixed), or in the flow at
  a fixed height that clips what overflows; external-graphic in JPEG, PNG and BMP at the image's own resolution
  (96 dpi, Antenna House's, when it gives none), with content-width, content-height and scaling. A page whose body has
  no room, as on a cover page, shows its static content and the flow starts on the next. `FoOptions.ImageResolution`
  and `FoOptions.BaseDirectory`.
- XSL-FO bodies in columns (`column-count`, `column-gap`), filled in turn; `break-before` and `break-after` for columns
  and pages, a first child's break taken as its parent's. Blocks with `span="all"` across the columns, as Antenna House
  lays them out: the columns above them balanced, those at the end of the flow not.
- XSL-FO `page-number-citation`: the page an id is first drawn on, from the pass before, counted again until it stays
  the same ("Page 1 of 3"); a missing or repeated id warns. Static content longer than its region is shown, as
  Antenna House shows it, and clipped only where the region's overflow is hidden.
- `FoRenderer.Render(xml, stylesheetPath, options)`: XML and an XSLT stylesheet to PDF bytes in one call, stylesheets
  compiled once and installed fonts indexed once; `FoRenderOptions.AntennaHouseService` for replacing
  Antenna House in a service (PDF 1.4, fonts embedded, colors as gray: `FoOptions.Grayscale`). Generic font
  families are the installed font for them when a resolver has it. A sample (samples/XslFo) and a guide page.
- `PdfDocument.Version`: the PDF version the header declares, 1.4 to 2.0.
- XSL-FO checked on 27 existing documents (662 pages, the same page counts, words within 0.04 pt):
  keeps chain, a continued table part keeps its first row's own top border; `tools/fo-compare` reports both formatters'
  times.
- XSL-FO pages as Antenna House makes them, measured with `tools/fo-compare` (docs/research/xsl-fo-antenna-house.md):
  baselines placed by the font's OS/2 metrics, text kerned (`FoOptions.Kerning`), leaders after text, no border at
  the top of a table continued after a break, rows that move whole when a cell can't start, a table's header with
  no body rows.
- `TextSpan.Kerning`: rich text kerned by the font's letter pairs, never a pair with a space, as Antenna House kerns. `Font.TypoAscender`, `TypoDescender`
  and `WinDescent`: the OS/2 metrics layout engines place lines by.
- `PdfImage.FromBmp`: Windows and OS/2 bitmaps, decoded as Pillow decodes them. `PdfImage.Load` tells JPEG, PNG and BMP
  apart by their first bytes. `PdfImage.Resolution`: the pixels per inch a BMP, PNG (pHYs) or JPEG (JFIF) gives.
- XSL-FO: SVG in `instream-foreign-object` (svg, g, rect, line, circle, ellipse, polyline, polygon and path, with
  fill, stroke, opacity and transforms), sized as images are; `cmyk()` colors as DeviceCMYK, in properties and SVG.
- XSL-FO: SVG clip paths (SVG 1.1, 14.3): `clip-path="url(#id)"`, as an attribute or in style, on shapes and groups,
  to a `clipPath` in `defs` or anywhere in the svg; its children with their transforms and `clip-rule`,
  `clipPathUnits` in user space or the bounding box, the clipPath's own transform and clip-path; clips nest by
  intersecting. Logos that a drawing program clips draw as Antenna House draws them; they were refused. `mask`,
  `filter`, markers and `<style>` sheets in an svg are refused by name.
- OpenType fonts with CFF outlines (.otf): `EmbedFont` reads them as it reads TrueType fonts and embeds them as a
  CIDFontType0 with a CFF subset (FontFile3 /CIDFontType0C). Only the glyphs used and the subroutines they call are
  kept; name-keyed and CID-keyed fonts alike, so CJK fonts too. CFF2 (variable) fonts are refused by name.
- XSL-FO written for Antenna House: `axf:document-info` sets the document information; `fo:declarations` with
  `fo:color-profile` is accepted; `rgb-icc()` colors are their CMYK values or their sRGB fallback; XSL 1.0's
  `position="absolute"` and `"fixed"`. `FoDocument.DocumentInfo`.
- Links and bookmarks that open another PDF file (remote go-to actions): `FileDestination.Fit`, `At`, `FitWidth`,
  `FitRectangle` (a page index) and `Named`, given to `PdfPage.AddLink(..., FileDestination, newWindow)` and
  `Outline.Add` / `OutlineItem.Add`; `LinkAnnotation.FileDestination`, `LinkAnnotation.NewWindow` and
  `OutlineItem.FileDestination` read them back. Paths are written as file specifications, "/" between their parts and a
  name outside ASCII also in /UF, except in PDF/A-3, which takes a text string there. `validate.py` follows them: the
  file must sit where the link says and hold the page or name. The Document sample links to an appendix file.
- `PdfPage.Underlay` draws under a page's content, as iText's `GetUnderContent` does: a background, or a page number
  or watermark that hides nothing. On a page of an opened file or an imported one, `/Contents` becomes
  `[underlay, q, own streams, Q, stamp]`, the underlay in a q/Q pair of its own; on a new page it comes first in the
  page's stream. Text extraction, redaction, tagging (artifacts; MCIDs on new pages) and incremental saves see it.
  The Watermark sample draws a band under each page's heading.
- `PdfDocument.ImportPageAsForm` and `ContentBuilder.DrawPage`: a page of another PDF as a form XObject, drawn at any
  size as often as wanted, shown as a viewer shows it (crop box, /Rotate), its text still extractable.
- XSL-FO `external-graphic` with a PDF source: `#page=n` picks the page; plain paths as well as `url()`; a height in
  percent is of the reference area, as Antenna House takes it.
- XSL-FO `reference-orientation` on block-containers: content turned 90, 180 or 270 degrees, absolute or in the flow,
  as Antenna House turns it; on page masters and regions it is refused by name.
- `PdfDocument.Attachments`: files attached to a document (the /EmbeddedFiles name tree), added with their media
  type, description, dates and relationship, listed, read and removed; an opened file's read through name trees of
  any depth and kept by incremental saves.
- PDF/A-3 (`PdfA3b`, `PdfA3u`, `PdfA3a`): PDF/A-2 with attachments of any kind, each with a media type and associated
  with the document (the catalog's `/AF`); PDF/A-2 takes only attachments that are PDF/A files themselves.
- ZUGFeRD 2 / Factur-X 1 e-invoices: `PdfDocument.AttachInvoice(xml)` attaches the invoice's CII XML as
  `factur-x.xml` (`xrechnung.xml` for XRECHNUNG), related as its profile says, with the Factur-X XMP and its extension
  schema, in a PDF/A-3 document; `PdfDocument.Invoice` reads the XML and its profile back, older ZUGFeRD names
  included. `InvoiceProfile` names the profiles.
- The EInvoice sample: a PDF/A-3b Factur-X invoice whose CII XML is built from the same lines as its pages; CI checks
  it with veraPDF, with Factur-X's hybrid rules (tools/validate/validate.py) and with Mustang's validator
  (tools/validate/mustang.sh, the jar pinned by its SHA-256). A guide section on attachments and e-invoices.
- Documentation for every public member, which the build now requires; an API reference site and eight guides
  (getting started, text and fonts, images, layout, editing, text extraction, forms and signatures, PDF/A and
  PDF/UA), with examples that CI compiles and runs.

### Changed
- The HTML package's margin boxes are as wide as their content on each page, as CSS Paged Media 3 sizes them (5.3.2)
  and WeasyPrint lays them out: `@top-left` and `@top-right` share the row by what they hold, `@top-center` stays
  centred with the room either side, and each box's background is as wide as its text and padding. A long title
  beside a short page number stays on one line. The boxes down each side share its height as WeasyPrint shares it,
  and `width` and `height` on a margin box size it. Until now the three boxes across the top or bottom took a third
  of the width each (a half without a middle box), and those down a side a third of the height.
- Redaction clears a JPEG image partly in an area instead of removing it whole. The image is changed in its DCT
  coefficients, as jpegtran wipes a region: every 8×8 block an area reaches becomes, whole, a block of the paper's
  color, and every other block keeps its data bit for bit. Whole blocks, because a pixel kept in a block partly in the
  area still carries what was removed (docs/research/jpeg-redaction.md): up to 7 pixels past the area show the paper,
  15 of color at half resolution. Dummy blocks are made anew, and the file is written anew, JFIF and Adobe markers
  without thumbnails and no other marker of the original's (EXIF, XMP, ICC, comments). Arithmetic-coded, 12-bit,
  lossless and hierarchical JPEG are still removed whole, as are JPEG 2000 and JBIG2 images. The Redaction sample
  redacts the address label on a photo of a parcel, and CI checks that the rest of the photo renders as before.
- Redaction clears a CCITT fax image (a scan, a fax, a stencil of scanned text) partly in an area instead of removing it
  whole: its pixels are decoded (ITU-T T.4 and T.6, every /DecodeParms entry), the ones the areas reach cleared, and the
  image coded again as Group 4 from its samples alone, so every other pixel stays as it was and the file stays about as
  small. Two images that differ only in the areas come out the same. Uncompressed mode, damaged data, and data viewers
  show differently (fewer rows than /Height, missing EOLs, /Columns other than /Width; docs/research/ccitt-redaction.md)
  still remove the image whole, with the reason, since clearing it would change some viewer's picture outside the areas.
- Redaction clears a JBIG2 image (a scan, often coded as symbols other pages share) partly in an area instead of
  removing it whole. A JBIG2 decoder (ITU-T T.88, every segment type PDF may hold: generic, refinement, text and
  halftone regions, symbol and pattern dictionaries, arithmetic and Huffman coding) gives its pixels; the ones the areas
  reach are cleared and the image written as CCITT Group 4. The shared symbol dictionary (/JBIG2Globals) holds the
  shapes of what was redacted, so every other image that shares it is coded anew as Group 4 too, every pixel as it was,
  and the dictionary goes when the file is saved; an image that can't be keeps it, which the report says. JBIG2 data
  that pdfium and jbig2dec (MuPDF) show differently is removed whole, with the reason (docs/research/jbig2-redaction.md).
- Redaction clears a JPEG 2000 image (JPXDecode) partly in an area instead of removing it whole, the last image format
  that went whole. A JPEG 2000 decoder (ITU-T T.800: JP2 files and codestreams, tiles, every progression order,
  precincts, layers, every code-block style, the 5-3 and 9-7 wavelets, component transforms, regions of interest)
  decodes it as OpenJPEG does, which pdfium, poppler, MuPDF and pdf.js all use; the pixels the areas reach are cleared
  and the image written with Flate, its palette applied and an opacity channel /SMaskInData uses turned into /SMask.
  Nothing of the codestream or its boxes stays. A lossily coded image already carries faint traces of an area's content
  around it, so the 8 pixels around each area are cleared too and the report says so;
  `RedactionCleanup.LossyJpeg2000Margin` sets the margin and `RemoveLossyJpeg2000Images` removes such images whole.
  What viewers draw differently (sub-sampled or signed components, depths below 8 bits outside Indexed, sYCC or ICC
  colour without /ColorSpace, premultiplied opacity, a size other than the dictionary's, data cut short) is removed
  whole, with the reason (docs/research/jpx-redaction.md).
- Images redaction writes with Flate use PNG predictors, each row's filter chosen as libpng does: a fifth smaller.
- Kerning comes from the font's GPOS table too, as HarfBuzz applies it: pair adjustments of the `kern` feature (glyph
  pairs and classes, extension lookups, lookup flags), which replace the `kern` table when the font has them for Latin
  text. Fonts that keep their kerning only in GPOS, such as Noto Sans, are now kerned without the HarfBuzz package; every
  pair of letters, digits and punctuation in the fonts checked kerns as HarfBuzz kerns it (docs/research/gpos-kerning.md).
  The default shaper looks right-to-left pairs up in reading order, so kerned Hebrew lands where HarfBuzz draws it;
  measuring kerned text stays as fast as with a `kern` table. Antenna House kerns by GPOS too, so XSL-FO output kerns
  such fonts as it does.
- XSL-FO: a block or list block with no margin on a side keeps its content where its parent's is, its border and padding
  outside it, as XSL's indent rule says and Antenna House places it; they were drawn inside. An explicit
  `space-before` or `space-after` now wins over the margin the `margin` shorthand sets.
- XSL-FO: a table row that goes on from the page before has no top border and no top padding there, and the part before
  the break no bottom border, as Antenna House discards them.

### Fixed
- XSL-FO: SVG reads `display` and `visibility` (SVG 1.1, 11.5): a hidden layer, such as `<g style="display:none">` a
  drawing program keeps, is left out, as Antenna House leaves it out; it was drawn over the visible one.
  `visibility="hidden"` is inherited, and a child that sets `visible` shows.
- XSL-FO: an SVG of zero width or height, such as `<svg width="0" height="0"/>` for "no logo", draws nothing, as SVG
  1.1 says, and takes the room Antenna House gives it; it ended the render with an unhandled exception. A negative
  width or height is an `FoException`.
- XSL-FO and HTML: a word's narrowest width, which `table-layout="auto"` columns and shrink-to-fit boxes start from,
  is kerned as its line is. It was measured without kerning, a little wider than the word is drawn.
- Preserved spaces a line ends with count when it is aligned, as Antenna House and WeasyPrint align them:
  `TextSpan.PreserveSpaces`, set by XSL-FO's `white-space-treatment="preserve"` and by the HTML package's `white-space:
  pre`, `pre-wrap` and `break-spaces`. A right-aligned line ending in such spaces ends that far before the edge; the
  spaces still don't decide whether a word fits on the line.
- Lines leave out only the spaces (U+0020) and tabs they end with when they are aligned: a no-break space or an en
  space at a line's end keeps its width, as XSL's `suppress-at-line-break="auto"` says and Antenna House and WeasyPrint
  lay it out. In the HTML package, outside list markers keep the space they end with, so they sit where WeasyPrint puts
  them, not one space to the right.
- XSL-FO: a link, footnote citation or line height in a paragraph continued from an earlier page took the span of
  the paragraph's start, so the link landed on the wrong text.
- XSL-FO keeps spaces where `white-space-collapse="false"` and `white-space-treatment="preserve"` say, and a space
  before a preserved line feed where `white-space-treatment` keeps it; they were collapsed whatever these said. A
  character the font lacks is drawn as "?" with a warning, and a zero-width one it lacks goes, where the formatter
  threw an `ArgumentException`.
- XSL-FO graphics as Antenna House places them: the line's half-leading over a graphic taller than the line; content
  smaller than its viewport placed by `text-align` and `display-align`; an absolutely positioned block after a graphic
  that overflowed the page stays on that page. SVG given as text in `instream-foreign-object`, as `xsl:value-of` copies
  markup kept as text in the data, is drawn as SVG.
- XSL-FO: at the top of a page or column, a block's `space-before` is dropped and its `margin-top` kept, and the space
  after a column's last block doesn't carry into the next column, as Antenna House lays them out.
- XSL-FO block-containers, as Antenna House lays them out: content taller than its box is aligned by `display-align`
  all the same, over the box's top; an absolutely positioned container without a height reaches the bottom of its
  reference area.
- Text extraction:
  - fonts whose embedded Type 1 program has its own encoding (TeX's fonts) read as that encoding says;
  - `/ToUnicode /Identity-H` given as a name reads codes as their own Unicode;
  - Flate data with a wrong zlib checksum is inflated whole;
  - Zapf Dingbats glyph names apply only to Dingbats fonts;
  - a bare sign in content (`-`) is 0;
  - a damaged CMap loses only what it spoils.
- Signature verification and revisions: Microsoft Word's hybrid updates, whose cross-reference stream lies in the
  original, split into revisions; the same move after a signature, over its bytes, is reported as a shadow attack.
- Damaged files no longer throw unexpected exceptions: a key length in an RC4 or AES-128 encryption dictionary
  longer than MD5 gives is held to 16 bytes, and zlib's own errors in damaged Flate data keep what was inflated
  before them. Seeded mutation tests of the parser fixtures guard this in CI.

### Known limits
- Signature verification doesn't check revocation (CRLs and OCSP responses): .NET has no API for checking
  embedded revocation data.
- Tagging, PDF/A and PDF/UA apply to documents PdfOmnibus creates, not to opened files.
- Symbol and ZapfDingbats can't be used in PDF/A documents.
- Text in mixed styles (`RichTextBlock`, the layout engine's text) runs left to right, one glyph per character;
  shaping and right-to-left text need `TextBlock`, which has one style.
- XSL-FO and HTML cover what their guides list; anything else (in HTML: flexbox, grid, floats and positioning but
  `fixed`) is refused by name, never left out silently.

## [0.1.0] - 2026-12-01

The first release: a PDF library written from ISO 32000, in two packages. `PdfOmnibus` has no native
dependencies; `PdfOmnibus.Shaping.HarfBuzz` adds text shaping with HarfBuzz. Their namespaces are `PdfOmnibus` and
`PdfOmnibus.Shaping.HarfBuzz`.

### Added

#### Creating PDFs
- Pages, the 14 standard fonts with Adobe's metrics, WinAnsi text, and Flate compression.
- Vector graphics: paths, fills and fill rules, clipping, colors in gray, RGB and CMYK, line styles, transforms and
  opacity.
- Images: JPEG embedded as is; PNG decoded, with transparency as a soft mask; raw pixels in gray, RGB and CMYK.
- Embedded TrueType fonts, subset to the glyphs used, with a ToUnicode map so their text copies.
- Paragraphs broken into lines by Unicode's line breaking rules (UAX #14): aligned or justified, with line and
  paragraph spacing, kerning, fallback fonts, and right-to-left text ordered by the bidirectional algorithm (UAX #9).
  With `PdfOmnibus.Shaping.HarfBuzz`: ligatures, Arabic joining and Indic vowel signs.
- Links, named destinations, bookmarks, page labels, document information and XMP metadata, and viewer settings.
- Compact files: object streams and cross-reference streams.

#### Layout
- A layout engine: columns, rows, padding, backgrounds, borders, alignment and fixed sizes, each breaking across
  pages with its content.
- Text in mixed styles: spans with their own font, size, color and underline, sharing each line's baseline.
- Tables with constant, automatic and relative columns, cells spanning columns and rows, and header rows repeated on
  every page.
- Page templates with headers and footers, page breaks, and "Page X of Y".
- A fluent API over all of it: `document.Compose(PageSize.A4, page => …)`.

#### Opening and editing
- A parser for real-world and damaged files: cross-reference tables and streams, object streams, all standard
  filters, repair of broken cross-references, and RC4 and AES decryption. Of the 889 files in pdf.js's test corpus,
  880 open, with qpdf's page count wherever qpdf reads them.
- Editing: changing metadata and pages, merging, splitting, stamping onto existing pages, and incremental saves that
  keep the original bytes.
- Text extraction in reading order, with each letter's position and font. On the corpus, 751 of the 851 files pypdf
  also reads give the same characters.

#### Forms, security and signatures
- Filling AcroForms (text, check boxes, radio buttons, combo and list boxes) with appearances drawn by PdfOmnibus, and
  creating forms.
- Encrypting with AES-128 or AES-256, with user and owner passwords and permissions.
- Signing: PAdES B-B and B-T (with an RFC 3161 timestamp) or PKCS #7, certification (DocMDP), and prepared signature
  fields, through a signer interface that also works with keys outside the process.
- Verifying signatures: what each covers, whether it is intact, its certificate chain at the signing or timestamp
  time, and what changed in later revisions and whether a certification allows it.

#### Standards
- Tagged PDF: a structure tree with marked content, artifacts, alternate text and table header scopes.
- PDF/A-2b, PDF/A-2u and PDF/A-2a, with the standard fonts replaced by embedded ones and an sRGB output intent;
  PDF/UA-1. veraPDF passes the samples.

### Known limits
- Signature verification doesn't check revocation (CRLs and OCSP responses): .NET has no API for checking
  embedded revocation data.
- Tagging, PDF/A and PDF/UA apply to documents PdfOmnibus creates, not to opened files.
- Symbol and ZapfDingbats can't be used in PDF/A documents.
- Text in mixed styles (`RichTextBlock`, the layout engine's text) runs left to right, one glyph per character;
  shaping and right-to-left text need `TextBlock`, which has one style.
- Some public members have no XML documentation yet.

[Unreleased]: https://github.com/inferenceailab/PdfOmnibus/compare/v2.3.0...main
[2.3.0]: https://github.com/inferenceailab/PdfOmnibus/compare/v2.2.0...v2.3.0
[2.2.0]: https://github.com/inferenceailab/PdfOmnibus/compare/v2.1.1...v2.2.0
[2.1.1]: https://github.com/inferenceailab/PdfOmnibus/compare/v2.1.0...v2.1.1
[2.1.0]: https://github.com/inferenceailab/PdfOmnibus/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/inferenceailab/PdfOmnibus/releases/tag/v2.0.0
