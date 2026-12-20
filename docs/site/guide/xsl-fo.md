# XSL-FO: XML and a stylesheet to PDF

For documents that come as XML: an order, a report from a database, a manual. An XSLT stylesheet turns the XML into
XSL-FO, a description of pages, blocks and tables; PdfOmnibus formats that into PDF. It is the job Antenna House
Formatter and Apache FOP do, in the package **PdfOmnibus.Fo** (namespace `PdfOmnibus.Fo`).

## One call

[!code-csharp[](../../snippets/XslFoGuide.cs#render)]

- **The stylesheet** is XSLT 1.0, run by .NET's `XslCompiledTransform`. PdfOmnibus recompiles it when the size or
  modification time of the main file or any local `xsl:import` or `xsl:include` changes, including nested files.
  Relative paths resolve against the stylesheet that refers to them.
- **Fonts** are found among the installed fonts by the family the stylesheet names, and embedded. A family that
  isn't there falls back to a standard font with a warning.
- **Images** (JPEG, PNG, BMP, TIFF and SVG) given as relative paths resolve against the current directory, as Antenna House
  resolves them, or the folder you give.
- **Calls may run in parallel**, as a render service makes them.

## Options

[!code-csharp[](../../snippets/XslFoGuide.cs#options)]

- **`FoOptions`:** what XSL-FO leaves to the formatter, Antenna House's choices by default:
  - the default font (`serif`) and size (10pt)
  - `normal` line height (1.2)
  - border widths for thin, medium and thick (1, 3 and 5pt)
  - kerning (on), and images without a resolution at 96 dpi
  - `Grayscale` writes RGB and CMYK colors as gray, images too; pages of other PDFs stay as they are.
- **Fonts** are tried in order: a `FontRegistry` of files, the installed fonts. For fonts that aren't installed, pass
  a `SystemFontResolver` over their folder; families match whatever their case, and .otf fonts are embedded too.
- **`Warning`** hears of what was left out or stood in for something.

## Replacing Antenna House

[!code-csharp[](../../snippets/XslFoGuide.cs#service)]

`FoRenderOptions.AntennaHouseService` has the settings a service rendering with Antenna House's .NET API commonly
sets: PDF 1.4, fonts embedded, colors as gray. Where XSL-FO leaves a choice, PdfOmnibus does what Antenna House does:
where a line's baseline goes, kerning, leaders, borders where a table breaks, which rows move to the next page. The first
stylesheets it replaced Antenna House for come out the same: the same pages, every word within 0.16pt of where
Antenna House puts it ([how that was measured](https://github.com/inferenceailab/PdfOmnibus/blob/main/docs/research/xsl-fo-antenna-house.md)).
To measure your own stylesheets the same way, run `tools/fo-compare` against an Antenna House installation.

## What is formatted

| | |
|---|---|
| Pages | `simple-page-master` with its regions, `page-sequence-master` choosing by first, last, odd and even; bodies in columns, with blocks across them (`span="all"`); static content; page numbers and `page-number-citation` |
| Blocks | margins, padding, borders, backgrounds; `start-indent` and `end-indent`; `text-align`, `line-height`, white space as XSL says, `wrap-option="no-wrap"`; keeps, widows and orphans; breaks |
| Links and bookmarks | `basic-link` to an id (`internal-destination`) or a web address (`external-destination`), a link over each line of its text; `bookmark-tree` as the document outline |
| Running headers | `marker` on blocks, list items, containers and tables; `retrieve-marker` in static content, at every `retrieve-position` and `retrieve-boundary` |
| Footnotes | `footnote` with its citation and `footnote-body` at the foot of its page, under `xsl-footnote-separator`'s static content |
| Lists | `list-block` with its items, labels and bodies; `provisional-distance-between-starts`, `provisional-label-separation`, `label-end()` and `body-start()`; nested lists; items across pages and kept together |
| Text | `fo:inline` for fonts, sizes, weights, styles and colors; leaders as rules |
| Tables | the fixed layout: column widths in lengths, percentages and proportions; spans across columns and rows; headers repeated; footers repeated or only at the end; borders collapsed |
| Containers | `block-container` in the flow at a fixed height, or placed absolutely; `overflow="hidden"` and `"condense"`; turned by `reference-orientation` |
| Images | `external-graphic` in JPEG, PNG, BMP and TIFF, CMYK included, pages of PDFs (`file.pdf#page=2`) and [SVG](#svg) files; SVG also in `instream-foreign-object`; sized by `content-width`, `content-height` and `scaling` |
| Barcodes | Barcode4J's XML in `instream-foreign-object`, as Apache FOP reads it: Code 128, GS1-128, Code 39, EAN, UPC, ITF, QR and DataMatrix ([Barcodes](barcodes.md#in-xsl-fo)) |
| Colors | names, `#rgb`, `rgb()`, and Antenna House's `cmyk()` and `rgb-icc(#CMYK, ...)` for DeviceCMYK |

**Written for Antenna House:** `axf:document-info` sets the document's title, subject, author, keywords, creator
and producer; `fo:declarations` and its color profiles are accepted, and `rgb-icc()` is drawn by its CMYK or
`#Grayscale` values, numbers or percentages (or its sRGB fallback); XSL 1.0's `position="absolute"` places a container
as `absolute-position` does; `axf:kerning-mode="none"` or `"pair"` turns kerning off or on for a formatting object's text;
`axf:overflow-condense="font-stretch"` squeezes the text of a `block-container` with `overflow="condense"` sideways until
it fits.

**What isn't formatted is refused by name:** an `FoException` names the element and its place. A document never
comes out with a part silently missing. Properties PdfOmnibus doesn't know are left out with a warning.

## SVG

| | |
|---|---|
| Shapes | paths and the basic shapes, in lengths and percentages; fill, stroke and their opacities, `currentColor`, dashes, transforms, `display` and `visibility`, clip paths |
| Text | `text` and `tspan` with positions and angles per character, also in percentages and `em`; `text-anchor`, `baseline-shift` in lengths and percentages, letter and word spacing, outlined text, `xml:space`; fallback per character through the families named, as in the rest of the document |
| Structure | nested `svg` elements with their `viewBox` and `preserveAspectRatio`, `use`, `symbol` |
| Images | embedded as `data:` URLs: JPEG, PNG, BMP and TIFF |
| Patterns | `pattern` on fills and strokes, turned and scaled, up to 250,000 tiles in a shape |

An SVG file in `external-graphic` is as large as its `width` and `height`. Without them, or with percentages, it depends on
the area it is in: a `viewBox` is fitted into the area and centered; a drawing without one keeps its size and is cut where
the area ends.

Gradients, filters, masks, style sheets, text on a path and text in right-to-left or shaped scripts are refused by name.

Where the drawing of a turned pattern goes on from one tile into the next, viewers can show a thin, faint line. It comes
from how they smooth edges; drawn without smoothing, as printers do, there is none.

`SvgDrawing` draws the same SVG on a page of your own, without XSL-FO:

[!code-csharp[](../../snippets/XslFoGuide.cs#svg)]

## Step by step

[!code-csharp[](../../snippets/XslFoGuide.cs#steps)]

`FoDocument` holds the formatting objects and their computed properties; `FoFormatter` adds the pages to a document
you made, so you can add pages of your own, sign it or save it as PDF/A.
