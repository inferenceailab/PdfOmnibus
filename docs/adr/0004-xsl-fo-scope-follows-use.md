# XSL-FO: a package of its own, its scope following use, Antenna House as the reference

PdfOmnibus formats XSL-FO in a separate package, **PdfOmnibus.Fo**, built on the layout engine's contract (measure,
draw, reset). It supports the part of XSL-FO 1.1 that real documents use, and grows as new documents need more;
whatever is outside that part is refused by name. Its output is judged against Antenna House Formatter's, page by
page. Decided on 2026-12-01.

## Context

XSL-FO 1.1 is a large specification. Apache FOP has worked on it for twenty years and still implements a subset;
Antenna House adds CSS, MathML, SVG and its own extensions. Twelve stylesheets in use, inventoried on
2026-12-01, take XSLT 1.0 with no extension functions, 25 of the formatting objects and 60 properties, no vendor
extensions, no SVG or MathML, BMP images and TrueType fonts named by family. That part is a few weeks of work; the
whole specification is years.

## Decision

- **A package of its own:** PdfOmnibus stays a PDF library. Documents that never use XSL-FO don't carry an XSLT
  pipeline, a property system and a page-master model.
- **On the layout contract:** formatting objects lay out as layout elements, with page masters and regions in a
  renderer of their own. Text, tables, pagination and fonts are the layout engine's, not a second copy.
- **Scope follows use:** the supported part is what a known document needs, measured on its stylesheets first.
- **Refuse, don't drop:** an unsupported formatting object throws an exception that names it and where it is. A
  document that comes out with a table silently missing is worse than one that doesn't come out. Unsupported
  properties are left out with a warning, as XSL-FO allows.
- **Antenna House is the reference:** stylesheets in use are written for it, so "correct" means "the same pages as
  Antenna House", measured by rendering the same input through both and comparing the pages. Where the
  specification leaves a choice to the formatter (the size of `medium`, border widths, the default font), PdfOmnibus's
  default is Antenna House's.
- **Other people's material stays out:** stylesheets, data, fonts and images belong to their owners, and this
  repository is MIT licensed. Tests use synthetic FO; the comparison tool takes paths to the real files and keeps
  nothing.

## Considered

- **Apache FOP from .NET:** free and broad, but Java beside .NET, and short of Antenna House in typesetting.
  Matching Antenna House's pages is the goal, and FOP would be a second engine to reconcile.
- **A vocabulary of PdfOmnibus's own instead of XSL-FO:** cheaper, but every existing stylesheet would need rewriting.
- **The whole of XSL-FO up front:** most of it would never be used, and would be tested against nothing real.

## Consequences

- **A document that needs more of XSL-FO fails with a clear message** until that part is added. The message names
  what to add.
- **Equal to Antenna House where measured.** Elsewhere, nothing promises the same pages.
- **XSLT 1.0 only:** .NET has no free XSLT 2.0 or 3.0 processor. A stylesheet that needs one must be transformed
  outside, and its FO loaded directly.
