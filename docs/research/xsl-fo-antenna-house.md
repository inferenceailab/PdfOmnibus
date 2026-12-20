# PdfOmnibus.Fo against Antenna House Formatter

PdfOmnibus's XSL-FO formatter, measured against Antenna House Formatter 7.0 with
`tools/fo-compare`: the same XML and stylesheet through both, the pages rasterized and compared pixel by pixel and
word by word. This records what was found, what was changed to match, and the one difference left. Measured on
2026-12-01.

## What was compared

- **12 stylesheets,** in A4 and A5.
- **Synthetic documents:** each fills several pages: multi-column bodies, tables across pages, cover pages, a header on every page.
- **Kept outside this repository:** the stylesheets and documents (ADR 0004).
- **Settings:** Antenna House ran with PDF 1.4, fonts embedded and RGB as gray, and its built-in defaults otherwise.

| | Before the fixes below | After |
|---|---|---|
| Documents with the same page count | 11 of 12 | 12 of 12 |
| Words on the same page as Antenna House's | about 98% | 10,829 of 10,829 |
| Largest distance of a word from Antenna House's | 2.1 pt (not counting misplaced pages) | 0.16 pt |
| Largest per-page median distance | 0.84 pt | 0.01 pt |
| Pages with more than 0.2% of pixels differing | 9 | 3 (see "Accepted") |

## Larger documents

- **What was compared:** 27 existing documents of very different sizes, 662 pages in all, kept outside this repository.
- **What they found:** three more things, now changed (below):
  - Kerning doesn't apply to pairs with a space.
  - Keeps chain.
  - A continued table part keeps its first row's own top border.

| | Result |
|---|---|
| Documents with the same page count | 27 of 27 |
| Words matched | 339,493 of 339,511 (the 18 left: words that overlap, which pdfium groups differently) |
| Largest distance of a word, but for the two documents below | 0.04 pt |
| Pages with more than 0.2% of pixels differing | 99, all in the two documents with the A5 hairline rules (see "Accepted") |
| Time, all 27, a process start each | Antenna House 323 s, PdfOmnibus 152 s |

The 12 synthetic documents still match as they did: every word within 0.04 pt.

## The remaining stylesheets

Phase 18 compared 13 more stylesheets the same way. They use blocks across two columns, SVG kept as text, turned images, and pages of a PDF as images. They are kept outside this repository too.

- **The documents:** sample and synthetic data.
- **The fonts:** from a folder, given to both formatters with `--fonts`; nothing was installed.
- **What they found,** now changed (below, "Graphics in their line" and "Turned and positioned containers"; and under "Columns and blocks across them"):
  - SVG given as text is drawn as SVG.
  - A graphic sits under its line's half-leading.
  - Content smaller than its viewport is aligned in it.
  - What takes no room stays on a page a graphic overflowed.

| | Result |
|---|---|
| Stylesheets formatted with no refusal and no warning | 13 of 13 (one is a copy of another) |
| Documents with the same page count | 13 of 13 |
| Largest distance of a word | 0.02 pt |
| Pages with more than 0.2% of pixels differing | none (the most: 0.017%) |

The 27 documents above, run again with fonts from a folder after these changes, match as they did: 339,493 of 339,511 words, every one within 0.04 pt but for the two documents with the A5 hairline rules.

## What was changed

### Where the baseline goes in a line
XSL leaves the font's ascent and descent to the formatter (7.29.4). Antenna House doesn't use the font's hhea
ascender and descender, which most layout engines do.

- **The rule:** it centers a 1em box in the line. The baseline goes at the lower of two positions in that box:
  - the OS/2 typographic ascender and descender, centered: `(1 + typoAscender - typoDescender) / 2`
  - the Windows descent above the box's bottom: `1 - winDescent`
- **Measured on 10 fonts at 100pt,** each with line-height equal to the size (baseline below the line's top, in points):

| Font | Antenna House | Typographic, centered | 100 − Windows descent |
|---|---|---|---|
| Arial | 78.809 | 75.879 | **78.809** |
| Times New Roman | 78.369 | 73.877 | **78.369** |
| Courier New | 71.216 | **71.216** | 69.971 |
| Verdana | 79.004 | 77.905 | **79.004** |
| Georgia | 78.076 | 76.978 | **78.076** |
| Tahoma | 79.346 | 77.905 | **79.346** |
| Segoe UI | 75.879 | **75.879** | 74.902 |
| Calibri | 75.000 | **75.000** | 73.145 |
| Consolas | 74.902 | 74.268 | **74.902** |
| Trebuchet MS | 77.783 | 76.611 | **77.783** |

- **The fit:** the larger of the two matches every font to the thousandth of a point, including Trebuchet MS, which wasn't used to find the rule. Line heights were already the same.
- **The change:** `Font` gives `TypoAscender`, `TypoDescender` and `WinDescent`, and the FO formatter places lines by them.
- **Before:** every line was 0.059em too low in Arial, 0.35pt at 6pt.

### Kerning
- **What Antenna House does:** it kerns by default (`pair-kerning`), between letters only. It leaves a pair with a space alone, though Arial kerns "space A".
- **What changed:** `TextSpan.Kerning` kerns letter pairs within a span's words, and across a break opportunity inside a word (after a hyphen), never a pair with a space. FO text is kerned unless `FoOptions.Kerning` is false.
- **Before:** words drifted by up to 2.1pt after a kerned pair ("Te" in a large title, "y," in body text). Kerning the space too moved every word after " A" by 0.45pt at 6pt.

### Leaders
- **After text:** a leader after text goes on the text's last line if it fits after the space, and otherwise on a line of its own.
  - That line is kept with the text, as widows and orphans keep the two lines of one block together.
  - Before, the leader was left out with a warning, and the pages drifted.
- **Position:** the rule is centered on the baseline, not standing on it.
- **Drawing:** it is drawn as Antenna House draws it: round caps, clipped to its length and three times its thickness.

### Tables
- **A continued part:** where a table continues after a page or column break with no header repeated, the first row keeps only its own top border, its cells' and its own, and not the one between it and the row above.
  - Rows with only bottom borders start the part with none. Before, half the row above's border pushed that column down by 0.43pt.
  - Rows with top borders keep half of it.
- **Keeps chain:** rows (and blocks) kept each with the next move together. Each must fit whole after the one before, up to the first that may break after it; a row breaking inside still holds the keep. Before, only the next row had to start, so a heading kept with a header row kept with the first item could be left alone at a page's foot, and two documents ended a page short.
- **Rows that move whole:** a row breaks across pages only where every cell with content left can show some of it. A cell whose first line doesn't fit sends the whole row to the next page, as Antenna House does.
- **No body rows:** a table without body rows still shows its header.

### Static content and pages
- **Static content longer than its region:** it is drawn in full (the region's overflow is `auto`), and clipped only where the region says `overflow="hidden"`. Before, a footer's second row was cut off.
- **A page whose body has no room:** a cover page all in region-before shows its static content, and the flow starts on the next page.

### Turned and positioned containers
Measured with synthetic documents for `reference-orientation`: containers 60 points wide and 20 high, absolute and in the flow, at 0, 90, 180, 270 and -90. PdfOmnibus now draws every box exactly where Antenna House does, and its text within 0.2pt.
- **Turned a quarter:** width and height are the container's own, along and across its turned text. At 90 or 270 the box is its height wide and its width high on the page; `left` and `top` place that box. In the flow it takes its width down the page.
- **Which way:** at 90 text runs up the page, its first line at the box's left; at 180 upside down, its first line at the bottom; at 270 (and -90) down the page, its first line at the right.
- **Taller content is aligned too:** with `display-align` center or after, content taller than its box goes over the box's top, by half or all of the difference. PdfOmnibus put it at the top. This holds for upright containers too.
- **No height:** an absolutely positioned container without `height` or `bottom` reaches the bottom of its reference area (at 90 or 270, its right edge), its background with it. PdfOmnibus made it as high as its content. This holds for upright containers too.

### Borders of positioned containers and of inlines
Measured with synthetic documents: containers of 100 by 40 points with even and uneven borders and padding, placed by
`left` and `top`, by `right` and `bottom`, by all four and without a size, at 0, 90, 180 and 270; and inlines with a 1pt
border above and below in Arial, Times New Roman, Courier New, Segoe UI and Calibri at 20pt, line-height normal and 30pt.
- **Positioned containers:** `left`, `top`, `right`, `bottom`, `width` and `height` are the content's box. Padding and
  border go outside it, as the border of a block without a margin does ("Indents and the box model"). PdfOmnibus drew
  them inside.
- **Turned containers:** only the content turns. `border-left` and `padding-left` stay on the page's left. PdfOmnibus
  turned them with the content, which shows only where the sides differ.
- **Inlines:** background, padding and border go around a box one em high, centered in the line as "Where the baseline
  goes in a line" has it, in every font. PdfOmnibus took the font's ascent and descent.
- **Not changed:** a container in the flow without a margin still has its border inside its place (Antenna House puts it
  outside), and an absolute container without `left` and `top` too.

### Columns and blocks across them
Measured with synthetic documents (a two-column body, Helvetica 10pt in 12-point lines), for `span="all"`. PdfOmnibus now places every word within 0.1pt of Antenna House's in each case.
- **Balanced above a spanning block:** columns followed on the same page by a block with `span="all"` are balanced, the first as tall as any (seven lines: four and three; nine table rows: five and four). A forced column break is kept: the columns are as tall as it makes them. The spanning block goes under the tallest column.
- **Not balanced at the end of the flow,** nor when a page break moves the spanning block to the next page: those columns fill in turn as usual.
- **Longer than a page:** whole pages fill column after column; only what is left on the spanning block's page is balanced.
- **The top of an area:** the top of a page, of a column, and of each part above, across and below the columns. There, Antenna House drops a block's `space-before` and keeps its `margin-top`. The space after the last block of a column ends with it; it doesn't push the next column's first block down. PdfOmnibus kept both kinds of space at the top of a page and carried the space into the next column. The stylesheets above set margins, so their documents didn't show it.

### Graphics in their line
Measured with synthetic documents: an SVG drawing 50 by 30 points in blocks of several font sizes and line heights, and in viewports larger than itself.
- **Half-leading:** a graphic taller than its line sits under the line's half-leading, (line-height - font-size) / 2: 1 point at 10pt in 12-point lines, 5 at 10pt in 20-point lines, none at font-size 0. Under the graphic is the line's descent, as under text. PdfOmnibus put the graphic at the line's top. The first 12 stylesheets set font-size 0 around their images, so their documents didn't show it.
- **In its viewport:** a graphic smaller than its viewport (`width` and `height` larger than its content) is placed in it by its `text-align` and `display-align`, both inherited from its block. PdfOmnibus put it at the viewport's top-left corner.
- **SVG as text:** markup in `instream-foreign-object` as text (what `xsl:value-of` makes of SVG kept in the data as text) is read as markup, and drawn.
- **After an overflow:** a graphic as high as the page (`height="100%"` of the body), with its line's descent, overflows the page. A block placed absolutely after it stays on that page, as it takes no room. PdfOmnibus moved it to a page of its own.

## Beyond those stylesheets

Phase 22 formats what general stylesheets use and those above don't, each part measured with synthetic documents
in Liberation Sans, both formatters given the same font folder.

### Indents and the box model
Measured with blocks that have a 1pt border and 10pt padding: no margins, `margin-left` only, both margins, the
`margin` shorthand, and inside a block with `margin-left="30pt"`.
- **No margin on a side:** the content stays where the parent's is, and the border and padding go outside it, past the
  body's edge if need be. This is XSL's rule (5.3.2): with no margin specified, the indent is inherited and the margin
  follows from it. PdfOmnibus drew border and padding inside. The one padded block in the stylesheets above gives
  `margin`, so their documents didn't show it, and still match.
- **A margin given:** border and padding inside it, as before.
- **`start-indent` and `end-indent`:** measured from the reference area (the region, a cell, a container), not from the
  parent: `start-indent="0pt"` inside a block with a margin brings the content back to the region's edge. PdfOmnibus
  ignored them; the stylesheets above don't use them.
- **`margin` and an explicit `space-after`:** `margin="0pt" space-after="20pt"` leaves 20 points after the block. The
  explicit space wins over the margin the shorthand sets; PdfOmnibus took the margin.
- Result: 24 of 24 words where Antenna House puts them, within 0.01pt.

### Lists
Measured with bulleted, numbered, nested and bordered lists, right-aligned labels, two-block bodies, and a 30-item list
across two pages.
- **Label and body:** the label ends `provisional-label-separation` before the body; the body starts
  `provisional-distance-between-starts` after the list's start, through `label-end()` and `body-start()`.
- **Without those functions,** label and body both span the list and overlap, as XSL says.
- **Across a page:** an item's body goes on on the next page, its label on the first part only.
- Result: two pages, 1277 of 1277 words within 0.05pt of Antenna House's.

### Links and bookmarks
Measured with a web link that wraps over two lines, one inside a sentence, a link to a heading on the next page, and
nested bookmarks, one with `starting-state="hide"`.
- **A link's rectangles:** one per line of its text, from its first letter to its last, as high as its font size and
  centered in the line (its em box): 10 points in a 12-point line, under the line's 1-point half-leading.
- **Where a link or bookmark leads:** the top left of the target's area (the body's top for a block at a page's top,
  its space-before dropped there). Antenna House writes named destinations; PdfOmnibus writes the page and position
  directly, which viewers treat alike.
- **Bookmarks:** the titles' white space collapsed; a bookmark with children open, or closed with
  `starting-state="hide"`.
- Result: all four rectangles, both targets and all four bookmarks as Antenna House makes them, within 0.01pt.

### Running headers: markers
Measured with a dictionary of 16 entries in two chapters on eight A5 pages, each entry and chapter a block with a
marker, entries long enough to run over a page; a header retrieving the entries at all four positions and the
chapter, a footer retrieving the chapter with `retrieve-boundary="page"`.
- **The four positions:** first-starting-within-page and last-starting-within-page take the first or last marker whose
  element starts on the page; first-including-carryover the first on the page, an element continued from the page
  before included; last-ending-within-page the last whose element ends on the page.
- **A page none qualifies on:** the last marker before it, within the page-sequence (the default boundary) or the
  document; with `retrieve-boundary="page"`, nothing.
- **What is retrieved** inherits from where `fo:retrieve-marker` stands: the header's font and size, not the marker's
  block's.
- Result: eight pages, every header and footer word where Antenna House puts it, within 0.04pt, but one space (below).
- **Accepted:** in one footer of eight, Antenna House drops the space after the retrieved chapter title
  ("part two(page 5)"); it keeps it on page 1, written the same way. PdfOmnibus keeps it on both.

### Footnotes
Measured with 14 paragraphs on A5 pages citing eight footnotes, one of four lines, under a separator of a rule 30% of
the body wide.
- **Where a footnote goes:** at the foot of the body region of the page its citation is drawn on, under the
  separator's static content, in the order of the citations, set in the body's width.
- **The body's room:** shrinks by the footnotes and the separator; a line whose footnote doesn't fit with it goes to
  the next page with it.
- Result: three pages, every word of text and notes within 0.03pt of Antenna House's.

### Row spans and table footers
Measured with a tall cell spanning three short rows, a short one beside two tall rows that break across a page, a
five-row span among 40 rows, and two 39-row tables with a footer, one repeating it at breaks and one with
`table-omit-footer-at-break="true"`.
- **A spanning cell taller than its rows** makes the last of them higher; the rows above keep their height.
- **Spans across a page:** rows a cell spans are not kept together. A page break falls between them or inside one of
  them, and the spanning cell goes on with its rows on the next page.
- **At a break,** a row that goes on from the page before has no top border and no top padding there, and the part
  before the break no bottom border: their conditionality (7.8.9) discards them. A row that starts fresh at the top of
  the next page keeps its own top border. PdfOmnibus drew a border and padding on rows that go on; the 27
  documents, whose rows have no top borders or padding where they break, compare as before.
- **Row backgrounds** stay out of the columns a cell from a row above spans.
- **Footers** end the table and, unless omitted at breaks, the body rows of every page it breaks on, their room kept.
  Omitted at breaks, a page fills with rows and the footer comes with the last of them.
- Result: six pages, every word within 0.02pt; pages with footers and the five-row span identical to the pixel.

### All of it together: the report sample
The XslFo sample's report (`samples/XslFo/assets/report.xsl`) uses all of the above in one document: bookmarks, a
contents table of links and page citations, a running header from chapter markers (first-including-carryover), three
footnotes on its first page, two lists, and a table whose product lines span rows, with a footer, breaking across the
page. Compared in Liberation Sans (the stylesheet's `font` parameter):
- **Found and fixed:** a block whose text cited a footnote didn't give up the footnote's room to what came after it in
  the same block; the table under such a paragraph ran 4 points into the footnotes. Every stack now gives up the room
  of the footnotes its own entries commit, and re-checks whether an entry ended when they took room.
- Result: two pages, every word within 0.25pt of Antenna House's.

### Squeezed text: overflow-condense
Measured with Antenna House 7.0 on about 200 small boxes of one to seven lines, reading the `Tz` each was drawn with.
- **What squeezes:** `overflow="condense"` does nothing alone. `axf:overflow-condense="font-stretch"`, which is inherited,
  scales all text of a block-container with a height by one factor. `font-size` did nothing in these boxes.
- **One line:** exactly the width there is over the width the text needs, its kerning included.
- **Several lines:** the first try is the lines' width over the text's, at most 1; it is then divided by 1.05 until the
  words, unbroken, fit. 86.38% is 1 divided three times.
- **Text that can't fit,** as its first line is already higher than the box: each paragraph, from line feed to line
  feed, is squeezed to one line. Text with `wrap-option="no-wrap"` is squeezed to the width whatever the box's height.
- Result: the same factor to four digits in every box whose text ends on one line, and in 47 of 51 paragraphs squeezed
  onto two to four lines. In the other four, Antenna House squeezes further, by up to 0.045. It depends on less than a
  line of the box's height; no rule was found.
- **Accepted:** boxes with indents, lists, leaders, images or several paragraphs of several lines end up to 0.05 apart.
  Antenna House drops `space-before` at the top of a container, squeezed or not; PdfOmnibus keeps it, so it has less room
  and squeezes further. Antenna House stretches the last line of squeezed text of several lines to the width; PdfOmnibus
  aligns it as `text-align` says. It leaves tables, and containers without a height inside the box, as they are;
  PdfOmnibus squeezes their text too. `letter-spacing` isn't supported in either kind of text.

### Colors of a profile: rgb-icc
- `rgb-icc(r, g, b, #CMYK, c, m, y, k)` is DeviceCMYK. The values are numbers from 0 to 1 or percentages; the sRGB
  fallback may be left out, as in `rgb-icc(#CMYK, 0, 0, 0, 1)`; the name may be in quotes and in lower case.
- `#Grayscale` with one value is DeviceGray. All of it holds in SVG's `fill` and `stroke` too.

### SVG files
Measured with `external-graphic` on 80 drawings of simple shapes: alone in a block, in the flow and in turned containers,
with and without `scaling="uniform"`.
- **Without a width and height** the drawing is as large as the area it is in: the page's body, or the block-container.
  Its `viewBox` is fitted into that and centered. Without a `viewBox` a user unit is a pixel, from the area's top left,
  cut where the area ends; `content-width="scale-to-fit"` then changes nothing.
- **Percentages** are of the same area. With one side given and a `viewBox`, the other side follows its shape.
- Result: every drawing at the same place and size.
- **Accepted:** with `width="100%"` alone, and with only `content-height` for a file without a size in a line of text,
  Antenna House ends up with other sizes than these rules give. SVG in `instream-foreign-object` without a size still
  takes its `viewBox` in pixels, as before; Antenna House treats it as it does a file.

### CMYK TIFF
- Files of every kind PdfOmnibus reads, drawn by both: Antenna House writes the inks as they are in the file, as DeviceCMYK,
  and so does PdfOmnibus.

## Accepted

- **Hairline rules in three A5 pages,** about 0.54% of their pixels: 0.1pt leader rules.
  - Both formatters draw them at the same place and width. Their content streams agree, and at 600 dpi both fill the same pixel row.
  - At 100 dpi pdfium shades Antenna House's lighter. Antenna House draws in a coordinate system flipped upside down, and pdfium rasterizes a sub-pixel stroke differently there.
  - It is a difference of the rasterizer, not of the pages.

## Not compared yet

- **Long paragraphs:** Antenna House breaks Latin text into lines with Knuth and Plass's algorithm (its `bpil` setting); PdfOmnibus breaks greedily. The documents above set short lines and `no-wrap`, so this didn't show. Documents with long paragraphs may break lines differently.
- **What none of these stylesheets use** is refused by name, as ADR 0004 says. It was compared only as far as the tests describe it.
