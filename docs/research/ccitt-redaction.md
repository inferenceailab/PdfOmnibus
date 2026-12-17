# CCITT fax images in redaction: how decoders read the parameters, what can leak, what to write

**As of 2026-12-03.** Every claim links to a primary source: a standard, a tool's source code or documentation, or a test file.
Claims I worked out but that no source states are marked **(inference)**. Behaviours checked with a small program are marked **(tested)**: Pillow 13.0.0 with libtiff 4.7.2, PyMuPDF 2.2 with MuPDF 1.28.6, pypdfium2 5.15.2 with pdfium 159.0.8149.0, and pdfjs-dist 6.5.438 under Node 26, on Windows (section 8). Points I could not confirm are listed in section 9.6.

Purpose: what to know before redacting CCITT images: the fax decoder, the Group 4 encoder, and redacting pixel by pixel.

Licences: MuPDF, PyMuPDF, Ghostscript, iText and pdfSweep are AGPL or commercial, poppler is GPL; this note describes their behaviour and does not copy their code. pdfium (BSD-3-Clause), pdf.js (Apache-2.0, including its port of xpdf's decoder, which Glyph & Cog released under Apache-2.0 for pdf.js), libtiff (its own permissive licence), Pillow (MIT-CMU), Tesseract (Apache-2.0) and OCRmyPDF (MPL-2.0) are described from their code.

---

## Top findings

1. **The plan holds: decode, clear, write Group 4 with the image's BlackIs1.**
   - MuPDF, pdfium and pdf.js decode Group 4 with `BlackIs1` true and false identically, pixel for pixel **(tested)**. PDF/A-1 to PDF/A-4 allow `CCITTFaxDecode` (section 5.3).
   - libtiff's Group 4 encoder, run through Pillow, wrote byte-identical streams for six of the seven Group 4 XObjects compared from pdf.js's test files: Ghostscript 9.10, iText 5.5.0, QuarkXPress 7.3 and two files without a producer. Acrobat Distiller 8.1's differs **(tested)**. That makes it a bit-exact test oracle for #160 (section 6.5).
2. **pdf.js no longer has its own CCITT decoder.**
   - Since February 2026 it runs pdfium's, compiled to WebAssembly, with a JavaScript build of the same code as fallback since April 2026 (section 1.2).
   - So the viewers come in three families: pdfium and pdf.js; MuPDF; and xpdf with poppler. Ghostscript's decoder is a fourth.
3. **The families disagree in seven places (section 1.4):**
   - `Rows` with `EndOfBlock` false;
   - what follows a decoding error;
   - `Columns` ≠ `Width`;
   - `EndOfLine` true on data without EOLs;
   - Group 3 2D data whose EOL plus tag bit is padded to a byte boundary;
   - rows after an early EOFB (pdfium reads on; from code);
   - rows the data doesn't cover: black in MuPDF, pdfium and pdf.js **(tested)**, white in poppler (inference from code).

   Everything a clean writer produces decodes the same in all three tested engines **(tested)**.
4. **Nobody implements `DamagedRowsBeforeError` or uncompressed mode.**
   - MuPDF throws on uncompressed mode. pdfium skips the extension code and reads on. libtiff reports "not supported". Ghostscript's routine is a stub; the disabled one says "no sample data available".
   - poppler parses `DamagedRowsBeforeError` and never uses it (section 1.2).
5. **A CCITT stream can hold pixels no viewer shows.**
   - These are bytes after EOFB, rows past `Height`, and columns past `Width` (pdfium and pdf.js crop them) **(tested)**.
   - Re-encoding exactly `Width` × `Height` from samples drops them all.
   - Re-coding only the cleared rows would not be enough. The next row's 2D codes are differences from the row above, so they would still describe the cleared row (section 4.2, inference). The plan re-codes the whole image, which avoids this.
6. **Neither AGPL tool keeps CCITT.**
   - MuPDF stores raw 1-bit samples in an ICCBased gray it adds: 1,052,700 bytes for a letter page whose Group 4 stream was 77,998, or 94,851 with Flate when saving with `deflate` **(tested)**.
   - pdfSweep decodes with iText's own decoder, sets the samples in the area to 0 and writes the image anew without CCITT (section 3, from code).
7. **Group 4 is usually smaller than Flate, not always.**
   - On a real 300 dpi library scan it is half Flate's size, and on synthetic scanned pages 25–30% smaller.
   - On one clean synthetic text page Flate was 18% smaller (section 5.1, **tested**). Group 4 stays the right default.

---

## 1. CCITTFaxDecode in PDF

### 1.1 What the standards say

- **ISO 32000-1 §7.4.6** ([ISO 32000-1][iso32000-1] pp. 30–31):
  - "Encoded data shall ordinarily be treated as a continuous, unbroken bit stream. The EncodedByteAlign parameter … may be used to cause each encoded scan line to be filled to a byte boundary." NOTE 3: "fax machines never do this".
  - "The filter shall not perform any error correction or resynchronization, except as noted for the DamagedRowsBeforeError parameter."
  - Unencoded data is "complete scan lines, with unused bits inserted at the end of each scan line to fill out the last byte".
- **Table 11** (same pages):
  - `K`: <0 Group 4, 0 Group 3 1-D, >0 mixed. The filter "shall not distinguish between different positive K values". Default 0.
  - `EndOfLine`: "The CCITTFaxDecode filter shall always accept end-of-line bit patterns. If EndOfLine is true end-of-line bit patterns shall be present." Default false.
  - `EncodedByteAlign`: "expect extra 0 bits before each encoded line so that the line begins on a byte boundary". Default false.
  - `Columns`: the width, default 1728. If not a multiple of 8, the unencoded width is rounded up.
  - `Rows`: "If the value is 0 or absent, the image's height is not predetermined". Default 0.
  - `EndOfBlock`: "expect the encoded data to be terminated by an end-of-block pattern, overriding the Rows parameter. If false, the filter shall stop when it has decoded the number of lines indicated by Rows or when its data has been exhausted". Default true.
  - `BlackIs1`: "whether 1 bits shall be interpreted as black pixels and 0 bits as white pixels, the reverse of the normal PDF convention". Default false.
  - `DamagedRowsBeforeError`: applies "only if EndOfLine is true and K is non-negative". A damaged row is replaced by the previous row, or by white. Default 0.
- **PDF 2.0.** The pdf-raku extraction of Table 11 has the same rules in present tense ([PDF 2.0 Table 11 extract][iso2-t11]).
- **Image dictionaries.** "a CCITTFaxDecode or JBIG2Decode filter shall always deliver 1-bit samples" ([ISO 32000-1][iso32000-1] Table 89, p. 207).
  - For a stencil mask, `Decode [0 1]` means "a sample value of 0 shall mark the page with the current colour, and a 1 shall leave the previous contents unchanged" (§8.9.6.2, pp. 213–214).
- **ITU-T T.4 (07/2003)** ([T.4][t4]):
  - EOL is `000000000001`, "a unique code word that can never be found within a valid line of data" (§4.1.2).
  - Fill is "a variable length string of 0s" placed "between a line of Data and an EOL, but never within a line of Data" (§4.1.3).
  - RTC is six EOLs (§4.1.4). In 2-D mode each EOL carries a tag bit, "EOL + 1" for a 1-D line and "EOL + 0" for a 2-D one, and RTC is "6 × (EOL + 1)" (§4.2.2, §4.2.4).
  - The maximum K runs from 2 to 24 by resolution (§4.2.1.1).
  - Extension codes `0000001xxx` (2-D) and `000000001xxx` (1-D) with `xxx` = 111 enter the optional uncompressed mode (Table 4 note 2, Table 5).
  - Make-up codes go up to 2560; longer runs repeat the 2560 code (§4.1.1 note).
- **ITU-T T.6 (11/88)** ([T.6][t6]):
  - "The reference line for the first coding line in a page is an imaginary white line" (§2.2.1).
  - The coding procedure picks the mode for each changing element: pass mode, then vertical mode if |a1b1| ≤ 3, else horizontal mode (§2.2.4).
  - The data ends in EOFB, `000000000001000000000001` (§2.4.1.1). "Pad bits may be used after the end-of-facsimile block code" (§2.4.1.2).
  - T.6 has no EOL. Its only extension is uncompressed mode (§2.3.1, §2.4.1.3).

### 1.2 How decoders read each parameter

Read at pdfium `98cc8bd1`, pdf.js `1ddb90f6`, MuPDF `0aefc5fd`, poppler `e0dc1fe3`, libtiff `6e8f985d`, Ghostscript `2cde312f`.

- **pdf.js runs pdfium's decoder.**
  - Commit [88c20516][pdfjs-88c2] (2026-02-02), "Use the ccittfax decoder from pdfium", wired the WebAssembly build in.
  - Commit [a6988582][pdfjs-a698] (2026-04-22) removed `ccitt.js` and replaced the fallback "with a JS version of the PDFium decoder".
  - The wrapper passes `K`, `EndOfLine`, `EncodedByteAlign`, `BlackIs1`, `Columns` and `Rows`, with defaults 0, false, false, false, 1728 and 0. `EndOfBlock` is read but not passed ([ccitt_stream.js][pdfjs-ccittstream] L35–43; [jbig2_ccittFax.js][pdfjs-wasm] L51–63).
  - The module is built from pdfium `66ed17ef` ([Dockerfile][jbig2-docker] L4), whose `faxmodule.cpp` equals the one at `98cc8bd1`. Its loop stops at the first empty scanline and leaves the remaining rows zero ([decoder.cpp][jbig2-decoder] L67–89).
- **The old pdf.js decoder** (until 2026) was an Apache-2.0 port of xpdf's ([ccitt.js @3a797317][pdfjs-oldccitt] L15–20). poppler descends from the same code. Both lines are described here from the pdf.js port and poppler's [Stream.cc][poppler-stream].

| Parameter | pdfium, pdf.js | MuPDF | poppler (xpdf) | libtiff (as TIFF) | Ghostscript |
|---|---|---|---|---|---|
| `K` > 0 | Reads a tag bit at the start of every row, EOL or not ([faxmodule.cpp][pdfium-fax] L656–662) | Reads the tag after an EOL, or at the row's start without one ([filter-fax.c][mu-fax] L611–636) | Reads the tag after every row ([Stream.cc][poppler-stream] L2245–2250) | T4Options bit 0, tag after EOL | Tag after each EOL ([scfd.c][gs-scfd] L419–433) |
| EOLs when `EndOfLine` is false | Skipped before every row ([faxmodule.cpp][pdfium-fax] L510–522, L645) | Any run of zeros, and any EOL, is skipped between codes ([filter-fax.c][mu-fax] L605–627) | Searched for after each row ([Stream.cc][poppler-stream] L2210–2227). A stream that starts with an EOL turns `endOfLine` on (L1879–1887) | `SYNC_EOL` scans for them ([tif_fax3.h][lt-fax3h] L403–437) | Accepted (L413–433) |
| `EndOfLine` true, no EOLs | Decodes normally | Warns, then eats bits looking for an EOL; "initial EOL not found" ([filter-fax.c][mu-fax] L573–584) | Eats bits until it finds an EOL (L2212–2216) | Retries without EOLs, with a warning ([tif_fax3.c][lt-fax3c] L437–447) | Error: "EOL is required, but none is present" ([scfd.c][gs-scfd] L446) |
| `EncodedByteAlign` | After each row and its EOL. Turns itself off for the rest of the image if a padding bit is 1 ([faxmodule.cpp][pdfium-fax] L668–682) | Only when `EndOfLine` is false: aligns before each row ([filter-fax.c][mu-fax] L737–744) | Aligns after a row unless an EOL was just read ([Stream.cc][poppler-stream] L2229–2239). With `EndOfLine` false it doesn't look for EOLs (L2201–2210) | T4Options bit 2: "fill bits … such that EOL always ends on a byte boundary". Nothing for Group 4 | Only when `EndOfLine` is false ([scfd.c][gs-scfd] L409–410) |
| `Columns` | Default 1728. The decoder uses `Columns` and draws `Width`: it fails when `Columns` < `Width` ([fpdf_parser_decode.cpp][pdfium-decode] L338–353; [cpdf_dib.cpp][pdfium-dib] L506–520) | Default 1728 ([pdf-stream.c][mu-stream] L149–158). Reads the rows at `Width`'s stride, so another `Columns` shears the picture **(tested)** | Default 1728 (L301–325) | ImageWidth | `Columns` |
| `Rows` | Validated, not used to stop: rows are read until `Height` ([faxmodule.cpp][pdfium-fax] L715–727; [scanlinedecoder.cpp][pdfium-scan] L32–52) | Stops after `Rows` only when `EndOfBlock` is false ([filter-fax.c][mu-fax] L725–726) | Same as MuPDF ([Stream.cc][poppler-stream] L2208) | RowsPerStrip | Same as MuPDF ([scfd.c][gs-scfd] L93) |
| `EndOfBlock` | Ignored. EOFB decodes as one white row, then decoding goes on until `Height` (inference from L466–475) | EOFB or RTC (2 or 6 EOLs) always ends the data ([filter-fax.c][mu-fax] L678–686) | Looks for EOFB or RTC after an EOL only when `EndOfBlock` is true (L2253–2280) | RTC and EOFB end a strip | "the decoder should always check for the EOD sequence, regardless of EndOfBlock" ([scfd.c][gs-scfd] L414–433) |
| `BlackIs1` | Inverts the row ([faxmodule.cpp][pdfium-fax] L683–685) | Inverts unless set (L691–700) | XOR 0xff (L2359–2361) | PhotometricInterpretation | Sets the fill byte (L401) |
| `DamagedRowsBeforeError` | Not read | Not read | Stored, never used ([Stream.cc][poppler-stream] L341, L1809) | — | Parsed; "Substitute undamaged data … NOT IMPLEMENTED YET" ([scfd.c][gs-scfd] L474–486) |
| Uncompressed mode | Skips the 3 `xxx` bits and reads on ([faxmodule.cpp][pdfium-fax] L466–475) | Throws "uncompressed data in faxd"; the file says "TODO: uncompressed" ([filter-fax.c][mu-fax] L30, L414, L453, L552) | No code for it, so "Bad 2D code" (inference) | "Uncompressed data (not supported)" ([tif_fax3.c][lt-fax3c] L340–352) | Returns an error; the real routine is disabled: "(Not tested: no sample data available!)" ([scfd.c][gs-scfd] L972–979) |

- **The first 2-D row** is coded against a white reference in every decoder:
  - pdfium fills its reference row with white on rewind ([faxmodule.cpp][pdfium-fax] L636–641);
  - MuPDF clears its reference buffer ([filter-fax.c][mu-fax] L840–841);
  - poppler starts with `codingLine[0] = columns`, one white run ([Stream.cc][poppler-stream] L1872–1877).
- **Fill bits.** Every decoder skips zero runs before an EOL, so T.4 fill needs no flag (references above).
- **`EncodedByteAlign`: what is aligned (tested, section 1.4):**
  - `K` < 0: each row's code starts on a byte boundary. issue5726.pdf is such a file (section 2.3), and the three engines decode it identically.
  - `K` = 0 without EOLs: each row starts on a byte boundary. This is TIFF's Modified Huffman (Compression 2).
  - `K` = 0 with EOLs, two layouts:
    - TIFF fill bits: the EOL ends on a byte boundary.
    - Padding after the row: the EOL starts on a byte boundary, as in issue5592.pdf.
    - poppler's comment names both layouts: "Adobe apparently doesn't do byte alignment after EOL markers … `xx:x0:01:yy:yy` … `xx:00:1y:yy:yy`" ([Stream.cc][poppler-stream] L2229–2236). All three engines decode both.
  - `K` > 0 with EOLs, two layouts:
    - TIFF fill bits: the EOL ends on a boundary and the tag bit follows.
    - Ghostscript's encoder, which follows Adobe's PostScript filter: it pads so that EOL and tag bit together end on a boundary, so the row data starts on one ([scfe.c][gs-scfe] L285–311).
    - Only the second layout matches the spec's "the line begins on a byte boundary" (inference). It breaks pdfium and pdf.js: they align after the EOL and take a 0 tag bit for padding.

### 1.3 What decoders do with errors and short data

- **MuPDF stops at the first error.**
  - An overlong run throws "overflow in 1d faxd" ([filter-fax.c][mu-fax] L414–420). The `error:` path emits the row decoded so far and ends the stream (L759–776).
  - The image layer pads the missing samples with 0, "padding truncated image" ([image.c][mu-image] L697–702). In DeviceGray, 0 is black.
- **pdfium and pdf.js end the row and continue.**
  - A run past `Columns` or a bad code ends the row, which stays white from there ([faxmodule.cpp][pdfium-fax] L544–558, L347–357). The next row is read from wherever the bits are.
  - When the data runs out, the scanline is empty. pdfium fills such a line with 0 ([cpdf_dib.cpp][pdfium-dib] L1199–1203), and pdf.js leaves its buffer at zero ([decoder.cpp][jbig2-decoder] L78–88).
- **poppler "plows on".**
  - It logs "CCITTFax row is wrong length" and clamps the run ([Stream.cc][poppler-stream] L1896–1903). A bad code fills the rest of the row white (L2170–2175).
  - It resynchronizes at the next EOL only when `EndOfLine` is true. Its comment explains: "the 'just plow on' technique tends to work better otherwise" (L2284–2299).
  - Rows the stream doesn't deliver are filled with `EOF` bytes, all 1 bits ([Stream.cc][poppler-stream] L672–678), which is white in DeviceGray (inference).
- **libtiff repairs and counts.**
  - `CLEANUP_RUNS` truncates a long row or pads a short one with white, with "Line length mismatch" or "Premature EOL" ([tif_fax3.h][lt-fax3h] L443–470).
  - It gives up after a threshold of such errors ([tif_fax3.c][lt-fax3c] L468–497). It zeroes the rows it can't decode, which is white in its convention (L514–520).

### 1.4 Where the engines agree and differ (tested)

A 1001 × 301 scanned-text bitmap (width not a multiple of 8) and a 2550 × 3300 page were encoded by Pillow 13.0.0 with libtiff 4.7.2, embedded with chosen `DecodeParms`, and rendered at one pixel per sample. pdf.js's decoded image was compared instead of a render.

| Case | MuPDF 1.28.6 | pdfium 159.0.8149.0 | pdf.js 6.5.438 |
|---|---|---|---|
| Group 4 (`BlackIs1` true and false), Group 3 1D, Group 3 2D, fill bits with `EncodedByteAlign` true or false, Modified Huffman as `K 0` with `EncodedByteAlign`, EOLs with `EndOfLine` false, no `Rows`, `Rows` > `Height`, `Rows` < `Height` with `EndOfBlock` true, 64 random bytes after EOFB, `EndOfBlock` false with and without EOFB | exact | exact | exact |
| `Rows` = `Height`/2, `EndOfBlock` false | stops; lower half black | whole image | whole image |
| `Height` = 2 × coded rows | lower half black | lower half black | lower half black |
| Data cut at half | black below | black below | black below |
| 4 bytes changed at 40% | stops ("overflow in 2d faxd"); black below | reads on; noise below | as pdfium |
| `Width` = `Columns` − 8 | rows sheared | cropped, exact | cropped, exact |
| `Width` = `Columns` + 8 | sheared, padded | image not drawn | drawn, 8 columns from padding |
| `Columns` missing (1728 used) | garbage | garbage | garbage |
| `EndOfLine` true on Group 4 or Modified Huffman data | all black | exact | exact |
| Group 3 2D, EOL + tag padded to a byte boundary, `EncodedByteAlign` true | exact | wrong from row 1 (68,490 pixels) | as pdfium |
| Same data, `EncodedByteAlign` false | exact | exact | exact |
| 16 CCITT XObjects from 9 pdf.js test files (section 2.3); pdf.js not compared on the 4 stencil masks | identical to each other, pixel for pixel | | |

---

## 2. Where CCITT images come from

### 2.1 Writers and their parameters

- **Ghostscript's pdfwrite** sets `MonoImageFilter` to `/CCITTFaxEncode` in every `PDFSETTINGS` preset ([VectorDevices.rst][gs-vector] L569–571).
  - It writes `K -1` and `BlackIs1 true`, `Columns` = `Width`, and `Rows` only when `EndOfBlock` is false ([gdevpsdi.c][gs-psdi] L309–320).
  - So by default: Group 4, black as 1, EOFB, no `Rows`. Its other choices for 1-bit images are Flate, LZW and Brotli (L246–251); it has no JBIG2 encoder (inference).
- **libtiff's tiff2pdf** passes a single-strip Group 4 TIFF through unchanged ([tiff2pdf.c][lt-t2p] L2140–2147).
  - It writes `/K -1`, `/Columns`, `/Rows`, and `/BlackIs1 true` unless the TIFF is WhiteIsZero (L1712–1728, L6935–7013).
- **Tesseract's PDF renderer** writes 1-bit pages as Group 4 with `/K -1 /Columns`, no `Rows`, no `BlackIs1` ([pdfrenderer.cpp][tess-pdf] L747–757, L821–834).
- **OCRmyPDF** converts "monochrome images to CCITT G4" in every run ([optimizer.md][ocr-opt] L49–54).
  - It uses JBIG2 instead when an encoder is installed ([jbig2.md][ocr-jbig2] L12–14), each image "encoded independently … No symbol dictionary (JBIG2Globals) is used" ([optimize.py][ocr-optpy] L583).
  - It leaves Group 3 images alone: "pikepdf doesn't support Group 3 yet" (L186–193).
- **MuPDF's image rewriter** encodes 1-bit images as Group 4.
  - It writes `K -1`, `Columns` and `Rows`, and keeps whichever of the two polarities is smaller, setting `BlackIs1` only when that is more than 15 bytes smaller ([pdf-image-rewriter.c][mu-rewriter] L539–590). Its encoder ends with EOFB ([encode-fax.c][mu-encfax] L274–275).
- **Producers in pdf.js's test files** (section 2.3): Ghostscript 9.10, Acrobat Distiller 8.1, QuarkXPress 7.3, iText 5.5.0, PDFCreator 1.9.1 and PDF::API2. PDF::API2 wrote a library scan with `K -1` and `EncodedByteAlign` true.
  - A 2026 pdf.js bug report gives "`/K -1 /Columns 3308 /BlackIs1 true`" as "what Ghostscript 9.27 emits for scanned 1-bit pages" ([pdf.js #21352][pdfjs-21352]; a report, not a source).

### 2.2 CCITT versus JBIG2

- **The standard.** "JBIG2 provides considerably better compression than the existing CCITT standard" ([ISO 32000-1][iso32000-1] §7.4.7, p. 32).
- **Writers fall back to CCITT.** OCRmyPDF: "If JBIG2 encoding is not available, lower quality CCITT encoding will be used" ([jbig2.md][ocr-jbig2] L12–14). Ghostscript and Tesseract write only CCITT for 1-bit images (section 2.1).
- **No statistics.** I found no survey of how often each appears in PDFs at large (section 9.6).
- **In PdfOmnibus's corpus** (pdf.js's test files of at most 100 KB), 12 files of 889 hold CCITT data **(tested)**.
  - Most of those images are stencil masks, many of them inline images. Ghostscript writes bitmap glyphs this way: `/IM true … /D[1 0] /F/CCF /DP<</K -1 /Columns 39>>`.
  - The JBIG2 files outnumber them, but most are JBIG2 conformance bitmaps added in 2026, so the count says nothing about use.

### 2.3 CCITT files in pdf.js's test corpus

| File | What it exercises |
|---|---|
| `ccitt_EndOfBlock_false.pdf` ([PR 8901][pdfjs-8901]) | 81 × 26 (odd width), `K` -1, 0 and 1, each with `EndOfBlock` true and false, `Rows` 26 |
| `images_1bit_grayscale.pdf` | Group 4, `BlackIs1` true and false, plus an inline image mask with `/CCF` and a `/CS /G` it shouldn't have |
| `perf_codecs_ccitt.pdf` (benchmark) | 2550 × 3300 Group 4, `BlackIs1` true, `Rows` 3300; byte-identical to libtiff's encoding (section 6.5) |
| `issue4379.pdf` | Stencil mask, Group 4, `Rows` 800, iText 5.5.0 |
| `issue1985.pdf` | Stencil mask, Group 4, `/Decode [1 0]`, QuarkXPress 7.3 |
| `issue13372.pdf`, `issue13561_reduced.pdf` | Stencil masks, Group 4, no `Rows`; Ghostscript 9.10 and Acrobat Distiller 8.1 |
| `bug1001080.pdf`, `issue14999_reduced.pdf`, `issue19532.pdf`, `issue4706.pdf` | 1 to 20 inline stencil masks each, `/F/CCF /DP<</K -1 /Columns n>>`, mostly `/D[1 0]` |
| `bug1020226.pdf` | A 184-byte file whose inline `/CCF` image is cut off |
| `issue5592.pdf` (link, [PR 5597][pdfjs-5597]) | Two 1728 × 2236 fax pages: `K` 0, `EncodedByteAlign` true, `EndOfLine` false, yet an EOL before every row, padded to start on a byte |
| `issue5726.pdf` (link, [PR 5729][pdfjs-5729]) | 3071 × 4724 scan: `K` -1 with `EncodedByteAlign` true (each row starts on a byte), `Columns` 3071, `BlackIs1` false |
| `poppler-90-0-fuzzed.pdf` ([PR 14350][pdfjs-14350]) | Corrupt CCITT data that made pdf.js loop forever; used by a unit test |

The two link files' MD5s match the manifest ([test_manifest.json][pdfjs-manifest]).

---

## 3. What other redaction tools do with CCITT images

### 3.1 MuPDF and PyMuPDF

- **The code path.** As for JPEG ([jpeg-redaction.md][pl-jpeg] §2.1), an image partly under an area is decoded whole to a pixmap ([pdf-clean.c][mu-clean] L653). It is cleared, and made into a new image with no compressed buffer (L943–957).
- **(tested)** PyMuPDF 2.2 redacted part of a 2550 × 3300 Group 4 image of 77,998 bytes:
  - The result had `BitsPerComponent` 1, no `/Filter`, an empty `DecodeParms` and 1,052,700 bytes.
  - `DeviceGray` became `[/ICCBased …]` with MuPDF's sGray profile. With `deflate=True` it became `/FlateDecode`, 94,851 bytes.
  - The cleared pixels were white.
- **A Group 4 encoder is there but unused.** MuPDF's rewriter has one (section 2.1); its redaction code doesn't call it (inference from [pdf-clean.c][mu-clean]).

### 3.2 iText pdfSweep

Read at pdfSweep `9cea41ec`, iText `a32096e7`. Not run.

- **The direct path.** `CCITTFaxDecode` isn't in pdfSweep's list of filters excluded from direct cleaning ([PdfCleanUpFilter.java][sw-filter] L96–97). So a CCITT image in DeviceGray, or without a colour space (stencils), takes it (L108–114, L443–467).
- **Clearing.** `processImageDirectly` reads the decoded samples and sets those in each rectangle to 0 (L568–620): black in DeviceGray, painted in a stencil with `Decode [0 1]` (inference).
- **Writing.** `setData` removes `/Filter` and `/DecodeParms` ([PdfStream.java][it-stream] L319–323). The samples then go back through `getImageBytes` and `ImageDataFactory`, so the image is written anew without CCITT (inference).
- **iText's decoder** ([CCITTFaxDecodeFilter.java][it-ccitt] L40–100):
  - It uses `Width` and `Height`, `K`, `BlackIs1` and `EncodedByteAlign`. It ignores `Columns`, `Rows`, `EndOfLine`, `EndOfBlock` and `DamagedRowsBeforeError`.
  - For `K` ≥ 0 it decodes as Group 3, then again as Modified Huffman, and keeps whichever had fewer failures.

### 3.3 Acrobat

Adobe documents nothing about how image encodings are treated under redaction. Its help pages were not reachable before ([redaction.md][pl-redaction] §9).

---

## 4. How CCITT redactions can leak

### 4.1 Pixels no viewer shows

- **Bytes after EOFB.** No engine shows them: 64 random bytes after EOFB changed nothing in any of the three **(tested)**. A tool that copies the stream copies them (inference).
- **Rows past `Height`.**
  - Every decoder stops at `Height` (section 1.2). A stream can carry more rows than the image shows (inference).
  - Rows past `Rows` but within `Height` are another case: with `EndOfBlock` false they show in pdfium and pdf.js and not in MuPDF **(tested)**.
- **Columns past `Width`.** pdfium and pdf.js crop a wider `Columns` to `Width` without a sign **(tested)**.
- **The plan already drops them (inference).** It re-encodes exactly `Width` × `Height` decoded samples and ends at its own EOFB.

### 4.2 Two-dimensional coding

- **What a 2-D row encodes.** Its changing elements are coded relative to the row above: vertical mode codes a1 − b1 in −3 … 3, and pass mode skips to b2 ([T.6][t6] §2.2.3–2.2.4; [T.4][t4] §4.2.1.3).
- **Why copying codes leaks (inference).** Suppose a tool cleared rows, re-coded only those, and copied the codes of the rows below.
  - Then the row below the area would be decoded against the cleared row, which garbles it.
  - Worse, its codes still give positions relative to the original row. With the row's true pixels known, the cleared row's changing elements could be recovered within ±3 pixels wherever vertical mode was used.
- **Group 3 2-D limits it, not to zero (inference).** Every `K`-th row is 1-D and independent, so only the rows up to the next 1-D row are affected.
- **The plan codes every row again from samples,** so no old code survives.

### 4.3 The paper, `BlackIs1`, `/Decode` and stencils

- **Three steps from bit to colour.** `BlackIs1` maps CCITT colours to samples, `/Decode` maps samples to colours, and `ImageMask` turns samples into paint or no paint (Table 11; §8.9.6.2).
- **The paper is a sample value (inference).**
  - DeviceGray with the default `Decode` takes sample 1. That is a CCITT white run when `BlackIs1` is false, and a black run when it is true.
  - A stencil takes the "not painted" sample, which `ImageRedaction` already computes.
- **The encoder's rule (inference).** It codes a pixel as CCITT black exactly when its sample equals `BlackIs1 ? 1 : 0`.
- **(tested)** Pillow's default Photometric 1 (BlackIsZero) writes the picture's black as CCITT white. Embedded with `BlackIs1 true`, it shows correctly in all three engines, as TIFF 6.0 requires: "if the PhotometricInterpretation is BlackIsZero, the TIFF reader must reverse the meaning of white and black" ([TIFF 6.0][tiff6] p. 50).

### 4.4 Alternates, OPI, thumbnails, metadata

`ImageRedaction` already drops `/Alternates`, `/OPI` and `/Metadata` from a cleared image, and document cleanup removes page thumbnails ([redaction.md][pl-redaction] §8.1). Nothing here is specific to CCITT.

### 4.5 Later: JBIG2 and its shared dictionaries

- **The parameter.** `JBIG2Globals` is "A stream containing the JBIG2 global (page 0) segments", such as the symbol dictionary ([ISO 32000-1][iso32000-1] Table 12, pp. 32–33).
- **The leak (inference).** Several images can share one such stream. Redacting one page's image would leave the redacted words' glyph bitmaps in a dictionary other pages still use.
- **For a JBIG2 phase.** The dictionary would have to be rebuilt or the images recoded. OCRmyPDF avoids sharing dictionaries today ([optimize.py][ocr-optpy] L583).

---

## 5. Writing the result

### 5.1 Group 4 versus Flate (tested)

1-bit samples with 1 = white, as DeviceGray stores them. Flate by Python's zlib at levels 6 and 9; .NET's `Optimal` is close to level 6 (inference). Group 4 by Pillow 13.0.0 with libtiff 4.7.2, in both polarities.

| Image | Raw | Group 4, paper = CCITT white | Group 4, paper = CCITT black | Flate 6 / 9 | Other |
|---|---|---|---|---|---|
| Synthetic text page, 2550 × 3300 | 1,052,700 | 75,887 | 78,916 | 101,459 / 99,983 | G3 2D 140,043; G3 1D 189,601; MH 185,351 |
| Same with scanner noise | 1,052,700 | 77,998 | 80,978 | 111,812 / 109,817 | G3 2D 141,265; G3 1D 189,977 |
| `perf_codecs_ccitt.pdf`, 2550 × 3300 | 1,052,700 | 37,256 | 37,347 (as in the file) | 30,800 / 30,797 | |
| `issue5726.pdf`, library scan, 3071 × 4724 | 1,814,016 | 105,626 | 109,640 | 225,613 / 218,839 | file: 107,744 (Group 4, byte-aligned rows) |
| `issue5592.pdf`, fax page, 1728 × 2236 | 482,976 | 58,985 | 61,150 | 80,469 / 80,487 | file: 92,789 (Group 3 1D with EOLs) |

- **Keeping the source's `BlackIs1`** costs up to 4% against the better polarity. MuPDF picks the smaller one (section 2.1).
- **Group 3 to Group 4.** Re-encoding a Group 3 source as Group 4 shrinks it by a third or more.

### 5.2 Viewers and `BlackIs1`

- **(tested)** Both polarities, at 1001 × 301 and 2550 × 3300, render exactly in MuPDF, pdfium and pdf.js. So do the two images of `images_1bit_grayscale.pdf`, one with each `BlackIs1`.
- **poppler** XORs each byte with 0xff for `BlackIs1` ([Stream.cc][poppler-stream] L2359–2361; not run).

### 5.3 PDF/A

- **PDF/A-1.** Its only filter rule is "The LZWDecode filter shall not be permitted" (ISO 19005-1 rule 6.1.10-1, [veraPDF PDF/A-1 rules][vera-1]).
- **PDF/A-2 and -3.** "All standard stream filters listed in ISO 32000-1:2008, 7.4, Table 6 may be used, with the exception of LZWDecode" (rule 6.1.7.2-1). The test condition lists `CCITTFaxDecode`, and inline images may use `/CCF` (6.1.7.2-2) ([veraPDF PDF/A-2 and -3 rules][vera-23]).
- **PDF/A-4.** The same wording against ISO 32000-2 Table 6 (rule 6.1.6.2-1, [veraPDF PDF/A-4 rules][vera-4]).
- **So** writing Group 4 keeps a PDF/A file valid, as Flate does.

### 5.4 What to write

- **Parameters:**
  - `K -1`;
  - `Columns` = `Width` and `Rows` = `Height`, both written, as tiff2pdf and MuPDF do;
  - `BlackIs1 true` only when the source had it;
  - no `EncodedByteAlign`, no `EndOfLine`, no `DamagedRowsBeforeError`;
  - `EndOfBlock` left at its default, true.
- **The stream:** rows coded back to back, then EOFB, then zero bits to the byte ([T.6][t6] §2.4.1.1–2.4.1.2). That is what libtiff, MuPDF and Ghostscript write.
- **Why every reader agrees on it:**
  - pdfium and pdf.js ignore `EndOfBlock` and stop at `Height`;
  - MuPDF, poppler and Ghostscript stop at EOFB;
  - `Rows` = `Height` removes the one disagreement (section 1.4).

---

## 6. libtiff and Pillow as a test reference

### 6.1 PDF parameters and TIFF tags

| PDF | TIFF ([TIFF 6.0][tiff6] §10–11) | libtiff's writer |
|---|---|---|
| `K` < 0 | Compression 4 (T.6). T6Options bit 1 "uncompressed mode is allowed" | EOFB at the end of each strip ([tif_fax3.c][lt-fax3c] L2628–2640) |
| `K` = 0, EOLs | Compression 3, T4Options bit 0 clear | An EOL before each row, none after the last, and no RTC: "The default format is Class/F-style w/o RTC" (L1869–1877, L2419–2422) |
| `K` > 0 | Compression 3, T4Options bit 0 set ("2-dimensional coding") | EOL plus tag before each row. K is 4 above 150 dpi, otherwise 2 (L1358) |
| `EncodedByteAlign`, `K` ≥ 0 with EOLs | T4Options bit 2: "fill bits have been added as necessary before EOL codes such that EOL always ends on a byte boundary" (p. 52) | Pads so the EOL ends on a byte (L1262–1290) |
| `K` = 0, `EncodedByteAlign`, no EOLs | Compression 2 (Modified Huffman): "New rows always begin on the next available byte boundary. No EOL code words are used … RTC is not used" (p. 44) | |
| `BlackIs1` true | PhotometricInterpretation 1 (BlackIsZero), which reverses CCITT white and black (p. 50) | |
| `BlackIs1` false | PhotometricInterpretation 0 (WhiteIsZero), "the 'normal'" one (p. 50) | |
| (always MSB first) | FillOrder 1 | |

So a PDF made from libtiff's Group 3 data says `EndOfLine true`, `EndOfBlock false` and `Rows`. The data has no RTC, so with `EndOfBlock` true it would end only where the data ends.

### 6.2 What TIFF can't represent

- **Group 4 with `EncodedByteAlign`.** T.6 coding in TIFF has "no provisions for fill codes or explicit end-of-line indicators" ([TIFF 6.0][tiff6] p. 52).
  - **(tested)** libtiff failed on issue5726's data at line 1. iText decodes such data through a flag of its own ([CCITTFaxDecodeFilter.java][it-ccitt] L86–89).
- **Group 3 without EOLs** (`K` ≥ 0 with neither EOLs nor alignment). libtiff's `FAXMODE_NOEOL` is a pseudo-tag that isn't stored in the file; its reader falls back to it with a warning ([tif_fax3.c][lt-fax3c] L437–447).
- **Ghostscript's `K` > 0 alignment** (EOL plus tag on a byte boundary, section 1.2).
- **FillOrder 2.** PDF has no fill order, so such data must be bit-reversed byte by byte before embedding (inference from [TIFF 6.0][tiff6] pp. 50–51).
- **Several strips.** Each strip "must each start as fresh, independent encodings" (p. 51), and a Group 4 strip ends in EOFB. Strips can't be concatenated into one PDF stream; tiff2pdf passes Group 4 through only from a single strip ([tiff2pdf.c][lt-t2p] L2140–2147).

### 6.3 Pillow: writing each coding and getting the strip

- **The compression names.** `"group3"`, `"group4"` and `"tiff_ccitt"` (Compression 2) are save options, "valid only with libtiff installed" ([image-file-formats.rst][pil-docs] L1425–1446; [TiffImagePlugin.py][pil-tiff] L140–142).
- **Options for Group 3:**
  - T4Options isn't one of Pillow's core libtiff tags ([TiffTags.py][pil-tags] L519–563). It still reaches libtiff from `tiffinfo={292: 1}` (2D), `{292: 4}` (fill bits) or `{292: 5}` (both) **(tested)**. libtiff read each file back to the same picture.
- **Photometric.**
  - Mode `"1"` is written with Photometric 1 ([TiffImagePlugin.py][pil-tiff] L1776).
  - With `tiffinfo={262: 0}`, Pillow inverts the image before writing, so the picture stays the same (L1953–1954). That gives the other CCITT polarity.
- **One strip.** Pass `strip_size=1 << 30`, or `tiffinfo={278: height}` (L1968–1980; [docs][pil-docs] L1441–1446).
- **The bytes.** Open the result and read `tag_v2[273]` (StripOffsets) and `tag_v2[279]` (StripByteCounts); the strip is exactly what goes between `stream` and `endstream` **(tested)**.
- **What each output looks like (tested):**
  - Group 3 1D starts `000000000001` with no fill;
  - Group 3 with fill bits starts `0000 000000000001`, so the EOL ends on the second byte;
  - Group 4 ends `…00 10 01` when EOFB happens to fall on a byte.

### 6.4 Decoding PDF data with libtiff

- **The wrapper.** A minimal TIFF with one strip (Compression 4, 3 or 2 chosen from `K`, `EndOfLine` and `EncodedByteAlign`) lets Pillow decode a PDF's CCITT stream through libtiff.
- **(tested)** It matched the engines on 12 of the 16 corpus images: every Group 4 image but one, and three of the four Group 3 images of `ccitt_EndOfBlock_false.pdf`.
  - It failed where TIFF has no equivalent: issue5726 (Group 4 with aligned rows) and issue5592 (EOLs under `EndOfLine` false, wrapped as Modified Huffman).
  - It also disagreed on that file's `K 0`, `EndOfBlock true` image, which the engines decode identically.

### 6.5 libtiff's encoder as a bit-exact oracle

- **Why it works.** T.6 fixes the mode for every changing element ([T.6][t6] §2.2.4), so two conforming encoders should write the same bits (inference). T.6 allows one variation in its note on pass mode.
- **(tested)** Each Group 4 XObject in the corpus was decoded by MuPDF and re-encoded by Pillow in both polarities:
  - `perf_codecs_ccitt.pdf`, `issue4379.pdf` (iText 5.5.0), `issue13372.pdf` (Ghostscript 9.10), `issue1985.pdf` (QuarkXPress 7.3) and both images of `images_1bit_grayscale.pdf` came out byte-identical in the polarity the file used.
  - `issue13561_reduced.pdf` (Acrobat Distiller 8.1) did not.

---

## 7. The planned design against the evidence

| Point of the plan | Verdict | Evidence |
|---|---|---|
| Decode T.4 1D, 2D and T.6 to 1-bit samples | Confirmed; refuse uncompressed mode | §1.2: no viewer decodes it |
| Clear the reached pixels to the paper | Confirmed: the paper is a *sample*; `BlackIs1` decides its CCITT colour | §4.3 |
| Re-encode the whole image | Confirmed; required, not only convenient | §4.1, §4.2 |
| Write Group 4 (`K -1`) | Confirmed; usually smaller than Flate, PDF/A-safe | §5.1, §5.3 |
| Keep the image's `BlackIs1` | Confirmed; up to 4% larger than the better polarity | §5.1 |
| (not in the plan) the other parameters | **Add: `Columns` = `Width`, `Rows` = `Height`, EOFB; drop `EncodedByteAlign`, `EndOfLine`, `DamagedRowsBeforeError`** | §5.4 |
| (not in the plan) where viewers disagree | **Add: refuse those images (remove whole, report)** | §1.4, §9.2 |
| (not in the plan) stencils | **Add: most CCITT images in the corpus are stencil masks, many inline** | §2.2, §2.3 |

---

## 8. Method

- **Standards.**
  - ISO 32000-1 from Adobe's free copy, read with `pdftotext`. PDF 2.0's Table 11 from the pdf-raku extraction, commit `df304246`.
  - ITU-T T.4 (07/2003) and T.6 (11/88) from itu.int. TIFF 6.0 from the copy itu.int hosts.
  - The PDF/A rules from veraPDF's validation-profile wiki.
- **Source code**, fetched at fixed commits:
  - pdfium `98cc8bd1` and `66ed17ef`; pdf.js `1ddb90f6`, and `3a797317` for the old decoder; pdf.js.jbig2 `5588b233`;
  - MuPDF `0aefc5fd`; poppler `e0dc1fe3`; libtiff `6e8f985d`; Ghostscript `2cde312f`;
  - iText `a32096e7`, pdfSweep `9cea41ec`; Pillow `ed0ca1c4`; Tesseract `fe4a1552`; OCRmyPDF `7b7707bc`.
- **Test files.**
  - pdf.js's test PDFs: the corpus copies PdfOmnibus's `tools/corpus` uses (tag v6.5.438), plus `issue5592` and `issue5726` from their archive.org links.
  - Every CCITT image was found with pypdf 7.2.0, both XObjects and inline images in content streams.
- **Tests**, Python and Node scripts in a scratch directory, not kept in the repository:
  1. **Pillow 13.0.0 (libtiff 4.7.2).**
     - Drew a 1001 × 301 text bitmap with noise and two 2550 × 3300 pages.
     - Saved each as `group4` (Photometric 1 and 0), `group3` (T4Options 0, 1, 4, 5) and `tiff_ccitt`, in one strip. Took the strip bytes.
     - Built one-image PDFs with the `DecodeParms` of section 1.4, and variants that change bytes, cut the data, add bytes, and change `Rows`, `Columns`, `Width`, `Height`, `EndOfLine` and `EncodedByteAlign`.
  2. **The second Group 3 2D layout.** Built by moving the EOLs in libtiff's 2D output so each EOL plus tag bit ends on a byte.
  3. **Rendering.** Each PDF went through MuPDF 1.28.6 (PyMuPDF 2.2, `get_pixmap` at 72 dpi, gray) and pdfium 159.0.8149.0 (pypdfium2 5.15.2, scale 1, gray). pdf.js 6.5.438 (pdfjs-dist legacy build, `getOperatorList` and the image object) gave the decoded image.
  4. **Comparisons.** Results were compared with the source bitmap and with each other, pixel by pixel. Rows the data didn't cover were read as band averages.
  5. **Corpus images.** Each was rebuilt as a one-image PDF from its raw stream and decoded in the three engines and through libtiff (section 6.4). Then it was re-encoded by Pillow and compared byte for byte.
  6. **PyMuPDF 2.2.** `apply_redactions(images=PDF_REDACT_IMAGE_PIXELS)` on the 2550 × 3300 Group 4 page, saved with and without `deflate`.
  7. **Sizes.** zlib levels 6 and 9 and Pillow's codings on the same samples.
- **Not run:** poppler, Ghostscript, pdfSweep, Acrobat.
- **PdfOmnibus.** `src/PdfOmnibus/Redaction/ImageRedaction.cs`, `src/PdfOmnibus/PdfPage.Redaction.cs`, `src/PdfOmnibus/Filters/StreamFilters.cs`, `src/PdfOmnibus/Images/Ccitt` and `tools/fixtures/make_ccitt_fixtures.py`, from the working tree of 2026-12-03, read in part.

---

## 9. Recommendation for PdfOmnibus

### 9.1 Decoder

Rules for decoding any CCITT stream, matching the majority of the decoders in section 1.2, with the pdfium/pdf.js family counted once:

- **`K`.** Negative means T.6, zero T.4 1-D, positive T.4 mixed. For `K` > 0, read a tag bit at the start of every row, after the EOL when there is one.
- **EOLs.**
  - Skip zero fill and an EOL before any row, whatever `EndOfLine` says (Table 11: "shall always accept").
  - Don't require EOLs when `EndOfLine` is true; record that they were missing (section 9.2).
- **`EncodedByteAlign`.**
  - When rows have no EOL (`K` < 0, or `K` = 0 without EOLs), start each row on a byte boundary.
  - When they have EOLs, skip the zero fill before the EOL and don't align after it (MuPDF, poppler, Ghostscript). This decodes every layout of section 1.2.
- **End of data.**
  - Stop at EOFB (`K` < 0) or RTC (`K` ≥ 0) whatever `EndOfBlock` says (MuPDF, Ghostscript).
  - Also stop after `Rows` rows when `EndOfBlock` is false and `Rows` > 0 (spec, MuPDF, poppler, Ghostscript).
  - Ignore `Rows` when `EndOfBlock` is true.
- **Rows out.** Return exactly `Height` rows of `Columns` pixels, each padded to a byte. Drop rows past `Height`.
  - Rows the data doesn't reach become sample 0, as in MuPDF, pdfium and pdf.js.
- **Polarity.** CCITT black becomes 1 when `BlackIs1` is true, 0 otherwise.
- **`Columns`.** Default 1728. Width limit 65,535, as pdfium.
- **Errors.**
  - An invalid code, a run past `Columns`, a premature EOL, an extension or uncompressed-mode code: report the row and kind of each.
  - For display, end the row white and go on, resynchronizing at the next EOL when the data has them (pdfium, poppler, libtiff).
- **`DamagedRowsBeforeError`.** No viewer implements it (section 1.2). A decoder that does, as Table 11 asks, shows something no viewer shows; see section 9.2 for redaction.

### 9.2 Redaction: refuse, remove the image whole, and say why

A redaction must leave the picture outside the areas as every viewer showed it. So refuse every case where viewers' pictures differ, or where the decoder can't be sure of the picture:

- **Decoding errors** of any kind (section 9.1), uncompressed mode included.
- **Damaged rows**, even within `DamagedRowsBeforeError`. Table 11's substitution shows a row no viewer showed.
- **`Rows` < `Height` with `EndOfBlock` false.** MuPDF and poppler stop; pdfium and pdf.js don't. Either output changes some viewer's picture outside the area.
- **An EOFB or RTC before `Height` rows with more coded data after it.** pdfium and pdf.js read that data as rows (from code).
- **`Columns` ≠ `Width`.** This includes a missing `Columns` with `Width` ≠ 1728.
- **`EndOfLine` true and a row without an EOL.** MuPDF, poppler and Ghostscript fail where pdfium decodes.
- **`K` > 0 with `EncodedByteAlign` and EOLs, unless every EOL ends on a byte boundary.** That is libtiff's fill-bit layout, which every engine reads. In Ghostscript's layout, pdfium and pdf.js misread the 0 tag bits.
- **The stream:**
  - `BitsPerComponent` other than 1 (Table 89);
  - `CCITTFaxDecode` that isn't the last filter;
  - `Width` or `Height` over 65,535.

Data that simply ends before `Height` rows may be padded with sample 0 instead of refused. MuPDF, pdfium and pdf.js show those rows black; poppler shows them white (from code). Say so in the report.

Everything else is cleared:

- Decode, then set each reached pixel to the paper sample (or "not painted" for a stencil), as `ClearSamples` does.
- Encode every row again and write the dictionary as in section 9.3. Keep `/Decode`, `/ImageMask`, the colour space and the other keys `ImageRedaction` keeps today. Inline `/CCF` images go through `FromInline` as now.
- Report the image as cleared, and say when the source had data past its EOFB, rows past `Height` or columns past `Width` that are now gone.

### 9.3 Encoder

- **One T.6 stream for the whole image.** Code the modes as T.6 §2.2.4 says, with a single pass mode per step. Use make-up codes to 2560 and repeat the 2560 code for longer runs (T.4 §4.1.1). Write EOFB, then zero pad bits to the byte.
- **The dictionary:** `/Filter /CCITTFaxDecode` and `/DecodeParms << /K -1 /Columns W /Rows H >>`, plus `/BlackIs1 true` only if the source had it.
- **Nothing else.** No `EncodedByteAlign`, `EndOfLine`, `EndOfBlock false` or `DamagedRowsBeforeError`.
- **Determinism.** The output depends only on the samples, so the independence test of [jpeg-redaction.md][pl-jpeg] §9.4 applies unchanged: two sources that differ only inside the area must give identical streams.
- **Optional, later:** pick the smaller polarity as MuPDF does (up to 4%). This needs `BlackIs1` flipped and the samples kept.

### 9.4 Tests and fixtures

- **The generator.** `tools/fixtures/make_ccitt_fixtures.py`, in the working tree today, already writes most inputs.
  - It uses libtiff through Pillow, plus a coder of its own for what TIFF can't hold. That covers Group 4 aligned, Group 4 with EOLs, `K` > 0 without EOLs, and fill bits in libtiff's layout, which every engine reads (section 1.2).
  - Its pictures include widths over 2560 (the 2560 make-up code). Keep Pillow 13.0.0 with libtiff 4.7.2, one strip per image (section 6.3), and the `DecodeParms` of section 6.1.
- **Inputs to add:**
  - both `BlackIs1` polarities of the same picture;
  - widths not a multiple of 8, a 1 × 1 image, all-white and all-black images;
  - stencil masks with `Decode [0 1]` and `[1 0]`, also inline with `/CCF`;
  - the issue5592 layout (EOL starting on a byte under `EndOfLine` false) and Ghostscript's `K` > 0 layout (EOL plus tag ending on a byte), as decode cases and, for the latter, a refusal;
  - bytes after EOFB.
- **Refusal cases:**
  - cut data and changed bytes; an extension code `0000001111` put into a Group 4 row;
  - `Columns` ≠ `Width`; `Rows` < `Height` with `EndOfBlock` false;
  - EOFB before `Height`; `EndOfLine` true on Group 4 data.
- **Oracles independent of PdfOmnibus:**
  - libtiff decodes the inputs through the TIFF wrapper (section 6.4);
  - PdfOmnibus's Group 4 output equals Pillow's Group 4 strip for the same bitmap, byte for byte (section 6.5);
  - MuPDF and poppler renders in CI, and pdfium where available, match the expected bitmap exactly;
  - inside each area every pixel shows the paper or the overlay.
- **The corpus check.**
  - Decode every CCITT image of the 12 corpus files (section 2.2) and compare with MuPDF's decoding, pixel for pixel.
  - Redact a band across each and check that no case of section 9.2 fires on them, except `bug1020226.pdf`, which is cut off.

### 9.5 What this changes in the plan

- **Write `Columns` and `Rows` explicitly** (= `Width` and `Height`), and drop the source's other parameters.
- **Refuse the cases of section 9.2** instead of decoding them the way one viewer would.
- **Expect stencil masks, often inline,** as the common CCITT case.

The working tree of 2026-12-03 (`src/PdfOmnibus/Images/Ccitt`, `ImageRedaction.ClearFax`), read in part:

- **Already in line with this note:**
  - it refuses `Columns` ≠ `Width`, uncompressed mode and codes no table has;
  - it ends the data at EOFB or RTC whatever `EndOfBlock` says, and doesn't align after an EOL;
  - it writes `K -1`, `Columns`, `Rows` and the source's `BlackIs1`.
- **Different from section 9.2:**
  - the decoder applies `DamagedRowsBeforeError`, and the redaction path keeps the substituted rows;
  - with `Rows` < `Height` and `EndOfBlock` false, and after an early EOFB, the missing rows become sample 0 (black in DeviceGray) and are written. That changes pdfium's and pdf.js's picture outside the areas.

### 9.6 Open points

1. **poppler and Ghostscript were not run.** Their behaviour, including poppler's white fill of missing rows, is read from code.
2. **Acrobat** was not checked: neither how it decodes the ambiguous cases nor what its redaction writes.
3. **How common CCITT is** against JBIG2 and Flate in PDFs at large: no survey found.
4. **Uncompressed mode in real files:** none found. Ghostscript's authors had "no sample data".
5. **Acrobat Distiller 8.1's Group 4 stream** isn't byte-identical to libtiff's for the same picture. Which choice differs was not looked into; the oracle of section 6.5 holds only for encoders that make libtiff's choices.
6. **pdfium's behaviour after an early EOFB** (decoding the bytes that follow as rows) is read from code, not tested with data after EOFB and `Height` larger than the coded rows.
7. **Real files with Ghostscript's `K` > 0 alignment** were not found; only `K -1` appears in its pdfwrite defaults.

<!-- Link definitions -->
[iso32000-1]: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
[iso2-t11]: https://github.com/pdf-raku/PDF-ISO_32000_2-raku/blob/df30424692e87c837b0dfe63dace9621ac18d69e/resources/ISO_32000_2/Table_11-Optional_parameters_for_the_CCITTFaxDecode_filter.json
[t4]: https://www.itu.int/rec/T-REC-T.4-200307-I/en
[t6]: https://www.itu.int/rec/T-REC-T.6-198811-I/en
[tiff6]: https://www.itu.int/itudoc/itu-t/com16/tiff-fx/docs/tiff6.pdf
[vera-1]: https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Part-1-rules#rule-6110-1
[vera-23]: https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Parts-2-and-3-rules#rule-6172-1
[vera-4]: https://github.com/veraPDF/veraPDF-validation-profiles/wiki/PDFA-Part-4-rules#rule-6162-1
[pdfium-fax]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/fax/faxmodule.cpp
[pdfium-decode]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fpdfapi/parser/fpdf_parser_decode.cpp
[pdfium-dib]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fpdfapi/page/cpdf_dib.cpp
[pdfium-scan]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/scanlinedecoder.cpp
[pdfjs-ccittstream]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/ccitt_stream.js
[pdfjs-wasm]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/jbig2_ccittFax.js
[pdfjs-manifest]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/test/test_manifest.json
[pdfjs-oldccitt]: https://github.com/mozilla/pdf.js/blob/3a797317c81613b2b62fdd0e08229b1c89d91a88/src/core/ccitt.js
[pdfjs-88c2]: https://github.com/mozilla/pdf.js/commit/88c20516987a27ff339b2ede061d27afdc5ffd02
[pdfjs-a698]: https://github.com/mozilla/pdf.js/commit/a6988582d22488021734027cd05358e04a3cda05
[pdfjs-5597]: https://github.com/mozilla/pdf.js/pull/5597
[pdfjs-5729]: https://github.com/mozilla/pdf.js/pull/5729
[pdfjs-8901]: https://github.com/mozilla/pdf.js/pull/8901
[pdfjs-14350]: https://github.com/mozilla/pdf.js/pull/14350
[pdfjs-21352]: https://github.com/mozilla/pdf.js/issues/21352
[jbig2-decoder]: https://github.com/mozilla/pdf.js.jbig2/blob/5588b23388072aa4f6102380ab5b2c6747921363/src/decoder.cpp
[jbig2-docker]: https://github.com/mozilla/pdf.js.jbig2/blob/5588b23388072aa4f6102380ab5b2c6747921363/Dockerfile
[mu-fax]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/fitz/filter-fax.c
[mu-encfax]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/fitz/encode-fax.c
[mu-stream]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/pdf/pdf-stream.c
[mu-image]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/fitz/image.c
[mu-clean]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/pdf/pdf-clean.c
[mu-rewriter]: https://github.com/ArtifexSoftware/mupdf/blob/0aefc5fda2dafeca9b7d3ea9375af65c5777e4fb/source/pdf/pdf-image-rewriter.c
[poppler-stream]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/e0dc1fe37e9aa671d65d531b21f2b3bc9d526a77/poppler/Stream.cc
[lt-fax3c]: https://gitlab.com/libtiff/libtiff/-/blob/6e8f985da60953179c2fa71d2f4734a66a8abfcc/libtiff/tif_fax3.c
[lt-fax3h]: https://gitlab.com/libtiff/libtiff/-/blob/6e8f985da60953179c2fa71d2f4734a66a8abfcc/libtiff/tif_fax3.h
[lt-t2p]: https://gitlab.com/libtiff/libtiff/-/blob/6e8f985da60953179c2fa71d2f4734a66a8abfcc/tools/tiff2pdf.c
[gs-scfd]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/base/scfd.c
[gs-scfe]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/base/scfe.c
[gs-psdi]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/devices/vector/gdevpsdi.c
[gs-vector]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/doc/src/VectorDevices.rst
[it-ccitt]: https://github.com/itext/itext-java/blob/a32096e7d17b3fe7709f580e20ee71aa265529e1/kernel/src/main/java/com/itextpdf/kernel/pdf/filters/CCITTFaxDecodeFilter.java
[it-stream]: https://github.com/itext/itext-java/blob/a32096e7d17b3fe7709f580e20ee71aa265529e1/kernel/src/main/java/com/itextpdf/kernel/pdf/PdfStream.java
[sw-filter]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpFilter.java
[tess-pdf]: https://github.com/tesseract-ocr/tesseract/blob/fe4a1552cad7b466e37a5f614595d13fb0923a4a/src/api/pdfrenderer.cpp
[ocr-opt]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/docs/optimizer.md
[ocr-jbig2]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/docs/jbig2.md
[ocr-optpy]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/src/ocrmypdf/optimize.py
[pil-tiff]: https://github.com/python-pillow/Pillow/blob/ed0ca1c4ccb01c3339aaef1e3a686ce88dff042d/src/PIL/TiffImagePlugin.py
[pil-tags]: https://github.com/python-pillow/Pillow/blob/ed0ca1c4ccb01c3339aaef1e3a686ce88dff042d/src/PIL/TiffTags.py
[pil-docs]: https://github.com/python-pillow/Pillow/blob/ed0ca1c4ccb01c3339aaef1e3a686ce88dff042d/docs/handbook/image-file-formats.rst
[pl-jpeg]: jpeg-redaction.md
[pl-redaction]: redaction.md
