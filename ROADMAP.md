# PdfOmnibus roadmap

Goal: a complete PDF library for .NET, built from the spec, to learn how PDF works end to end.

Spec references are ISO 32000-1 (PDF 1.7) unless noted. Adobe hosts a free copy;
ISO 32000-2 (PDF 2.0) is free from the PDF Association.

What to copy and avoid from other libraries, phase by phase:
[docs/research/pdf-library-comparison.md](docs/research/pdf-library-comparison.md), section 5.

## Stage 1: Create PDFs

- [x] **Phase 1: File writer.** Object model (7.3), file structure: header, body, xref, trailer (7.5),
      catalog and page tree (7.7), standard fonts (9.6.2.2), WinAnsi text (Annex D), Flate (7.4.4).
  - [x] Pages and metadata wrap their dictionaries ([ADR 0001](docs/adr/0001-high-level-classes-wrap-pdf-objects.md)).
- [x] **Phase 1.5: CI and validation.** Generated PDFs checked by qpdf and pypdf.
- [x] **Phase 2: Graphics.** Paths and fills (8.5), colors (8.6), transforms with `cm` (8.3),
      graphics state stack `q`/`Q` (8.4), line width, dash, caps and joins.
- [x] **Phase 3: Images.** Image XObjects (8.9). JPEG copied as-is (`DCTDecode`).
      PNG decoded, alpha split into an `SMask` (11.6.5.3).
- [x] **Phase 4: Fonts.** Standard font metrics from AFM files, for measuring text.
      TrueType parsing (OpenType spec), subsetting, Type0/CIDFontType2 with `Identity-H` (9.7),
      `ToUnicode` CMap so copy/paste works (9.10).
- [x] **Phase 5: Text layout.** Measuring, line wrapping (UAX #14), alignment,
      shaping with HarfBuzzSharp, right-to-left text (UAX #9).
- [x] **Phase 6: Document features.** Links and annotations (12.5), bookmarks (12.3.3),
      XMP metadata (14.3.2), page labels (12.4.2).

## Stage 2: Read and edit PDFs

- [x] **Phase 7: Parser.** Lexer (7.2), objects, xref tables, xref streams and object streams (7.5.7, 7.5.8),
      all standard filters (7.4), repairing broken files, decrypting RC4 and AES files (7.6).
      Tested against 889 files of the pdf.js corpus in CI: 880 open, with qpdf's page count wherever qpdf reads them.
- [x] **Phase 8: Editing.** Merge, split, stamp onto existing pages, incremental updates (7.5.6).
      Every corpus file PdfOmnibus opens is watermarked and saved, in full and (828 of 880) incrementally; pypdf and qpdf read them all.
- [x] **Phase 9: Text extraction.** Content stream interpreter, font decoding, reading order.
      On the corpus, 751 of the 851 files pypdf also reads give the same characters.
- [x] **Phase 10: Forms and security.** AcroForms (12.7), encrypting on write with AES (7.6),
      digital signatures (12.8).
      Filled and created forms show in poppler and MuPDF; PAdES B-B and B-T signatures pass pyHanko's AdES
      validation; signature checking reports what each signature covers and what changed after it.

## Stage 3: Standards

- [x] **Phase 11: PDF/A and PDF/UA.** Archiving and accessibility: tagged PDF (14.8),
      ICC output intents, everything embedded. Validate with veraPDF.
      veraPDF passes the samples as PDF/A-2u, PDF/A-2a and PDF/UA-1 in CI (PDF/A-2b in the tests).

## Stage 4: Optional

- [x] **Phase 12: Layout engine** like QuestPDF: measure and arrange, automatic page breaks,
      tables, headers and footers, fluent API.
      The Invoice sample is 49 lines of the fluent API; its table and the Report's break across pages with their
      header rows repeated, and CI checks both with qpdf and pypdf.

## Stage 5: Release and polish

- [x] **Phase 13: Release 0.1.** NuGet packages with complete metadata, third-party notices and symbols, a changelog,
      and a pipeline that publishes on a version tag.
      Version 0.1.0 of the first two packages went to a private registry; the tag pipeline installed the
      published package into a new project that wrote a PDF and read it back.
- [x] **Phase 14: Robustness on real files.** Revisions and text extraction on the corpus files that still differ
      from other tools; malformed input that fails cleanly.
      852 of 880 corpus files split into revisions (was 844), each of the rest with its reason recorded; 764 files'
      text has pypdf's characters (was 751), each remaining difference listed with its cause; 2,160 seeded mutants of
      the parser fixtures in CI (216,000 locally) open or fail with PdfOmnibus's own exceptions.
- [x] **Phase 15: Documentation.** Every public member documented, an API reference site, a getting-started guide
      and a guide for each area.
      The build requires documentation on every public member; the API reference and eight guides build in CI, and
      their 14 examples run there too.

## Stage 6: XSL-FO

- [x] **Phase 16: XSL-FO formatter.** XML and an XSLT stylesheet in, PDF out: the part of XSL-FO 1.1 real stylesheets
      use (page masters, regions, blocks, tables, positioned containers, columns, citations), with the same pages as
      Antenna House Formatter ([ADR 0004](docs/adr/0004-xsl-fo-scope-follows-use.md)).
- [x] **Phase 17: OpenType fonts with CFF outlines.** .otf fonts measured, embedded and subset like TrueType fonts,
      name-keyed and CID-keyed; found by `SystemFontResolver`, shaped by HarfBuzz.
      The fontTools reference covers the new test fonts; installed CJK fonts (Source Han Sans among them) draw the same
      in pdfium and Ghostscript, 87 KB for 36 glyphs; the Fonts sample's .otf page passes veraPDF as PDF/A-2u.
- [x] **Phase 18: XSL-FO for the remaining stylesheets.** More stylesheets as Antenna House formats them: SVG and
      CMYK, rotated content, blocks across columns, PDF pages as images, Antenna House's extensions and fonts from a
      folder.
      All 13 format with no refusal or warning and match Antenna House: the same pages, every word within 0.02pt, no
      page more than 0.017% of its pixels different; the 27 documents of Phase 16 still match as they did.

## Stage 7: E-invoicing

- [x] **Phase 19: Attachments, PDF/A-3 and e-invoices.** Files attached to a PDF, written and read back; PDF/A-3a,
      3b and 3u; ZUGFeRD 2 / Factur-X 1 invoices: the CII XML attached, related and described as their profile says.
      veraPDF passes PdfOmnibus's PDF/A-3 files and its e-invoice sample, and Mustang, the free ZUGFeRD validator, finds
      the sample's PDF and XML valid in CI; pypdf reads the attachments byte for byte.

## Stage 8: Barcodes and annotations

- [x] **Phase 20: Barcodes and QR codes.** Code 128, GS1-128, Code 39, EAN-13, EAN-8, UPC-A, ITF and ITF-14; QR codes
      of every version and level; DataMatrix in all 30 sizes; drawn as vectors on a page, in layouts and in XSL-FO
      (Barcode4J's XML). zxing-cpp decodes every symbology, every QR version and level and every DataMatrix size, and
      in CI each code of the Barcodes sample, from pages poppler renders.
- [x] **Phase 21: Annotations and form flattening.** Reading every annotation of a page; notes, free text, text
      markup, shapes, lines, ink and stamps, each with its appearance; forms and annotations flattened into the page.
      pypdf reads every annotation of the Annotations sample and poppler draws each one, its flattened copy renders
      like the original, and veraPDF passes its PDF/A-2b copy.

## Stage 9: XSL-FO for general stylesheets

- [x] **Phase 22: XSL-FO lists, links, markers, footnotes and row spans.** What general stylesheets use and
      those of Phases 16 and 18 don't: lists with `label-end()` and `body-start()`, and the indents they rest on; links and bookmarks;
      running headers from markers; footnotes; cells spanning rows and table footers. Each compared with Antenna House
      on synthetic documents, within 0.05pt a word, and a report using all of them within 0.25pt; the 27 documents
      of Phase 16 compare as before.

## Stage 10: Redaction

- [x] **Phase 23: Redaction.** Marking text and areas for redaction, and applying the marks so what they cover leaves
      the file: glyphs (the rest of each line where it was), the parts of paths, image pixels, what forms draw,
      annotations and form fields there, and what the structure tree says of it; cleaning metadata, attachments,
      scripts and bookmark titles; saving whole; and a search of what stays for the removed text. Built on a research
      note of how pdfSweep and MuPDF do it and how redactions have failed. CI checks the Redaction sample: pypdf,
      poppler and MuPDF extract none of what was redacted, the decompressed file doesn't hold it, and the areas render
      dark.

- [x] **Phase 26: JPEG images in redaction.** A JPEG decoder (sequential and progressive) to DCT coefficients and
      samples, and a writer from coefficients; a JPEG image partly in a redacted area loses, whole, the 8×8 blocks the
      area reaches and keeps every other block bit for bit, written anew without the original's markers. Built on a
      research note of how JPEG redactions leaked: two images differing only in the areas come out as the same file,
      every JPEG of the pdf.js corpus decodes within three levels of libjpeg and is written again with the same
      coefficients, and CI checks the Redaction sample's photo.

- [x] **Phase 27: CCITT fax images in redaction.** A CCITT fax decoder (T.4 one- and two-dimensional, T.6) with
      every /DecodeParms entry, and a Group 4 encoder that codes as libtiff does; a scan, fax or stencil partly in a
      redacted area loses just the pixels the area reaches and is coded again as Group 4 from its samples alone. Built
      on a research note of how viewers read CCITT data: images they show differently are removed whole, the 13 CCITT
      images of the pdf.js corpus decode as libtiff decodes them, and CI checks the Redaction sample's scanned page.

- [x] **Phase 28: JBIG2 images in redaction.** A JBIG2 decoder (every segment type PDF may hold: generic, refinement,
      text and halftone regions, symbol and pattern dictionaries, arithmetic and Huffman coding); a JBIG2 scan partly in
      a redacted area loses just the pixels the area reaches and is written as CCITT Group 4, and every other image
      that shares its symbol dictionary is coded anew without it, so the shapes of what was redacted go. Built on a
      research note of how pdfium and jbig2dec differ: JBIG2 they show differently is removed whole, all 103 JBIG2
      images of the pdf.js corpus decode as pdfium decodes them, and CI checks the Redaction sample's statement.

- [x] **Phase 30: JPEG 2000 images in redaction.** A JPEG 2000 decoder (ITU-T T.800: JP2 files and codestreams,
      tiles, every progression order, precincts, layers, every code-block style, the 5-3 and 9-7 wavelets, component
      transforms, regions of interest) that decodes as OpenJPEG does, sample for sample; a JPEG 2000 image partly in a
      redacted area loses the pixels the area reaches and is written with Flate, nothing of its codestream or boxes
      kept; a lossily coded one also loses the 8 pixels around each area, where its coding left traces of what was
      there, or goes whole if asked. Built on a research note of how the OpenJPEG-based viewers differ: what they draw
      differently is removed whole. CI checks the Redaction sample's library card.

## Stage 11: HTML

- [x] **Phase 24: HTML to PDF for print templates.** HTML and CSS written for paper (invoices, reports, letters) to
      PDF in one call, as WeasyPrint lays them out (ADR 0005): an HTML parser to the WHATWG standard; CSS syntax,
      selectors, cascade and computed values; styled boxes as formatting objects (blocks, inline text, lists, tables,
      images and SVG, links, generated content); CSS line boxes and margins at breaks, separate table borders and
      automatic table layout, inline-blocks and images within lines in the formatter; paged media with margin boxes,
      running headers and bookmarks; `position: fixed`; `@font-face` and font matching. `tools/html-compare` measures
      it against WeasyPrint 70.0: eight documents, an invoice and a report among them, within 0.2% of its pixels but
      one whose generic monospace font differs. CI checks the Html sample's text, bookmarks and link.

- [x] **Phase 29: Margin boxes sized from their content.** Page headers and footers as wide as what they hold on
      each page, as CSS Paged Media 3 sizes margin boxes and WeasyPrint lays them out: the formatter sizes each row
      from what its boxes show on that page (page numbers, named strings, running elements), the middle box centred;
      the side boxes share their height as WeasyPrint shares it; `width` and `height` on margin boxes. A margin-box
      document in `tools/html-compare` is within 0.045% of WeasyPrint's pixels.

## Stage 12: Typography

- [x] **Phase 25: Kerning from GPOS.** Text kerned by the pair adjustments of the font's GPOS table, as HarfBuzz kerns
      it, without the HarfBuzz package: glyph pairs and classes, extension lookups, lookup flags, right-to-left pairs,
      and the `kern` table where GPOS has no kern feature; in measuring, text blocks, rich text, XSL-FO
      (`axf:kerning-mode`) and HTML (`font-kerning`, `font-feature-settings`). Every pair of letters, digits and
      punctuation in six fonts in the repository and eleven installed ones kerns as HarfBuzz kerns it; Antenna House kerns
      the same; the HTML comparison's median word is where WeasyPrint puts it, to 0.01pt.

## Stage 13: 1.0

- [x] **Release 1.0.** Version 1.0.0 of the four packages (PdfOmnibus, PdfOmnibus.Shaping.HarfBuzz,
      PdfOmnibus.Fo, PdfOmnibus.Html), tagged v1.0.0 on 2026-12-05: everything since 0.1.0, and from here on a
      public API that changes incompatibly only in a major version. The tag pipeline publishes them to a private
      registry and installs the published package into a new project.
- [ ] **Release 2.0.** The first public release, on nuget.org, under the name PdfOmnibus
      ([ADR 0003](docs/adr/0003-one-name-pdfomnibus.md)).
