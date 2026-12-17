# JBIG2 images in redaction: what PDF embeds, how decoders differ, what can leak, what to write

**As of 2026-12-03.** Every claim links to a primary source: a standard, a tool's source code or documentation, or a test file.
Claims I worked out but that no source states are marked **(inference)**. Behaviours checked with a small program are marked **(tested)**: PyMuPDF 2.2 with MuPDF 1.28.6, Ghostscript 10.08.0, pypdfium2 5.15.2 with pdfium 159.0.8149.0, pdfjs-dist 6.5.438 under Node 26, and Pillow 13.0.0 with libtiff 4.7.2, on Windows (section 8). Points I could not confirm are listed in section 9.7.

Purpose: what to know before redacting JBIG2 images: the decoder (segments, MQ decoder, generic regions with MMR, page assembly), symbol dictionaries, text regions, refinement, patterns and halftones, Huffman tables, and redacting pixel by pixel.

Licences: jbig2dec, MuPDF, PyMuPDF, Ghostscript, iText and pdfSweep are AGPL or commercial, poppler is GPL; this note describes their behaviour and does not copy their code. pdfium (BSD-3-Clause), pdf.js and pdf.js.jbig2 (Apache-2.0) and OCRmyPDF (MPL-2.0) are described from their code. ITU-T T.88 is free to download; its conformance data comes with a licence of its own (section 3.1).

---

## Top findings

1. **The plan holds: decode to the page bitmap, clear, write Group 4, drop `/JBIG2Globals`.**
   - A Group 4 copy of the decoded picture (`K -1`, `Columns`, `Rows`, no `BlackIs1`) shows the same pixels in MuPDF, pdfium and pdf.js **(tested)**.
   - A JBIG2 generic region would be 23–74% smaller than Group 4 on six pages **(tested)**. Group 4 still wins: PdfOmnibus's encoder is bit-exact against libtiff, and no viewer misreads it (section 6).
2. **pdf.js has no JBIG2 decoder of its own any more.** Since January 2026 it runs pdfium's, compiled to WebAssembly (section 2.1). So there are three families: pdfium with pdf.js; jbig2dec, in MuPDF and Ghostscript; xpdf's, in poppler.
3. **The families agree on conforming streams and disagree a lot elsewhere (section 2):**
   - 99 files in pdf.js's tests code one 399 × 400 picture with different features. pdfium and pdf.js decode all 99 to it. MuPDF gets 26 wrong: 20 fail (intermediate regions, context reuse, Huffman refinement) and 6 differ silently **(tested)**.
   - jbig2dec misreads the long form of the referred-to segments field: a text region that refers to 5, 8 or 9 dictionaries loses its text without a warning **(tested)**. poppler is off by one byte for 7, 15, … references (from code).
   - jbig2dec draws regions that follow an end-of-page segment; pdfium doesn't **(tested)**.
   - pdfium makes the page `/Width` × `/Height`; jbig2dec uses the JBIG2 page, so a mismatch shears the picture or pads it black in MuPDF **(tested)**.
4. **Shared `/JBIG2Globals` keep the glyph bitmaps of redacted text.** PyMuPDF's redaction leaves them to the images that still use them **(tested)**. PdfOmnibus's current whole-image removal does the same **(inference)**. Re-encoding every image that shares the stream removes it (section 5.1).
5. **ITU-T T.88 (08/2018) is free and has conformance data, only partly usable.**
   - Only TT9, TT10 and TT1 decode to the given bitmaps, TT1 only after two bytes are set back to the stream printed in Annex H. TT2–TT8's text regions refer to no symbol dictionary **(tested)**.
   - The better reference is the 96 BSD-2-Clause `bitmap-*.pdf` streams from SerenityOS in pdf.js's tests, which all decode to one bitmap (section 3).
6. **Oracles and fixtures are at hand.**
   - pypdfium2's `get_bitmap(render=False)` returns pdfium's exact decoded image, and PyMuPDF's `Pixmap(doc, xref)` jbig2dec's **(tested)**.
   - A 150-line Python generic-region encoder round-trips exactly through all four engines **(tested)**. Spliced segments of the Serenity streams cover the symbol cases (section 3.5).

---

## 1. JBIG2Decode in PDF

### 1.1 What the standards say

- **ISO 32000-1 §7.4.7** ([ISO 32000-1][iso32000-1] pp. 32–34):
  - "The filter shall use the embedded file organization of JBIG2." "The JBIG2 file header, end-of-page segments, and end-of-file segment shall not be used in PDF."
  - The image holds "all segments that are associated with the JBIG2 page represented by that image"; "the segment's page number should always be 1".
  - Global segments "shall be placed in a separate PDF stream … The stream can be shared by multiple image XObjects". Table 12: "Global segments shall be placed in this stream even if only a single JBIG2 image XObject refers to it."
  - "the JBIG2Decode filter shall not be used with inline images". It "shall always deliver 1-bit samples" (Table 89, p. 207).
  - It cites "ISO/IEC 11544" for JBIG2, which is JBIG1; JBIG2 is ISO/IEC 14492 ([T.88][t88], title page).
- **Polarity.** ISO 32000-1 doesn't say which sample a JBIG2 1 becomes. All four engines show it as black in `DeviceGray`, i.e. sample 0 **(tested)**.
- **PDF 2.0.** Table 12 has the same rule ([PDF 2.0 Table 12 extract][iso2-t12]). I could not read 2.0's prose (section 9.7).
- **ITU-T T.88 (08/2018)**, which is ISO/IEC 14492:2019 ([T.88][t88]):
  - A stream that breaks a restriction has undefined behaviour: a decoder "may give up … may ignore the error and attempt to continue" (§6.1).
  - Embedded organisation has "no defined storage order for these segments" (D.3).
  - Only an immediate generic region may have data length `0xFFFFFFFF`. Its data then ends with `FF AC` or `00 00` and a four-byte row count (§7.2.7).
  - Types other than 0, 4, 6, 7, 16, 20, 22, 23, 36, 38–40, 42, 43, 48–54 and 62 "are reserved and must not be used" (§7.3).
  - "Every region segment must be associated with some page", and so must page information, end of page and end of stripe (§7.3.2).
  - Region X and Y are "relative to the page bitmap" (§7.4.1.3); values are unsigned unless stated (§5.4.4).
  - Page information comes first (§7.4.8). Its height may be `0xFFFFFFFF`, and the page must then be striped and close with end of stripe (§7.4.8.6, §7.4.9). With the override bit 0, "every direct region segment … must use the page's default combination operator" (§7.4.8.5).
  - The page is filled with the default pixel. Immediate regions are combined with OR, AND, XOR, XNOR or REPLACE; intermediate ones wait for a refinement (§8.2).
  - An extension with the "Necessary" bit can't be skipped (§7.4.14). Two comment types hold name–value text (§7.4.15).
  - MMR data may omit EOFB when its length is known; T.6's extension codes "must not be present" (§6.2.6).
  - The 2018 edition adds colour (segment 54, region flag bit 3, page flag bit 7) and a 12-pixel template, `EXTTEMPLATE` (§6.2.5.3, §6.2.7, §7.4.16).
  - "The hazard of lossy symbol coding is to have substitution errors" (§0.2.1).

### 1.2 What may be in `JBIG2Globals`

- **By the rules (inference).** PDF puts there the segments whose page association is 0 (Table 12). T.88 §7.3.2 lets only these be unassociated:
  - symbol dictionaries (0), pattern dictionaries (16), profiles (52), tables (53), colour palettes (54) and extensions (62).
  - Never regions, page information, end of page or end of stripe. A global segment may refer only to other global segments (§7.3.2).
- **(tested)** Globals holding a generic region, or the page information, give no picture in any engine: no image in pdfium, an error or a black image in MuPDF, a blank one in Ghostscript (section 2.4).

### 1.3 Which segment types PDFs use

- **jbig2enc** (Apache-2.0) writes only segment types 0, 6, 38, 48, 49 and 51 ([jbig2structs.h][je-structs]; [jbig2enc.cc][je-enc]):
  - by default, one generic region, template 0, nominal AT pixels, TPGDON with `-d`;
  - with `-s`, an arithmetic symbol dictionary and a text region, page marked lossy;
  - with `-s -p`, one global dictionary for all pages plus one stream per page: the shared-globals case of section 5.1.
  - Refinement (`-r`) is disabled: "Refinement broke in recent releases" ([jbig2.cc][je-main]).
- **OCRmyPDF** runs `jbig2 --pdf` without `-s`: generic regions, one per image, no globals ([jbig2enc.py][ocr-exec]; [optimize.py][ocr-optpy] L582–583). It removed lossy mode ([jbig2.md][ocr-jbig2] L61–67).
- **Producers of real files in pdf.js's tests** (segments read with my lister):
  - Xerox WorkCentre 7346 wrote a generic region of unknown length; Xerox WorkCentre 7855, striped symbol coding.
  - ABBYY FineReader 8.0 wrote Huffman symbols and text with custom tables. ABBYY FineReader 12, arithmetic symbols with text refinement.
  - ExperVision TypeReader 6 and CNKI ReaderEx wrote aggregate dictionaries and text refinement; CVISION PDFCompressor 2.0, global dictionaries; PaperPort 11, transposed text.
  - Of these 12 files, 9 use symbol coding (1 Huffman), 4 refinement inside it, 8 generic regions, 3 globals and 2 stripes. None has MMR, a refinement region or a halftone. They were added because they broke a decoder, so the sample is biased.
- **No survey** of segment types in PDFs at large was found. Halftones occur in real files, per pdf.js PR [#8491][pj-8491].

So expect generic regions and arithmetic symbol coding, often with globals, then Huffman tables and refinement inside symbol coding. Halftones and refinement regions are rare (inference).

---

## 2. How decoders behave

### 2.1 Who decodes JBIG2

Read at pdfium `98cc8bd1`, pdf.js `1ddb90f6` (and `fe487368` for its old decoder), pdf.js.jbig2 `5588b233`, jbig2dec `27817ffb`, MuPDF `0aefc5fd`, Ghostscript `2cde312f`, poppler `e0dc1fe3`.

- **pdf.js runs pdfium's decoder:**
  - PR [#20546][pj-20546] (2026-01-03), "Use the PDFium JBig2 decoder compiled into wasm", made it the default. Until April a failure fell back to pdf.js's own `jbig2.js` ([jbig2_stream.js @fe487368][pj-old-stream] L64–81).
  - Commit [a6988582][pdfjs-a698] (April 2026) removed `jbig2.js`, whose "old `Jbig2Image` implementation has various bugs and missing features". The fallback is now pdfium's code compiled to JavaScript.
  - PR [#22577][pj-22577] (2026-11-22) ships pdfium `66ed17ef` ([Dockerfile][jbig2-docker] L4). Its `jbig2` directory differs from `98cc8bd1` only by a refactoring of the generic-region decoder.
  - pdf.js strips a JBIG2 file header itself, then passes `Width`, `Height` and the globals' bytes ([jbig2_stream.js][pj-stream] L59–90; PR [#21388][pj-21388]). If decoding fails, the image isn't drawn ([jbig2_ccittFax.js][pj-wasm] L72–73; [evaluator.js][pj-eval] L835).
- **jbig2dec** decodes for MuPDF ([filter-jbig2.c][mu-fj] L99–112) and Ghostscript ([sjbig2.c][gs-sjbig2] L211–258), with the globals in a context of their own.
- **poppler** carries xpdf's `JBIG2Stream` ([JBIG2Stream.cc][pp-jbig2]). So did Apple's CoreGraphics, which FORCEDENTRY exploited ([Project Zero][p0-forced]).

### 2.2 How each family reads the stream

pdfium lines are in `core/fxcodec/jbig2` ([context][pf-ctx], [image][pf-img], [generic][pf-grd], [refinement][pf-grrd], [text][pf-trd], [bit stream][pf-bs]) and [cpdf_dib.cpp][pf-dib]. jbig2dec's are in [segment][jd-seg], [page][jd-page], [image][jd-image], [generic][jd-gen], [refinement][jd-ref], [symbol][jd-sym], [text][jd-text] and [halftone][jd-ht].

| Point | pdfium, pdf.js | jbig2dec (MuPDF, Ghostscript) | poppler |
|---|---|---|---|
| JBIG2 file header in the stream | Not recognised: read as a segment, the image comes out blank **(tested)**. pdf.js strips it first | Warns "file header ignored in supposedly embedded stream", then parses it ([jbig2.c][jd-main] L300–351) **(tested)** | Not recognised (L1298–1525) |
| Size of the page | `/Width` × `/Height`; the JBIG2 page size is not used. Pixels outside are clipped, the rest keeps the default pixel ([context][pf-ctx] L354–390; [cpdf_dib.cpp][pf-dib] L476–486) **(tested)** | The JBIG2 page, grown as regions arrive ([page][jd-page] L288–306). MuPDF and Ghostscript then read it with `/Width`'s stride **(tested)** | The JBIG2 page; read with `/Width`'s stride |
| Segments of several pages | Page association is ignored; a second page information segment refills the page, so the last page wins **(tested)** | The first completed page ([page][jd-page] L333–347) **(tested)** | The last page (L4024) |
| End of page (49), end of file (51) | Stop decoding ([context][pf-ctx] L391–398) **(tested)** | Go on parsing; later regions are drawn ([segment][jd-seg] L369) **(tested)** | 51 stops (L1460–1463); 49 is skipped as unknown |
| Unknown and reserved types | Skipped by length (L407) **(tested)** | Skipped with a warning (L380–381) **(tested)** | Skipped (L1395–1488) |
| Extension with the necessary bit | Skipped like any extension **(tested)** | Fatal error (L210–248) **(tested)** | Skipped (L4150–4156) |
| More than four referred-to segments | ⌈(R+1)/8⌉ retention bytes, as T.88 §7.2.4 ([context][pf-ctx] L233–244) **(tested)** | ⌊(R+1)/8⌋ ([segment][jd-seg] L80): wrong unless R+1 is a multiple of 8 **(tested)** | ⌊(R+9)/8⌋ (L1328): wrong when R+1 is a multiple of 8 |
| Default combination operator, override bit | Not read; each region uses its own operator **(tested)** | Not read **(tested)** | Read, not used (L4016) |
| Operator values 5–7 (reserved) | Taken as AND, XOR, XNOR ([context][pf-ctx] L46–51) **(tested)** | Nothing drawn, no error ([image][jd-image] L439–456) **(tested)** | Nothing drawn (L909–925) |
| Region X or Y ≥ 2³¹ | Read as signed: a region at (−100, −20) shows its lower-right part **(tested)** | "ignoring … region … outside of page" **(tested)** | Read unsigned, used as `int` |
| Intermediate generic region (36) | Decoded and kept for its refinement | "unhandled segment type 'intermediate generic region' (NYI)", fatal ([segment][jd-seg] L353–354) **(tested)** | Decoded |
| Refinement of part of the page (no reference) | The page's sub-rectangle as reference ([context][pf-ctx] L1151–1154) | The whole page at offset 0,0: "TODO: subset the image" ([refinement][jd-ref] L483–492) **(tested: 3,878 pixels off)** | The sub-rectangle (L3781) |
| Bitmap coding context used / retained | Both ([context][pf-ctx] L549–623) | "used (NYI)" fails the segment; "retained (NYI)" is ignored ([symbol][jd-sym] L1050–1085) **(tested)** | Both (L1718–1735) |
| Huffman symbol dictionary with refinement or aggregation | Supported | Refinement starts its arithmetic decoder at the segment's start (from code, [symbol][jd-sym] L277, L528–599) **(tested: 1,664 pixels off, or fails)** | Supported (L1814–1820) |
| Halftone combination operator other than OR | Supported ([context][pf-ctx] L945) | **(tested: 15,525 pixels off)** | Not checked |
| `EXTTEMPLATE`, colour flags (T.88 2018) | Flag bits above 3 not read: decoded as if absent ([context][pf-ctx] L1014–1016) | Fatal ([generic][jd-gen] L1463–1465; [page][jd-page] L66–172) | Not read (L2815–2817) |
| Unknown data length (`0xFFFFFFFF`) | No search for the end: the header's height, then the row count skipped ([context][pf-ctx] L1009–1011, L1087–1088, L130–131) | Searches for `FF AC` or `00 00` and takes the row count ([jbig2.c][jd-main] L393–430) | The header's height (L2860–2866) |

- **Older pdf.js** (`jbig2.js`, until April 2026) refused intermediate and refinement regions, operators other than OR and XOR, TPGRON in symbols and Huffman refinement ([jbig2.js @fe487368][pj-old] L535, L899, L1020, L1147, L1487).
- **Segment boundaries.** pdfium's decoders read on into the next segment, then reset to the declared end ([context][pf-ctx] L122–129).

### 2.3 Errors and truncated data

- **pdfium and pdf.js draw nothing when any segment fails** ([cpdf_dib.cpp][pf-dib] L301–306).
  - One exception: an immediate generic region whose data runs out keeps the rows decoded so far, and the page is finished ([generic][pf-grd] L475–490; [context][pf-ctx] L1079–1086) **(tested)**.
  - Past the end of the stream the MQ decoder reads `0xFF` ([bit stream][pf-bs] L146–152).
- **jbig2dec** feeds 1-bits once the arithmetic data ends, after warning "assuming terminating marker code", so a short region is completed with predicted pixels ([arith.c][jd-arith] L105–171) **(tested)**. A segment whose data isn't all there is never decoded ([jbig2.c][jd-main] L431) **(tested)**.
  - **MuPDF** turns any failure into the end of the stream and pads the image with zeros, "padding truncated image": black in `DeviceGray` ([image.c][mu-image] L697–702) **(tested)**.
  - **Ghostscript** keeps the partial page for warnings; on a fatal error the image is not painted ([sjbig2.c][gs-sjbig2] L58–61, L367–374) **(tested: blank)**.
- **poppler** reads past the segment into the stream, returns no bitmap at a real end of data, and skips the image when the segments can't be read ([JBIG2Stream.cc][pp-jbig2] L1221–1225; [JArithmeticDecoder.cc][pp-arith] L95–107).
- **Limits.**
  - pdfium caps dimensions at 0x1FFFF ([cpdf_dib.cpp][pf-dib] L54–57), the stream at 256 MiB ([bit stream][pf-bs] L16–21), and the number of symbols at 2²⁰ ([context][pf-ctx] L443–446).
  - jbig2dec limits a bitmap to `INT32_MAX` bytes ([image][jd-image] L51–58).

### 2.4 Where the engines agree and differ (tested)

Cases built from a 401 × 121 text bitmap with the encoder of section 3.5, and from pieces of `bitmap-symbol.pdf` (section 3.2). pdfium and pdf.js gave the same result in every case, so they share a column.

| Case | MuPDF | Ghostscript | pdfium, pdf.js |
|---|---|---|---|
| Generic region; default pixel 1 with REPLACE, XOR, AND, XNOR; region partly or wholly off the page; height `0xFFFFFFFF` with end of stripe; an unknown segment type; a comment extension; 20 bytes after the last segment; symbol dictionary in the globals, shared by two images, or present twice with one copy unused; 4 bytes changed (the same noise everywhere) | exact | exact | exact |
| Page operator XOR, override bit 0, region says OR | region's OR | region's OR | region's OR |
| Region operator 5, 6, 7 | not drawn | not drawn | AND, XOR, XNOR |
| Necessary extension | black (error) | blank | ignored, picture |
| Region at (−100, −20) | ignored | ignored | lower-right part drawn |
| `/Height` 150, JBIG2 page 121 | rows below black | white | white |
| `/Width` 450, JBIG2 page 401 | sheared, black | sheared | cropped exactly, white |
| `/Height` 100, page 121; height `0xFFFFFFFF` without end of stripe, or with it at row 59 | as pdfium | as pdfium | the first `/Height` rows |
| A region after an end-of-page segment | drawn | drawn | not drawn |
| Segments of JBIG2 page 2 after page 1 | page 1 | page 1 | page 2 |
| Second page information segment for page 1 | first part only | first part only | second part only |
| No page information; globals with a region or the page information | black (globals with a region: error, no image) | blank | no image |
| Text region referring to a dictionary in no stream | text missing | text missing | no image |
| Region data cut in half, length field matching | completed with noise (48% black below) | as MuPDF | rows decoded so far, white below |
| Stream ends inside the region | region dropped | region dropped | rows decoded so far, white below |
| JBIG2 file header (`jbig2_file_header.pdf`) | decoded | decoded | blank (pdf.js: decoded) |
| Text region referring to 5, 8 or 9 dictionaries (7 is fine) | text missing | — | exact |
| 99 corpus files of one picture (section 3.2) | 26 wrong | 26 wrong | all exact |

---

## 3. Test data, encoders and oracles

### 3.1 The T.88 conformance data

- **What comes with T.88.** The ITU's download is a zip with the PDF, a JBIG2 encoder and decoder for Visual Studio 6, and ten codestreams with their original and decoded bitmaps, "mse=0" for all ([T.88 download][t88-zip]; Annex K, Table K.1).
- **The licence.** The copyright holder grants a "royalty-free, sub-licensable copyright licence … for the limited purposes of: (i) including the Software in a conforming implementation …, (ii) evaluating the Software …, and (iii) determining whether your implementation conforms". "No patent licence is granted" (`Software/Copyright Notice.txt` in the zip).
  - That fits tests, but not an MIT repository (inference). Download the files at test time, as the corpus is.
- **What they exercise (tested, my segment lister):**

| Codestream | Content |
|---|---|
| TT1 | 3 pages, global symbol dictionaries; Huffman and arithmetic dictionaries and text regions, MMR and arithmetic generic regions with TPGDON, MMR and arithmetic patterns and halftones, refinement/aggregate dictionary, text refinement |
| TT2–TT5, TT7 | 64 × 56 page: dictionary (Huffman in TT2, refinement in TT5), text region, generic region (template 1 in TT4, `EXTTEMPLATE` in TT7) |
| TT6, TT8 | 37 × 8 and 38 × 8: text refinement; TT8 with the colour flags |
| TT9, TT10 | 1728 × 2339 (CCITT test chart 1): one MMR and one arithmetic generic region |

- **(tested)** Converted to embedded organisation and decoded by MuPDF, pdfium and pdf.js:
  - TT9, TT10 and TT1's pages 2 and 3 are exact in all three.
  - TT1's page 1 is 74 pixels off in all three, identically. The cause is two bytes that differ from the stream T.88 prints in Annex H.1 (section 3.3).
  - TT2–TT8 fail in pdfium and pdf.js and come out wrong in MuPDF. Their text regions refer to no segment, so they have no symbols (T.88 §7.4.3.2: `SBSYMS` are the referred dictionaries' symbols).
- **So** only TT9 and TT10 (and TT1 with Annex H's bytes) are usable references.

### 3.2 pdf.js's test files

- **The 96 `bitmap-*.pdf` files** came in PR [#20552][pj-20552] (2026-01-09), from the "jbig2 test suite donation" of issue [#20529][pj-20529]. Their author:
  - "They all decode to exactly the same bitmap when decoded correctly", `bitmap.bmp` (399 × 400), in SerenityOS's `Tests/LibGfx/test-inputs/jbig2/` ([Serenity tests][sr-tests]).
  - They were generated by his own writer, `jbig2-from-json`.
  - Licence: "All bitmap-*json are by me. The project license is BSD 2-clause, but you could also use them under a different license if that's more convenient".
  - There are no `EXTTEMPLATE` or colour tests, "since not a single jbig2 reader seems to have support for that".
  - In pdf.js's manifest they run with `useWasm: false`, so they test the JavaScript build of pdfium's decoder ([test_manifest.json][pj-manifest]).
- **What they exercise:**

| Group | Files (`bitmap-` omitted) |
|---|---|
| Generic regions | template1/2/3, each plain, `-customat`, `-tpgdon`, `-customat-tpgdon`; `customat`, `customat-tpgdon`, `tpgdon`; `mmr`; `initially-unknown-size` (length `0xFFFFFFFF`); `trailing-7fff-stripped`, `-harder`, `-harder-refine` |
| Stripes | `stripe`, `stripe-initially-unknown-height`, `-last-implicit`, `-single`, `-single-no-end-of-stripe` |
| Refinement regions | `refine`, `-page`, `-page-subrect`, `-customat`, `-customat-tpgron`, `-lossless`, `-refine`, `-tpgron`, `-template1`, `-template1-tpgron` |
| Patterns and halftones | `halftone`, `-10bpp`, `-10bpp-mmr`, `-composite`, `-grid`, `-refine`, `-skip-dummy`, `-skip-grid`, `-skip-grid-template1/2/3`, `-template1/2/3` |
| Combination operators | `composite-and-xnor` and `composite-or-xor-replace`, each plain, `-halftone`, `-refine`, `-text` |
| File level | `p32-eof` (4-byte page association, comment extension in the globals), `randomaccess` |
| Symbols and text, arithmetic | `symbol`; `symbol-text{bottomleft,bottomright,topright}` and their `transpose` variants, `-texttranspose`; `-negative-sbdsoffset`; `-empty`; `-big-segmentid`; `-context-reuse`; `-textcomposite` |
| Symbol and text refinement | `symbol-symbolrefineone` (plain, `-customat`, `-template1`), `-symbolrefineseveral`, `-symbolrefine-textrefine`, `-textrefine` (plain, `-customat`, `-negative-delta-width`), `-refine` |
| Huffman | `symbol-symhuff-texthuff`, `-texthuffB10B13`, `-symhuffB5B3-texthuffB7B9B12`, `-symhuffuncompressed-texthuff`, `-symhuffcustom-texthuffcustom`; with refinement: `-symhuffrefineone`, `-symhuffrefineseveral`, `-symhuffrefine-textrefine`, `-texthuffrefine`, `-texthuffrefineB15`, `-texthuffrefinecustom{,dims,pos,posdims,size}` |

- **Other JBIG2 files:**

| File | What it exercises |
|---|---|
| `issue17871_bottom_right.pdf`, `issue17871_top_right.pdf` (PR [#17875][pj-17875]) | Text regions with those reference corners; same picture |
| `issue20439.pdf` (PR [#20440][pj-20440]) | A text region referring to 5 dictionaries; same picture |
| `jbig2_file_header.pdf` (PR [#21388][pj-21388]) | A stream that starts with a JBIG2 file header and ends with end of page and end of file |
| `jbig2_symbol_offset.pdf` (PR [#8932][pj-8932]) | Symbol dictionary (template 2) and text region, 132 × 14 |
| `perf_codecs_jbig2.pdf` | One generic region, 2550 × 3300 |
| Links: `issue1810`, `issue2129`, `issue2139`, `issue3666`, `issue3999`, `issue7308`, `issue7802`, `issue15942`, `jbig2_huffman_1`/`_2`, `JBIG2Globals`, `pr8491` | The real files of section 1.3; `jbig2_huffman_1` is the T.88 Annex H stream in a PDF |

- **(tested)** All 102 local files decode identically in pdfium and pdf.js, except `jbig2_file_header.pdf` (section 2.4). 99 give `bitmap.bmp`'s picture (the 96, `issue17871_*`, `issue20439`).

### 3.3 Other test sets

- **pdfium** carries 111 of the Serenity files as PDFs, each with an expected PNG, under SerenityOS's BSD-2-Clause licence ([pdfium_tests third_party/jbig2][pf-corpus]).
- **SerenityOS** has 118 `.jbig2` files: the 116 `bitmap-*` (20 more than pdf.js), `bitmap.jbig2` and `annex-h.jbig2`, with their JSON sources ([Serenity tests][sr-tests]). The decoder and the writer are BSD-2-Clause ([JBIG2Loader.cpp][sr-loader]).
- **T.88 Annex H:**
  - H.1 prints a three-page datastream byte by byte, pages 1 and 2 the same picture, one Huffman and one arithmetic. H.2 is a test sequence for the arithmetic coder with a step-by-step trace (Table H.1).
  - `annex-h.jbig2` in SerenityOS is H.1 exactly.
  - **(tested)** T.88's own `codeStreamTest1_TT1.jb2` differs from H.1 in two bytes, at offset 0x9B, in page 1's Huffman text region (`11 00` for `01 10`). That is the 74-pixel error of section 3.1. With H.1's bytes all three pages decode exactly in pdfium and MuPDF.
- **The UBC streams** `042_1` … `042_25`, `amb_1`, `amb_2` were made in 1999 with the "Power JBIG-2" encoder, mostly in random-access organisation. They carry no licence.
  - jbig2dec's test script lists the hash of each decoded result; 042_13 and 042_14 decode to a white page ([test_jbig2dec.py][jd-test] L83–84).
  - Not for an MIT repository.
- **hayro** (Apache-2.0 or MIT) has about 190 JBIG2 streams, `EXTTEMPLATE` and malformed cases among them ([hayro-jbig2][hayro]). Not checked here.

### 3.4 Engines as oracles

- **pdfium, exactly.** `PdfImage.get_bitmap(render=False)` (FPDFImageObj_GetBitmap) returns the decoded image at `/Width` × `/Height` as 8-bit gray, unscaled. It matched the T.88 bitmaps and the encoder's input exactly **(tested)**. A failed decode raises `PdfiumError`.
- **pdf.js, without a PDF.** `Jbig2Image.instance.decode(bytes, width, height, globals)` from pdfjs-dist's `image_decoders` returns packed rows, 1 = white **(tested)**. Under Node the `.wasm` fetch from a file URL fails and the JavaScript build runs. It is pdfium's decoder, not a second opinion.
- **jbig2dec.** PyMuPDF's `Pixmap(doc, xref)` decodes one image; `TOOLS.mupdf_warnings()` gives jbig2dec's warnings **(tested)**. Ghostscript (`pgmraw` at 72 dpi) is a second front end to it.

### 3.5 Encoders for fixtures

- **No pip package encodes JBIG2,** and I found no pure-Python encoder. PyPI has decoder wrappers and pdfminer.six's segment reader only.
- **jbig2enc** has Windows builds: x64 and ARM64 MSVC zips with release 0.32 ([releases][je-rel]), and a conda-forge package. Not run here. It is the realistic source of symbol coding with shared globals (`-s -p`).
- **SerenityOS's `jbig2-from-json`** (BSD-2-Clause) writes nearly every feature except `EXTTEMPLATE` and colour. It needs SerenityOS's host-tools CMake build of AK, LibGfx and LibMain. Not tried.
- **The T.88 sample software** comes as Visual Studio 6 projects under the limited licence (section 3.1). Not built.
- **My own encoder (tested)** suffices for generic regions:
  - an MQ encoder after T.88 Annex E;
  - a template-0 context with nominal AT pixels laid out as in Figure 3(a);
  - TPGDON with the pseudo-pixel context `0x9B25`;
  - segment, page and region headers.
  - About 150 lines of Python with numpy, 1–3 s for a 2550 × 3300 page. It round-tripped 3,000 random sequences through a reference MQ decoder, and every bitmap through all four engines.
  - One trap: FLUSH's second shift is by CT, not 8. CT is 7 after a stuffed byte, and shifting by 8 corrupted the last pixels of one image in every engine.
- **Symbol cases need no encoder.** Segment headers carry their data length, so the Serenity files can be spliced (inference). The symbol cases of section 2.4 were made that way:
  - a dictionary moved to `JBIG2Globals` and shared by two images;
  - empty dictionaries added to lengthen the referred-to list;
  - an unused dictionary added.

---

## 4. What redaction tools do with JBIG2 images

### 4.1 MuPDF and PyMuPDF

- **The code path** is the one for every image: decoded whole to a pixmap ([pdf-clean.c][mu-clean] L641–653), cleared, and made into a new image with no compressed buffer (L956). Nothing is specific to JBIG2.
- **(tested)** PyMuPDF 2.2 redacted part of page 1 of a file whose two images share one `JBIG2Globals` stream:
  - Page 1's image became 20,000 bytes of uncompressed 1-bit samples in an `ICCBased` gray it adds, without `JBIG2Globals`.
  - Page 2's image and the globals stream were unchanged, with all 7 symbols, also with `garbage=4`.
  - With `garbage=0`, page 1's original JBIG2 image also stayed in the file, unreferenced.
- **MuPDF writes JBIG2 elsewhere.** `pdf_add_image` stores a JBIG2 buffer as such, with a new `JBIG2Globals` object; it turns a `.jb2` file into embedded form by keeping page 1 and the page-0 segments and dropping segments 49 and 51 ([pdf-image.c][mu-pimg] L436–441, L505–541, L612–628).

### 4.2 iText pdfSweep

Read at pdfSweep `9cea41ec`, iText `a32096e7`. Not run.

- **Not cleaned directly.** `JBIG2Decode` is one of the "NOT_SUPPORTED_FILTERS_FOR_DIRECT_CLEANUP" ([PdfCleanUpFilter.java][sw-filter] L96–97).
- **The other path.** pdfSweep takes the image's bytes and hands them to `CleanUpImageUtil.cleanUpImage` (L463–465). For JBIG2 those bytes are the raw stream, since "JBIG2Decode … filters will be ignored" ([PdfImageXObject.java][it-imgx] L217–218, L368).
  - `cleanUpImage` starts with Apache Commons Imaging's `getImageInfo` and turns its errors into a `CleanupImageHandlingUtilException` ([CleanUpImageUtil.java][sw-img] L65–79).
  - Commons Imaging reads no JBIG2, so the clean-up of such an image fails (inference).

### 4.3 Acrobat

Adobe documents nothing about how image encodings are treated under redaction ([redaction.md][pl-redaction] §9).

---

## 5. How JBIG2 redactions can leak

### 5.1 Shared symbol dictionaries

- **What stays (inference).** One globals stream may serve several images (§7.4.7). After one of them is redacted and written without globals, the stream stays for the others, with every symbol, including those placed only inside the area.
  - Their positions are gone, but their shapes are not: the font-subset leak of [redaction.md][pl-redaction] §6 in bitmap form.
  - It matters most for marks that occur once (a signature, handwriting, a stamp) and for CJK names, whose characters are often unique in a document.
  - Today's whole-image removal leaves the same stream behind.
- **Symbols nobody uses.** A dictionary may export symbols that no region places. No engine shows them; a duplicate dictionary nothing refers to changed nothing **(tested)**. They travel with the stream all the same.
- **What can be done:**
  1. **Re-encode every image that refers to the same stream,** then drop it. The pixels stay as they were; the cost is size and decoding time. If one of them can't be decoded safely (section 9.3), fall back to option 3.
  2. **Rebuild the dictionary without the area's symbols.** Text regions index the concatenated exported symbols, so all other text regions would need re-coding too, with a symbol encoder. Not worth it.
  3. **Keep the globals and report** how many images share them and how many of their symbols the area reached.
- **The others.** MuPDF keeps the globals (section 4.1). OCRmyPDF avoids them: "No symbol dictionary (JBIG2Globals) is used" ([optimize.py][ocr-optpy] L582–583).

### 5.2 Content that viewers don't show, or show differently

Writing the decoded page as Group 4 drops all of these (inference). A tool that copies segments keeps them, and some show differently in different viewers.

- **After the end of page.** Regions after an end-of-page segment show in MuPDF and Ghostscript, not in pdfium or pdf.js. Bytes that don't make a segment are ignored by all **(tested)**.
- **Outside the page.** Region pixels beyond the page are clipped by all. A region at a negative offset is drawn in part by pdfium only **(tested)**.
- **Beyond `/Width` and `/Height`.** pdfium shows exactly `/Width` × `/Height`; MuPDF and Ghostscript shear or pad **(tested)**.
- **Other JBIG2 pages** in the same stream: pdfium shows the last, jbig2dec the first **(tested)**.
- **Comments.** Extension segments 0x20000000 and 0x20000002 carry name–value text (T.88 §7.4.15), shown by no engine **(tested)**.
- **Intermediate regions** that no refinement uses are never drawn (T.88 §8.2 step 6) **(inference)**.

### 5.3 Lossy symbol coding and refinement

- **Substitution.** T.88 names "substitution errors" as the hazard of lossy symbol coding (§0.2.1).
  - In 2013 Xerox scanners stored wrong digits, "The 65 became an 85", because "pattern matching" judged the symbols identical ([D. Kriesel][kriesel], 2013-08-02). Xerox patched from 2013-08-22 (same source).
  - OCRmyPDF removed `--jbig2-lossy` "due to the well-known risk of character substitution errors" ([jbig2.md][ocr-jbig2] L61–67).
- **For redaction (inference).** Viewers show the decoded picture, so that is what PdfOmnibus redacts, substitution or not. What lossy coding adds is one symbol standing for many places, and section 5.1 follows from it.
- **Refinement.** A refined instance differs from its dictionary symbol (T.88 §6.4.11). Refinement and intermediate regions are where decoders disagree most (section 2.4).

### 5.4 The decoder as an attack surface

- **FORCEDENTRY** (CVE-2021-30860) used xpdf's decoder in Apple's CoreGraphics ([Project Zero][p0-forced], 2021-12-15):
  - "a classic integer overflow when collating referenced segments": the sum of the referred dictionaries' symbol counts wrapped;
  - then "AND, OR, XOR and XNOR" refinements, over 70,000 segment commands, built "a small computer".
- **Hardening:**
  - pdfium has "Somewhat arbitrary limits to limit damage done by malicious inputs" ([jbig2_define.h][pf-define] L22) and checked arithmetic.
  - jbig2dec fixed CVE-2009-0196 ([CHANGES][jd-changes] L91). poppler fixed CVE-2005-3624/3625/3627 and CVE-2009-0799/0800/1179–1183 ([history][pp-jbig2-hist]).
- **For PdfOmnibus (inference):** count symbols with checked arithmetic, bound every size by `/Width` × `/Height` and the stream's length, and cap segments and symbols.

---

## 6. Writing the result

### 6.1 Sizes (tested)

- **The samples:** 1-bit, 1 = white, as `DeviceGray` stores them. Flate by Python's zlib at levels 6 and 9.
- **Group 4:** Pillow 13.0.0 with libtiff 4.7.2, in both polarities.
- **JBIG2:** a whole embedded stream, with page information and one immediate lossless generic region, template 0 with nominal AT pixels and TPGDON, from the encoder of section 3.5. Each was checked to decode exactly in pdfium.

| Page | Raw | Group 4, ink = CCITT black / white | Flate 6 / 9 | JBIG2 generic | In the file |
|---|---|---|---|---|---|
| T.88 test chart (`F01_200.bmp`), 1728 × 2339 | 505,224 | 16,619 / 17,820 | 26,725 / 26,444 | 12,767 | TT10: 12,666 (generic), TT9: 16,634 (MMR) |
| `perf_codecs_jbig2.pdf`, 2550 × 3300 | 1,052,700 | 36,263 / 36,405 | 30,117 / 30,311 | 9,275 | 9,211 (generic) |
| Synthetic text page, 2550 × 3300 | 1,052,700 | 79,022 / 82,005 | 113,245 / 111,023 | 40,602 | |
| Same with scanner noise | 1,052,700 | 82,227 / 85,192 | 124,978 / 122,928 | 47,364 | |
| `issue5592.pdf`, fax page, 1728 × 2236 | 482,976 | 58,985 / 61,150 | 80,469 / 80,487 | 42,877 | 92,789 (Group 3) |
| `issue5726.pdf`, library scan, 3071 × 4724 | 1,814,016 | 105,626 / 109,640 | 225,613 / 218,839 | 75,797 | 107,744 (Group 4) |

- **JBIG2 generic** is 0.26 to 0.77 of Group 4. My encoder came within 64 bytes of `perf_codecs_jbig2.pdf`'s own stream.
- **Symbol coding** is smaller again: "20:1 to 50:1 for a page full of text" (ISO 32000-1 §7.4.7), against 13:1 for Group 4 on the synthetic page. A symbol-coded page written as Group 4 can grow several times, and stays far below Flate **(inference)**.

### 6.2 Why Group 4 rather than JBIG2

- **For Group 4:** PdfOmnibus's encoder exists and matches libtiff byte for byte ([ccitt-redaction.md][pl-ccitt] §6.5), and every engine reads it identically (§1.4 there). JBIG2 decoders each refuse something (section 2.2), and no oracle checks a JBIG2 encoder byte for byte.
- **For JBIG2 generic:** a quarter to a half smaller, and cheap once the decoder has the MQ tables (inference). A stream of page information and one immediate lossless generic region (template 0, nominal AT, TPGDON) decoded exactly in all four engines **(tested)**.
- **Verdict:** Group 4 now; a JBIG2 generic writer later, if size matters.

### 6.3 What to write

- **`/Filter /CCITTFaxDecode`, `/DecodeParms << /K -1 /Columns W /Rows H >>`, no `BlackIs1`.** Ink is coded as CCITT black, the smaller polarity on every page of section 6.1. The samples then equal the JBIG2 image's, so `/Decode`, `/ImageMask` and the colour space stay **(tested)**.
- **Drop** the filters before `JBIG2Decode` (ISO 32000-1's example has `ASCIIHexDecode`), its `DecodeParms` and with them `/JBIG2Globals`.
- **PDF/A** allows both filters; only LZW is banned ([ccitt-redaction.md][pl-ccitt] §5.3).

---

## 7. The planned design against the evidence

| Point of the plan | Verdict | Evidence |
|---|---|---|
| Decode JBIG2 to the page bitmap | Confirmed; the page is `/Width` × `/Height`, and a JBIG2 page of another size is refused | §2.2, §2.4 |
| Clear the reached pixels, write Group 4 | Confirmed; no `BlackIs1`, keep `/Decode` and `/ImageMask` | §6.1, §6.3 |
| Drop the `JBIG2Globals` reference | Confirmed, but not enough: the shared stream keeps the symbols | §5.1 |
| (not in the plan) other images on the same globals | **Add: re-encode them too, or report** | §5.1, §9.3 |
| (not in the plan) where viewers disagree | **Add: refuse those images (remove whole, report)** | §2.2, §2.4, §9.3 |
| (not in the plan) the T.88 conformance data | **Add with care: only TT9, TT10 and TT1 (with Annex H's bytes) are usable; the licence limits use** | §3.1, §3.3 |

---

## 8. Method

- **Standards.**
  - ISO 32000-1 from Adobe's free copy, read with `pdftotext`. PDF 2.0's Table 12 from the pdf-raku extraction, commit `df304246`.
  - ITU-T T.88 (08/2018) with its conformance data and software from itu.int. The PDF/A rules as in [ccitt-redaction.md][pl-ccitt].
- **Source code**, fetched at fixed commits:
  - pdfium `98cc8bd1` and `66ed17ef`; pdf.js `1ddb90f6` and `fe487368`; pdf.js.jbig2 `5588b233`;
  - jbig2dec `27817ffb`; MuPDF `0aefc5fd`; Ghostscript `2cde312f`; poppler `e0dc1fe3`;
  - iText `a32096e7`, pdfSweep `9cea41ec`; OCRmyPDF `7b7707bc`.
- **Test files.** The 102 JBIG2 files among PdfOmnibus's corpus copies of pdf.js's test PDFs (tag v6.5.438), found with pypdf 7.2.0; `issue5592.pdf` and `issue5726.pdf` from their archive.org links.
- **Tests**, Python and Node scripts in a scratch directory, not kept in the repository:
  1. **A segment lister** for headers and flags (T.88 §7.2, §7.4), from `.jb2` files and PDF streams.
  2. **The T.88 codestreams** were split into globals and one image per page, page association 1, header, end of page and end of file dropped (ISO 32000-1 §7.4.7).
  3. **The encoder** of section 3.5, checked against a reference MQ decoder on 3,000 random sequences.
  4. **The 35 edge cases** of section 2.4, and text regions referring to 5, 7, 8 and 9 dictionaries built from `bitmap-symbol.pdf` and `bitmap-symbol-empty.pdf`.
  5. **Decoding** with `pymupdf.Pixmap(doc, xref)`, pypdfium2's `get_bitmap(render=False)`, pdf.js's `getOperatorList` and image object (once its standalone `Jbig2Image`), and Ghostscript's `pgmraw` at 72 dpi. Results were compared pixel by pixel.
  6. **PyMuPDF** `apply_redactions(images=PDF_REDACT_IMAGE_PIXELS)` on a two-page file sharing `JBIG2Globals`, saved with `garbage` 0 and 4.
  7. **Sizes** with Pillow's Group 4 in both polarities, zlib and the encoder; Group 4 copies of three JBIG2 images decoded in three engines.
- **Not run:** poppler, jbig2enc, Acrobat, pdfSweep.
- **PdfOmnibus.** `src/PdfOmnibus/Redaction/ImageRedaction.cs` and `src/PdfOmnibus/Filters/StreamFilters.cs`, from the working tree of 2026-12-03, read in part.

---

## 9. Recommendation for PdfOmnibus

### 9.1 Decoder core

- **Input.** The globals stream, then the image stream, both concatenated segments (ISO 32000-1 §7.4.7). Decode the globals first. Look a referred-to number up in the image, then the globals; a number in both is an error.
- **Segment header** (T.88 §7.2):
  - number, flags, referred-to count (long form with 4 + ⌈(R+1)/8⌉ bytes);
  - referred-to numbers of 1, 2 or 4 bytes by the segment's own number;
  - page association of 1 or 4 bytes, and data length.
  - Length `0xFFFFFFFF` only for type 38: find `FF AC` or `00 00` and a row count after the 18th byte (§7.2.7).
- **Bounds.** Decoders read only their segment's data. pdfium reads on into the next segment; PdfOmnibus should report that as running out of data.
- **Types the decoder starts with:** 48; 36, 38, 39; 50 (record the end row); 49 and 51 (stop); 52 and 62 (skip, noting a necessary extension). Skip any other by its length, and report it.
- **MQ decoder** after Annex E or G, unit-tested with H.2. Reading past the data is reported.
- **Generic regions.** Templates 0–3, adaptive pixels anywhere T.88 allows, TPGDON with the contexts of §6.2.5.7. MMR through PdfOmnibus's T.6 decoder with JBIG2's rules: black is 1, the data ends on a byte, EOFB is optional when the length is known, extension codes are errors (§6.2.6).
- **Page assembly** (§8.2):
  - The JBIG2 page's size, filled with the default pixel.
  - Each immediate region combined with its own operator and clipped. Every engine ignores the page's default operator **(tested)**.
  - Unknown height: grow by stripes to the last end row plus one.
- **Samples out.** JBIG2's 1 becomes sample 0 **(tested)**, exactly `/Width` × `/Height`. For display, crop or pad as pdfium does; redaction refuses (section 9.3).
- **Limits.** Checked arithmetic. Regions bounded by the page, the page by `/Width` × `/Height` and a pixel cap; segments and symbols capped (pdfium: 2²⁰ symbols).
- **Errors.** Reported with segment number and kind. Never a partial page for redaction.

### 9.2 The other segment types

- **Symbol dictionaries:**
  - arithmetic and Huffman (tables B.1–B.15, custom tables in segment 53);
  - refinement and aggregation in both;
  - collective bitmaps, uncompressed or MMR;
  - export flags with range checks;
  - context used and retained.
- **Text regions:**
  - all reference corners, transposed, signed `SBDSOFFSET`, `SBSTRIPS`, `SBCOMBOP`, `SBDEFPIXEL`;
  - the symbol-ID Huffman table (§7.4.3.1.7);
  - refinement with `GRREFERENCEDX` = ⌊RDW/2⌋ + RDX (§6.4.11);
  - a symbol ID out of range is an error.
- **Refinement regions:** templates 0 and 1, adaptive pixels, TPGRON. The reference is an intermediate region or the page's sub-rectangle at the region's place (§8.2).
- **Patterns and halftones:** arithmetic and MMR, skip, grid, `HCOMBOP`, `HDEFPIXEL`, gray-scale decoding (Annex C). Intermediate regions (4, 20, 36, 40) are kept until refined.
- **Refuse rather than decode:** `EXTTEMPLATE` and colour (region flag bit 3, page flag bit 7, segment 54). No tested viewer decodes them as T.88 says (section 2.2).

### 9.3 Redaction: refuse, remove the image whole, and say why

A redaction must leave the picture outside the areas as every viewer showed it. Refuse every case where the families differ (section 2.4) or the decoder can't be sure:

- **Errors.** Any decoding error, and any reading past a segment's data (truncation). Refuse also a missing referred-to segment and a symbol ID out of range.
- **Structure:**
  - a JBIG2 file header in the image or the globals;
  - more than one page information segment, a region before it, or a page association other than 1 (0 in the globals);
  - any segment after an end-of-page or end-of-file segment. Trailing bytes that make no complete segment are ignored by all engines **(tested)** and may stay;
  - globals holding anything but types 0, 16, 52, 53 and 62;
  - a segment number used in both streams: pdfium looks in the globals first, jbig2dec in the image (from code: [context][pf-ctx] L193–206; [segment][jd-seg] L176–194).
- **Size.** A JBIG2 page width other than `/Width`, or a final height other than `/Height`.
- **What jbig2dec gets wrong (tested):**
  - intermediate regions and refinements that refer to them;
  - refinement of the page at a position other than (0,0);
  - coding contexts used or retained;
  - Huffman symbol dictionaries with refinement or aggregation, and Huffman text regions with refinement;
  - halftones with `HCOMBOP` other than OR, or with `HDEFPIXEL` 1 (from code);
  - more than four referred-to segments (poppler as well).
- **What pdfium and jbig2dec read differently:**
  - combination operators 5–7, a region X or Y of 2³¹ or more, a necessary extension **(tested)**;
  - unknown length whose row count isn't the region's height, `EXTTEMPLATE` and colour (from code, section 2.2).
- **The stream.** `BitsPerComponent` other than 1, or `JBIG2Decode` that isn't the last filter.

Everything else is cleared:
- Decode, set each reached pixel to the paper sample (or "not painted" for a stencil), as `ClearSamples` does.
- Write the image as in section 9.4, and report it as cleared.
- Say when the source had parts no viewer shows (section 5.2) that are now gone.

**Shared globals.** When the image refers to a `JBIG2Globals` stream that other images also refer to, re-encode each of them the same way, without areas, so the stream is no longer referenced and is dropped. Look for such images anywhere in the file: other pages, form XObjects, annotation appearances, unused resources.
- If one of them is refused, keep it and its globals. Report that the stream still holds the symbols of the redacted image, and which images use it.
- The rule applies equally when the redacted image itself is refused and removed whole: removing it doesn't remove the globals.
- An option may keep the other images as JBIG2, for size, with the same report.

### 9.4 Writing

- `/Filter /CCITTFaxDecode`, `/DecodeParms << /K -1 /Columns W /Rows H >>`, no `BlackIs1`; Group 4 from the samples with PdfOmnibus's encoder ([ccitt-redaction.md][pl-ccitt] §9.3).
- Remove `JBIG2Decode`, its `DecodeParms` and the filters before it. Keep `/Decode`, `/ImageMask`, the colour space and the other keys `ImageRedaction` keeps today.
- **Determinism.** The output depends only on the samples, so the independence test of [jpeg-redaction.md][pl-jpeg] §9.4 applies: two sources that differ only inside the area give identical streams.
- **Later, optional:** a JBIG2 generic writer (section 6.2) for files where size matters.

### 9.5 Tests and fixtures

- **A generator,** `tools/fixtures/make_jbig2_fixtures.py`, next to the CCITT one, with two sources:
  - the generic-region encoder of section 3.5, for any picture, placement, operator, default pixel and stripes;
  - splicing of the BSD-2 Serenity streams for symbols, Huffman, refinement and halftones. Keep their `LICENSE` with any copy, or download them as the corpus is.
- **Inputs:**
  - each agreeing case of section 2.4 as a decode test, each disagreeing one as a refusal test;
  - two and three images sharing one globals stream, one redacted;
  - a JBIG2 stencil mask.
- **Reference data:**
  - `bitmap.bmp` for the Serenity files;
  - Serenity's `annex-h.jbig2` (three pages, page 1 = page 2);
  - H.2 for the MQ decoder;
  - TT9 and TT10, downloaded at test time because of their licence.
- **Oracles:** pdfium through pypdfium2's `get_bitmap(render=False)`, and jbig2dec through PyMuPDF's `Pixmap`. Where they agree, PdfOmnibus matches exactly; where they differ, PdfOmnibus refuses.
- **The corpus check.**
  - Decode the 102 corpus JBIG2 files and compare with pdfium.
  - Redaction refuses `jbig2_file_header.pdf` and the 26 files where jbig2dec differs.
  - Redact a band across each of the others; no refusal may fire.

### 9.6 What this changes in the plan

- **Add a rule for shared globals** (section 9.3). The current whole-image removal needs it too.
- **Refuse the cases of section 9.3** instead of decoding them as one viewer would.
- **Use jbig2dec as the second opinion;** pdf.js is pdfium.
- **Make fixtures with a small encoder and the Serenity streams;** of the T.88 data, only TT9, TT10 and TT1 (with Annex H's bytes) help.

### 9.7 Open points

1. **poppler, jbig2enc and Acrobat were not run.** poppler's behaviour, including its referred-to formula, is read from code. jbig2enc's sizes in symbol mode were not measured.
2. **PDF 2.0's prose of §7.4.7** was not available; only its Table 12.
3. **How common each segment type is** in PDFs at large: no survey found. The 12 real files of section 1.3 were chosen by bugs.
4. **Why TT2–TT8 of the T.88 data** have text regions without references is not known. The ITU's sample decoder was not built to see how it reads them.
5. **pdfium's Huffman text refinement** uses `RDW >> 2` where its arithmetic path uses `>> 1` (from code, [text][pf-trd] L174–177, L346–349). Not tested; T.88 §6.4.11 has ⌊RDW/2⌋.
6. **The UBC 042 streams** have no licence; **hayro's** were not checked.
7. **Real files with intermediate regions, context reuse or many referred-to segments** were not found. The refusals of section 9.3 rest on the test streams.

<!-- Link definitions -->
[iso32000-1]: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
[iso2-t12]: https://github.com/pdf-raku/PDF-ISO_32000_2-raku/blob/df30424692e87c837b0dfe63dace9621ac18d69e/resources/ISO_32000_2/Table_12-Optional_parameter_for_the_JBIG2Decode_filter.json
[t88]: https://www.itu.int/rec/T-REC-T.88-201808-I/en
[t88-zip]: https://www.itu.int/rec/dologin_pub.asp?lang=e&id=T-REC-T.88-201808-I!!SOFT-ZST-E&type=items
[pf-ctx]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_context.cpp
[pf-img]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_image.cpp
[pf-grd]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_grd_proc.cpp
[pf-grrd]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_grrd_proc.cpp
[pf-trd]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_trd_proc.cpp
[pf-bs]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_bit_stream.cpp
[pf-define]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jbig2/jbig2_define.h
[pf-dib]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fpdfapi/page/cpdf_dib.cpp
[pj-stream]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/jbig2_stream.js
[pj-wasm]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/jbig2_ccittFax.js
[pj-eval]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/evaluator.js
[pj-old]: https://github.com/mozilla/pdf.js/blob/fe48736846e2043696738bd54435ebb5ab24ecff/src/core/jbig2.js
[pj-old-stream]: https://github.com/mozilla/pdf.js/blob/fe48736846e2043696738bd54435ebb5ab24ecff/src/core/jbig2_stream.js
[pj-20546]: https://github.com/mozilla/pdf.js/pull/20546
[pj-21388]: https://github.com/mozilla/pdf.js/pull/21388
[pj-22577]: https://github.com/mozilla/pdf.js/pull/22577
[pdfjs-a698]: https://github.com/mozilla/pdf.js/commit/a6988582d22488021734027cd05358e04a3cda05
[jbig2-docker]: https://github.com/mozilla/pdf.js.jbig2/blob/5588b23388072aa4f6102380ab5b2c6747921363/Dockerfile
[jd-main]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2.c
[jd-seg]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_segment.c
[jd-page]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_page.c
[jd-image]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_image.c
[jd-gen]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_generic.c
[jd-ref]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_refinement.c
[jd-sym]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_symbol_dict.c
[jd-text]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_text.c
[jd-ht]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_halftone.c
[jd-arith]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/jbig2_arith.c
[jd-changes]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/CHANGES
[mu-fj]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/fitz/filter-jbig2.c
[mu-image]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/fitz/image.c
[mu-clean]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/pdf/pdf-clean.c
[mu-pimg]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/pdf/pdf-image.c
[gs-sjbig2]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/base/sjbig2.c
[pp-jbig2]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/e0dc1fe37e9aa671d65d531b21f2b3bc9d526a77/poppler/JBIG2Stream.cc
[pp-arith]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/e0dc1fe37e9aa671d65d531b21f2b3bc9d526a77/poppler/JArithmeticDecoder.cc
[pp-jbig2-hist]: https://gitlab.freedesktop.org/poppler/poppler/-/commits/e0dc1fe37e9aa671d65d531b21f2b3bc9d526a77/poppler/JBIG2Stream.cc
[sw-filter]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpFilter.java
[sw-img]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/util/CleanUpImageUtil.java
[it-imgx]: https://github.com/itext/itext-java/blob/a32096e7d17b3fe7709f580e20ee71aa265529e1/kernel/src/main/java/com/itextpdf/kernel/pdf/xobject/PdfImageXObject.java
[ocr-jbig2]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/docs/jbig2.md
[ocr-optpy]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/src/ocrmypdf/optimize.py
[p0-forced]: https://projectzero.google/2021/12/a-deep-dive-into-nso-zero-click.html
[kriesel]: https://www.dkriesel.com/en/blog/2013/0802_xerox-workcentres_are_switching_written_numbers_when_scanning
[pj-manifest]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/test/test_manifest.json
[pj-8491]: https://github.com/mozilla/pdf.js/pull/8491
[pj-8932]: https://github.com/mozilla/pdf.js/pull/8932
[pj-17875]: https://github.com/mozilla/pdf.js/pull/17875
[pj-20440]: https://github.com/mozilla/pdf.js/pull/20440
[pj-20529]: https://github.com/mozilla/pdf.js/issues/20529
[pj-20552]: https://github.com/mozilla/pdf.js/pull/20552
[pf-corpus]: https://pdfium.googlesource.com/pdfium_tests/+/2bcc4fdc9abe4c4c115c82c486ac4c46f1d474c5/third_party/jbig2/
[sr-tests]: https://github.com/SerenityOS/serenity/tree/7bfaa8171d0059a6e7bb8c6481f2e828330a6dd1/Tests/LibGfx/test-inputs/jbig2
[sr-loader]: https://github.com/SerenityOS/serenity/blob/7bfaa8171d0059a6e7bb8c6481f2e828330a6dd1/Userland/Libraries/LibGfx/ImageFormats/JBIG2Loader.cpp
[hayro]: https://github.com/LaurenzV/hayro/tree/2caf278738c21e9209e1f32b7e35dd89a0cd044a/hayro-jbig2/tests/streams
[jd-test]: https://github.com/ArtifexSoftware/jbig2dec/blob/27817ffbb6aa4ba9d3ef4601538c1f83a74de5b9/test_jbig2dec.py
[je-structs]: https://github.com/agl/jbig2enc/blob/8b0e39e72fb3296340e49ab4e9ae9edf6e3ed135/src/jbig2structs.h
[je-enc]: https://github.com/agl/jbig2enc/blob/8b0e39e72fb3296340e49ab4e9ae9edf6e3ed135/src/jbig2enc.cc
[je-main]: https://github.com/agl/jbig2enc/blob/8b0e39e72fb3296340e49ab4e9ae9edf6e3ed135/src/jbig2.cc
[je-rel]: https://github.com/agl/jbig2enc/releases/tag/0.32
[ocr-exec]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/src/ocrmypdf/_exec/jbig2enc.py
[pl-ccitt]: ccitt-redaction.md
[pl-jpeg]: jpeg-redaction.md
[pl-redaction]: redaction.md
