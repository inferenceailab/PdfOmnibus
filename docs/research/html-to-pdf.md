# HTML and CSS to PDF for print templates

What HTML print templates (invoices, reports, letters, labels) use, how that maps onto PdfOmnibus's XSL-FO formatter, and
how to measure the result against WeasyPrint. Researched on 2026-12-02 for Phase 24 of the
[roadmap](../../ROADMAP.md).

- **Sources:** each claim names its source in brackets, listed at the end. PdfOmnibus code is cited as file and line.
- **(tested):** run here, on 2026-12-02. WeasyPrint 70.0 and Chromium 156 ran in the Docker image in section 3.
  Templates were counted with a script (section 1).
- **(inference):** my conclusion, not stated by a source.
- **Scope as decided:** HTML and CSS written for paper. No JavaScript, floats, absolute positioning, flexbox or grid in
  this phase. Layout maps styled boxes onto PdfOmnibus.Fo, as ADR 0004 scoped XSL-FO: what real documents use,
  refuse the rest by name, one reference engine.

## Top findings

1. **The exclusions cost most templates (tested).** Of 46 real templates, only 10 use none of float, flexbox, grid,
   absolute or fixed positioning.
   - **Grid and flexbox:** the 20 Invoice Ninja designs, written for Chrome, are grid layouts (18 of 20).
   - **Fixed positioning:** the ten InvenTree reports, written for WeasyPrint, use no excluded feature but
     `position: fixed`, for a header and footer on every page.
   - **With `position: fixed` supported** as CSS 2.1 defines it for paper (repeated on every page), 20 of 46 are
     in scope.
2. **WeasyPrint-style templates need paged-media CSS that Chrome doesn't have (tested).** Chromium 156 draws `@page`
   margin boxes and `counter(pages)`. It ignores `running()`/`element()`, `string-set`, `target-counter()`, `leader()`
   and `float: footnote`, which WeasyPrint 70.0 formats. XSL-FO has a direct counterpart for each.
3. **The HTML defaults are not the FO defaults.** HTML tables are `border-collapse: separate` with 2px spacing. Fonts
   are 16px. `line-height: normal` comes from the font, and the baseline follows CSS's half-leading. PdfOmnibus.Fo lays
   out separate borders as collapsed, sets `normal` at 1.2 and places baselines as Antenna House does
   (`FoTable.cs:44-47`, `FoOptions.cs:17`, `FoStrut.cs:18-22`). The HTML package needs these as options of the
   formatter, not a second engine.
4. **Margins at page breaks are the clearest semantic gap.**
   - **CSS and both engines:** CSS truncates margins at unforced breaks and keeps them after forced ones
     ([CSS-BREAK] 5.2). Both engines do exactly that (tested).
   - **XSL-FO:** a margin is a space with conditionality `retain` ([XSL] 5.3.2), always kept. A space with `discard`
     is dropped at every area's start, forced breaks included ([XSL] 4.3.1).
   - **Result:** neither FO setting gives CSS's behaviour. The formatter needs a third.
5. **The largest gaps in PdfOmnibus.Fo, by how many templates hit them:**
   - automatic table layout and separate borders (34 templates have tables)
   - `display: inline-block`, as `fo:inline-container` (19)
   - inline images and leaders within a line
   - `vertical-align` for inline content
   - CSS's line-box model
   - font weights other than regular and bold, and per-character font fallback
6. **HTML parsing has moved under PdfOmnibus's feet.**
   - **Processing instructions:** the WHATWG standard now tokenizes them, adding five states for 84 in all ([WHATWG-PARSE]
     13.2.5.72-76).
   - **Tree-construction tests:** they left html5lib-tests for web-platform-tests on 2026-06-26 [H5T]. WPT now holds 62
     `.dat` files with 1,973 cases, 124 of them for processing instructions (tested).
   - **PdfOmnibus's parser:** it was committed in parallel (d482a51, "all 80 states", fixtures at html5lib-tests 9329e64).
     It predates both.

## 1. What print templates use

### The corpus

| Group | Written for | Templates | Licence | Version read |
|---|---|---|---|---|
| WeasyPrint's samples (invoice, report, letter, ticket, book, poster) | WeasyPrint | 6 | none stated (no LICENSE file) | 6dc675b, 2026-03-24 [WS-SAMPLES] |
| InvenTree reports (10) and labels (6) | WeasyPrint | 16 | MIT | 7ede9a0 [INVENTREE] |
| Invoice Ninja PDF designs | Chrome (headless) | 20 | Elastic License 2.0 | v5-stable at 40a67c4 [NINJA] |
| Anvil HTML invoice | Anvil's HTML-to-PDF API | 1 | MIT | 1d6c94d [ANVIL] |
| Sparksuite simple invoice | the browser's print | 1 | MIT | 7d74fe3 [SPARK] |
| Prince's invoice samples (colorful, plain) | Prince | 2 | not stated | fetched 2026-12-02 [PRINCE] |

- **Searching for more:** "invoice template weasyprint", "puppeteer invoice" and "wkhtmltopdf invoice" on GitHub found only small repositories, 38 stars at most (tested). For comparison, on 2026-12-02: Invoice Ninja 10,644 stars, InvenTree 7,982, Sparksuite's template 1,727, WeasyPrint's samples 425, Anvil's 96.
- **The method (tested):**
  - **What a template is:** one HTML file, with the CSS it links and the stylesheets its `printall.sh` passes with `-s`. Also its `<style>` elements, `style` attributes and `@import`s, and for Django templates the templates it `{% extends %}`.
  - **Parsing:** HTML through Python's `html.parser`, CSS through tinycss2 1.5.1. `{% %}`, `{{ }}` and Invoice Ninja's `$variables` were neutralised first.
  - **Counts:** templates using a feature at least once, of 46.
- **Bias:**
  - **Invoice Ninja is 20 of 46** and all Chrome; InvenTree is 16 and all WeasyPrint.
  - **WeasyPrint's own samples are showcases:** 5 of 6 use flexbox.
- **Licences:** none of this material is copied into PdfOmnibus. The samples with no licence, and Invoice Ninja's, stay outside the repository, as ADR 0004 says for XSL-FO.

### Elements

| Element | Templates | Element | Templates |
|---|---|---|---|
| div | 40 | h3 / h1 / h2 / h4 | 11 / 10 / 8 / 8 |
| img | 39 | br | 8 |
| table, tr, td | 34 | span | 7 |
| tbody | 30 | ul / ol, li | 5 |
| thead | 28 | dl, dt, dd | 4-5 |
| p | 27 | a | 4 |
| th | 16 | section | 4 |
| tfoot | 12 | strong, b, em, i, small | 1-4 each |

- **Rare:** header, footer, article, aside, address, figure, figcaption.
- **Form fields:** one sample uses them (form, fieldset, input, textarea).
- **Not present:** no caption, colgroup or col; no script; no inline svg.
- **Custom elements:** Invoice Ninja uses its own `<ninja>` element in 9 designs.
- **Presentational attributes:** `cellspacing` 18, `cellpadding` 13, `width` 13, `colspan` 10, `align` 4, `valign` 2,
  `border` 3, `bgcolor` 2. Also `style` in 23 templates and `rowspan` once.

### Properties

Templates using each property, of 46: all of them, then by group (WeasyPrint samples 6, InvenTree 16, Invoice Ninja 20,
Anvil 1, Sparksuite 1, Prince 2).

| Property | All | WS | IT | IN | An | Sp | Pr |
|---|---|---|---|---|---|---|---|
| font-family | 45 | 6 | 16 | 20 | 0 | 1 | 2 |
| margin | 45 | 6 | 16 | 19 | 1 | 1 | 2 |
| width | 41 | 6 | 16 | 15 | 1 | 1 | 2 |
| font-size | 39 | 5 | 10 | 20 | 1 | 1 | 2 |
| position | 34 | 4 | 16 | 12 | 1 | 0 | 1 |
| display | 33 | 6 | 6 | 18 | 1 | 1 | 1 |
| color | 32 | 5 | 6 | 17 | 1 | 1 | 2 |
| margin-top | 32 | 2 | 10 | 18 | 1 | 0 | 1 |
| margin-bottom | 30 | 1 | 10 | 17 | 1 | 0 | 1 |
| margin-left | 20 | 1 | 0 | 17 | 0 | 0 | 2 |
| margin-right | 19 | 0 | 0 | 17 | 1 | 0 | 1 |
| top | 31 | 3 | 16 | 11 | 1 | 0 | 0 |
| bottom | 23 | 0 | 10 | 12 | 0 | 0 | 1 |
| left | 19 | 2 | 16 | 0 | 0 | 0 | 1 |
| size (in @page) | 31 | 3 | 10 | 16 | 0 | 0 | 2 |
| text-align | 27 | 5 | 0 | 18 | 1 | 1 | 2 |
| height | 25 | 5 | 6 | 13 | 0 | 0 | 1 |
| padding (and its sides, 17-21 each) | 24 | 2 | 0 | 18 | 1 | 1 | 2 |
| font-weight | 21 | 5 | 0 | 12 | 1 | 1 | 2 |
| border (shorthand) | 21 | 2 | 0 | 16 | 0 | 1 | 2 |
| max-width | 21 | 1 | 0 | 18 | 0 | 1 | 1 |
| line-height | 20 | 4 | 0 | 14 | 1 | 1 | 0 |
| page-break-inside | 20 | 0 | 10 | 10 | 0 | 0 | 0 |
| content | 18 | 4 | 10 | 2 | 1 | 0 | 1 |
| background-color | 18 | 1 | 6 | 10 | 0 | 0 | 1 |
| background | 11 | 5 | 0 | 3 | 0 | 1 | 2 |
| border-bottom | 18 | 1 | 0 | 14 | 1 | 1 | 1 |
| border-top | 11 | 1 | 0 | 8 | 0 | 1 | 1 |
| grid-template-columns | 18 | 0 | 0 | 18 | 0 | 0 | 0 |
| min-width, table-layout, overflow-wrap | 16 each | 0 | 0 | 16 | 0 | 0 | 0 |
| white-space | 15 | 0 | 0 | 14 | 0 | 0 | 1 |
| text-transform | 14 | 1 | 0 | 12 | 1 | 0 | 0 |
| opacity | 13 | 1 | 0 | 11 | 0 | 0 | 1 |
| z-index, flex-direction | 13 each | 2 | 0 | 11 | 0 | 0 | 0 |
| border-radius | 12 | 1 | 0 | 11 | 0 | 0 | 0 |
| vertical-align | 12 | 1 | 0 | 7 | 1 | 1 | 2 |
| transform | 12 | 0 | 0 | 12 | 0 | 0 | 0 |
| float | 9 | 0 | 0 | 6 | 1 | 0 | 2 |
| break-after | 8 | 2 | 6 | 0 | 0 | 0 | 0 |
| page-break-before, page-break-after | 7 each | 0 | 6 | 1 | 0 | 0 | 0 |
| font-style | 8 | 1 | 0 | 6 | 0 | 0 | 1 |
| src (in @font-face) | 6 | 6 | 0 | 0 | 0 | 0 | 0 |
| border-collapse | 4 | 1 | 0 | 0 | 1 | 0 | 2 |
| string-set, columns, list-style | 2 each | 2 | 0 | 0 | 0 | 0 | 0 |
| letter-spacing, box-sizing | 2 each | 1 | 0 | 1 | 0 | 0 | 0 |
| counter-reset, counter-increment, break-before, background-image | 1 each | 1 | 0 | 0 | 0 | 0 | 0 |

- **Invoice Ninja's own properties:** all 20 designs carry `-webkit-font-smoothing`, `-moz-osx-font-smoothing` and `zoom: 80%`.
- **Custom properties:** 14 templates use `var()`; 10 use `calc()`; 20 use `!important` (all Invoice Ninja).
- **Units:** px 33, mm 30, em 18, cm 17, rem 17, pt 8.
- **Functions:** `counter()` 13, `rotate()` 12, `minmax()` 7, `url()` 7, `string()` 2, `content()` 2, `rgba()` 2. Also `leader()`, `element()`, `running()` and `format()` once each.
- **Values seen:**
  - **display:** `inline-block` 19, `block` 18, `grid` 18, `flex` 17, `none` 7, `inline` 1.
  - **position:** `fixed` 22, `relative` 18, `absolute` 4, `running()` 1.
  - **float:** `right` 9, `left` 1.
  - **vertical-align:** `top` 7, `middle` 5.
  - **white-space:** `nowrap` 14, `pre` 1.
  - **table-layout:** `fixed` 16. **border-collapse:** `collapse` 4.
  - **page-break-inside:** `auto` 16, `avoid` 4. **page-break-before/after:** `always` 6 each.
  - **break-after:** `always` 6, `left`, `right`, `avoid`. **break-inside:** `avoid` 2.
  - **content:** `"Page " counter(page) " of " counter(pages)` 10 (InvenTree). Also `counter(page)` 3, `string(heading)` 2 and `leader(dotted)` 1.

### @page, at-rules and selectors

- **At-rules:**
  - `@page` 37
  - `@import` 20: Invoice Ninja's font stylesheet by URL (17), Google Fonts in both Prince samples (2), and one local stylesheet (WeasyPrint's poster)
  - `@font-face` 6, all WeasyPrint's samples, from local `.ttf` and `.otf` files
  - `@media` 5
- **In @page:**
  - **Page and margins:** `size` 31, `margin` 28.
  - **Margin boxes:** `@bottom-left` and `@bottom-right` 13 each, `@top-left/-center/-right` 11 each, `@bottom-center` 10. Inside them, `content` 14, `font-size` 12, `font-family` 11.
  - **Page selectors:** `:first` 1, `:left`/`:right` 1, `:blank` 2. **Named pages:** in 2 samples (report, book).
- **Selectors (templates using each):**
  - **Simple:** type 46, class 40, id 20, attribute 14, universal 11.
  - **Combinators:** descendant 29, list 16, child 15, `+` 12, `~` 10.
  - **Pseudo-classes:** `:root` 15, `:nth-child()` 14, `:last-child` 11, `:not()` 10, `:first-child` 8, `:nth-last-child()` 1.
  - **Pseudo-elements:** `::after` 5, `::before` 3, `:before` 1.

### What the exclusions cost (tested)

| Feature | All | WeasyPrint samples | InvenTree | Invoice Ninja | Anvil | Sparksuite | Prince |
|---|---|---|---|---|---|---|---|
| float left/right | 9 | 0 | 0 | 6 | 1 | 0 | 2 |
| display flex | 17 | 5 | 0 | 12 | 0 | 0 | 0 |
| display grid | 18 | 0 | 0 | 18 | 0 | 0 | 0 |
| position absolute | 4 | 3 | 0 | 0 | 0 | 0 | 1 |
| position fixed | 22 | 0 | 10 | 12 | 0 | 0 | 0 |
| position relative | 18 | 1 | 16 | 0 | 1 | 0 | 0 |
| display inline-block | 19 | 0 | 6 | 12 | 1 | 0 | 0 |
| transform | 12 | 0 | 0 | 12 | 0 | 0 | 0 |

- **None of float, flex, grid, absolute, fixed:** 10 of 46 — WeasyPrint's letter, InvenTree's six labels, two Invoice Ninja receipts, Sparksuite's invoice.
- **Supporting more:** with `position: fixed`, 20 (the ten InvenTree reports join). With fixed, absolute and float, 23. Only grid excluded, 28.
- **InvenTree's fixed boxes:** `.header` and `.footer` are `position: fixed` with negative margins into the page margin, so they repeat on every page [INVENTREE, report_base.html]. Its `relative` boxes have no offsets, or zero ones.

## 2. The CSS specifications, mapped onto XSL-FO

XSL 1.1 copies 105 of its properties from CSS2: each carries a "CSS2 Definition" ([XSL] chapter 7; counted, tested).
Some it treats as shorthands for its own properties: `vertical-align`, `white-space`, `page-break-*`, `position`,
`size` ([XSL] 7.31.16-23). Percentages that CSS takes of the containing block are taken of the closest ancestor
block-area ([XSL] 7.3), which is CSS's containing block for block boxes.

### 2.1 CSS 2.1

- **Boxes:**
  - **Blocks and inlines:** `display: block` maps to `fo:block`, `inline` to `fo:inline` (or `fo:basic-link` for `a[href]`).
  - **Tables:** table, row groups, rows and cells map one to one onto `fo:table` and its parts.
  - **Lists:** `list-item` maps to `fo:list-block` / `fo:list-item`, the marker in the label.
  - **inline-block:** maps to `fo:inline-container`. PdfOmnibus.Fo doesn't support it (`FoDocument.cs:31-44`).
  - **Block in inline:** a block inside an inline splits it into anonymous blocks ([CSS21] 9.2.1.1). PdfOmnibus drops a block found inside inline content with a warning (`FoParagraph.cs:413-414`), so the HTML layer must do the split (inference).
- **Width and height:** `fo:block` takes neither. A box with `width` or `height` becomes an `fo:block-container`, a reference area, which PdfOmnibus supports (`FoContainer.cs`).
  - **box-sizing:** `border-box` has no FO counterpart. The HTML layer subtracts padding and border.
  - **min-/max-width/-height:** not in `FoProperties.Known` (`FoProperties.cs:12-123`).
  - **Images:** `img { max-width: 100% }` corresponds to `content-width="scale-down-to-fit"` with `width="100%"`, which PdfOmnibus has (`FoParagraph.cs:678-685`). The viewport is then the full width, where CSS's box keeps the image's width. They look the same when nothing follows on the line (inference).
- **Margins:** `margin-top`/`-bottom` correspond to `space-before`/`-after` ([XSL] 5.3.2).
  - **Between siblings:** CSS collapses adjoining margins: the largest positive plus the most negative ([CSS21] 8.3.1). XSL resolves adjacent spaces to the greatest ([XSL] 4.3.1). PdfOmnibus takes the larger of the two (`FoContent.cs:505-519`) and joins a parent's space with its first or last child's when no border or padding separates them (`FoContent.cs:440-454`). That matches positive margins only.
  - **Negative margins:** they don't combine as CSS says (inference from that code).
  - **Empty blocks:** an empty block's own top and bottom margins don't collapse through it (inference).
  - **At page breaks:** see 2.5.
- **Line height:** CSS gives each inline box its `line-height`, with half the leading above and below the font's A+D ([CSS21] 10.8.1). It recommends OS/2 sTypoAscender/sTypoDescender, else hhea.
  - **WeasyPrint:** `normal` is the Pango line's logical height, and other values add half-leading around it [WP-SRC, text/line_break.py:531-565].
  - **XSL:** CSS's model is `line-stacking-strategy="line-height"`. The initial value is `max-height`, and a formatter may treat `line-height` as `max-height` ([XSL] 7.16.6).
  - **PdfOmnibus:** a line is its largest font's height times the block's spacing (`RichText.cs:37`, `FoParagraph.cs:165-168`). `normal` is 1.2 (`FoOptions.cs:17`), and baselines follow Antenna House's rule (`FoStrut.cs:18-22`).
- **vertical-align:**
  - **Inline content:** maps to `baseline-shift` (sub, super) or `alignment-adjust` (lengths) ([XSL] 7.31.22). PdfOmnibus knows none of them, and `TextSpan` has no rise (`RichText.cs:10-24`). The UA stylesheet uses it for `sub`, `sup` and footnote calls.
  - **Table cells:** maps to `display-align`, which PdfOmnibus has (`FoTable.cs:842`).
- **white-space:** `normal`, `pre` and `nowrap` map to `linefeed-treatment`, `white-space-collapse`, `white-space-treatment` and `wrap-option` ([XSL] 7.31.23). PdfOmnibus reads `wrap-option` and `linefeed-treatment`, but always collapses spaces (`FoParagraph.cs:245-253`), so `pre` loses its runs of spaces.
- **Known but never read:** `white-space-collapse`, `white-space-treatment`, `text-indent`, `text-align-last`, `hyphenate`, `visibility` and `border-separation` are accepted (`FoProperties.cs:21-35,103`), but nothing in `src/PdfOmnibus.Fo` reads them (tested with grep). They are ignored without a warning today.
- **Text decoration and spacing:**
  - **Decoration:** PdfOmnibus draws underline only (`FoParagraph.cs:443`). `line-through` (the UA's `del`, `s`) and `overline` are not drawn.
  - **Spacing:** `letter-spacing` and `word-spacing` are not known.
- **Inline boxes:** a `fo:inline` passes its children through (`FoParagraph.cs:400-406`). Background, border and padding on inline content are not drawn: a span carries only font, size, color, underline and kerning (`FoParagraph.cs:439-445`).
- **Tables:**
  - **Collapsing borders:** PdfOmnibus follows the model's conflict resolution ([CSS21] 17.6.2.1; `FoTable.cs:14-17`).
  - **Separate borders:** laid out as collapsed, with a warning (`FoTable.cs:44-47`). HTML's default table is `separate` with `border-spacing: 2px` [WP-SRC, html5_ua.css:66], and `cellspacing` sets the spacing in 18 templates.
  - **Automatic layout:** CSS 2.1 leaves it to the UA and gives only a non-normative algorithm ([CSS21] 17.5.2.2). PdfOmnibus lays every table out fixed (`FoTable.cs:9-12,39-42`). WeasyPrint and browsers size columns by their content's minimum and maximum widths (inference).
  - **Header and footer groups:** `thead` and `tfoot` repeat at page breaks in both engines (tested), as `fo:table-header` and `fo:table-footer` do.
  - **Captions:** `caption` needs `fo:table-and-caption`, not supported (`FoDocument.cs:31-44`).
  - **Row spans in a header or footer:** refused (`FoTable.cs:71-74`).
- **Lists:**
  - **Outside markers:** they sit before the content box. In WeasyPrint the marker's text, suffix included ("1. ", "• " from `@counter-style`), ends where the content starts (tested: plain.html).
  - **In FO:** a label with `text-align="end"` and `end-indent="label-end()"`, `provisional-distance-between-starts` the list's `padding-left`, separation 0. The suffix's space must survive white-space handling (inference).
  - **Counters:** `counter-reset`, `counter-increment`, `counter()` and `counters()` don't depend on layout. The HTML layer computes them; FO has no counters but page numbers (inference).
- **Generated content:** `::before`/`::after` with strings, `attr()`, `counter()` and quotes become inline or block FO in the HTML layer ([CSS21] 12).
- **position: fixed:**
  - **In CSS:** "for paged media, boxes with fixed positions are repeated on every page" ([CSS21] 9.6.1).
  - **In PdfOmnibus:** `absolute-position="fixed"` places a box against the page once and marks it drawn (`FoContainer.cs:166-183`).
  - **The FO equivalent:** a fixed box is a static-content overlay, which XSL has no region for (inference).
- **Colors and units:** the HTML layer computes them before FO sees them (inference).
  - **Colors:** PdfOmnibus reads 18 color names, `#rgb`, `#rrggbb` and `rgb()` (`FoValues.cs:33-53,118-185`). CSS Color 4 adds the rest of the named colors, alpha, `hsl()` and `currentColor`.
  - **Units:** PdfOmnibus reads pt, pc, in, cm, mm, px and em (`FoValues.cs:22-30,97-101`). The templates add rem, `%` of various bases and `calc()`.
  - **What FO can't express:** only alpha (`rgba`, `opacity`). PdfOmnibus's core can draw it (`ContentBuilder.SetOpacity`, `Content/ContentBuilder.Opacity.cs:18`).
- **Defaults that differ:**
  - **Font-size keywords:** CSS steps are 3/5, 3/4, 8/9, 1, 6/5, 3/2, 2 of 16px [WP-SRC, css/computed_values.py:17-30]. PdfOmnibus.Fo uses powers of 1.2 (`FoNode.cs:124-138`).
  - **Border keywords:** thin, medium, thick are 1, 3, 5 px in WeasyPrint [WP-SRC, computed_values.py:33-37] and 1, 3, 5 pt in PdfOmnibus.Fo (`FoOptions.cs:41-47`).

### 2.2 CSS Paged Media 3

Working Draft, 14 September 2023 [CSS-PAGE].

- **Page size:** `size` maps to the page master's `page-width`/`page-height`. Without it, the size is "chosen by the UA" (7.1): WeasyPrint picks A4, Chromium Letter (section 4).
- **Page margins and margin boxes:**
  - **CSS:** 16 margin boxes fill the page margins (5.1), sized by content per side (5.3.2.2 "Resolving auto widths").
  - **XSL:** four regions, one static-content each. `@top-*` go to `region-before` (extent = margin-top), `@bottom-*` to `region-after`, `@left-*`/`@right-*` to `region-start`/`-end`, and `region-body` takes the page margins (inference).
  - **The three boxes of a side:** they need a three-cell table or positioned block-containers inside one static-content. CSS's width rules are not FO's, so the HTML layer computes the widths (inference).
  - **Widths by content, per page:** a box's content changes from page to page (`counter(page)`, `string()`, `element()`), so its width can't be fixed when the formatting objects are built. Only the formatter knows each page's content when it lays the static content out.
    - **In PdfOmnibus:** the HTML layer makes the top and bottom rows tables of seven columns: a corner, A, the room between A and B, B, the room between B and C, C, and the other corner. It marks them in code, not in FO (`FoElement.MarginRow`). The formatter sizes the five middle columns on each page from the cells' min- and max-content widths (`FoMarginBoxes`).
    - **WeasyPrint 70, `layout/page.py`:** `compute_variable_dimension` follows 5.3.2.2's three cases. B is resolved against an imaginary box twice the wider of A and C, and A and C get half of what B leaves. PdfOmnibus's arithmetic is the same, checked on its own numbers (`FoMarginBoxesTests`).
    - **Where WeasyPrint departs from the spec, and PdfOmnibus follows it:** its `outer` setter keeps a box's content width between its min- and max-content widths. So a box is no wider than its content, though the spec has the outer widths fill the side; this shows only in backgrounds and borders. Side boxes' heights aren't measured: their content counts as 0 to 10^6 points high, so two side boxes take half the height each and three a third. It applies neither `min-width`/`max-width` (5.3.2.3) nor, in PdfOmnibus, margins on margin boxes.
    - **Overflow:** where the boxes' min-content widths don't fit, WeasyPrint draws them over each other. A table can't, so PdfOmnibus takes the excess from the boxes.
- **Page selectors:**
  - `:first`, `:left`, `:right` map to `page-sequence-master` with `conditional-page-master-reference` (`page-position`, `odd-or-even`). In left-to-right documents the first page is a right page (3.3).
  - **`:blank`:** needs `blank-or-not-blank`. PdfOmnibus treats every page as not blank (`FoPageMasters.cs:163-164,183`).
- **Named pages:** the `page` property maps to a page-sequence per run with its own master. A change of page forces a break (8.1).
- **Page counters:** a counter named `pages` "is automatically created by the UA" (6.1).
  - **counter(page):** maps to `fo:page-number`. PdfOmnibus writes it in decimal only, with no `format` (`FoParagraph.cs:365-367`); `counter(page, lower-roman)` needs it.
  - **counter(pages):** maps to `fo:page-number-citation` of an id at the end of the flow, which PdfOmnibus has (inference: the usual FO idiom). `fo:page-number-citation-last` is not supported.
- **Inheritance:** "the page context inherits from the root element" (4.4). In both engines, margin boxes took the root's serif, not the body's font (tested: invoice.html).

### 2.3 CSS GCPM 3 and CSS Generated Content 3

GCPM 3 (WD 25 January 2024) keeps named strings, running elements, footnotes and page selection. Leaders,
cross-references and bookmarks have moved to CSS Generated Content 3 (WD 4 December 2025) [GCPM sections 4-6;
CSS-CONTENT 2.6, 3].

| CSS | XSL-FO | Exact? | PdfOmnibus.Fo |
|---|---|---|---|
| `position: running(x)` + `content: element(x)` | the element's FO inside `fo:marker`; `fo:retrieve-marker` in static-content | yes (inference) | markers, all four positions (`FoContent.cs:75-90`) |
| `string-set: x content()` + `string(x)` | `fo:marker` with the text; `string(x, first)` ≈ `first-starting-within-page`, `last` ≈ `last-starting-within-page`, `start` ≈ `first-including-carryover` | close; `start` differs when the page starts with other content; `first-except` has no counterpart (inference) | yes |
| `target-counter(attr(href), page)` | `fo:page-number-citation ref-id` | yes | yes |
| `leader(dotted)` | `fo:leader leader-pattern="dots"` | yes | rule and space only (`FoParagraph.cs:485-488`); text after a leader starts a new line (`FoContent.cs:341-353`), and a leader inside text is dropped (`FoParagraph.cs:407-408`). A contents line "Title …… 5" doesn't come out |
| `bookmark-level`, `bookmark-label`, `bookmark-state` | `fo:bookmark-tree` / `fo:bookmark` / `starting-state` | yes | yes |
| `float: footnote`, `::footnote-call`, `::footnote-marker` | `fo:footnote` + `fo:footnote-body` | yes | yes (`FoParagraph.cs:390-399`) |
| `@page :nth()` | no counterpart | no | no |

### 2.4 CSS Fonts 4

Working Draft, 2 December 2026 [CSS-FONTS].

- **What templates use:** `@font-face` (§4) with local `.ttf` and `.otf` files, in 6 templates. Invoice Ninja (17) and Prince (2) `@import` font stylesheets by URL.
- **@font-face:** XSL leaves fonts to the formatter. The HTML layer fills a `FontRegistry` from the rules (inference). PdfOmnibus reads TrueType and collections (`IFontResolver.cs:16-24`), and OpenType since Phase 16; no WOFF or WOFF2 (tested with grep).
- **Matching (§5):** per character, the first family in the list with a face that has the glyph, then installed-font fallback.
  - **PdfOmnibus:** it picks one font for a whole span, the first family that resolves, falling back to Helvetica (`FoFontSelector.cs:48-86`).
  - **WeasyPrint:** it doesn't conform either. It passes the family list to Pango, and fontconfig falls back per glyph [WP-DOC, Fonts; CSS 2.1 list].
- **Weights and styles:**
  - **PdfOmnibus:** four faces per family (`IFontResolver.cs:5-14`), bold from weight 600 (`FoNode.cs:209-211`). Light (300) and semibold, as in WeasyPrint's report sample, can't be selected.
  - **Synthetic bold:** WeasyPrint embedded `Pacifico-Bold` for a bold `h1` in a family with only a regular face (tested). Pango synthesizes bold (inference). PdfOmnibus would fall to the next family.
- **Generic families:**
  - **PdfOmnibus:** `serif`, `sans-serif` and `monospace` resolve to Times New Roman, Arial and Courier New, else the standard 14 (`FoFontSelector.cs:55-60`).
  - **WeasyPrint:** the initial family is `serif` [WP-SRC, css/properties.py:109], which fontconfig resolved to DejaVu Serif in the image (tested).

### 2.5 CSS Fragmentation 3

Candidate Recommendation, 4 December 2018 [CSS-BREAK].

- **Break values:**
  - **page:** `break-before`/`-after: page` (and `page-break-*: always`) map to `break-before`/`-after="page"` ([XSL] 7.31.16-17).
  - **left / right:** map to `even-page`/`odd-page`. PdfOmnibus breaks to the next page whichever it is, with a warning (`FoContent.cs:495-497`). The book sample uses them.
  - **avoid:** `break-after: avoid` maps to `keep-with-next`, `break-before: avoid` to `keep-with-previous`, `break-inside: avoid` to `keep-together.within-page="always"`. PdfOmnibus has all three.
- **orphans, widows:** the same in both ([CSS-BREAK] 3.3), both 2 initially; PdfOmnibus has them (`FoParagraph.cs:56-57,194-200`).
- **Margins at breaks (5.2):**
  - **CSS:** "When an unforced break occurs before or after a block-level box, any margins adjoining the break are truncated to zero. When a forced break occurs there, adjoining margins before the break are truncated, but margins after the break are preserved."
  - **Both engines:** 39 paragraphs with 30pt margins on A5 pages. The first paragraph's glyphs start 32.5 points below the page area on page 1. Pages 2 and 3, after unforced breaks, start 2.5 points below it. After a forced break, an `h2` keeps its margin (tested).
  - **XSL:** a margin is a retained space ([XSL] 5.3.2), and PdfOmnibus keeps it at a page's top (`FoContent.cs:514`). A discarded space is dropped at every area's start, the first page and forced breaks included ([XSL] 4.3.1).
  - **The gap:** CSS needs a third behaviour, kept at the flow's start and after a forced break and dropped after an unforced one. It is a flag on the stack's entries (inference).

### 2.6 HTML's other CSS: syntax, selectors, cascade

- **CSS Syntax 3:** tokenizer, stylesheet and declaration parsing, nested `@page` margin rules. Candidate Recommendation Draft [CSS-SYNTAX]. Simon Sapin's css-parsing-tests (CC0, by their LICENSE) are a test source; a copy is in the working tree under `tests/PdfOmnibus.Tests/Fixtures/css-parsing-tests`.
- **Selectors:** the templates' set is listed in section 1.
  - **The UA stylesheet adds** `:is()`, `:link`, attribute flags (`[type=checkbox i]`) and `:has()` (for `select` only) [WP-SRC, html5_ua.css].
  - **Never matching:** `:hover`, `:focus` and `:visited`, as in WeasyPrint [WP-DOC, Selectors].
  - **Status:** Selectors 4 is a Working Draft of 22 January 2026 [SELECTORS].
- **Cascade 4:** origins (UA, user, author), `!important`, specificity, order, inheritance, `initial`/`inherit` [CASCADE]. WeasyPrint doesn't support `unset` [WP-DOC, Values and Units].
- **Custom properties:** `var()` in 14 templates. **calc():** in 10.
- **Presentational hints:** `cellspacing`, `width`, `align`, `bgcolor` and their kin are rendered from HTML's attributes ([WHATWG-REND] 15.3.8 and others).
  - **WeasyPrint:** it ignores them unless run with `--presentational-hints` [WP-DOC, HTML].
  - **Chrome:** it applies them (inference: browsers follow 15).

## 3. WeasyPrint as the reference

- **Version:** pin 70.0, released 2026-09-08, the latest on PyPI. BSD licence, Python 3.10 or later [PYPI].
  - **Its parsers:** tinyhtml5 2.1.0 (MIT, "HTML parser based on the WHATWG HTML specification"), tinycss2 1.5.1 and cssselect2 0.10.1 (BSD).
  - **Pango:** it needs 1.44 or later [WP-DOC, Installation].
- **Running it reproducibly:** the documented Debian packages for a pip install with wheels are `libpango-1.0-0 libpangoft2-1.0-0 libharfbuzz-subset0` [WP-DOC, Debian ≥ 11]. A slim image has no fonts, so add some. This built and ran (tested):

```dockerfile
FROM python:3.13-slim-trixie@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      libpango-1.0-0 libpangoft2-1.0-0 libharfbuzz-subset0 \
      fonts-liberation fonts-dejavu-core \
 && rm -rf /var/lib/apt/lists/*
RUN pip install --no-cache-dir weasyprint==70.0
WORKDIR /work
```

  - **What it holds (tested):** Debian 13.8, Python 3.13.18, Pango 1.56.3, HarfBuzz 10.2.0, fontconfig 2.15.0.
  - **Python packages it resolved:** cffi 2.1.1, cssselect2 0.10.1, fonttools 4.69.1, pillow 13.0.0, pydyf 0.13.0, pyphen 0.19.0, tinycss2 1.5.1, tinyhtml5 2.1.0. Pin them in a `requirements.txt` for the image.
  - **The command:** `weasyprint [-p] in.html out.pdf` (`-p` applies presentational hints; `-s` adds a user stylesheet).
  - **For the comparison only:** add `chromium` to the same image.
- **Supported features** [WP-DOC, Supported Features]:
  - **CSS 2.1 and paged media:** all of CSS 2.1 for print but `visibility: collapse` on tables, min/max sizes on table boxes and margin boxes, conforming font matching, bidi and system colors. All of Paged Media 3. GCPM: running elements (not `element()`'s start parameter), footnotes, `@page :nth()`.
  - **Generated content:** named strings, `target-counter()`, `target-text()`, leaders, bookmarks; not quotes.
  - **Selectors:** Selectors 3 and most of 4.
  - **Layout:** flexbox and grid "for simple cases", multi-column without spans or breaks.
  - **Fragmentation:** break-* for pages but not columns, `box-decoration-break`, `margin-break`.
  - **Other modules:** custom properties, `calc()`, transforms in 2D, backgrounds and borders 3 with radii and shadows, Color 4 and parts of 5, `@font-face`.
- **User-agent stylesheet:** `weasyprint/css/html5_ua.css`, 256 lines, "based on suggested styles in the HTML5 specification, CSS 2.1, and what various web browsers use" [WP-SRC].
  - **Body and tables:** `body { margin: 8px }` (line 35), `table { border-spacing: 2px; border-collapse: separate }` (66).
  - **Bookmarks:** `h1`…`h6` get `bookmark-level: 1`…`6` and `bookmark-label: content(text)` (148-154).
  - **Headings:** `break-after: avoid; break-inside: avoid` (158).
  - **Page:** `@page { margin: 75px }` with alignments for the 16 margin boxes (185-203), then the predefined `@counter-style`s.
  - **Page size:** the initial `size` is A4 [WP-SRC, computed_values.py:122]; medium is 16px [properties.py:113].
- **Bookmarks:** every `h1`-`h6` makes one, nested by level and open (`bookmark-state: open`) [properties.py:140]; `bookmark-level: none` removes it [WP-DOC, CSS Generated Content]. Tested: Heading one, two and three nested in plain.html; `bookmark-label: "BM " content(text)` honoured.
- **Font fallback:** families are resolved by Pango through fontconfig, which also falls back per glyph [WP-DOC, Fonts]. A code point no font has is drawn as `.notdef` with a warning.
  - **In the image (tested):** `fc-match` resolves serif to DejaVu Serif, sans-serif to DejaVu Sans, monospace to DejaVu Sans Mono, and Arial and Helvetica to Liberation Sans.
- **What it produced (tested):**
  - **plain.html, no CSS:** A4 (595.28 × 841.89 pt), content 56.25 pt (75px) from each edge plus the body's 8px. Text in DejaVu Serif and DejaVu Sans Mono, three nested bookmarks, the link as a URI annotation.
  - **invoice.html** (`@page { size: A4; margin: 20mm 15mm 25mm }`, running header, `string-set`, 60 rows): 3 pages. The running header is at the top-left of every page. The section title is top-right on pages 2 and 3, not on 1 (`@page :first`). "Page n of 3" is at the bottom right. `thead` repeats and rows 1-30 are on page 1. Fonts: Liberation Sans, and DejaVu Serif in the margin boxes, which inherit from the root.
  - **WeasyPrint's own invoice and letter samples:** A4, their `@font-face` fonts embedded (Pacifico, Source Sans Pro, "soon"), one page each.
- **Quirks mode:** WeasyPrint has none (no "quirk" anywhere in the installed package, tested). tinyhtml5 parses with scripting off by default (`tinyhtml5/parser.py:71`). Documents without a DOCTYPE, like InvenTree's reports, are styled as standard documents.

## 4. Chromium's print to PDF against WeasyPrint

Chromium 156.0.8078.114, Debian's package, in the same image and with the same fonts:
`chromium --headless --no-sandbox --print-to-pdf=out.pdf file:///work/in.html`.

| | WeasyPrint 70.0 | Chromium 156 (`--print-to-pdf`) |
|---|---|---|
| Page size without `size` | A4, 595.28 × 841.89 pt (tested) | Letter, 612 × 792 pt (tested); `kLetterWidthInch` default [CHROMIUM, pdf_print_utils.cc:157-160] |
| Margins without `@page margin` | 75px = 56.25 pt (measured 56.2-56.3, tested) | 10 mm, `kDefaultMarginInMM = 10.0` [pdf_print_utils.cc:33-36] (measured 27.7-28.2 pt, tested) |
| A4 from `@page { size: A4 }` | 595.28 × 841.89 | 594.96 × 841.92 (tested) |
| Headers and footers | none | date and time top left, title top center, URL bottom left, "1/1" bottom right (tested). Off with `--no-pdf-header-footer`; the CLI passes `displayHeaderFooter: !noHeaderFooter` [headless_command.js:231-241]. DevTools' `Page.printToPDF` defaults to off [pdf_print_utils.cc:109-110] |
| Backgrounds | drawn | drawn by the CLI (`printBackground: true`, `preferCSSPageSize: true` [headless_command.js:240-241]); DevTools defaults to not drawing them [pdf_print_utils.cc:108] |
| Bookmarks | from h1-h6, `bookmark-label` honoured (tested) | none unless `--generate-pdf-document-outline`, then from headings, ignoring `bookmark-label` (tested) |
| Tagged PDF | only with `--pdf-tags` [WP-DOC, `--help`] | by default; `--disable-pdf-tagging` turns it off [headless_command_switches.cc:24-25] |
| Margin boxes, `counter(page)`, `counter(pages)` | yes | yes (tested) |
| `running()` / `element()` | yes | no: the header stayed in the flow on page 1 (tested) |
| `string-set` / `string()` | yes | no (tested) |
| `target-counter()`, `leader()` | yes | no: only the link text (tested) |
| `float: footnote` | footnote at the page foot, call "1" | text left inline (tested) |
| Counters with `upper-roman`, `inline-block` | yes | yes (tested) |
| Named page with `size: A5 landscape` | yes | yes (tested) |
| `position: fixed` | on every page, 3 of 3 | pages 1 and 2, not on the landscape page 3 (tested) |
| Margins at unforced / forced breaks | truncated / kept | truncated / kept (tested) |
| `thead` across pages | repeated | repeated (tested) |
| Generic `serif` | DejaVu Serif (fontconfig) | Liberation Serif (tested) |
| 60-row invoice | rows 1-30 on page 1 | rows 1-29: the running header took room in the flow (tested) |

- **Same input, different paper:** a template that relies on the defaults comes out on different paper with different margins in the two engines. Templates written for Chrome set `@page { size }` (Invoice Ninja: 16 of 20) or pass the size to the API (Anvil: `page.marginLeft` in its call [ANVIL, generate-pdf.js]).
- **Puppeteer and PuppeteerSharp call `Page.printToPDF`:** they get DevTools' defaults, not the CLI's (inference from [pdf_print_utils.cc:88-110]).

## 5. Parsing HTML

- **The standard:** WHATWG HTML, Living Standard, last updated 2 December 2026, section 13.2 [WHATWG-PARSE].
- **Tokenizer:** 84 states (13.2.5.1-84, tested by listing).
  - **New:** the processing-instruction states 13.2.5.72-76 (open, target, after target, data, questionable).
    - **In the tree:** `<?target data>` in a body is now a processing-instruction node, not a bogus comment.
    - **Tests:** WPT's `processing-instructions.dat` has 124 cases (tested). html5lib-tests added tokenizer cases
      for them on 2026-10-01 [H5T commits].
    - **WeasyPrint's parser:** tinyhtml5 2.1.0 still makes `<?target data>` a comment (tested). Neither node is
      rendered, so pages don't differ (inference).
  - **Character references:** 13.2.5.77-84.
- **Insertion modes:** 21 (13.2.6.4.1-21).
  - **What a print document goes through:** initial, before html, before head, in head, after head, in body, text (title, style), in table, in table text, in caption, in column group, in table body, in row, in cell, after body, after after body. Also in template, for `<template>`, whose content isn't rendered.
  - **in head noscript:** only applies with scripting off, which is the case here (13.2.6.4.4). tinyhtml5 implements
    it (`parser.py:628-633`, `InHeadNoscriptPhase` at 678).
  - **Frameset modes:** in frameset, after frameset, after after frameset. A print renderer can refuse those documents (inference).
  - **Foreign content:** 13.2.6.5 is needed for inline `<svg>` and `<math>`.
  - **Algorithms tables and misnesting need:** foster parenting, the adoption agency, and reconstructing active formatting elements.
- **Named character references:**
  - **The table:** 2,231 names in `entities.json`, 106 of them without the semicolon (legacy), each one or two code points (tested). "This list is static and will not be expanded or changed in the future" ([WHATWG-NAMED] 13.5).
  - **Licence:** "This work is licensed under a Creative Commons Attribution 4.0 International License. To the extent portions of it are incorporated into source code, such portions in the source code are licensed under the BSD 3-Clause License instead" [WHATWG-IPR; the whatwg/html repository's LICENSE says the same]. A table generated into PdfOmnibus's source is BSD-3-Clause, with its notice, not CC BY (inference).
- **Tests:**
  - **html5lib-tests:** MIT [H5T]. `tokenizer/*.test` are JSON (`{"tests": [{"description", "input", "output", "initialStates", "lastStartTag", "errors", "doubleEscaped"}]}`), 14 files with 6,824 cases at c5495c5 (tested). `encoding/` and `serializer/` hold the rest.
  - **Tree construction:** "The HTML parser tree construction tests are now solely maintained on web-platform-tests" [H5T README], moved on 2026-06-26.
  - **Where they are now:** `html/syntax/parsing/resources/*.dat` in WPT (3-Clause BSD [WPT LICENSE.md]). 62 files, 1,973 cases, at b5bed9a (tested).
  - **The format:** blocks of `#data`, `#errors`, then optionally `#new-errors` (301), `#document-fragment` (206), `#script-on` (14) or `#script-off` (28) and `#description` (16), then `#document` as an indented tree (`| <html>`, `|   <head>`, `"text"`) (counted, tested).
  - **PdfOmnibus's fixtures:** commit d482a51 vendors html5lib-tests at 9329e64, the last commit with these files. Following the standard now means taking the `.dat` files from WPT.
- **WHATWG's rendering section** (15) gives the expected UA stylesheet in 39 CSS blocks, about 210 rule blocks (tested) ([WHATWG-REND] 15.3-15.5).
  - **The body margin:** the 8px is a presentational-hint table (15.3.2).
  - **Margin-collapsing quirks:** 15.3.9 lists them.
  - **Print media:** 15.8 says no more than that the UA "is expected to create a new rendering of the Document for the print media". Nothing about page size or margins.
  - **WeasyPrint's sheet** says it is based on the HTML standard's suggested styles, and adds bookmarks, page-break hints, `@page` and counter styles [WP-SRC, html5_ua.css:1-11].

## 6. Other libraries, briefly

| Library | Engine | CSS for print | Licence |
|---|---|---|---|
| iText pdfHTML 6.3.x (.NET and Java) | own | `@page`, margin boxes, `:first`/`:left`/`:right`, floats, positioning, flexbox, grid, `orphans`/`widows`; not `string-set`/`string()`, `leader()`, bookmarks, `:blank`, `break-*` (only `page-break-*`), `table-layout` [ITEXT-KB] | AGPL or commercial [ITEXT-LIC]; release 6.3.4, 2026-10-01 |
| OpenHTMLtoPDF (Java) | own, from Flying Saucer | "CSS 2.1 (and later standards)"; "the CSS flex box and grid layout schemes are not supported"; no transparency; well-formed XHTML, Jsoup recommended for HTML5 [OHTP README] | LGPL 2.1 or later [OHTP LICENSE]; the community fork released 1.2.2 on 2026-12-02; the original repository's last push was 2024-06-14 |
| PuppeteerSharp, Playwright for .NET | Chromium | Chrome's (section 4) | MIT; PuppeteerSharp v25.19.0, 2026-11-30 [PUPSHARP] |
| wkhtmltopdf | QtWebKit | old WebKit | LGPL-3.0; repository archived, last push 2022-11-22 [WKHTML] |
| HTML-Renderer (.NET) | own | "HTML 4.01 and CSS level 2", PDF through PdfSharp [HTMLR] | BSD-3-Clause; 1.6.1, 2026-07-29 |

- **Copying:** iText may be read, not copied (ADR 0002).
- **Permissive code to adapt with attribution** (if ADR 0002's list is extended, a decision for the maintainer, inference):
  - WeasyPrint, tinycss2 and cssselect2 (BSD)
  - tinyhtml5 (MIT)
  - the WHATWG standard's code portions (BSD-3)
  - html5lib-tests (MIT), WPT (BSD-3), css-parsing-tests (CC0)
- **LGPL:** OpenHTMLtoPDF is LGPL; reading it to learn is fine, copying into MIT code is not (inference).

## For PdfOmnibus

### Recommended scope for Phase 24

**Support**
- **HTML:** the WHATWG parser for whole documents, scripting off, including the processing-instruction states that
  tinyhtml5 doesn't have yet (section 5).
  - **Quirks mode:** parsed but styled as no-quirks, with a warning, as WeasyPrint styles it.
  - **Input:** UTF-8, or the encoding a BOM or `<meta charset>` gives.
- **The UA stylesheet:** WHATWG 15 with WeasyPrint's additions (bookmarks from headings, heading break hints, `@page`
  margin-box alignment, counter styles), so default output matches the reference.
- **Presentational hints:** the table and image attributes the templates use (`cellspacing`, `cellpadding`, `width`,
  `height`, `align`, `valign`, `border`, `bgcolor`, `colspan`, `rowspan`). Compare with WeasyPrint's `-p`.
- **CSS:**
  - **Parsing and matching:** Syntax 3, the selectors in section 1 plus the UA sheet's, the cascade with `!important`
    and inheritance, `var()`, `calc()`.
  - **Values:** the units used (px, pt, pc, in, cm, mm, Q, em, rem, %), Color 4 colors.
  - **At-rules:** `@import` of local files, `@media print`/`all`, `@font-face` from local `.ttf`/`.otf`.
- **Boxes:** block, inline, inline-block, list-item with outside and inside markers, the table display types, `none`.
  Also `width`/`height` on blocks, `box-sizing`, `max-width` on images.
- **Pages:** `@page` with size, margins, the 16 margin boxes, `:first`, `:left`, `:right`, `:blank`, named pages.
- **Paged content:**
  - `counter(page)` and `counter(pages)` in decimal and the predefined counter styles
  - `string-set`/`string()`, `running()`/`element()`, `target-counter()`, `leader()`
  - bookmarks, `float: footnote`
- **Breaks:** `break-*` and `page-break-*`, orphans, widows; margins truncated at unforced breaks.
- **Content:** images (PNG, JPEG, SVG, local or `data:`), inline SVG, links (external and `#id`), document title.

**Refuse by name** (an exception naming the property and value or element, and where):
- **Layout modes:**
  - `display: flex | inline-flex | grid | inline-grid`
  - `float: left | right`
  - `position: absolute`
  - `position: relative` with a non-zero offset
  - `columns`/`column-count`
  - `transform` other than `none`
  - `writing-mode` other than horizontal, `direction: rtl`
- **position: fixed:** decided on 2026-12-02: **supported** in Phase 24, as its own issue. The user chose it after
  reading this note's counts; absolute positioning stays refused.
  - **Why:** CSS defines it for paper as "repeated on every page" ([CSS21] 9.6.1). It is the one exclusion that kept
    WeasyPrint-written reports out: the ten InvenTree reports use no other excluded feature.
  - **What it needs:** a static overlay for the whole page in PdfOmnibus.Fo (inference).
- **Elements:** frameset, iframe, object, embed, video, audio, canvas, and form controls (input, select, textarea,
  button), until a template needs them. Also `caption`, until `fo:table-and-caption` is formatted.
- **Resources:** images and stylesheets by `http(s)` URL, as PdfOmnibus.Fo refuses them (`FoContent.cs:217-220`). The
  caller resolves them first.

**Ignore with a warning** (once per name):
- **Decoration XSL 1.1 lacks:** `border-radius`, `box-shadow`, `text-shadow`, `opacity` and alpha (drawn opaque),
  `mix-blend-mode`, `filter`, gradients. PdfOmnibus's core can draw radii and opacity
  (`ContentBuilder.Shapes.cs:44`, `ContentBuilder.Opacity.cs:18`), so these are cheap follow-ups.
- **Properties with no meaning on paper:** `z-index`, `zoom`, `cursor`, vendor-prefixed properties, unknown
  properties.
- **Missing fonts:** `@import` of remote font CSS and unreachable `@font-face` sources. The fallback font is used, as
  `FoFontSelector` warns today.
- **Scripts:** `<script>`, not run.
- **Without a warning:** `:hover`, `:focus` and `:visited` never match; `@media screen` rules don't apply.

### The CSS-to-FO mapping to implement

The HTML package computes values (cascade, inheritance, keywords, units, percentages that don't depend on layout).
It hands PdfOmnibus.Fo FO in points, so FO's own keyword defaults never apply (inference).

| CSS | XSL-FO | Exact? | In PdfOmnibus.Fo today |
|---|---|---|---|
| block boxes | `fo:block` | yes | yes |
| block box with `width`/`height` | `fo:block-container` | yes | yes |
| inline boxes, `a[href]` | `fo:inline`, `fo:basic-link` | yes | font, size, color, underline only |
| `inline-block` | `fo:inline-container` | close | **no** |
| block inside inline | anonymous blocks around it, made by the HTML layer | yes | n/a |
| `list-item`, `::marker` | `fo:list-block`/`list-item`, label `end-indent="label-end()"`, `text-align="end"` | close | yes |
| table, row groups, rows, cells, `col` | `fo:table`, `-header`/`-body`/`-footer`, `-row`, `-cell`, `-column` | yes | yes, fixed layout |
| `caption` | `fo:table-and-caption` | yes | **no** |
| `img` | `fo:external-graphic` | yes | alone in its block; **not within text** |
| `svg` (inline) | `fo:instream-foreign-object` | yes | yes |
| `::before`/`::after`, counters, quotes | text in `fo:inline`/`fo:block` | yes | n/a |
| `margin-top`/`-bottom` | `space-before`/`-after` | **no**: collapsing of negatives, truncation at breaks | positive maxima; kept at page top |
| `margin-left`/`-right`, `padding-*`, `border-*` | the same names (start/end-indent per [XSL] 5.3.2) | yes | yes |
| `margin: auto` on a sized block | computed indents | yes | n/a |
| `background-color` | `background-color` | yes | yes |
| `background-image`/`-repeat`/`-position` | the same names ([XSL] 7.8) | yes | **color only** (`FoProperties.cs:283-296`) |
| `overflow: hidden` | `overflow="hidden"` | yes | yes |
| `visibility: hidden` | `visibility` | yes | **known, not read** |
| `font-family` | `font-family` | matching differs | first family for the whole span |
| `font-size` | `font-size` in pt | yes | yes |
| `font-weight` 100-900 | `font-weight` | yes | **regular and bold only** |
| `font-style` | `font-style` | yes | yes |
| `line-height` | `line-height` + `line-stacking-strategy="line-height"` | yes | **line = largest font × spacing** |
| `vertical-align` on inline content | `baseline-shift`, `alignment-baseline`, `alignment-adjust` | yes ([XSL] 7.31.22) | **no** |
| `vertical-align` on cells | `display-align` | yes | yes |
| `text-align` | `text-align` (+ `text-align-last` for justify) | yes | yes |
| `text-indent` | `text-indent` | yes | **known, not read** |
| `text-transform` | `text-transform` | yes | yes |
| `text-decoration` | `text-decoration` | yes | **underline only** |
| `letter-spacing`, `word-spacing` | the same names | yes | **no** |
| `white-space` | four properties ([XSL] 7.31.23) | yes | wrap and line feeds; **spaces always collapse** |
| `hyphens: auto` + `lang` | `hyphenate`, `language` | yes | **known, not read** |
| `color` | `color` | yes | yes |
| `border-collapse: separate`, `border-spacing` | `border-collapse`, `border-separation` | yes | **laid out as collapse** |
| `table-layout: auto` | `table-layout="auto"` | yes | **laid out as fixed** |
| `@page size`, `margin` | `simple-page-master` page size, `region-body` margins, region extents | yes | yes |
| `@page :first/:left/:right/:blank` | `page-sequence-master`, conditional references | yes | **no blank pages** |
| `page` (named pages) | a page-sequence per run | yes | yes |
| margin boxes | static-content in the four regions; three per side laid out by the HTML layer | **no** (16 boxes, CSS widths) | regions yes |
| `counter(page)`, styles | `fo:page-number`, `format` | yes | **decimal only** |
| `counter(pages)` | `fo:page-number-citation` to a last id | yes | yes |
| `string-set`/`string()` | `fo:marker`/`fo:retrieve-marker` | close (`first-except` none) | yes |
| `running()`/`element()` | `fo:marker`/`fo:retrieve-marker` | yes | yes |
| `target-counter()` | `fo:page-number-citation` | yes | yes |
| `leader()` | `fo:leader` | yes | **rule/space; not mid-line; no dots** |
| `bookmark-*` | `fo:bookmark-tree` | yes | yes |
| `float: footnote` | `fo:footnote` | yes | yes |
| `break-before/after: page` | `break-before/after="page"` | yes | yes |
| `break-*: left/right` | `even-page`/`odd-page` | yes | **next page, warning** |
| `break-*: avoid`, `break-inside: avoid` | `keep-with-*`, `keep-together` | yes | yes |
| `orphans`, `widows` | the same | yes | yes |
| `position: fixed` (if decided) | a page overlay | **no** counterpart | drawn once (`FoContainer.cs:166-183`) |

### The gaps in PdfOmnibus.Fo to fill

In the order the templates need them:

1. **Tables:**
   - `border-collapse: separate` with `border-separation`, HTML's default.
   - Automatic layout, which needs min- and max-content widths of cell content.
   - `fo:table-and-caption` when a template needs it (`FoTable.cs:9-12,39-47`).
2. **`fo:inline-container`**, for `inline-block` (19 templates).
3. **Inline formatting:**
   - images and leaders within text (`FoParagraph.cs:407-411`)
   - a leader followed by text on the same line, and `leader-pattern="dots"` (`FoContent.cs:341-353`, `FoParagraph.cs:485-488`)
   - `baseline-shift`
   - inline backgrounds, borders and padding
   - `line-through`, `letter-spacing`, `word-spacing`
4. **The CSS line box:**
   - `line-stacking-strategy="line-height"`, each inline box's line-height counted
   - `normal` from the font's metrics
   - baselines by half-leading from the font's ascent and descent
   - **As options:** beside Antenna House's rules (`FoStrut.cs:18-22`, `FoOptions.cs:17`, `RichText.cs:37`), chosen
     by the HTML package.
5. **Margins at breaks:** a space kept at the flow's start and after a forced break, dropped after an unforced one
   (`FoContent.cs:505-519`). Also negative margins collapsing as CSS does.
6. **White space:** `white-space-collapse="false"` and `white-space-treatment` (`FoParagraph.cs:245-253`), and
   `text-indent`.
7. **Pages:**
   - blank pages for `:blank`, `even-page`/`odd-page` and `force-page-count` (`FoPageMasters.cs:163-164,183`, `FoContent.cs:495-497`)
   - `format` on page numbers (`FoParagraph.cs:365-367`)
   - margin boxes laid out in a region by CSS's width rules, inside the HTML package
8. **Fonts:**
   - weights 100-900 and widths (`IFontResolver.cs:5-14`, `FoNode.cs:209-211`)
   - per-character fallback across the family list (`FoFontSelector.cs:48-86`)
   - synthetic bold and italic when a family lacks the face
   - a configurable mapping of the generic families (`FoFontSelector.cs:55-60`)
9. **Images:** SVG files through `fo:external-graphic` (`FoDocument.cs:195-217`, `FoContent.cs:227`); GIF if a
   template needs it (`PdfImage.cs:214-216`).
10. **Decoration:** background images, then border radii and opacity, outside XSL 1.1 as Antenna House's `axf:`
    extensions are.
11. **Properties accepted but not read** (`white-space-collapse`, `white-space-treatment`, `text-indent`,
    `text-align-last`, `hyphenate`, `visibility`, `border-separation`): implement them or warn. Today an FO
    stylesheet that sets them gets no warning, which ADR 0004's "left out with a warning" doesn't intend (inference).

### Measuring against WeasyPrint

As `tools/fo-compare` does for Antenna House: the same input through both, then pages compared word by word and
pixel by pixel.

- **The reference:** WeasyPrint 70.0 in the pinned image of section 3, run with `-p`, the HTML and its folder
  mounted read-only. Pin the image by digest and the Python packages by version.
- **The fonts:** one folder of fonts for both engines.
  - **WeasyPrint:** a `fonts.conf`, which `FONTCONFIG_FILE` points to, listing only that folder and aliasing
    `serif`/`sans-serif`/`monospace` to named faces.
  - **PdfOmnibus:** a `SystemFontResolver` over the folder, the generic families mapped to the same faces.
  - **Why:** otherwise generic families differ (DejaVu against Times New Roman), as `--fonts` keeps Antenna House and
    PdfOmnibus on the same files (`tools/fo-compare/README.md`).
  - **Which faces:** Liberation (metric-compatible with Times, Arial, Courier) and the samples' own fonts.
- **What is compared per document:**
  - **Pages:** count and sizes (MediaBox).
  - **Words:** pypdfium2's characters grouped into words, each of WeasyPrint's matched to the nearest PdfOmnibus word with
    the same text. Report the count matched and the largest and median distance. These are `words()` and
    `compare_page()` in `tools/fo-compare/compare.py:72-131`.
  - **Pixels:** pages rasterized at 100 dpi in gray, a pixel differing when nothing within one pixel in the other page
    comes close (`differing()`, `compare.py:96-100`). Pages beyond 0.2% are shown with the difference in red.
  - **Outline:** titles, levels, target page and top.
  - **Links:** rectangles and URIs.
- **The documents:**
  - **In the repository:** synthetic templates written for the repository (MIT), one per feature in the scope above.
  - **Kept outside:** the real templates of section 1, with the HTML they produce kept outside, as ADR 0004 says for
    XSL-FO. InvenTree's are MIT but need its data. WeasyPrint's samples carry no licence.
- **Chrome:** not a reference. Its differences (section 4) are documented, so a user moving from Chrome knows to set
  `@page { size; margin }`.
- **Expected differences, to watch first (inference):**
  - **Kerning:** HarfBuzz kerns pairs with a space; PdfOmnibus doesn't.
  - **Ligatures:** HarfBuzz applies them by default.
  - **Line breaking:** Pango breaks lines by UAX #14.
  - **Baselines:** Pango takes them from hhea or typo metrics.

### Measured against WeasyPrint (tested)

`tools/html-compare` renders each document with WeasyPrint 70.0 in the pinned image and with PdfOmnibus, then compares
pages as `tools/fo-compare` does: the share of pixels that differ at 100 dpi, and the words matched by text with their
distance. Run on 2026-12-03 over the eight documents in `tools/html-compare/documents`, written for the repository,
again once PdfOmnibus kerned by GPOS, once outside markers kept their space, and on 2026-12-04
once margin boxes took their content's widths, with a ninth document, `margins`: the numbers below are
from then.

- **The fonts:** every document takes Noto Sans from the test fixtures through `@font-face` (`fonts.css`), so both
  engines draw the same glyphs. That is simpler than a `fonts.conf` for the container, and it exercises `@font-face`.
  Generic families stay each engine's own, which shows in one place: `pre` (below).
- **The tolerance:** 0.2% of a page's pixels, as for Antenna House.

| Document | What it covers | Pages | Pixels differing (worst page) | Words matched | Word offset max / median (pt) |
|---|---|---|---|---|---|
| text | headings, inline styles, alignment, line heights, `pre`, `sup`/`sub`, `br` | 1 / 1 | 0.077% (was 0.377%) | 157/159 | 1.12 / 0.00 |
| lists | nested lists, `start`, `reversed`, list-style types, inside markers | 1 / 1 | 0.028% (was 0.157%) | 63/65 | (`ol start`) / 0.01 |
| tables | collapsed and separate borders, header, colspan, percentage, auto width | 1 / 1 | 0.010% (was 0.017%) | 48/48 | 0.75 / 0.00 |
| boxes | box model, centering, a sized box, negative margins, inline-blocks, inline decorations, images, SVG | 1 / 1 | 0.001% (was 0.190%) | 57/57 | 0.03 / 0.00 |
| pages | margin boxes, running header, named strings, `:first`, a named page, page counts | 4 / 4 | 0.014% | all | 0.96 / 0.00 |
| fixed | fixed header and footer in the page margins | 3 / 3 | 0.055% | all | 0.01 / 0.00 |
| invoice | a one-page invoice template | 1 / 1 | 0.001% (was 0.072%) | 125/125 | 0.01 / 0.00 |
| report | a cover page and a two-section report | 2 / 2 | 0.001% (was 0.172%) | 257/257 | 0.18 / 0.00 (was 0.27 / 0.01) |
| margins | margin boxes sized by their content on each page, with backgrounds; boxes down both sides | 3 / 3 | 0.045% | all | 0.96 / 0.96 |

- **Fixed while measuring:**
  - **Page sizes:** `A6` and the rest of the A, B, C and JIS-B series are WeasyPrint's (CSS Paged Media 3 names only
    A3 to A5, B4, B5, JIS-B4, JIS-B5 and the US sizes). Without them, `pages` and `fixed` were A4.
  - **Font sizes:** `smaller` and `larger` step to the next absolute size, and the absolute sizes are WeasyPrint's
    ratios of 16px (CSS Fonts 4, 2.5): a `sup` in 10pt text is 9pt, not 8.33pt. The line it is on is then as high as
    WeasyPrint's, to the thousandth of a point.
  - **Fallback:** characters no listed family has come from the generic families' fonts before Helvetica: the `◦` and
    `▪` list markers, which Noto Sans lacks.
  - **Sized boxes:** a block with a height draws its border and background around all of it.
  - **Tables:** a table with separate borders and no width draws its border around its columns, not the page width.
  - **Kerning:** WeasyPrint kerns Noto's GPOS pairs through HarfBuzz, and PdfOmnibus now does too
    ([gpos-kerning.md](gpos-kerning.md)). Words had drifted up to 2.8pt along a long line, a median of 0.2pt; the median
    is now 0.00 in every document, and most of the pixels that differed went with it. `font-kerning` and
    `font-feature-settings: "kern"` turn it off and on, as `axf:kerning-mode` in the formatter.
  - **Outside list markers:** WeasyPrint's marker ends with its suffix's space (`"1. "`, `"• "`), which
    stays at the end of the marker's line; PdfOmnibus's label dropped it as a line-end space, so its markers sat one space
    to the right, 2.6pt at 10pt. The label now ends with a no-break space. Lines leave out only the U+0020 spaces and
    tabs they end with, so a no-break space or an en space keeps its width at a line's end, as WeasyPrint and Antenna
    House both lay it out and XSL's `suppress-at-line-break="auto"` says (7.17.3); XSL-FO lines with them now match
    Antenna House's too. The `◦` and `▪` markers are still up to 3.5pt off: Noto Sans lacks them, and each engine takes
    them from a different fallback font.
  - **Preserved spaces at a line's end:** WeasyPrint, with `white-space: pre` or `pre-wrap`, and Antenna
    House, with `white-space-treatment="preserve"`, count the spaces a line ends with when they align it: at the
    paragraph's end, before a preserved line feed, and at a wrap (where CSS would hang them and XSL's
    `suppress-at-line-break="auto"` suppress them). PdfOmnibus left them out, 3.12pt each at 12pt. Now `TextSpan.PreserveSpaces`
    counts them for alignment, not for whether a word fits; XSL-FO sets it with `white-space-treatment="preserve"`, and
    the HTML package passes `preserve` only for `pre`, `pre-wrap` and `break-spaces`. Probes of each case match both
    references to 0.01pt, but one: WeasyPrint leaves a `break-spaces` line's last space out, which CSS counts and PdfOmnibus
    counts.
  - **Margin boxes:** a centred box's background was 0.2pt wider than WeasyPrint's: a word's min-content
    width was measured without kerning, though the line kerns it, and the box takes the larger of its min- and
    max-content widths. It is kerned now, which brought `tables` from 0.017% to 0.010% and `report`'s worst word from
    0.27pt to 0.18pt, as automatic columns start from the same widths.
- **Recorded, not fixed:**
  - **`pre`:** the generic monospace family is DejaVu Sans Mono in the container, Courier New or Courier in PdfOmnibus: the
    rest of `text`'s 0.08%. The layout is the same.
  - **`ol start`:** WeasyPrint 70.0 numbers `<ol start="7">` from 1; PdfOmnibus from 7, as HTML says (15.3.8).
  - **Words:** pypdfium2 groups a superscript with its base (`x2`) in WeasyPrint's PDF and not in PdfOmnibus's (and, in an
    earlier version, a list marker with its item's first word in PdfOmnibus's); the glyphs are where WeasyPrint puts them. On
    `pages`' second page, and on `margins`' second and third, every word's box is 0.96pt from WeasyPrint's while no
    pixel differs.

## Sources

- [WS-SAMPLES] CourtBouillon/weasyprint-samples at 6dc675b (2026-03-24): `*/**.html`, `*.css`, `printall.sh`, `README.rst`: https://github.com/CourtBouillon/weasyprint-samples
- [INVENTREE] inventree/InvenTree at 7ede9a0, `src/backend/InvenTree/report/templates/` (`report/inventree_report_base.html`, `label/label_base.html`): https://github.com/inventree/InvenTree
- [NINJA] invoiceninja/invoiceninja, branch v5-stable at 40a67c4 (2026-11-29), `resources/views/pdf-designs/*.html`, `LICENSE`: https://github.com/invoiceninja/invoiceninja
- [ANVIL] anvilco/html-pdf-invoice-template at 1d6c94d: `invoice.html`, `invoice.css`, `invoice-pdf.css`, `generate-pdf.js`, `README.md`: https://github.com/anvilco/html-pdf-invoice-template
- [SPARK] sparksuite/simple-html-invoice-template at 7d74fe3, `invoice.html`: https://github.com/sparksuite/simple-html-invoice-template
- [PRINCE] Prince samples, invoices: https://www.princexml.com/samples/ ; https://www.princexml.com/samples/invoice-colorful/invoicesample.html (and `.css`); https://www.princexml.com/samples/invoice-plain/index.html
- [PYPI] https://pypi.org/pypi/weasyprint/json (70.0, 2026-09-08); https://pypi.org/project/tinyhtml5/ ; https://pypi.org/project/tinycss2/ ; https://pypi.org/project/cssselect2/
- [WP-DOC] WeasyPrint 70.0 documentation: First Steps (Installation, Debian ≥ 11, Troubleshooting) https://doc.courtbouillon.org/weasyprint/stable/first_steps.html ; API Reference, Supported Features https://doc.courtbouillon.org/weasyprint/stable/api_reference.html ; `weasyprint --help` in the image
- [WP-SRC] Kozea/WeasyPrint, tag v70.0 (4d3b7b6): `weasyprint/css/html5_ua.css`, `css/properties.py`, `css/computed_values.py`, `text/line_break.py`: https://github.com/Kozea/WeasyPrint ; tinyhtml5 2.1.0 `parser.py` as installed in the image
- [CHROMIUM] chromium/chromium at 6c697c6 (2026-12-02): `components/printing/browser/print_to_pdf/pdf_print_utils.cc`, `components/headless/command_handler/headless_command.js`, `headless_command_handler.cc`, `headless_command_switches.cc`: https://github.com/chromium/chromium
- [WHATWG-PARSE] HTML Living Standard, 13.2 Parsing HTML documents (last updated 2 December 2026): https://html.spec.whatwg.org/multipage/parsing.html
- [WHATWG-NAMED] 13.5 Named character references: https://html.spec.whatwg.org/multipage/named-characters.html ; https://html.spec.whatwg.org/entities.json
- [WHATWG-REND] 15 Rendering: https://html.spec.whatwg.org/multipage/rendering.html
- [WHATWG-IPR] https://html.spec.whatwg.org/multipage/acknowledgements.html (closing licence paragraph); `LICENSE` in https://github.com/whatwg/html
- [H5T] html5lib/html5lib-tests at c5495c5 (2026-11-05): `README.md`, `tokenizer/README.md`, `tokenizer/*.test`, `LICENSE` (MIT); commit history (2026-06-26 "Tree construction tests have moved to WPT"; 2026-10-01 "Add tokenizer tests for processing instructions"): https://github.com/html5lib/html5lib-tests
- [WPT] web-platform-tests/wpt at b5bed9a (2026-12-02): `html/syntax/parsing/README`, `html/syntax/parsing/resources/*.dat`, `LICENSE.md` (3-Clause BSD): https://github.com/web-platform-tests/wpt
- [CSS21] CSS 2.1: 8.3.1 https://www.w3.org/TR/CSS21/box.html ; 9.2.1.1, 9.6.1 https://www.w3.org/TR/CSS21/visuren.html ; 10.8 https://www.w3.org/TR/CSS21/visudet.html ; 12 https://www.w3.org/TR/CSS21/generate.html ; 13 https://www.w3.org/TR/CSS21/page.html ; 17.5.2, 17.6.2 https://www.w3.org/TR/CSS21/tables.html
- [CSS-PAGE] CSS Paged Media Module Level 3, WD 14 September 2023: https://www.w3.org/TR/css-page-3/
- [GCPM] CSS Generated Content for Paged Media Module Level 3, WD 25 January 2024: https://www.w3.org/TR/css-gcpm-3/
- [CSS-CONTENT] CSS Generated Content Module Level 3, WD 4 December 2025: https://www.w3.org/TR/css-content-3/
- [CSS-FONTS] CSS Fonts Module Level 4, WD 2 December 2026: https://www.w3.org/TR/css-fonts-4/
- [CSS-BREAK] CSS Fragmentation Module Level 3, CR 4 December 2018: https://www.w3.org/TR/css-break-3/
- [CSS-SYNTAX] https://www.w3.org/TR/css-syntax-3/ ; [SELECTORS] https://www.w3.org/TR/selectors-4/ ; [CASCADE] https://www.w3.org/TR/css-cascade-4/
- [XSL] Extensible Stylesheet Language (XSL) 1.1: 4.3.1, 5.3.2, 7.3, 7.15.14, 7.16.6, 7.31.16-23 and every "CSS2 Definition" in chapter 7: https://www.w3.org/TR/xsl11/
- [ITEXT-KB] "What features are supported or unsupported in pdfHTML" (pdfHTML 6.3.3): https://kb.itextpdf.com/itext/what-features-are-supported-or-unsupported-in-pdfh ; [ITEXT-LIC] `LICENSE.md` in https://github.com/itext/itext-pdfhtml-dotnet
- [OHTP] openhtmltopdf/openhtmltopdf `README.md`, `LICENSE`: https://github.com/openhtmltopdf/openhtmltopdf ; https://github.com/danfickle/openhtmltopdf
- [PUPSHARP] https://github.com/hardkoded/puppeteer-sharp ; https://github.com/microsoft/playwright-dotnet
- [WKHTML] https://github.com/wkhtmltopdf/wkhtmltopdf
- [HTMLR] https://github.com/ArthurHub/HTML-Renderer
