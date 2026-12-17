# HTML: a package of its own on the XSL-FO formatter, print templates first, WeasyPrint as the reference

PdfOmnibus turns HTML and CSS into PDF in a separate package, **PdfOmnibus.Html**. It parses HTML as the WHATWG
standard says and CSS as CSS Syntax 3 says. The cascade's styled boxes are laid out by PdfOmnibus's XSL-FO formatter.
The first target is print templates: invoices, reports and letters written for paper, not web pages. Their output is
judged against WeasyPrint's. Decided on 2026-12-02, when the user chose print templates for Phase 24, and
`position: fixed` with them.

## Context

- **Browsers' layout is years of work.** Floats, positioning, flexbox and grid each come with their own algorithm.
  Print templates need far less: blocks, text, tables, lists, images, and the paged media that browsers mostly lack.
- **The corpus.** The research note (docs/research/html-to-pdf.md) counted features in 46 real templates.
  - 10 use none of float, flex, grid, absolute or fixed positioning.
  - 10 more, reports written for WeasyPrint, use only `position: fixed`, which CSS 2.1 repeats on every page.
  - The rest are written for Chrome, almost all in grid.
- **XSL-FO's properties are CSS 2's** (XSL 1.1, section 7), and PdfOmnibus.Fo already formats pages, regions,
  tables with spans, lists, footnotes, markers and links, compared with Antenna House to a tenth of a point.

## Decision

- **A package of its own,** as the XSL-FO one is: PdfOmnibus stays a PDF library.
- **Standards for the front end:** the WHATWG HTML parser, checked with html5lib-tests; CSS Syntax 3, Selectors 4,
  Cascade 4 and Media Queries 4, checked with css-parsing-tests. A template parses and cascades as in a browser.
- **The XSL-FO formatter for layout:** styled boxes become formatting objects, not FO text. What CSS needs and the
  formatter lacks is added to the formatter as options, such as separate table borders, automatic table layout,
  inline containers, CSS's line box, and margins kept or dropped at breaks. XSL-FO documents gain them too.
- **Print templates first:** blocks, inline text, inline-block, tables, lists, images, links, `@page` with its margin
  boxes, running headers, page numbers, footnotes, bookmarks, `@font-face`, and `position: fixed`.
- **Refuse, don't drop,** as ADR 0004 says.
  - `float: left|right`, `position: absolute`, a relative offset, flexbox, grid, columns, transforms and vertical
    writing are refused with an exception naming the property and value.
  - Decoration XSL-FO lacks (radii, shadows, opacity, gradients) is left out with a warning.
- **WeasyPrint is the reference:** it was written for paged media and is reproducible from a pinned Docker image.
  "Correct" means the same pages as WeasyPrint, measured by word positions and pixels, as tools/fo-compare measures
  against Antenna House. Its defaults (A4 and 75px margins, its user-agent stylesheet's additions) are PdfOmnibus's.

## Considered

- **Chromium (headless, or through PuppeteerSharp):** follows the web closely, but ships a browser beside .NET.
  It ignores running elements, `string-set`, `target-counter()`, leaders and footnotes, which templates use.
- **A layout engine of its own for CSS:** the long road to floats, flexbox and grid. It would duplicate the
  formatter's pagination, tables and fonts before printing a single template.
- **HTML to XSL-FO text, then the FO package:** simple, but it loses the cascade's computed values, and an
  intermediate document is one more thing to get wrong.

## Consequences

- **A template that uses grid, flexbox or floats fails with a clear message** until a later phase adds them. Chrome-
  written designs are the ones affected.
- **The formatter grows CSS's behaviour** as options. Where CSS and Antenna House differ, the HTML package chooses
  CSS's and XSL-FO documents keep Antenna House's.
- **Equal to WeasyPrint where measured.** Elsewhere, nothing promises the same pages.
