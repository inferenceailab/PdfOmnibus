# PDF redaction: what it must remove, how others do it, how it fails

**As of 2026-12-02.** Every claim links to a primary source: the standard, a tool's source code or documentation, a paper, or a forensic report.
Claims I worked out from code but that no source states are marked **(inference)**. Behaviours checked with a small program are marked **(tested)**: PyMuPDF 2.2 with MuPDF 1.28.6 on Windows (section 10). Points I could not confirm are listed in section 9.

Purpose: how redaction is done and how it fails, before building it: marking, applying the marks to page content, and what lies beyond the page content.

Licences: pdfSweep, MuPDF and PyMuPDF are all AGPL or commercial ([pdfSweep LICENSE][sw-license], [MuPDF license][mu-license], [PyMuPDF README][pm-readme]). This note describes their behaviour; PdfOmnibus should not port their code.

---

## Top findings

1. **The standard defines the goal, not the method.**
   - ISO 32000-1 says an application "shall remove all traces of the specified content", and that image data in the area "shall be destroyed; clipping or image masks shall not be used" ([ISO 32000-1][iso32000-1] §12.5.6.23).
   - Which glyphs count as covered, what happens to the rest of the line, shared resources, metadata and the file structure are left to the application (section 1.4).
2. **Both open implementations remove text glyph by glyph and keep the remaining glyphs exactly where they were.**
   - The removed glyphs become one number in a TJ array, equal to their width (sections 2.2 and 3.2).
   - That number, and the overlay box drawn over it, are what Bland et al. used to recover redacted names in hundreds of real documents ([PETS 2023][bland]).
   - Neither tool defends against it (section 5.2).
3. **They differ on vector graphics.**
   - pdfSweep cuts paths geometrically and keeps what lies outside the area (section 2.3).
   - MuPDF removes whole subpaths. With PyMuPDF's default, a path that crosses the area survives whole, including the part inside, and a shading painted with `sh` is not touched **(tested)** (section 3.3).
4. **Most real leaks were not in the page content.**
   - Leaks came from black boxes drawn over text that was still there, bookmarks, metadata left in unreferenced objects, and earlier revisions appended to the file (section 5).
5. **PdfOmnibus's own save is the first risk.**
   - `Save` keeps every object of an opened file unless `RemoveUnusedObjects` is set, and `SaveIncremental` appends to the original bytes ([PdfDocument.cs][pl-doc] L925–929, L995–1009).
   - MuPDF's default save also keeps the replaced content stream, with the redacted text in it, and an incremental save after redaction succeeds **(tested)**.
   - After applying redactions, PdfOmnibus must write a full, compact file.
6. **Recommendation (section 8).**
   - Remove what the areas cover: text, paths, shadings, image pixels, annotations and form fields.
   - Write a compact full rewrite.
   - Report, rather than silently keep, what the file still holds elsewhere: metadata, outlines, attachments, fonts, revisions.

---

## 1. The standard: ISO 32000-1 §12.5.6.23

### 1.1 The process

- **Two steps.** The standard describes "Content identification" (the user places redaction annotations and "can see, move and redefine" them) and "Content removal" (the viewer applies them) ([ISO 32000-1][iso32000-1] §12.5.6.23, p. 412).
- **What applying does.** "the content in the area specified by the redact annotations is removed. In the removed content's place, some marking appears to indicate the area has been redacted. Also, the redact annotations are removed from the PDF document" (p. 413).
- **Who does it.** The removal phase "is application-specific and requires the conforming reader to remove all content identified by the redaction annotation, as well as the annotation itself" (p. 413).

### 1.2 Keys (Table 192)

| Key | Type | Meaning (quoted or close paraphrase) |
|---|---|---|
| `Subtype` | name | `Redact` (required). |
| `QuadPoints` | array | 8 × n numbers: quadrilaterals in default user space "as described in Table 175 for text markup annotations"; if absent, `Rect` is the area. |
| `IC` | array | Three DeviceRGB numbers: "the interior colour with which to fill the redacted region after the affected content has been removed". Absent: "the interior of the redaction region is left transparent". Ignored when `RO` is present. |
| `RO` | stream | A form XObject: the overlay appearance, drawn "such that its origin lines up with the lower-left corner of the annotation rectangle". It "is not necessarily related to other annotation appearances". It "takes precedence over the IC, OverlayText, DA, and Q entries". |
| `OverlayText` | text string | Text drawn over the redacted region after removal. Ignored when `RO` is present. |
| `Repeat` | boolean | Repeat `OverlayText` "to fill the redacted region". Default false. |
| `DA` | byte string | "Required if OverlayText is present": the appearance string for the overlay text (12.7.3.3, Variable Text). |
| `Q` | integer | Justification of the overlay text: 0 left (default), 1 centred, 2 right. |

Source: [ISO 32000-1][iso32000-1] Table 192, pp. 413–414.

- **A stale cross-reference.** Table 192 points to "Table 175" for QuadPoints, but Table 175 is the line annotation table; the text markup table is Table 179 ([ISO 32000-1][iso32000-1] pp. 398, 403).
- **QuadPoints order, per the standard.** For text markup, "x1 y1 x2 y2 x3 y3 x4 y4 specifying the quadrilateral's four vertices in counterclockwise order" (Table 179).

**PDF 2.0.** I did not have the text of ISO 32000-2. The PDF Association's Arlington model and issue tracker give these facts:
- The redaction keys are the same set, all "since 1.7" ([Arlington AnnotRedact.tsv][arl-redact]).
- In PDF 2.0, `AP` is required when `Rect` has a non-zero width or height ([Arlington AnnotRedact.tsv][arl-redact]). PdfOmnibus's marks need an appearance stream.
- The model links `IC` to the generic annotation colour array of 0, 1, 3 or 4 numbers, not only to RGB ([Arlington AnnotRedact.tsv][arl-redact], [ArrayOf_4NumbersColorAnnotation.tsv][arl-color]).
- In ISO 32000-2:2020 the redaction table is Table 195, and its `DA` is typed "byte string" while other `DA` entries are strings ([pdf-issues #318][pdfi-318]).

### 1.3 What "apply" must achieve (the normative sentences)

- "Conforming readers that support redaction annotations shall provide a mechanism for applying content removal, and they shall remove all traces of the specified content" ([ISO 32000-1][iso32000-1] p. 413).
- "If a portion of an image is contained in a redaction region, that portion of the image data shall be destroyed; clipping or image masks shall not be used to hide that data" (p. 413).
- Such readers "shall also be diligent in their consideration of all content that can exist in a PDF document, including XML Forms Architecture (XFA) content and Extensible Metadata Platform (XMP) content" (p. 413).
- The overlay is a "should": the form XObject "should be drawn", the text "should be drawn" (Table 192).

### 1.4 What the standard leaves to the application

- **What "covered" means.** No rule says whether a glyph, path or pixel partly inside the area is removed (inference from the text of §12.5.6.23).
- **The rest of the line.** Nothing says whether remaining glyphs keep their positions. That choice decides the glyph-position leak of section 5.2.
- **Shared content.** Nothing covers a form XObject or image used on other pages.
- **The rest of the file.** Beyond the XFA and XMP sentence, nothing names annotations, form fields, bookmarks, structure tree text, attachments, fonts or earlier revisions.
- **Saving.** Nothing requires a full rewrite. Incremental updates keep "original contents intact" by definition ([ISO 32000-1][iso32000-1] §7.5.6).

### 1.5 Reading redaction annotations made by other tools

- **QuadPoints order differs from the standard.**
  - Acrobat and others write the points top-left, top-right, bottom-left, bottom-right, not counterclockwise ([pdf-issues #68][pdfi-68], [#743][pdfi-743]).
  - A redaction annotation is one of the examples where viewers draw the quadrilateral differently ([#743][pdfi-743], comment of 2026-09-16).
  - Safe reading: take the bounding box of all four points of each quadrilateral, whatever their order. MuPDF does this (`fz_rect_from_quad`, [pdf-clean.c][mu-clean] L590–610).
  - pdfSweep instead reads points 2 and 3 and assumes the "Z" order ([PdfCleanUpTool.java][sw-tool] L311–326). A quadrilateral in the standard's counterclockwise order would give it a rectangle of zero width **(inference)**.
- **Empty QuadPoints.**
  - Acrobat writes `/QuadPoints []` for an area redaction, with the area in `Rect` ([pdf-issues #761][pdfi-761]).
  - Treat an empty array, or one whose length isn't a multiple of 8, as absent. MuPDF (`n > 0`) and pdfSweep (`!quadPoints.isEmpty()`) do the first ([pdf-clean.c][mu-clean] L590–610; [PdfCleanUpTool.java][sw-tool] L284–289).
- **Acrobat's RO.**
  - In the same sample, `/RO` is the same stream as the appearance's `/R` and `/D` entries, `IC` is `[0 0 0]`, and `OverlayText` is empty ([pdf-issues #761][pdfi-761]).
  - That sample also has an `/OC` entry that is a colour array, not an optional-content dictionary. A reader must tolerate it ([pdf-issues #761][pdfi-761]).

---

## 2. iText pdfSweep

Read at [itext-pdfsweep-java][sw-repo] `develop` commit `9cea41ec` (version 5.0.9-SNAPSHOT, on iText 9.9.0-SNAPSHOT); the last release is 5.0.8 (2026-10-01).
- The .NET version ([itext-pdfsweep-dotnet][sw-net]) is generated from the Java code; a comment notes code written so it "autoport[s] correctly in .Net" ([PdfCleanUpProcessor.java][sw-proc] L131).
- Line numbers below refer to that commit.

### 2.1 Input, overlay and annotations it reads

- **Stamping mode only.** The document must have both a reader and a writer, or it throws ([PdfCleanUpTool.java][sw-tool] L117–119).
- **Append mode isn't refused.** Nothing in the code checks iText's append mode, which keeps the original bytes **(inference: no reference to append mode in `src/main`)**.
- **Areas from annotations.** Each redaction annotation gives its QuadPoints as rectangles, or its `Rect` ([PdfCleanUpTool.java][sw-tool] L281–304).
- **IC.** `IC` becomes a fill colour, drawn as a rectangle over each area after the content is cleaned; there is no fill when `RO` is present ([PdfCleanUpTool.java][sw-tool] L294–299, L218–255).
- **Overlay rectangles are rounded** down to half points, "to avoid the float calculation precision differences in Java and .Net" ([PdfCleanUpTool.java][sw-tool] L237–243). The overlay can be up to half a point smaller than the cleaned area **(inference)**.
- **RO** is drawn at the lower-left corner of `Rect`, clipped to the areas ([PdfCleanUpTool.java][sw-tool] L360–380).
- **OverlayText.**
  - It is laid out in the `Rect` with the font named in `DA`, taken from the AcroForm's `/DR`, or a default font ([PdfCleanUpTool.java][sw-tool] L382–449).
  - A missing `DA` throws "DefaultAppearance is required but not found" (L386–389).
  - `Repeat` and `Q` are honoured (L408–443).
- **Removal of the marks.** The redaction annotations and their popups are removed ([PdfCleanUpTool.java][sw-tool] L334–358).

### 2.2 Text

- **Glyph by glyph.**
  - Each text-showing operator (`TJ`, `Tj`, `'`, `"`) is split into character render infos ([PdfCleanUpProcessor.java][sw-proc] L99–100, L565–625; [PdfCleanUpFilter.java][sw-filter] L226–247).
  - A glyph that is removed is replaced by a number equal to its width in the TJ array (L240–242). Glyphs that are kept stay as strings.
- **Consecutive numbers are summed.**
  - iText's `PdfTextArray` adds a number to the previous one ([PdfTextArray.java][it-textarray] L81–102).
  - The gap is therefore a single number equal to the removed glyphs' widths plus any adjustments between them **(inference from the two files)**.
  - The width used includes character and word spacing ([TextRenderInfo.java][it-tri] L397–400, L409–410).
- **A whole string removed.** Its width is carried into the next positioning operator, so later text stays in place ([TextPositioning.java][sw-textpos] L117–125).
- **Which glyphs count as covered.**
  - The glyph's box runs from the font's ascent line to its descent line over the advance width ([PdfCleanUpFilter.java][sw-filter] L805–814).
  - Any intersection with an area that isn't degenerate removes the glyph; rotated text is tested as a polygon (L427–441, L201–218).
- **Partly covered glyphs.**
  - These are removed whole by default.
  - `CleanUpProperties.setOverlapRatio` (0 to 1] instead requires that fraction of the glyph box to be covered ([CleanUpProperties.java][sw-props] L112; [PdfCleanUpFilter.java][sw-filter] L209–217).
- **Render modes.** All text is tested, whatever its render mode, so invisible (mode 3) OCR text is removed too **(inference: the filter never reads the render mode)**.
- **Bland et al.'s measurement.** pdfSweep 7.1.6 "removes [the glyph shifts of a word], and applies their sum to the last glyph in the word before the redaction". This keeps "the exact width of redacted text" ([PETS 2023][bland] §3, Table 2).

### 2.3 Paths and clipping paths

- **Fill paths** are cut geometrically.
  - Clipper computes the path minus the areas, using the path's fill rule ([PdfCleanUpFilter.java][sw-filter] L308–352).
  - A path that doesn't intersect any area is written unchanged (L343–346).
- **Strokes** become filled outlines before cutting.
  - The outline accounts for line width, joins, caps, miter limit and dash pattern; it is then cut like a fill ([PdfCleanUpFilter.java][sw-filter] L383–420; [PdfCleanUpProcessor.java][sw-proc] L964–979).
  - A stroked line partly in an area becomes a filled shape in the stroke colour (L1049–1055).
- **Clipping paths.**
  - These are cut the same way.
  - A clipping path that an area covers completely is replaced by a degenerate one (`0 0 m W n`), because without a clip "the invisible content would become visible" ([PdfCleanUpProcessor.java][sw-proc] L981–1011).
- **Shadings painted with `sh`** are written unchanged, without testing the areas ([PdfCleanUpProcessor.java][sw-proc] L557–559) **(inference: untested)**.

### 2.4 Images (XObjects)

- **Region.** The area is mapped into the image's unit square, and its bounding box is cleaned ([PdfCleanUpFilter.java][sw-filter] L360–381).
- **Fully covered images.** An image the area covers completely is not drawn (L372–374).
- **Edge pixels.**
  - Pixel bounds are rounded inward (`ceil` on the left and bottom, `floor` on the right and top) ([CleanUpHelperUtil.java][sw-help] L46–59).
  - A pixel only partly inside the area keeps its value **(inference)**.
- **Direct cleaning** of the samples is used only when two things hold:
  - the image has no colour space or is DeviceGray;
  - its filters are not JBIG2Decode, DCTDecode or JPXDecode.

  The covered samples are set to 0 ([PdfCleanUpFilter.java][sw-filter] L96–97, L108–114, L568–620).
- **Other images.**
  - These are decoded with Apache Commons Imaging or ImageIO, painted white, and re-encoded in their original format ([CleanUpImageUtil.java][sw-img] L53, L65–102, L124–142).
  - JPEG is written at quality 1.0 (L149–167).
- **Masks.**
  - `SMask` and `Mask` images are cleaned with the same areas ([PdfCleanUpProcessor.java][sw-proc] L839–856, L868–884).
  - A mask encoded with JBIG2, DCT or JPX is logged: "Partial clean up of transparent images with mask encoded with one of the following filters is not supported … Image will become non-transparent" ([CleanUpLogMessageConstant.java][sw-log] L39–41).
- **Shared images.**
  - The original image XObject is not modified: a cleaned copy is made, and cached per image and set of areas ([PdfCleanUpFilter.java][sw-filter] L453–461; [PdfCleanUpProcessor.java][sw-proc] L806–866).
  - Another page that draws the same image keeps the original.
- **Inline images** are filtered the same way and always written back as a new inline image ([PdfCleanUpProcessor.java][sw-proc] L890–920).

### 2.5 Form XObjects

- **Every form XObject drawn on the page is replaced by a cleaned copy** with its own resources; the original stays for other pages ([PdfCleanUpProcessor.java][sw-proc] L486–515).
- **Patterns and soft masks.** The content of tiling patterns and of soft-mask groups is not processed (inference: `PdfCanvasProcessor` does not descend into them). Paths painted with a pattern are still cut (section 2.3).

### 2.6 Annotations and form fields

- **Any annotation whose `Rect` overlaps an area is removed**, with its popup; this is on by default (`setProcessAnnotations`) ([CleanUpProperties.java][sw-props] L42, L78; [PdfCleanUpProcessor.java][sw-proc] L220–245).
- **QuadPoints for some types.** Links and text markup are tested by their QuadPoints, when valid (L391–407). A line's own coordinates are also tested (L408–416).
- **Partial overlap removes.** Planned finer handling is a list of open tickets (L373–374, L444–448).
- **Watermark annotations** are logged as "not supported" (L377–381).
- **Form fields.**
  - Removing a widget takes it out of the page's `/Annots` only ([PdfPage.java][it-page] L974–1000).
  - The field, with its value, stays in the AcroForm **(inference)**.

### 2.7 Tagged content

- **Marked content.** `ActualText` and `Alt` of marked content whose content was cleaned are replaced with "Redacted content" ([PdfCleanUpProcessor.java][sw-proc] L125, L627–643).
- **Structure elements.** The same is done for the structure element and all its ancestors up to the root (L645–677).
- **Removed content items.** A marked-content sequence left empty has its content item removed from the structure tree, and empty parents with it (L1064–1081).

### 2.8 What pdfSweep does not do

- It does not touch metadata, outlines, attachments, JavaScript, thumbnails or fonts. The only document-level object it reads is the AcroForm, for the `DA` font ([PdfCleanUpTool.java][sw-tool] L393–397, L492–498; inference from a search of `src/main`).
- It warns rather than fails on a noninvertible matrix: "Some content may be placed not as expected" ([CleanUpLogMessageConstant.java][sw-log] L34–36).
- **Unused objects.**
  - In stamping mode without append mode, iText frees objects that are not flushed by the time the document closes.
  - Unreachable objects are therefore not written, unless `setFlushUnusedObjects(true)` ([PdfDocument.java][it-pdfdoc] L1094–1107, L1562–1581) **(reading of `close()`, untested)**.

---

## 3. MuPDF and PyMuPDF

Read at [MuPDF][mu-repo] `master` commit `ab8c1a1b` (2026-12-02) and [PyMuPDF][pm-repo] `main` commit `8000aaba`. Tests used PyMuPDF 2.2 with MuPDF 1.28.6.

### 3.1 Entry points and options

- **C.** `pdf_redact_page(ctx, doc, page, opts)` applies all redaction annotations of a page. `pdf_apply_redaction` applies one ([page.h][mu-page-h] L295–303; [pdf-clean.c][mu-clean] L1163–1231).
- **Python.** `Page.apply_redactions(images=2, graphics=1, text=0)` calls it with `black_boxes = 0` and then draws the overlay itself ([PyMuPDF \_\_init\_\_.py][pm-init] L11320–11429, L10542–10550).

| Option | Values (C enum = PyMuPDF int) | C default (`opts` NULL) | PyMuPDF default |
|---|---|---|---|
| Text | `REMOVE`=0, `NONE`=1 ("INSECURE"), `REMOVE_INVISIBLE`=2 (only text invisible by render mode or alpha, "will NOT remove … white-on-white") | `REMOVE` | 0 (`REMOVE`) |
| Images | `NONE`=0, `REMOVE`=1 (drop any image touching), `PIXELS`=2 (blank the covered pixels), `REMOVE_UNLESS_INVISIBLE`=3 ("can effectively 'leak' invisible information") | `PIXELS` | 2 |
| Line art | `NONE`=0, `REMOVE_IF_COVERED`=1, `REMOVE_IF_TOUCHED`=2 | `NONE` | 1 |
| Black boxes | 0 or 1 | 0 | always 0 |

Sources: [page.h][mu-page-h] L246–301; [pdf-clean.c][mu-clean] L1120–1160.

- **The documentation contradicts the code.**
  - PyMuPDF's `Page.apply_redactions` docs say graphics=1 "removes any overlapping vector graphics" and graphics=2 "removes graphics fully contained" ([page.rst][pm-page-rst] L344).
  - The code and the docstring do the opposite ([pdf-clean.c][mu-clean] L1107–1112; [\_\_init\_\_.py][pm-init] L11336–11338).
  - So does the program **(tested, section 3.3)**.

### 3.2 Text

- **Glyph by glyph.**
  - The content filter decodes each character and asks the text filter whether to remove it ([pdf-op-filter.c][mu-filter] L740–807, L966–1018).
  - A removed character ends a segment. The next segment is written after a TJ number equal to the displacement between where the last sent glyph ended and where the next one starts ([pdf-op-filter.c][mu-filter] L1082–1113).
  - Remaining glyphs therefore keep their positions, and the gap holds the removed width.
- **A recent fix.**
  - Until commit [`ab8c1a1`][mu-5201] (2026-12-02, "Fix for PyMuPDF issue 5201 - text redaction moves text"), the displacement was computed from the wrong starting point.
  - In MuPDF 1.28.6, the text after a redacted word moves left by the width of the first removed glyph **(tested)**:
    - redacting "Johnson" in 12 pt Helvetica wrote `[(Patient: )-3279.9989( Smithfield, born 1970.)]TJ`, against a width of 3780;
    - "Smithfield" moved from x = 164.724 to 158.724, which is 6 pt, the width of "J".
  - Either way the gap is a function of the redacted glyphs' widths.
- **Which glyphs count as covered.**
  - The box runs over the advance width, from the font's descender to its ascender ([pdf-op-filter.c][mu-filter] L777–790).
  - It is shrunk by 10% of its width and height on each side; any valid intersection with an area then removes the glyph ([pdf-clean.c][mu-clean] L558–612).
  - A glyph whose outer tenth only touches the area is kept **(inference)**.
  - PyMuPDF's docs say "removes all characters whose boundary box overlaps any redaction rectangle", which leaves out the 10% margin ([page.rst][pm-page-rst] L346).
- **Render modes.** Text is removed whatever its render mode under `REMOVE` ([pdf-clean.c][mu-clean] L1141–1144).
- **Clipping text.** When all glyphs of a clipping text object (render modes 4–7) are removed, the filter sets the clip to empty itself, so content that was clipped away doesn't appear ([pdf-op-filter.c][mu-filter] L2143–2152).

### 3.3 Paths and shadings

- **Whole subpaths.**
  - A path is split at each `m` and `re` into subpaths ([pdf-op-filter.c][mu-filter] L1703–1765).
  - Each subpath's bounds, with stroke width, are given to the culler; `REMOVE_IF_COVERED` drops it only if an area contains it, `REMOVE_IF_TOUCHED` if it touches one ([pdf-op-filter.c][mu-filter] L1663–1700; [pdf-clean.c][mu-clean] L1097–1117).
  - Nothing is cut **(tested)**:
    - with graphics=1, a 2 pt line crossing the area stayed whole, including its middle inside the area;
    - with graphics=2, it was removed whole, including its ends outside the area;
    - a filled square inside the area was removed in both cases.
- **Stroke margin.** The PyMuPDF docs warn that a stroked path's box grows by half the line width, or `miter * width / 2` with a miter limit ([page.rst][pm-page-rst] L344).
- **A clipping path removed completely** sets the clip to empty, so what it clipped isn't revealed ([pdf-op-filter.c][mu-filter] L1879–1884).
- **Shadings.**
  - The redaction culler answers only for paths, so a shading painted with `sh` is never removed ([pdf-clean.c][mu-clean] L1097–1117; [pdf-op-filter.c][mu-filter] L2721–2744).
  - **(tested):** an axial shading clipped to a box overlapping the area rendered the same pixel colour inside the area before and after applying, with graphics=1 and 2.

### 3.4 Images and inline images

- **PIXELS.**
  - The image is decoded and the pixels in the area's bounding box, in image space, are set to white: 255, or 0 for subtractive colour spaces ([pdf-clean.c][mu-clean] L642–759).
  - A new image replaces the old one for this draw ([pdf-clean.c][mu-clean] L859–972). **(tested):** the covered pixels rendered (255, 255, 255).
- **Rounding.** Bounds are rounded outward, so partly covered pixels are cleared ([geometry.c][mu-geom] L426–441).
- **Masks.**
  - A soft mask is cleared in the same region, made opaque (`0xff`) ([pdf-clean.c][mu-clean] L743–756).
  - A 1 × 1 image with a mask has only its mask changed (L710–715).
- **Fully covered** images are dropped (L876–902).
- **The original image object is kept.**
  - "other pages may still show the original", and the new image "currently is **stored uncompressed**" ([page.rst][pm-page-rst] L357–359).
- **Inline images** go through the same filter ([pdf-op-filter.c][mu-filter] L2674–2716).

### 3.5 Form XObjects, patterns, soft masks, Type 3 fonts

- **Form XObjects.**
  - These are redacted "with instancing": each use gets a filtered copy as a new object, and the original stays for other uses ([pdf-clean.c][mu-clean] L1131, L363–414).
  - Two comments in that code ask what happens to `StructParents` of a copied XObject ([pdf-clean.c][mu-clean] L377–378).
- **Not redacted.** Patterns, soft masks and the glyph procedures of Type 3 fonts: `recurse = 0; /* don't redact patterns, softmasks, and type3 fonts */` ([pdf-clean.c][mu-clean] L1130).
  - Text shown with a Type 3 font is still tested glyph by glyph like any other font (inference from section 3.2).
- **Page content.** It is always written to a new stream object, "if the contents is an array of streams, is entirely missing or if the contents are shared between pages" ([pdf-clean.c][mu-clean] L436–443).

### 3.6 Annotations and form fields

- **Links** whose `Rect` touches an area are deleted ([pdf-clean.c][mu-clean] L1050–1074).
- **FreeText annotations** that touch an area are deleted ([pdf-clean.c][mu-clean] L1077–1095).
- **Everything else stays**, widgets included: "Other annotations are unaffected" ([page.rst][pm-page-rst] L351).

### 3.7 Tagged content

- **Per-character editing.**
  - For each character processed inside marked content, the code steps through the structure element's `Alt` and `ActualText` strings and deletes the matching characters of removed text ([pdf-op-filter.c][mu-filter] L826–931).
  - When the strings don't match the content, it deletes `Alt` or `ActualText` whole (L913–928).
  - `E` (expansion) and `T` (title) are deleted when any character is removed (L889–895).
- **A recent bug.** Until 2026-11-06 the edited `ActualText` was written to `/Alt`, so redacted `ActualText` "was never removed" ([commit ab37474][mu-709973]).

### 3.8 Overlay

- **MuPDF's black boxes.** These are an opaque black fill (`0 g`) of each quadrilateral, or the `RO` stream run directly into the page content; `IC`, `OverlayText`, `DA` and `Q` are ignored ([pdf-clean.c][mu-clean] L506–555).
- **PyMuPDF's overlay.**
  - PyMuPDF ignores `RO` with the warning "Ignoring redaction key '/RO'" ([\_\_init\_\_.py][pm-init] L649–653).
  - It fills the annotation's `Rect`, not its quadrilaterals, with the fill colour, and writes `OverlayText` once with `Q` alignment (L11399–11428).
  - The text uses the font and size from `DA`, limited to Base-14 and CJK fonts ([page.rst][pm-page-rst] L312). `Repeat` is not read (L642–679).

### 3.9 Saving

- **Incremental saves.** After a redaction, `pdf_can_be_saved_incrementally` returns false ([pdf-write.c][mu-write] L2195–2202).
  - Nothing in `source/` calls it; PyMuPDF only exposes it as `can_save_incrementally` ([PyMuPDF \_\_init\_\_.py][pm-init] L4315–4320), and `save` doesn't check it (L6756–6764).
  - **(tested):** after redacting "Johnson", `can_save_incrementally()` returned 0, yet `saveIncr()` succeeded. The file then had two `%%EOF` markers, and its first revision still held the content stream with the name.
- **Unused objects stay by default.**
  - Without garbage collection every object in the cross-reference table is written ([pdf-write.c][mu-write] L2786–2798).
  - PyMuPDF's `save` defaults to `garbage=0` ([\_\_init\_\_.py][pm-init] L6720).
  - **(tested):** after redacting "Johnson", a save with `garbage=0` still held the old content stream with the name in it (11 objects); `garbage=3` dropped it (6 objects).
  - The docs say text is removed "assuming `Document.save` with a suitable garbage option" ([page.rst][pm-page-rst] L351). The FAQ example saves without one ([faq/index.rst][pm-faq] L874–884).
- **PyMuPDF's `Document.scrub`** is the separate clean-up ([document.rst][pm-doc-rst] L1622–1640; [\_\_init\_\_.py][pm-init] L6843–6987).
  - It removes metadata and XMP, links, embedded files, attachment contents, JavaScript, thumbnails and annotation replies.
  - It resets form fields.
  - It adds redactions over hidden text: text in "GlyphLessFont", with alpha 0, or neither filled nor stroked (L6860–6908).

### 3.10 What MuPDF's apply does not do

- **Inside other content.** It does not redact inside patterns, soft masks or Type 3 glyphs (section 3.5).
- **Shadings.** It does not remove `sh` shadings (section 3.3).
- **Annotations.** It does not remove annotations other than links and FreeText (section 3.6).
- **The rest of the file.** It does not touch metadata, outlines, attachments, fonts or the structure of the file; that is left to `scrub` and `save(garbage=…)`.

---

## 4. Adobe Acrobat (what is documented)

- **Help pages.** Adobe's help pages on redaction returned HTTP 403 to my tools (section 9). The points below come from Adobe's JavaScript reference and from NSA guidance written for Acrobat.
- **JavaScript.**
  - `Doc.applyRedactions` "Applies redaction marks to the document, removing all underlying content, and optionally removing the marks themselves" ([Acrobat JS API][acro-js], `applyRedactions`).
  - Its options are `aMarks`, `bKeepMarks` (default false), `bShowConfirmation` and `cProgText`.
- **Two steps, saved separately.** Acrobat X asks "You are about to permanently remove all content that has been marked for redaction. Once the document is saved, this operation cannot be undone" ([NSA, Acrobat X][nsa-acrox] §4.2).
- **Sanitize Document.** In Acrobat X this "removes metadata, embedded content and attached files, scripts, hidden layers, embedded search indexes, bookmarks, stored form data, review and comment data, hidden data from previous document saves, obscured text and images, comments hidden within the body of the PDF file, unreferenced data, links, actions and JavaScripts, and overlapping objects" ([NSA, Acrobat X][nsa-acrox] §2).
  - The NSA recommends Sanitize Document after applying redactions over "Remove Hidden Information", which lets users keep items (§4.5).
- **Adobe's server-side redaction.** AEM Forms has two options:
  - "Redact XObject references" ("Redacts all references of the same XObject");
  - "Redact whole image for unsupported filter".

  It removes "only displayable contents" ([AEM Forms, Redact PDF][aem-redact]).
- **Measured leaks.** Bland et al. measured Acrobat 21.5: the default flow leaks the "Raster Width", and the "postpone save" flow leaks "Width and Shifts" ([PETS 2023][bland] Table 2).
  - "After discussion with Adobe, they claimed they do not use a raster approach. We found empirically this was not the case" (Table 2 caption).

---

## 5. How redactions have failed

### 5.1 Covering instead of removing

- **The most common mistake.** The NSA guide of 2005 names it: "The most common mistake is covering text with black." The same holds for images covered with "separate graphics such as black rectangles" ([NSA 2005][nsa-2005] p. 2).
  - Its rule is "Deletion not Redaction": the information "must be removed from the document through deletion" (p. 4).
- **In US court records.**
  - Bland et al. found "over 6,000 vulnerable nonexcising redactions of names" in US court documents ([PETS 2023][bland] §1).
  - Of 11 redaction tools they tested, two (PDFzorro, PDFescape Online) left the text under the box; these received CVE-2022-30350 and CVE-2022-30351 (§3, §7.3).
- **Documented cases** (as cited by [Bland et al.][bland] §8):
  - a US military report of 2005 on an incident in Iraq, whose classified sections could be copied and pasted ([BBC][bbc-calipari]; also [Adhatarao and Lauradoux][adhatarao] §1);
  - Paul Manafort's lawyers' filing of January 2019 ([The Atlantic][atlantic-manafort]).
- **The Epstein files.**
  - The PDF Association found the December 2025 Epstein data sets 01–07 correctly redacted: "black box" redactions "correctly applied directly into the image pixel data" ([PDF Association][pdfa-epstein]).
  - Other DoJ PDFs released earlier "do contain incorrect and ineffective redactions, with black boxes that simply obscure text" ([PDF Association][pdfa-epstein], 26 December 2025 update).
- **A detector exists.**
  - The Free Law Project's x-ray (BSD-2-Clause) looks for "a black rectangle or a black highlight on top of black text" and reports the text under it ([x-ray README][xray]).

### 5.2 Glyph positions (Bland, Iyer and Levchenko, PoPETs 2023)

The paper is "Story Beyond the Eye: Glyph Positions Break PDF Text Redaction" ([PDF][bland], [DOI][bland-doi]).

**How the leak works.**
- **Positions are exact.** PDF places each glyph after the previous one's advance width plus any TJ adjustment, in thousandths of the font size. At 12 pt one unit is 1/6,000 inch (§2).
- **Tools keep the gap.** "most PDF redaction tools replace text selected for redaction with a single large shift of the same width as the redacted text" (§2).
  - The precise width rules out candidates.
  - "Any non-redacted glyph shifts conditioned on redacted glyphs can be used to eliminate potential redacted texts" (§2).
- **Width classes.** In Microsoft Word's Times New Roman, "martian, templar, and mineral all have the same width". Every other word has its own fingerprint (§2.1.1, Table 1).
- **Dependent shifts.**
  - Word's "Save as PDF" adds small per-glyph corrections that accumulate along the line.
  - The shifts on unredacted glyphs after a redaction therefore depend on the redacted glyphs (§2.1.3, Fig. 2).
- **The box leaks too.** The tools studied draw a box whose coordinates "match those of the first glyph in the redacted word", "revealing the redaction's exact width" (Appendix F, "Td" side channel).
- **OCR'd documents** are affected when OCR came before redaction (§2.1.2).

**How much it leaks** (10 pt Times New Roman, a surname from a 151,671-name list, 17.2 bits) (§5.3, Table 4):
- Width only (no shifts, e.g. Google Docs export): 8.2 bits.
- Word 2007–2016 shifts: 12.4 bits. With name frequencies, the most likely candidate is right more than half the time.
- Monospaced (Courier): 2.9 bits, the number of letters.
- In practice, the authors deredacted "over 300" redactions of names in Inspector General reports and FOIA releases (§1); 348 by §9.

**Defences the paper gives** (§7.1, §7.2):
- Replace the text before making the PDF (NSA practice, e.g. "REDACTED" or "X"). They call this "likely the only perfectly secure manner".
- Redact the whole line, or enough surrounding words: "redacting a name or one to two words from a PDF is not secure".
- Round all glyph shifts to a coarse grid, or remove them; optionally switch to a monospaced font.
- Round each gap up to a multiple of a fixed width (k × w).
- Remove or obscure the box-drawing commands, so the box doesn't give the width.
- Rasterize. At 300 dpi this still leaked 8 bits on average, against 11.
- Each of these except replacing the text "may only delay the issue" (§7.1).
- Several change the layout outside the redaction, which "may not be acceptable" where authenticity matters (§7.2).

**What pdfSweep and MuPDF do about it.**
- **Nothing in the default path.**
  - Both keep the remaining glyphs where they were, and write the removed width as one number (sections 2.2 and 3.2).
  - Both draw the overlay at the area's own bounds (sections 2.1 and 3.8).
- **pdfSweep** removes the adjustments inside the redacted word, keeping only their sum ([PETS 2023][bland] §3). Adjustments on the rest of the line stay (inference from [PdfCleanUpFilter.java][sw-filter] L226–247).
- **MuPDF**'s fix of 2026-12-02 makes the kept positions exact, which is the paper's leak by design ([commit ab8c1a1][mu-5201]).
- **Neither quantizes the gap**, rewrites other shifts, or widens the area.

### 5.3 Leaks outside the page content

- **Bookmarks.** The EU's AstraZeneca contract "disclosed funding information in the PDF's bookmarks" ([Bland et al.][bland] §8, citing [EUobserver][euobs-az]).
- **An index.** A Ghislaine Maxwell deposition "leaked redacted information … in the document's index" ([Bland et al.][bland] §8, citing [Slate][slate-maxwell]).
- **Orphaned objects.**
  - In the Epstein PDFs, a first incremental update holds a document information dictionary inside an object stream that no trailer references ("this orphaned dictionary is invisible to PDF software").
  - It names the OCR and processing software.
  - "Incremental updates may have marked other document information dictionaries or XMP metadata streams as free but not deleted the actual data" ([PDF Association][pdfa-epstein]).
- **Comments.** One Epstein PDF kept a `%` comment through the redaction workflow; the authors suggest effective workflows "typically remove all comments" ([PDF Association][pdfa-epstein]).
- **Metadata tools that append.**
  - ExifTool writes PDF metadata as an incremental update. "All metadata edits are reversible … a potential security problem because old information is never actually deleted from the file" ([ExifTool PDF tags][exiftool-pdf]).
  - Adhatarao and Lauradoux recovered the metadata with `grep` from all 1,237 PDFs in their corpus "sanitized" with ExifTool ([arXiv 2103.02707][adhatarao] §5.2).
  - Across 75 security agencies' PDFs, they found sensitive information in 65% of the files that had been sanitized at all (abstract).
- **Image metadata.**
  - The DoJ's Epstein pipeline converted every JPEG to a 96-dpi Flate bitmap.
  - The PDF Association reads this as avoiding EXIF, IPTC and XMP in JPEG streams, which can carry camera, GPS and operator data ([PDF Association][pdfa-epstein], "Photographs").
- **Pixelation and blur** are not redaction: hidden Markov models recovered text from mosaicked and blurred images ([Hill et al., PoPETs 2016][hill]).

### 5.4 The NSA's two procedures

- **Source documents (2005).** Delete in the source document, replace with filler of the same size if layout must not move ("all As or all Xs", a grey rectangle for images), copy into a new document, then convert ([NSA 2005][nsa-2005] pp. 6–12).
- **PDFs (Acrobat X).** Turn JavaScript off, mark, apply, then Sanitize Document, and optionally save as an optimized PDF to remove "sensitive or classified remnant data within the file format" ([NSA, Acrobat X][nsa-acrox] §3, §4.6).

---

## 6. Other places redacted content survives

| Place | Where in the file (ISO 32000-1) | pdfSweep / MuPDF apply | Plan for PdfOmnibus (section 8) |
|---|---|---|---|
| Annotations over the area (notes, stamps, ink, highlights, widgets) | `/Annots`, 12.5 | pdfSweep: any overlapping one, with popup. MuPDF: links and FreeText only | Remove |
| Annotations elsewhere that quote the text (`/Contents`, `/RC`, popups, replies) | 12.5.2, 12.5.6.2 | Neither | Report |
| Form fields shown in the area (`/V`, `/DV`, `/Opt`, widget `/AP`) | 12.7 | pdfSweep: widget out of `/Annots`, field and value stay (inference). MuPDF: untouched | Remove widget; clear or remove the field |
| XFA form data | 12.7.8 | Neither (inference) | Remove `/XFA` when any field is redacted; report |
| Document information dictionary | 14.3.3 | Neither | Option; report matches |
| XMP: document, page, image and font metadata streams | 14.3.2 | Neither | Option; report matches |
| Outline titles, named destination names | 12.3.3, 12.3.2.3 | Neither | Option for titles; report |
| Structure tree `Alt`, `ActualText`, `E`, `T` | 14.9.3–14.9.5 | pdfSweep: "Redacted content". MuPDF: per-character edit | Replace for every element whose content was touched |
| Embedded files, FileAttachment annotations, `/AF` | 7.11.4 | Neither (PyMuPDF `scrub` can) | Option; report |
| JavaScript (name tree, `OpenAction`, `/AA`) | 12.6.4.16 | Neither | Option; report |
| Hidden optional content (layers set off) | 8.11 | Both remove by geometry whatever the visibility (inference) | Remove by geometry; search hidden layers when marking text |
| Earlier revisions (incremental updates) | 7.5.6 | MuPDF flags but doesn't refuse (tested); pdfSweep doesn't refuse append mode (inference) | Refuse `SaveIncremental`; full rewrite |
| Unreferenced objects (old content streams, original images, orphaned Info) | 7.5.4, 7.5.8 | MuPDF keeps them at `garbage=0` (tested); iText frees them (reading of `close()`) | Always leave out |
| Resources that still name removed images and fonts | 7.8.3 | Both build new resources from what the new content uses | Same |
| Invisible text (render mode 3, OCR layers) | 9.3.6 | Both remove it in the areas | Remove; when marking text, search it too |
| Type 3 glyph procedures | 9.6.5 | Not filtered (MuPDF says so; pdfSweep inference) | Report |
| Font subsets and ToUnicode maps | 9.6.4, 9.10.3 | Neither re-subsets | Report; re-subsetting later |
| Page thumbnails (`/Thumb`) | 12.3.4 | Neither (`scrub` removes them) | Remove for redacted pages |
| Page-piece data (`/PieceInfo`) | 14.5 | Neither | Report; option to remove |
| Alternate images (`/Alternates`) | 8.9.5.4 | Neither (inference) | Remove for images that were changed |
| Soft-mask groups and pattern cells | 11.6.5, 8.7.3 | Not descended into | Report when they intersect an area |
| Content outside the crop box | 14.11.2 | Areas are on the page, so untouched | Report text found there |
| Digital signatures (signed earlier revision, `/V`) | 12.8 | Not addressed | Remove signature values; report |

Notes on rows that need explaining:
- **Fonts.**
  - A subset font keeps the glyph programs it had, and its ToUnicode map keeps their Unicode values, even when no remaining text uses them ([ISO 32000-1][iso32000-1] §9.6.4, §9.10.3).
  - A character used only in the redacted text stays in the font **(inference)**.
  - For CJK names, whose characters are often unique in a document, the font can list the redacted characters as a set **(inference)**.
  - MuPDF has a separate `pdf_subset_fonts` ([font.h][mu-font-h] L165). PyMuPDF warns that subsetting "leaves behind a large number of large, now unused PDF objects" ([document.rst][pm-doc-rst] L2319–2332).
- **Type 3.**
  - Text rendering mode has no effect on Type 3 fonts except mode 3 ([ISO 32000-1][iso32000-1] §9.3.6).
  - Their glyphs are content streams that may paint images, such as the bitmap fonts of TeX documents.
  - The glyph shapes stay in the font after the text is removed **(inference)**.
- **Page-piece data** "may be used to hold private conforming product data … such as information on object grouping for a graphics editor or the layer information used by Adobe Photoshop" ([ISO 32000-1][iso32000-1] §14.5).
- **Resources.**
  - pdfSweep writes each cleaned stream with a new resource dictionary holding only what it draws ([PdfCleanUpProcessor.java][sw-proc] L256–257; [PdfCleanUpTool.java][sw-tool] L205–207).
  - MuPDF puts the filter's new resource dictionary on the page ([pdf-clean.c][mu-clean] L440–443).
- **Thumbnails** are pictures of the page. The Epstein PDFs' page objects carry `/Thumb` entries ([PDF Association][pdfa-epstein], object 3).
- **Signatures.**
  - The signed bytes are an earlier version of the file, and signature validation depends on keeping them ([ISO 32000-1][iso32000-1] §12.8.1, p. 466).
  - A full rewrite therefore invalidates every signature (see [pdf-signature-validation.md](pdf-signature-validation.md) section 1).

---

## 7. Checks a conservative implementation makes

**Hard** marks the checks that are difficult to get right.

**A. Reading the marks**

1. **Read every `Redact` annotation's area.**
   - Each non-empty quadrilateral becomes the bounding box of its four points, whatever their order.
   - An empty `QuadPoints`, or one whose length isn't a multiple of 8, means `Rect` (section 1.5).
2. **Transform the areas into each content stream's space.**
   - Page areas are in default user space.
   - The content is under its own `cm` and form `/Matrix` chains, and `/Rotate` and `/UserUnit` must not shift the areas (inference).

**B. Page content**

3. **Remove every glyph whose box intersects an area,** in every render mode, including mode 3 and the clipping modes.
   - Use the advance width × the font's ascent and descent, or the glyph's bounding box when it is taller.
   - Don't shrink the box the way MuPDF does (section 3.2).
   - **Hard:**
     - Type 3 fonts (FontMatrix, FontBBox, glyphs drawing outside their box);
     - vertical writing;
     - fonts with bad metrics;
     - glyphs whose outline extends beyond the advance width (italic overhangs, combining marks).
4. **Keep the remaining glyphs in place.**
   - Write one TJ number for the gap, and keep `Tc`, `Tw`, `Tz`, `TL` and `Ts` correct for what follows.
   - **Hard:** `'` and `"` operators, a gap at the start of a string, text state set outside BT/ET, and `Tz` ≠ 100.
5. **Clipping that loses everything must become an empty clip, not no clip.** This applies to text in modes 4–7 and to clipping paths (sections 2.3, 3.2, 3.3).
6. **Remove path geometry in the areas.**
   - Strokes count with their line width, joins, caps and miter.
   - Either cut the geometry (pdfSweep) or remove every subpath that touches an area (MuPDF `REMOVE_IF_TOUCHED`). Never keep a subpath that crosses an area (MuPDF's default).
   - **Hard:** exact cutting of curves and fills needs polygon clipping; dash patterns.
7. **Remove `sh` shadings whose painted region intersects an area.** Neither tool does (sections 2.3, 3.3).
8. **Destroy image pixels in the areas.**
   - Cover the bounding box of the area in image space, rounded outward.
   - Include `SMask`, `Mask` and `/Alternates`; drop an image the area covers completely.
   - Write the result as a new image for this use, never by editing a shared one.
   - **Hard:** colour spaces (Indexed, Separation, DeviceN, ICC, Lab), `Decode` arrays, 1-bit image masks, 16-bit samples, images drawn rotated or skewed.
9. **Treat an image PdfOmnibus can't decode** (DCT, JPX, JBIG2, CCITT) **as covered entirely:** drop the draw if it intersects an area, and say so in the result (section 4, AEM's option).
10. **Inline images** get the same treatment as image XObjects.
11. **Form XObjects.**
    - A form drawn on a redacted page gets a filtered copy for that use, recursively.
    - Other pages keep the original.
    - **Hard:** forms drawn several times on one page, forms used as annotation appearances, `StructParents` of copies.
12. **Report when an area intersects content the filter can't see into.** That means pattern cells, soft-mask groups and Type 3 glyph procedures (section 3.5).
13. **Rebuild each changed content stream's resources** from what the new content uses, so removed images, fonts and forms become unreachable.
14. **Write new content stream objects.** A page's `/Contents` may be shared or an array (section 3.5).

**C. The rest of the page**

15. **Remove every annotation whose `Rect`, or whose QuadPoints if valid, intersects an area,** with its popup and replies (section 2.6).
16. **Widgets.**
    - Remove the widget from `/Annots`.
    - If the field has no other widget, remove it from the AcroForm's `/Fields`; otherwise clear `/V` and `/DV` and regenerate the other appearances.
    - Remove `/XFA` if present.
    - **Hard:** radio groups, and fields whose value appears on other pages.
17. **Structure tree.**
    - Replace `Alt` and `ActualText`, and delete `E` and `T`, on every structure element and marked-content property list whose content was touched, up to the root.
    - Drop empty content items (sections 2.7, 3.7).
    - **Hard:** matching MCIDs inside form XObjects (`/Stm`) and the parent tree.
18. **Remove `/Thumb`** from redacted pages.
19. **Draw the overlay after the cleaned content:** `RO`; else `IC` fill, `OverlayText` with `DA`, `Q` and `Repeat`. Then remove the redaction annotations.

**D. The file**

20. **Refuse `SaveIncremental`** once redactions have been applied, and write a full file.
21. **Leave out every object not reachable from the new trailer,** whatever `RemoveUnusedObjects` says.
    - Write no object stream's unused members.
    - Copy no bytes from the original file.
22. **Remove signature values,** or at least report that the signed revisions are gone (section 6).
23. **Never copy comments or bytes outside objects.** PdfOmnibus's writer already writes objects afresh (inference).

**E. Reporting**

24. **Search the redacted strings** (the ones marked by text, and the text that was removed) **in everything else.**
    - The search covers the text of other pages, annotation contents, field values, Info, XMP, outline titles, destination names, structure tree text, attachment names, and JavaScript.
    - Report each match by location.
    - **Hard:** encodings (PDFDocEncoding, UTF-16BE, hex strings), and text split across objects.
25. **Report what may still reveal removed text** but isn't removed:
    - subset fonts whose glyphs are no longer used;
    - Type 3 fonts;
    - `/PieceInfo`;
    - attachments;
    - hidden layers;
    - content outside the crop box.
26. **Report that each text gap keeps the removed width** (section 5.2).

---

## 8. Recommended scope for PdfOmnibus

### 8.1 Remove

- **Marks.**
  - Read redaction annotations as in check 1.
  - Write `QuadPoints` and an `AP`, required in PDF 2.0, and the overlay keys `IC`, `OverlayText`, `DA`, `Q`, `Repeat`.
  - `MarkForRedaction` finds text through `GetLetters` and `FindText` as `MarkText` does ([PdfPage.Markup.cs][pl-markup] L200–205). It should include invisible text and text in hidden layers.
  - Add an option to widen each match to its whole line. Bland et al. give this as the practical advice when the text can't be changed (section 5.2).
- **Text.** Checks 3–5, keeping remaining glyphs in place.
- **Paths and shadings.**
  - Cut `re` rectangles and straight-line segments exactly.
  - Remove any other subpath that touches an area, and any `sh` that does (checks 6–7).
  - This over-removes curves near an area but never keeps geometry inside one. Exact curve and fill clipping can come later.
- **Images.**
  - Pixel replacement for images PdfOmnibus decodes: no filter, Flate, LZW, RunLength, ASCII filters ([StreamFilters.cs][pl-filters] L7–13).
  - Re-encode with Flate as a new object.
  - Whole-image removal for DCT, JPX, JBIG2 and CCITT, reported (checks 8–10).
- **Form XObjects, resources, content streams.** Checks 11, 13 and 14.
- **Annotations, fields, structure tree, thumbnails.** Checks 15–18.
- **Saving.** Checks 20–23.
  - Today `Save` keeps every object unless `RemoveUnusedObjects` is set, and `SaveIncremental` appends ([PdfDocument.cs][pl-doc] L925–929, L937–979, L995–1009).
  - The `_garbage` mechanism that drops objects only removed pages used is a model, but redaction should sweep everything unreachable (L55, L951–953).
- **Document-level options.** Remove Info and XMP, attachments, JavaScript, outline titles that match. This follows #133's task list and Acrobat's Sanitize categories (section 4).

### 8.2 Report (warn) instead of removing

The apply call should return a report, not only change the file. It lists:
- matches of the redacted strings outside the areas (check 24);
- images removed whole because of their encoding;
- areas over pattern cells, soft masks or Type 3 glyphs;
- subset fonts that still hold glyphs no remaining text uses, and Type 3 fonts;
- `/PieceInfo`, hidden layers, content outside the crop box, attachments, JavaScript, when not removed by option;
- signatures that the save will invalidate;
- that every text gap keeps the removed width.

### 8.3 Out of scope for now

- **Glyph-position defences beyond whole-line marking:** gap quantization, removing other shifts, switching to a monospaced font, rasterizing.
  - These change the layout outside the areas, which conflicts with #132's "kept where they were". They are a later, opt-in decision (section 5.2).
- **Exact geometric cutting** of curves and filled shapes (check 6).
- **Decoding image formats** to redact part of such an image. JPEG (DCT) followed in Phase 26
  ([jpeg-redaction.md](jpeg-redaction.md)), CCITT fax in Phase 27 ([ccitt-redaction.md](ccitt-redaction.md)), JBIG2 in
  Phase 28 ([jbig2-redaction.md](jbig2-redaction.md)), JPEG 2000 in Phase 30 ([jpx-redaction.md](jpx-redaction.md)).
- **Re-subsetting embedded fonts** after redaction. PdfOmnibus has TrueType and CFF subsetters for writing ([TrueTypeSubsetter.cs][pl-ttsub], [CffSubsetter.cs][pl-cffsub]), so this is a natural follow-up.
- **Searching the content of attachments** (other file formats).
- **Encrypted output** of a redacted file is fine. Redacting a file PdfOmnibus can't decrypt is not possible.

### 8.4 How to verify each part with independent tools

| What | Tool and method |
|---|---|
| No glyph left in any area | MuPDF `mutool draw -F stext` gives each character's box; pdfium (through [pypdfium2][pypdfium2]) `FPDFText_GetCharBox` does the same. No box may intersect an area. |
| Remaining glyphs didn't move | The same character boxes before and after redaction, outside the areas, equal within 0.01 pt. |
| Redacted strings gone from extracted text | pypdf `extract_text`, poppler `pdftotext` (reads `ActualText`), `mutool draw -F txt`, pdfium. #134's check for three extractors. |
| Redacted strings gone from the bytes | `qpdf --qdf --object-streams=disable` (decompresses), then search for the strings as literal, UTF-16BE and hex. `mutool show file.pdf grep` lists every object on one line ([mutool show][mu-show]). |
| Areas look like the overlay, nothing else changed | Render the original and the result with pdfium and with `mutool draw -r 150`. Every pixel inside each area, one pixel in from the edge, is the overlay colour; pixels outside the areas match the original except where paths were removed. |
| Image pixels destroyed, not hidden | Extract the new images (pypdf `page.images`, poppler `pdfimages`) and check the region in image space. Check no `/SMask` or clip does the hiding. |
| No box over text anywhere | Free Law Project [x-ray][xray] reports `{}`. |
| One revision only | One `startxref` and no `/Prev` in the trailer; PdfOmnibus's [Revisions.cs][pl-revisions] and qpdf `--show-xref` agree. |
| No unreferenced objects | qpdf discards objects not reachable from the trailer unless told `--preserve-unreferenced` ([qpdf CLI][qpdf-cli]). Rewriting PdfOmnibus's output with qpdf must not lower its object count. |
| Annotations and fields | pypdf `page["/Annots"]` and `get_fields()`; `mutool run` with a script, as `validate.py` already does for widgets. |
| Document-level options | pypdf `metadata`, `xmp_metadata`, `outline`, `attachments`; poppler `pdfinfo -meta`, `pdfdetach -list`; `mutool show file.pdf trailer/Info` and `outline`. |
| Fonts reported | poppler `pdffonts` lists subset fonts; compare with the report. |

CI already runs qpdf, pypdf 7.2.0, poppler and MuPDF from [validate.py][pl-validate]. pypdfium2 and x-ray would be new dependencies.

### 8.5 What PdfOmnibus chose where this note leaves room

Decided after reading the note:

- **Covered glyphs: MuPDF's rule, not check 3's.**
  - A glyph goes when an area meets the inner 80% of its box, its outer tenth on each side left out.
  - Any intersection with the whole box would also remove glyphs on the next line wherever a font's ascent and descent add up to more than the line spacing. Their boxes overlap the area by a sliver while the glyphs stand outside it.
  - A glyph whose outer tenth is all the area reaches stands at least 90% outside it, and it shows there.
- **Paths: cut exactly, curves included.**
  - Curves are flattened to within 0.05 pt where a subpath reaches an area.
  - Fills are cut into the convex regions around each area; strokes are cut against the area grown by half the line width.
  - This keeps more than check 6's whole-subpath removal, and never keeps geometry inside an area. Dash patterns restart on each piece.
- **Shadings: clipped, not removed.** An `sh` that may reach an area is painted under a clip that leaves the areas out. The shading's function stays: it describes the whole region, nothing in particular inside the area.
- **Cleared pixels show the paper:** white, no ink, or an indexed image's lightest entry; soft masks are transparent there. The value carries nothing of what was there. It only matters when a mark has no fill.
- **JPEG images are cleared in their DCT coefficients (Phase 26):**
  - Every block an area reaches becomes, whole, the paper's color, and the others keep their coefficients; dummy blocks are made anew.
  - The file is written anew with only its JFIF and Adobe markers ([jpeg-redaction.md](jpeg-redaction.md)).
- **CCITT fax images are cleared pixel by pixel (Phase 27):**
  - The 1-bit samples are decoded (T.4 and T.6, every /DecodeParms entry), the pixels an area reaches cleared as raw samples are, and the image coded again as Group 4 from the samples alone, with its /BlackIs1 ([ccitt-redaction.md](ccitt-redaction.md)).
  - Damaged data, uncompressed mode and data viewers show differently (section 9.2 of that note) still remove the image whole, with the reason.
- **JBIG2 images are cleared pixel by pixel too (Phase 28)** and written as CCITT Group 4 ([jbig2-redaction.md](jbig2-redaction.md)):
  - Every other image that shares their /JBIG2Globals, which hold the shapes of what was redacted, is coded anew as Group 4, every pixel as it was, so the dictionaries go; one that can't be keeps them, and the report says so.
  - Data that pdfium and jbig2dec show differently (section 9.3 of that note) removes the image whole, with the reason.
- **JPEG 2000 images are cleared pixel by pixel too (Phase 30)** and written with Flate and PNG predictors
  ([jpx-redaction.md](jpx-redaction.md)):
  - No codestream byte or box is kept: a wavelet coefficient spreads over some 200 samples, so no part of the original
    data is free of what was in an area.
  - A lossily coded image keeps faint traces of an area's content around it. The 8 pixels around each area are cleared
    too and reported, and an option removes such images whole.
  - What the OpenJPEG-based viewers draw differently (section 9.3 of that note) removes the image whole, with the reason.
- **Vertical writing** is read (9.7.4.3), so check 3's vertical case is handled rather than reported.
- **Marking whole lines** is an option of `MarkForRedaction`, as section 8.1 suggests. The default keeps the match's own extent.

---

## 9. Unverified or open items

1. **ISO 32000-2.** I did not have the text. PDF 2.0 statements come from the Arlington model and pdf-issues.
2. **Adobe's help pages** (helpx.adobe.com) returned HTTP 403, and the Australian Cyber Security Centre's examination of Acrobat Pro DC 2017 redaction timed out. Acrobat's behaviour here rests on its JavaScript reference, the NSA guide for Acrobat X, the AEM Forms page and Bland et al.
3. **pdfSweep was not run.** Its behaviour is read from the code. Three points are inference:
   - shadings left as they are;
   - widgets' fields left in the AcroForm;
   - spec-order QuadPoints giving a zero-width area.
4. **MuPDF master was not built.** The tests used the released 1.28.6, which predates the 2026-12-02 text-position fix.
5. **News reports of failures** (Manafort, the 2005 Iraq report, AstraZeneca, Maxwell) are cited through Bland et al.; I did not open those articles.
6. **The font-subset leak** (section 6) is reasoned from the standard; I found no published measurement of it.
7. **iText's handling of unreachable objects** is read from `PdfDocument.close()`, not tested.

---

## 10. Method

- **Standard.** ISO 32000-1 from Adobe's free copy, read as text with `pdftotext`. The Arlington model TSV files and pdf-issues through GitHub.
- **pdfSweep.** `itext-pdfsweep-java` cloned at `develop` (`9cea41ec`). The iText kernel files `PdfTextArray`, `TextRenderInfo`, `PdfPage` and `PdfDocument` were fetched from `itext-java` `develop`.
- **MuPDF.** Cloned at `master` (`ab8c1a1b`), files `source/pdf`, `source/fitz`, `include`, `docs`; commit messages through `git show`.
- **PyMuPDF.** Cloned at `main` (`8000aaba`).
- **Tests.** Python scripts with PyMuPDF 2.2 (MuPDF 1.28.6) in a scratch virtual environment, not kept in the repository:
  1. **Text.** A page with "Patient: Johnson Smithfield, born 1970." in Helvetica, flate-compressed. Redact "Johnson" and then "Wilmaxx", and save with `garbage=0` and `garbage=3`. Read back the content streams and word positions.
  2. **Graphics.** A page with a line crossing the area, a square inside it, an RGB image overlapping it, and an axial shading painted with `sh` in a clip overlapping it. Apply with `images=2` and graphics 1 and 2, then read drawings, content and rendered pixels.
  3. **Incremental save.** Open the text file, redact "Johnson", call `can_save_incrementally()` and `saveIncr()`, then count `%%EOF` markers and search the decompressed streams.
- **Papers.**
  - Bland et al. (PoPETs 2023) from petsymposium.org.
  - Adhatarao and Lauradoux from arXiv.
  - The NSA guides (2005; Acrobat X) from copies at ca7.uscourts.gov and cs.columbia.edu.
  - The PDF Association's Epstein article through the Internet Archive (pdfa.org served a browser check).
- **Acrobat.** The JavaScript reference from opensource.adobe.com; AEM Forms help from help.adobe.com.
- **PdfOmnibus.** `src/PdfOmnibus` and `tools/validate/validate.py` at the working tree of 2026-12-02.

<!-- Link definitions -->
[iso32000-1]: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
[arl-redact]: https://github.com/pdf-association/arlington-pdf-model/blob/master/tsv/latest/AnnotRedact.tsv
[arl-color]: https://github.com/pdf-association/arlington-pdf-model/blob/master/tsv/latest/ArrayOf_4NumbersColorAnnotation.tsv
[pdfi-68]: https://github.com/pdf-association/pdf-issues/issues/68
[pdfi-318]: https://github.com/pdf-association/pdf-issues/issues/318
[pdfi-743]: https://github.com/pdf-association/pdf-issues/issues/743
[pdfi-761]: https://github.com/pdf-association/pdf-issues/issues/761
[sw-repo]: https://github.com/itext/itext-pdfsweep-java/tree/9cea41ec844a9be256a7e1716a2a188a2333d8c7
[sw-net]: https://github.com/itext/itext-pdfsweep-dotnet
[sw-license]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/LICENSE.md
[sw-filter]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpFilter.java
[sw-proc]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpProcessor.java
[sw-tool]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpTool.java
[sw-props]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/CleanUpProperties.java
[sw-textpos]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/TextPositioning.java
[sw-img]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/util/CleanUpImageUtil.java
[sw-help]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/util/CleanUpHelperUtil.java
[sw-log]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/logs/CleanUpLogMessageConstant.java
[it-textarray]: https://github.com/itext/itext-java/blob/develop/kernel/src/main/java/com/itextpdf/kernel/pdf/PdfTextArray.java
[it-tri]: https://github.com/itext/itext-java/blob/develop/kernel/src/main/java/com/itextpdf/kernel/pdf/canvas/parser/data/TextRenderInfo.java
[it-page]: https://github.com/itext/itext-java/blob/develop/kernel/src/main/java/com/itextpdf/kernel/pdf/PdfPage.java
[it-pdfdoc]: https://github.com/itext/itext-java/blob/develop/kernel/src/main/java/com/itextpdf/kernel/pdf/PdfDocument.java
[mu-repo]: https://github.com/ArtifexSoftware/mupdf/tree/ab8c1a1b6af43d790b7158b197d5930ab9d78712
[mu-license]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/docs/license.md
[mu-clean]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/source/pdf/pdf-clean.c
[mu-filter]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/source/pdf/pdf-op-filter.c
[mu-write]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/source/pdf/pdf-write.c
[mu-page-h]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/include/mupdf/pdf/page.h
[mu-font-h]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/include/mupdf/pdf/font.h
[mu-geom]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/source/fitz/geometry.c
[mu-show]: https://github.com/ArtifexSoftware/mupdf/blob/ab8c1a1b6af43d790b7158b197d5930ab9d78712/docs/tools/mutool-show.md
[mu-5201]: https://github.com/ArtifexSoftware/mupdf/commit/ab8c1a1b6af43d790b7158b197d5930ab9d78712
[mu-709973]: https://github.com/ArtifexSoftware/mupdf/commit/ab37474fcb41d23acdbc0c6be3cf8c97d32dceff
[pm-repo]: https://github.com/pymupdf/PyMuPDF/tree/8000aabad344a3e7d76a2b0acc0358c739cda0bb
[pm-readme]: https://github.com/pymupdf/PyMuPDF/blob/8000aabad344a3e7d76a2b0acc0358c739cda0bb/README.md
[pm-init]: https://github.com/pymupdf/PyMuPDF/blob/8000aabad344a3e7d76a2b0acc0358c739cda0bb/src/__init__.py
[pm-page-rst]: https://github.com/pymupdf/PyMuPDF/blob/8000aabad344a3e7d76a2b0acc0358c739cda0bb/docs/page.rst
[pm-doc-rst]: https://github.com/pymupdf/PyMuPDF/blob/8000aabad344a3e7d76a2b0acc0358c739cda0bb/docs/document.rst
[pm-faq]: https://github.com/pymupdf/PyMuPDF/blob/8000aabad344a3e7d76a2b0acc0358c739cda0bb/docs/faq/index.rst
[acro-js]: https://opensource.adobe.com/dc-acrobat-sdk-docs/library/jsapiref/doc.html
[nsa-acrox]: https://www.cs.columbia.edu/~Smb/doc/Redaction-of-PDF-Files-Using-Adobe-Acrobat-Professional-X.pdf
[aem-redact]: https://help.adobe.com/en_US/AEMForms/6.1/WorkbenchHelp/WSb96e41f8a4ca47a9353e8ad91300522d065-8000.2.html
[nsa-2005]: https://www.ca7.uscourts.gov/assets/pdf/nsa-redact.pdf
[bland]: https://petsymposium.org/popets/2023/popets-2023-0069.pdf
[bland-doi]: https://doi.org/10.56553/popets-2023-0069
[hill]: https://doi.org/10.1515/popets-2016-0047
[adhatarao]: https://arxiv.org/abs/2103.02707
[pdfa-epstein]: https://pdfa.org/a-case-study-in-pdf-forensics-the-epstein-pdfs/
[exiftool-pdf]: https://exiftool.org/TagNames/PDF.html
[xray]: https://github.com/freelawproject/x-ray
[pypdfium2]: https://github.com/pypdfium2-team/pypdfium2
[bbc-calipari]: http://news.bbc.co.uk/1/hi/world/europe/4504589.stm
[atlantic-manafort]: https://www.theatlantic.com/politics/archive/2019/01/paul-manafort-lawyers-failed-to-redact-documents/579910/
[euobs-az]: https://euobserver.com/coronavirus/150799
[slate-maxwell]: https://slate.com/news-and-politics/2020/10/ghislaine-maxwell-deposition-redactions-epstein-how-to-crack.html
[qpdf-cli]: https://qpdf.readthedocs.io/en/stable/cli.html
[pl-doc]: ../../src/PdfOmnibus/PdfDocument.cs
[pl-markup]: ../../src/PdfOmnibus/PdfPage.Markup.cs
[pl-filters]: ../../src/PdfOmnibus/Filters/StreamFilters.cs
[pl-revisions]: ../../src/PdfOmnibus/Parsing/Revisions.cs
[pl-ttsub]: ../../src/PdfOmnibus/Fonts/TrueType/TrueTypeSubsetter.cs
[pl-cffsub]: ../../src/PdfOmnibus/Fonts/TrueType/CffSubsetter.cs
[pl-validate]: ../../tools/validate/validate.py
