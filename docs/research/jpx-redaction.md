# JPEG 2000 images in redaction: what PDF embeds, how decoders differ, what can leak, what to write

**As of 2026-12-04.** Every claim links to a primary source: a standard, a tool's source code or documentation, a test file, or a CVE record.
Claims I worked out but that no source states are marked **(inference)**. Behaviours checked with a small program are marked **(tested)**: pypdfium2 5.15.2 with pdfium 159.0.8149.0, PyMuPDF 2.2 with MuPDF 1.28.6, pdfjs-dist 6.5.438 under Node 26, Pillow 13.0.0 with OpenJPEG 2.5.4 on Windows; and in an Ubuntu 24.04 container opj_decompress 2.5.0, Grok 10.0.5, JasPer 4.2.8, poppler 24.02 (`pdftoppm`, `pdfimages`), Ghostscript 10.02.1 and mutool 1.23.10 (section 8). Points I could not confirm are listed in section 9.7.

Purpose: what to know before redacting JPEG 2000 images: the decoder core (boxes, codestream, code-blocks), wavelets, components and colour, and redacting pixel by pixel.

Licences: MuPDF, Ghostscript, Grok, iText and pdfSweep are AGPL or commercial, poppler and xpdf GPL, Kakadu proprietary; this note describes their behaviour and copies no code. OpenJPEG (BSD-2-Clause), pdf.js and pdf.js.openjpeg (Apache-2.0 and BSD-2-Clause), pdfium (BSD-3-Clause), JasPer (JasPer License 2.0, MIT-style) and Pillow (MIT-CMU) are described from their code. ITU-T T.800, T.801 and T.803 are free to download; the T.803 conformance data has terms of its own (section 6.1).

---

## Top findings

1. **Decode, clear, and write Flate with PNG predictors. Don't keep any codestream bytes.**
   - A wavelet coefficient spreads over many samples: a level-5 9-7 coefficient over 219 samples in each direction (section 3.1). Editing the codestream would change pixels up to about 200 samples outside the area, and a 64 × 64 code-block at level 5 covers 2,048 × 2,048 samples.
   - Flate with PNG predictors is exact and every viewer reads it the same way. On 12 real images it is 4.4 to 92 times the original JPX (median 12). A lossless 5-3 JPX would be 0.73 to 1.14 of that (median 0.87). A lossy re-encode keeps the size but changes every pixel (section 5) **(tested)**.
2. **In a lossy JPX, the pixels outside the area already carry traces of what was inside.**
   - Two pictures that differ only inside a 128 × 32 area were each coded at 20:1. After decoding they differ by 3.5–6 levels on average within 4 pixels of the area, and by up to 14–24 levels 5–8 pixels out.
   - Smaller differences reach the edge of the picture, because rate control trims every code-block against one global threshold.
   - With fixed quantization the reach is the wavelet's (at most 2 levels); with lossless 5-3 nothing differs (section 3.2) **(tested)**.
   - So a lossy JPX can't pass the "two sources differing only inside the area give one output" test of the JPEG note. Clearing a margin removes the strong part, and only removing the image removes all of it.
3. **Every PDF engine decodes with OpenJPEG, but they wrap it differently, and that is where they differ.**
   - pdfium carries OpenJPEG 2.5.4 with 25 patches. pdf.js has used OpenJPEG compiled to WebAssembly since PR #17946 (2024-04-16); today it builds OpenJPEG master `8314119b`. MuPDF, poppler and Ghostscript link OpenJPEG too (section 2.1).
   - They read the same 9-7 data to the same samples **(tested)**. Their glue code disagrees on these points **(tested, section 2.3)**:
     - bit depths below 8 (4-bit white is 240 or 255);
     - signed samples;
     - sub-sampled components (pdfium and pdf.js may treat them as sYCC);
     - sYCC under a `/ColorSpace`;
     - opacity: SMaskInData, and an opacity channel when SMaskInData is 0;
     - `/Decode`; `ImageMask` (pdfium aborts);
     - `/Width` ≠ the codestream's width (pdfium crops a real scan to its top-left 75% in each direction);
     - component counts that don't match the colour space.
   - **Damaged data:** a codestream cut anywhere, even just its EOC marker, is drawn by none of the five engines **(tested)**.
4. **Real files use a small part of T.800.**
   - 578 JPX images in 48 real files: the pdf.js test corpus, Govdocs1 and the Internet Archive (section 1.4).
   - 86% are 9-7, all 8-bit except 6, all unsigned, none sub-sampled, none sYCC.
   - Features never seen: PPM, PPT, POC, RGN, custom precincts, the bypass code-block style.
   - Features that do occur: tiles (194 images), several layers (153), palettes (29 images, mostly Acrobat's), SOP/EPH and all code-block styles except bypass (Kakadu and `AVLT`, 3 files), ICC `colr` boxes (3 images) and EXIF/XMP `uuid` boxes.
5. **Acrobat wrote a non-conforming tile-part count that two of three decoders refuse.**
   - 98 images in 16 files declare TNsot 5 for 6 tile-parts. OpenJPEG has a workaround ("issue 254"); Grok 10.0.5 refuses 97 of them and JasPer 4.2.8 all 98 **(tested)**.
   - PdfOmnibus's decoder must not trust TNsot (section 2.4).
6. **Some content no viewer shows still travels in the file.**
   - Data after EOC, a second `jp2c` codestream, `xml` and `uuid` boxes: all five engines ignore them **(tested)**. Real files carry EXIF (camera model, firmware, archive identifiers) and XMP in `uuid` boxes.
   - An opacity channel with SMaskInData 0 is shown by MuPDF only.
   - Writing decoded samples drops all of it (section 3.3).
7. **The independent oracle is JasPer, and it disagrees on 9-7 by design.**
   - On 355 real images, JasPer matched OpenJPEG exactly on all 55 plain 5-3 images it decoded. It differed on all 176 9-7 images, by up to 9 levels, on a median 41% of samples.
   - Grok is OpenJPEG-derived and matched it, except one image.
   - The T.803 conformance codestreams may be used only for conformance testing, so download them at test time; don't commit them (section 6).
8. **The decoder is an attack surface.**
   - OpenJPEG has 82 CVEs and JasPer 101 (NVD).
   - OpenJPEG's README now says it "should be considered unmaintained", and its memory-exhaustion CVEs are still open.
   - PdfOmnibus's decoder needs hard limits checked from the headers before any allocation (section 3.5).

---

## 1. JPXDecode in PDF

### 1.1 What ISO 32000 says

- **ISO 32000-1 §7.4.9** ([ISO 32000-1][iso32000-1] pp. 35–37):
  - "This filter shall only be applied to image XObjects, and not to inline images." "The colour components in an image may have different numbers of bits per sample. Any value from 1 to 38 shall be allowed."
  - "The JPXDecode filter shall expect to read a full JPX file structure--either internal to the PDF file or as an external file." A raw codestream is therefore outside ISO 32000-1. Every engine I tested reads one **(tested)**. One real file holds 18 raw codestreams, and pdf.js's synthetic tests 12 more (section 1.4).
  - "Data used in PDF image XObjects shall be limited to the JPX baseline set of features, except for enumerated colour space 19 (CIEJab). In addition, enumerated colour space 12 (CMYK), which is part of JPX but not JPX baseline, shall be supported." NOTE 5 points to ISO/IEC 15444-2 for the baseline.
  - "Width and Height shall match the corresponding width and height values in the JPEG2000 data."
  - `ColorSpace` "shall be optional … If present, it shall determine how the image samples are interpreted, and the colour space specifications in the JPEG2000 data shall be ignored. The number of colour channels in the JPEG2000 data shall match the number of components in the colour space." An Indexed space "shall be subject to the PDF limit of 256 colours".
  - Without `ColorSpace`, the JPX data decides: the baseline spaces, CIEJab, CMYK, or "at least one ICC profile that is valid within PDF". Among several, "a conforming reader should attempt to use the one with the highest precedence and best approximation value"; if none is supported, DeviceGray, DeviceRGB or DeviceCMYK by channel count.
  - "If SMaskInData is nonzero, there shall be only one opacity channel in the JPEG2000 data and it shall apply to all colour channels."
  - "Decode shall be ignored, except in the case where the image is treated as a mask; that is, when ImageMask is true. In this case, the JPEG2000 data shall provide a single colour channel with 1-bit samples."
- **Table 89** ([ISO 32000-1][iso32000-1] pp. 206–208):
  - `BitsPerComponent` "is optional and shall be ignored if present"; the reader takes the depth from the data.
  - `SMaskInData` 0 ignores "encoded soft-mask image information". 1: "The image's data stream includes encoded soft-mask values." 2: colour "preblended with a background", plus an opacity channel. "If this entry has a nonzero value, SMask shall not be specified."
  - JPXDecode is not allowed in inline images (§8.9.7).
- **PDF 2.0 changes `/Decode`.** Its Table 87 reads: "If the image uses the JPXDecode filter and if ColorSpace is absent, the Decode array is ignored unless ImageMask is true" ([PDF 2.0 Table 87 extract][iso2-t87]). With a `ColorSpace`, `Decode` therefore applies in PDF 2.0.
  - SMaskInData 2 now reads "colour channels that have been premultiplied with an opacity channel".
  - I could not read PDF 2.0's prose of §7.4.9 (section 9.7).

### 1.2 What the JPX baseline and JP2 allow

- **The JPX baseline is clause M.9.2 of ISO/IEC 15444-2** (Annex M, the JPX file format) ([T.801 (06/2021)][t801] pp. 158–159; the same text in [T.801 (08/2002)][t801-2002] pp. 166–167):
  - **Codestream:** T.800 "and shall not require support for extensions other than the irreversible decorrelation transformation (specified in J.3.1.1.1) and non-linearity transformation (specified in Annex K)". Decorrelation is limited to array-based irreversible MCC/MCO (M.9.2.3).
  - **Colour:** at least one `colr` box from this list, with at least one APPROX ≤ 3 (M.9.2.4):
    - enumerated sRGB, sRGB-grey, ROMM-RGB, sYCC, e-sRGB or e-sYCC;
    - CIELab or CIEJab, with default or given parameters;
    - restricted ICC or any ICC.
    - Other `colr` boxes, vendor ones included, may follow.
  - **Fragmentation:** allowed, inside the file and in order (M.9.2.5).
  - **Compositing layers:** only the first is rendered, and it uses "one and only one codestream" (M.9.2.2).
  - **Opacity:** "through either direct mapping to a codestream component using either the Channel Definition box or the Opacity box, or by expansion from a palette" (M.9.2.8).
  - **Anything else** may be present if it does not "modify the visual appearance of the still image" (M.9.2.9).
  - Files claiming the baseline list `jpxb` in `ftyp`.
- **JP2** (T.800 Annex I) ([T.800 (06/2019)][t800]):
  - **`colr` methods.** METH 1 (enumerated) or 2 (restricted ICC: monochrome or three-component matrix, PCS XYZ). For other values "a conforming JP2 reader shall ignore the entire Colour Specification box" (Table I.9).
  - **Enumerated spaces.** The first `colr` box may only use 16 (sRGB), 17 (greyscale) or 18 (sYCC). Each "shall be used with channels carrying unsigned values only" (Table I.10). sYCC comes with "It is not recommended to use the ICT or RCT … with sYCC image data".
  - **Palette (`pclr`).** 1 to 1024 entries, 1 to 255 columns, each column 1 to 38 bits, signed or not (Tables I.12, I.13). `cmap` maps each channel to a component directly (MTYP 0) or through a palette column (MTYP 1) (Table I.14).
  - **Channel definitions (`cdef`).** Typ 0 colour, 1 opacity, 2 premultiplied opacity, 65535 unspecified. Asoc 0 means the whole image (Tables I.16–I.18). "All opacity channels shall be mapped from unsigned components."
- **The codestream** (T.800 Annex A) ([T.800][t800]):
  - **SIZ.** Up to 16,384 components (Table A.9). Each is 1 to 38 bits deep, signed when bit 7 of Ssiz is set (Table A.11). Each is sub-sampled by XRsiz, YRsiz from 1 to 255 (Table A.9).
  - **Coding style.** 0 to 32 decomposition levels, 1 to 65,535 layers, five progression orders (Tables A.14–A.16).
  - **Code-blocks.** Width and height exponents from 2 to 10 with a sum of at most 12 (Table A.18). Six code-block style bits (Table A.19).
  - **Wavelet.** 9-7 irreversible or 5-3 reversible (Table A.20).
- **So in principle (inference):**
  - Any T.800 codestream may appear, plus Part 2 decorrelation and NLT.
  - Colour may be an enumerated space (16, 17, 18, 20, 21, 24, 14, 12 in PDF), an ICC profile, or a vendor space.
  - Palettes, `cdef` and opacity, depths from 1 to 38 bits, sub-sampled and signed components are all allowed.

### 1.3 PDF/A

veraPDF's rules for ISO 19005-2 §6.2.8.3 ([veraPDF profiles][vera-jpx] t01–t05):
- "The number of colour channels in the JPEG2000 data shall be 1, 3 or 4."
- If `ColorSpace` is absent, there must be one `colr` box or exactly one with APPROX 1, with METH 1, 2 or 3, and not CIEJab.
- "The bit-depth of the JPEG2000 data shall have a value in the range 1 to 38. All colour channels in the JPEG2000 data shall have the same bit-depth."

A Flate image meets PDF/A without any of these conditions (inference).

### 1.4 Which features real files use (tested)

**Survey.** Images were extracted with PyMuPDF and listed with my box and marker parser (section 8).
- **Sources.** 578 images in 48 real files:
  - pdf.js v6.5.438: 3 of the 889 local test PDFs, plus 24 of 282 downloadable linked PDFs;
  - Govdocs1 threads 000–002: 13 of 726 PDFs (1.8%) have JPX;
  - 8 scanned books from the Internet Archive, chosen because they use JPX.
- **Left out:** pdf.js's six synthetic JPX test files (17 images), counted separately below.
- **Producers:**
  - Adobe PDF Library and Acrobat (InDesign, Photoshop, Illustrator, Distiller with the optimizer);
  - Kakadu 5.1 to 8.0.3 (the Internet Archive, HathiTrust, PDF24, ABBYY FineReader 14, iOS 13 Quartz);
  - LuraTech (`LWF_JP2`, LuraDocument), OpenJPEG 2.1 to 2.5.4, a RICOH MP C5504 scanner (`RJ2K`), Foxit's printer.

| Feature | Images | Files | Notes |
|---|---|---|---|
| JP2 file / raw codestream | 560 / 18 | 47 / 1 | `jpx` brand with `rreq` in 97 (LuraTech) |
| 9-7 / 5-3 | 496 / 82 | 35 / 17 | 5-3 often lossy too (inference: several layers, or one layer at a set rate) |
| Decomposition levels | 5: 572; 3, 4, 6: 5; 0: 1 | | |
| Progression | RLCP 346, LRCP 222, RPCL 10 | | no PCRL, CPRL |
| Tiles > 1 / tile-parts > tiles | 194 / 242 | 26 / 27 | Adobe: 256-sample tiles, 6 tile-parts per tile |
| Layers > 1 | 153 | 11 | Adobe writes 6 |
| Code-blocks 32 × 32 / 64 × 64 | 242 / 336 | | 32 × 32: Adobe, LuraTech |
| Code-block styles | predictable termination 15; reset, termination on each pass, vertically causal, segmentation symbols 7 each; bypass 0 | 3 | Kakadu (HathiTrust, PDF24), `AVLT` |
| SOP / EPH | 15 / 15 | 3 / 3 | same files |
| COC, QCC, PLT, TLM | 18, 107, 1, 0 | 2, 3, 1, 0 | |
| PPM, PPT, POC, RGN, CRG, custom precincts | 0 | 0 | |
| Components 1 / 2 / 3 / 4 | 56 / 2 / 507 / 13 | | 4 = CMYK or RGBA |
| Depth 8 / 4 / 16 | 572 / 5 / 1 | 45 / 4 / 1 | signed: 0; sub-sampled: 0 |
| `colr` enum 16 / 17 / 12 | 502 / 29 / 29 | | no sYCC, Lab or e-sRGB |
| `colr` restricted ICC, any ICC, vendor | 3, 3, 1 | 2, 2, 1 | InDesign writes ICC boxes before an sRGB box of higher precedence |
| `pclr` palette | 29 | 7 | 20 with CMYK palettes (Acrobat); one with a damaged `cmap` (Photoshop CS3) |
| `cdef` with opacity | 6 | 4 | one file marks channel 3 both opacity and premultiplied (iOS) |
| `uuid` EXIF / XMP, `res ` | 10 / 6, 371 | 2 / 2, 10 | |
| Data after EOC, truncated, missing EOC | 0 | 0 | |
| TNsot one short (TPsot = TNsot) | 98 | 16 | all Acrobat-era (section 2.4) |
| PDF: no `/ColorSpace` | 15 | 6 | |
| PDF: `/SMaskInData` 1 / 2 | 4 / 0 | 3 / 0 | |
| PDF: `/Decode` | 11 | 4 | non-default in 2 files: Separation `[1 0]`, CMYK `[1 0 1 0 1 0 1 0]` |
| PDF: no `/BitsPerComponent` | 14 | 5 | |
| PDF: `/Width`, `/Height` ≠ SIZ | 2 | 1 | LuraTech: dictionary 2480 × 3507, codestream 3307 × 4676 |
| PDF: filters before JPXDecode | FlateDecode 18, ASCII85Decode 8 | 1, 1 | |

- **pdf.js's synthetic files** add the cases the real files lack:
  - 4 sub-sampled images (`jpx_subsampling.pdf`);
  - component counts of 2 and 5 against the colour space (`jpx_numcomps.pdf`);
  - SMaskInData 2 (`jpx_smaskindata.pdf`);
  - a JasPer stream with reset (`jp2k-resetprob.pdf`).
- **Two more linked files** are marked JPX in the manifest: `issue3591` ("JPX with 0xFF55 marker") and `bug865858` ([test_manifest.json][pj-manifest]).

---

## 2. How decoders behave

### 2.1 Who decodes JPX

- **pdf.js.**
  - PR [#17946][pj-17946] (merged 2024-04-16), "Add a jpx decoder based on OpenJPEG 2.5.2", replaced its own 2,300-line `jpx.js` with a `WasmImage` subclass ([jpx.js][pj-jpx] L25–88).
  - `openjpeg.wasm` became a separate file in PR [#19329][pj-19329] (2025-01-16). A JavaScript fallback built with `wasm2js` came in PR [#19525][pj-19525] (2025-02-22) ([compile.sh][pjo-compile] L117–136).
  - The shipped build pins OpenJPEG master `8314119b`, after 2.5.4, with one local patch ([Dockerfile][pjo-docker] L1–13). It compiles OpenJPEG's command-line `convert.c` and `color.c` into the decoder ([compile.sh][pjo-compile] L43–56).
  - Later changes: decoding at reduced resolution, PR [#19893][pj-19893] (2025-05); sub-sampled components and component-count mismatches, PR [#22169][pj-22169] (2026-10).
- **pdfium** vendors OpenJPEG 2.5.4 (`6c4a29b0`) with 25 patches, mostly bounds and overflow fixes; patch 0007 reads `cmap` CMP big-endian ([README.pdfium][pf-readme] L1–46). It does not import `color.c`, and has its own port of the sYCC conversion ([cjpx_decoder.cpp][pf-cjpx] L90–427).
- **MuPDF** uses Artifex's OpenJPEG fork, 2.5.4 plus cherry-picks ([thirdparty-openjpeg 957029eb][mu-oj]); the decoder glue is [load-jpx.c][mu-loadjpx].
- **Ghostscript** uses OpenJPEG 2.5.4 in-tree, with no Luratech code left ([sjpx_openjpeg.c][gs-sjpx]).
- **poppler** uses the system OpenJPEG ([JPEG2000Stream.cc][pp-jpx]). Its old xpdf-derived `JPXStream`, with fixed-point wavelets, was removed in June 2026 ([commit 09755416][pp-remove]). xpdf still has its own decoder (4.06, not checked further).
- **Acrobat's engine is not known.** Adobe's third-party notices for Acrobat 9, XI, DC 2021, Pro DC 2025 and PDF Library SDK v25 mention no Kakadu, OpenJPEG, JasPer or Luratech ([Adobe notices archive][adobe-notices]). Not tested (section 9.7).
- **OpenJPEG's own status:** "This repository should be considered unmaintained. Commits may appear from time to time depending on committer interest" ([README.md][oj-readme] L3–7).

### 2.2 How each engine reads the image

From code: pdfium [cjpx_decoder.cpp][pf-cjpx], [cpdf_dib.cpp][pf-dib], [jpx_decode_conversion.cpp][pf-conv]; pdf.js [decoder.c][pjo-decoder], [image.js][pj-image]; poppler [JPEG2000Stream.cc][pp-jpx]; MuPDF [load-jpx.c][mu-loadjpx]; Ghostscript [sjpx_openjpeg.c][gs-sjpx], [pdf_image.c][gs-pdfimage].

| Point | pdfium | pdf.js | poppler | MuPDF | Ghostscript |
|---|---|---|---|---|---|
| 9-7 arithmetic | OpenJPEG float32 | OpenJPEG float32 (wasm) | OpenJPEG | OpenJPEG | OpenJPEG |
| Depth > 8 to 8 bits | rounded shift, clamped (L614–672) | truncating shift ([convert.c][oj-convert] L98–147) | rounded shift (L39–53) | truncating shift (L291–364) | passes 16 bits on; 12 widened to 16 (L429–444) |
| Depth < 8 | `v << (8−p)` | `v·255/(2^p−1)` | `v << (8−p)` | `v << (8−p)` | full range **(tested)** |
| Signed | `+2^(p−1)` (L642) | no offset; negatives clamp to 0 | `+2^(p−1)` of component 0 | `+2^(p−1)` | `+0x80` on the top byte (L548–554) |
| Sub-sampled | refused, except 3 components with component 1 sub-sampled, taken as sYCC (L547–555, L617–622) | nearest; the same sYCC guess when there is no `/ColorSpace` (decoder.c L280–301) | refused (L297–307) | each sample repeated dx × dy | nearest (L676–690) |
| sYCC | converted at full depth, `/ColorSpace` or not | converted only without `/ColorSpace` (L302–307) | not converted (L274–291) | converted on 8-bit values (L32–61) | sYCC and e-sYCC converted (L716–723) |
| ICC in the JP2 | discarded (L557–571) | discarded (decoder.c L269–274) | not used | used if its channel count fits | used without `/ColorSpace` (pdf_image.c L1453–1466) |
| Palette with PDF Indexed | palette ignored, indices kept (L503–505) | same (L176–178) | same | same | not checked |
| Opacity | SMaskInData 1 only: alpha becomes an SMask and colour is composited onto white first (cpdf_dib L751–800) | SMaskInData ≥ 1 gives RGBA; 2 un-premultiplied with `/Matte` (image.js L184–189, L788–797) | RGBA when the device can do it (L294–296; [Gfx.cc][pp-gfx] L4400–4413) | any component beyond the colour space becomes premultiplied alpha; SMaskInData not read (L528–533, L618–629) | builds an SMask from `cdef` alpha when SMaskInData ≠ 0 (pdf_image.c L1939–1943) |
| Truncated data | strict mode: fails (cpdf_dib L665–749) | strict: image dropped ([evaluator.js][pj-eval] L823–830) | strict; retries as J2K and JPT (L392–419) | throws (L463–479) | no strict call; fails **(tested)** |
| Reduced resolution | log₂ of the downscale (cpdf_dib L223–228) | budget-based ([image_resizer.js][pj-resizer] L120–146) | none | none | none |
| Size cap | 0x1FFFF × 0x1FFFF (cpdf_dib L54–57) | 2 GB wasm heap | — | — | — |

**OpenJPEG itself:**
- **9-7 inverse wavelet:** float32, scaled by `two_invK` = 1.625732422 ("BUG_WEIRD_TWO_INVK"), DC shift rounded with `lrintf` ([dwt.c][oj-dwt] L96–120, L3429–3442; [tcd.c][oj-tcd] L2265–2354).
- **Palettes and channel definitions:** `pclr` indices are clamped to the table. `cdef` reorders colour channels only and marks opacity ([jp2.c][oj-jp2] L1036–1136, L1329–1390).
- **sYCC:** converted only in the command-line `color.c` ([color.c][oj-color] L60–104), which pdf.js links in.
- **Strict mode** is on by default ([j2k.c][oj-j2k] L10705–10711).

**Old pdf.js `jpx.js`** ([jpx.js @2e945113][pj-old]):
- It warned "Unsupported COD options" for bypass, termination on each pass, vertically causal contexts and predictable termination (L301–359).
- It threw "Unknown codestream code" on PPM, PPT, POC, RGN and CRG, then kept what it had parsed (L390–411).
- It never used the signed flag (L188–194), and had no palettes, `cdef` or ICC (L75–117).

### 2.3 Where the engines differ (tested)

Synthetic cases, 96 × 64 pixels, from opj_compress or hand-wrapped JP2 boxes (section 8). Each case PDF has `/BitsPerComponent` as producers write it. Values are what each engine draws, or decodes for pdf.js and poppler's `pdfimages`.

| Case | pdfium | MuPDF 1.28 | pdf.js 6.5 | poppler 24.02 | Ghostscript 10.02 |
|---|---|---|---|---|---|
| 8-bit grey and RGB; `cdef` reordering B, G, R; palette with no or a matching `/ColorSpace`; tiles, layers, SOP/EPH (Adobe and Kakadu files); CMYK up to each engine's CMYK conversion | same | same | same | same | same |
| 1, 2 and 4-bit grey, top value | 128, 192, 240 | 128, 192, 240 | 255, 255, 255 | 128, 192, 240 | 255, 255, 255 |
| 12 and 16-bit grey | rounded | truncated | truncated | rounded | rounded |
| Signed 8-bit (−128..127) | `+128` | `+128` | negatives at 0 | `+128` | `+128` |
| RGB, components 1, 2 sub-sampled 2 × 2, raw, `/DeviceRGB` | read as sYCC: wrong colours | right | right | nothing drawn | right |
| Same in JP2 (sRGB), no `/ColorSpace` | sYCC: wrong | right | sYCC: wrong | nothing drawn | right |
| sYCC 4:2:0, no `/ColorSpace` | RGB | RGB (±1) | RGB | nothing drawn | RGB (±1) |
| sYCC 4:2:0 under `/DeviceRGB` | converted | converted | raw YCC, as §7.4.9 says | nothing drawn | converted |
| sYCC 4:4:4 | converted | converted | converted | raw YCC | converted |
| Palette JP2 under a PDF Indexed space | black | PDF palette | PDF palette | PDF palette | PDF palette |
| Palette JP2 under `/DeviceGray` | nothing | palette colours | thresholded | garbled | garbled |
| RGBA (`cdef` opacity), no SMaskInData | opaque | transparent | opaque | opaque | opaque |
| RGBA, SMaskInData 1, alpha 128 over white | 224/198/198 | 194/143/142 | RGBA, alpha 128 | garbled colours | 194/143/142 |
| SMaskInData 1 and an opaque `/SMask` | data alpha | data alpha | `/SMask` | garbled | `/SMask` |
| Grey, `/DeviceGray`, `/Decode [1 0]`, raw codestream | black | inverted | inverted | inverted | inverted |
| Same in JP2; CMYK raw with `[1 0 1 0 1 0 1 0]` | inverted | inverted | inverted | inverted | inverted |
| Grey, no `/ColorSpace`, `/Decode [1 0]` | not inverted | inverted | not inverted | inverted | nothing |
| 1-bit JPX, `/ImageMask true` | **process aborts** (libc++ "vector[] index out of bounds") | 50% grey where nothing should be painted | right; with `/Decode [1 0]` dropped ("offset is out of bounds") | nothing | right |
| `/Width`, `/Height` twice SIZ | nothing | stretched | stretched | top-left | wrong |
| `/Width`, `/Height` half SIZ | top-left crop | scaled | scaled | scaled | wrong |
| 1 component, `/DeviceRGB` | nothing | grey | red only | garbled | garbled |
| 3 components, `/DeviceGray` | first component | grey and alpha | first component | garbled | garbled |
| 3 components, `/DeviceCMYK` | **process exits** | RGB | K = 0 | garbled | garbled |
| No `/BitsPerComponent` | right | right | right | right | black, or not drawn |
| Data after EOC; a second `jp2c`; `xml` and `uuid` boxes | ignored | ignored | ignored | ignored | ignored |

**The same differences in real files** (one-page copies with the original dictionary, compared with MuPDF's render):
- **4-bit grey and RGB** (`issue12213.1`, `bug1659412`): pdf.js and Ghostscript are 13.9 levels lighter on average.
- **RGBA with SMaskInData 1** (`issue11306`, iOS; `issue16782`, OpenJPEG): pdfium is 6.9 and 11.5 levels off on average, with 12% and 32% of pixels more than 16 levels off; poppler is garbled.
- **16-bit grey with opacity and an SMask** (`issue19326`): Ghostscript is off.
- **LuraTech scan whose `/Width` is smaller than SIZ** (`issue9650`): pdfium shows the top-left 2480 × 3507 crop, mean difference 5 levels against that crop. MuPDF shows the whole page scaled, mean difference 2.5 levels.
- **pdf.js under Node** decoded a 2028 × 3319 Kakadu image at 1014 × 1660, i.e. at reduced resolution.
- **An explicit `/SMask` made from the JPX opacity** is drawn the same by all five, alpha 128 → 193–194/142–143/141–142 **(tested)**. pdfium's and poppler's opacity problems are in their JPX glue, not in soft masks.

### 2.4 Damaged and truncated data (tested)

Three codestreams (9-7 LRCP, 9-7 RLCP with four layers, 5-3 lossless; 256 × 192) and an Adobe JP2 were damaged:

| Damage | opj_decompress | Grok | JasPer | pdfium, MuPDF, pdf.js, poppler, Ghostscript |
|---|---|---|---|---|
| EOC removed | fails | exact | fails | nothing drawn |
| Cut at 30%, 60%, 90% | fails | partial picture | fails | nothing drawn |
| 8 bytes changed in packet data | slightly wrong, no error | same | same, with its 9-7 differences | slightly wrong, all identical, no error |
| 87 bytes after EOC | ignored | ignored | ignored | ignored |

- **Strict mode.** OpenJPEG's strict mode makes a short codestream an error. Non-strict decoding would keep it, with corrupted code-blocks skipped ([j2k.c][oj-j2k] L5017–5030, L10185–10195; [t2.c][oj-t2] L1447–1471). No PDF engine I read turns strict mode off when drawing a page.
- **TNsot.** 98 images in 16 files (Govdocs1, `bug865858`, `bug1659412`, `issue12213.1`) number six tile-parts 0–5 while TNsot says 5.
  - T.800 allows "the correct number of tile-parts for that tile and zero" (Table A.6).
  - OpenJPEG detects this "invalid number of tile-parts in SOT marker (TPsot==TNsot). See issue 254" and corrects it, "for files with 5 declared tileparts (where they were actually 6)" ([j2k.c][oj-j2k] L1329, L9975–9995).
  - Grok 10.0.5 refuses 97 of the 98 ("Tile part index (5) must be less than number of tile parts (5)"), and JasPer 4.2.8 all 98 **(tested)**.

### 2.5 9-7 rounding and the independent decoders (tested)

355 real images were decoded with opj_decompress 2.5.0, Grok 10.0.5 and JasPer 4.2.8: all corpus and linked ones, all of Govdocs1's, and 40 of the Internet Archive's.

| Decoder against OpenJPEG | 5-3 | 9-7 | Failed |
|---|---|---|---|
| Grok (OpenJPEG-derived) | 57 of 57 identical | 178 of 179 identical; one LuraTech image differs | 107: 97 TNsot, 2 `cdef` describing one channel twice, 8 output limits |
| JasPer (independent) | 55 of 55 identical; 12 more written in another layout (alpha, palette), one palette image differs | 0 of 176 identical: max 1 in 40, 2 in 5, 3–9 in 131; median 41.5% of samples differ | 103: 98 TNsot, 3 colour spaces, 2 output geometry |

- **The PDF engines agree with OpenJPEG.** pdfium, MuPDF, pdf.js, poppler's `pdfimages` and Ghostscript gave OpenJPEG's samples exactly on the 9-7 cases checked: two synthetic, an Adobe JP2 with 4 tiles and 6 layers, and two real InDesign images.
- **JasPer** differed by up to 7 levels on that Adobe file. It computes the 9-7 transform in fixed point (inference from its results; xpdf and poppler's old decoder did the same, [JPXStream.cc][pp-oldjpx] L170–172).
- **(inference)** A PdfOmnibus 9-7 path in float32 with OpenJPEG's constants reproduces what all five viewers show. Exactness against JasPer is impossible.

---

## 3. What can leak

### 3.1 Wavelet supports: why editing the codestream doesn't work

1-D supports, computed from T.800 Annex F's lifting steps with symmetric extension. "Depends on" is how many samples a coefficient is computed from; "reaches" is how many samples it contributes to **(tested, `support.py`)**.

| Level | 5-3 high band: depends on / reaches | 9-7 high band: depends on / reaches |
|---|---|---|
| 1 | 3 / 5 | 7 / 9 |
| 2 | 9 / 11 | 21 / 23 |
| 3 | 21 / 21 | 49 / 51 |
| 4 | 45 / 45 | 105 / 107 |
| 5 | 93 / 93 | 217 / 219 |
| Low band after 5 levels | 125 / 63 | 249 / 187 |

- **In general (inference):** at level j the 5-3 high band depends on 3·2^j − 3 samples, the 9-7 one on 7·2^j − 7. In two dimensions the footprint is the product.
- **Editing coefficients changes pixels far outside the area.** Take a 40-sample area and 5 levels. Zeroing every coefficient that depends on it changes the reconstruction 68–83 samples beyond its edges for 5-3, and 194–209 for 9-7 **(tested)**.
- **Code-blocks are coded as a whole.** A code-block (64 × 64, or 32 × 32 for Adobe and LuraTech) at level j covers 64·2^j samples per side: 128 at level 1, 2,048 at level 5. Changing one coefficient means coding the code-block again with T.800 Annex D's passes.
  - Its length in the packet header changes too, and with it the tag trees of the precinct and every later packet of the tile (B.10).
- **Compare JPEG.** [jpeg-redaction.md][pl-jpeg] keeps every 8 × 8 block outside the area bit for bit, because a JPEG block depends only on its own samples. Nothing in JPEG 2000 has that property short of a tile (inference).
- **Conclusion (inference).** There is no safe way to keep the original codestream for the parts outside the area, except whole tiles that the area's dependency doesn't reach. With 5 levels that dependency reaches 200 samples beyond the area for 9-7, and real files have one tile or 256-sample tiles. Decode, clear and write new data.

### 3.2 Residual information around the area (tested)

- **Method.** The Ho and Chang question ([jpeg-redaction.md][pl-jpeg] §4.3), for wavelets:
  - Two copies of a 512 × 512 crop got different text and paper noise inside a 128 × 32 area; outside they were identical. The crops came from an InDesign photo (`issue19319`) and an Internet Archive newspaper scan.
  - Each copy was coded with OpenJPEG through Pillow and decoded. Outside the area the two decodes were compared by distance from the area (Chebyshev distance).
- **Results** (mean |difference| in 8-bit levels, max in brackets; photo, the scan alike):

| Coding | Size | 1 px | 3–4 px | 5–8 px | 9–16 px | 17–32 px | 33–64 px | Farthest differing pixel |
|---|---|---|---|---|---|---|---|---|
| 9-7, 20:1, 5 levels | 39 KB | 5.9 [23] | 3.5 [17] | 2.4 [14] | 1.8 [17] | 1.1 [19] | 0.9 [21] | 240 (the crop's edge) |
| 9-7, 50:1 | 16 KB | 12.7 [70] | 6.0 [28] | 4.8 [20] | 3.4 [16] | 2.7 [23] | 1.8 [50] | 240 |
| 9-7, 10:1 | 79 KB | 3.3 [11] | 1.9 [8] | 1.3 [9] | 0.8 [9] | 0.7 [6] | 0.5 [6] | 240 |
| 9-7, 40 dB | 61 KB | 4.2 [16] | 2.5 [10] | 1.8 [10] | 1.1 [6] | 0.7 [5] | 0.5 [6] | 240 |
| 5-3, 20:1 | 39 KB | 6.3 [38] | 3.8 [18] | 2.6 [11] | 1.8 [11] | 1.2 [33] | 0.5 [28] | 240 |
| 5-3 lossless | 306 KB | 0 | 0 | 0 | 0 | 0 | 0 | none |
| 9-7, all passes kept (no rate control), 5 levels | 241 KB | 0.65 [2] | 0.50 [2] | 0.30 [1] | 0.17 [1] | 0.10 [1] | 0.05 [1] | 148 |
| Same, 3 levels | 241 KB | 0.65 [2] | 0.50 [2] | 0.29 [1] | 0.16 [1] | 0.03 [1] | 0 | 36 |
| 9-7, 20:1, 64 × 64 tiles | 40 KB | 8.9 [47] | 5.5 [29] | 3.9 [46] | 1.9 [45] | 1.1 [49] | 0.5 [50] | 48 (the area's tiles) |

- **Two mechanisms (inference from the table):**
  1. **Overlap.** A coefficient near the edge mixes samples on both sides, and its quantization error spreads back over its support. This is what the all-passes rows show: small, and within the supports of section 3.1.
  2. **Rate control.** At a target rate or quality the encoder truncates every code-block's passes against one threshold, and the area's content moves that threshold. Every code-block of the image, or of the tile, then decodes a little differently. This is the large part near the edge and the long tail.
- **What the samples outside the area encode (inference).** Near the edge they carry a low-pass picture of the area's border. Farther away they carry how much detail the area held, not its shape.
  - An attacker who knows the encoder, its settings and the rest of the original, and has a small set of candidates (an account number), could re-encode each candidate and compare. This is Ho and Chang's template test with the whole image as the template.
  - Without the uncompressed original the far field is much weaker evidence.
- **For PdfOmnibus (inference).**
  - Nothing written after decoding can remove what the source's lossy coding put outside the area.
  - Clearing a margin removes the strong near field: the mean drops from 6–13 levels at 1 pixel to 1.8–3.4 at 9–16 pixels.
  - Removing the image is the only complete answer. A lossless source leaves nothing outside.
  - Whether a source is lossless can be decided while decoding: 5-3, quantization style "none", every code-block's passes down to the last bit-plane, no ROI shift (T.800 Annex D, E).

### 3.3 Content no viewer shows (tested)

All five engines ignore each of these: data after EOC (a whole second codestream there), a second `jp2c` box, and `xml` and `uuid` boxes after the codestream (section 2.3).
- **Other carriers (inference):**
  - components beyond what the colour space uses: dropped by pdf.js, alpha in MuPDF;
  - palette entries no index uses;
  - a `cdef` channel of type 65535;
  - compositing layers other than the first (M.9.2.2);
  - an opacity channel under SMaskInData 0, shown by MuPDF only.
- **What real files carry:**
  - Kakadu's Internet Archive and PDF24 files hold EXIF (`JpgTiffExif->JP2` uuid) with the camera model and firmware, or an archive identifier of the source TIFF.
  - HathiTrust and PDF24 files hold XMP.
  - 336 images hold COM markers naming the encoder and its settings.
  - EXIF can carry a JPEG thumbnail (CVE-2005-0406, [jpeg-redaction.md][pl-jpeg] §4.1); none of the 10 EXIF boxes here did **(tested)**.
- **Resolution levels and layers.** Every engine decodes all layers. pdfium and pdf.js decode fewer resolution levels when they downscale (section 2.2). Neither hides data from a full-resolution decode (inference).

### 3.4 Boxes and markers that hold content

| Where | What it can hold | Source |
|---|---|---|
| `xml ` box | any XML: GML (GeoJP2), document metadata | T.800 I.7.1 |
| `uuid` box | XMP (`be7acfcb…`), EXIF (`JpgTiffExif->JP2`), GeoTIFF, vendor data | T.800 I.7.2; survey |
| `uinf` (`ulst`, `url `) | URLs of vendor information | T.800 I.7.3 |
| `ihdr` IPR flag and `jp2i` box | intellectual property rights data | T.800 I.5.3.1, I.6 |
| `res ` (`resc`, `resd`) | capture and display resolution | T.800 I.5.3.7 |
| `colr` ICC | a whole ICC profile, with text tags | T.800 I.5.3.3 |
| `pclr` | colour entries, used or not | T.800 I.5.3.4 |
| COM marker | any text or binary (Rcom 0/1) | T.800 A.9.2 |
| JPX: label, number list, association, composition, cross-reference, Media Data boxes | text labels, links between metadata and regions, data outside the codestream | T.801 Annex M |

- Writing decoded samples into a new stream drops all of them (inference).
- `/Metadata` on the image dictionary is already dropped by `ImageRedaction`.

### 3.5 The decoder as an attack surface

**CVE classes in OpenJPEG** (BSD-2-Clause; 82 CVEs under its NVD CPE, 25 of them from 2016; about half in the command-line tools or the encoder, by my keyword split):

| Class | Component | Examples | Fix |
|---|---|---|---|
| Unchecked count or index in a marker → heap write | j2k.c: MCC, SPCod, SQcd, SOT, TLM | [CVE-2016-8332][cve-2016-8332] (TALOS-2016-0193), CVE-2016-1681, CVE-2024-56826 | [734d57d5][oj-fix1] j2k.c L5606–5608 |
| Integer overflow → buffer too small | tcd.c tile and precinct sizes; pi.c | [CVE-2016-5139][cve-2016-5139], CVE-2016-5152, CVE-2020-8112 | [3fbe7136][oj-fix2] tcd.c L1277–1287 ("derived from" a pdfium patch) |
| Coordinates past `int` | j2k.c, tcd.c | [CVE-2020-6851][cve-2020-6851], CVE-2016-1923 | [024b8407][oj-fix3] j2k.c L9224–9231 |
| Division by zero | pi.c progression iterators | [CVE-2016-9112][cve-2016-9112], CVE-2016-4797 ("incorrect fix") | pi.c L372–382 |
| POC index out of range | pi.c | [CVE-2016-1626][cve-2016-1626], CVE-2016-1628 | pi.c L1216–1217 |
| Components of different geometry | tcd.c MCT, jp2.c pclr/cmap | CVE-2012-1499 | [28094e1e][oj-fix4] tcd.c L1985–1994: no MCT across different resolutions |
| sYCC of odd-sized sub-sampled components | color.c, pdfium's copy | [CVE-2021-3575][cve-2021-3575], CVE-2016-3183, [CVE-2016-1651][cve-2016-1651] (pdfium) | [7bd884f8][oj-fix5] color.c L361–368 |
| JP2 header error path | jp2.c | [CVE-2025-54874][cve-2025-54874] | jp2.c L2876 |
| Memory and CPU exhaustion | allocation, t1, t2 | [CVE-2019-6988][cve-2019-6988], [CVE-2023-39328][cve-2023-39328] | **open**: [#1178][oj-1178], [#1472][oj-1472]; a memory-cap PR was closed unmerged |

- **JasPer** (JasPer License 2.0, [LICENSE.txt][jas-license]; 101 CVEs):
  - SIZ validation (CVE-2016-8691, division by zero), SOT tile index off by one (CVE-2014-8157), progression iterators, fixed-size arrays, JP2 box cross-references ([CVE-2021-3272][cve-2021-3272]).
  - Assertions used as validation (CWE-617, CVE-2017-13745 to -13752).
- **PDF readers and proprietary engines:**
  - poppler's own JPXStream: [CVE-2017-2820][cve-2017-2820]. xpdf's decoder: CVE-2005-3193, [CVE-2018-8100][cve-2018-8100].
  - Apple ImageIO: [CVE-2014-1275][cve-2014-1275], "crafted JPEG2000 data in a PDF document".
  - Acrobat: [CVE-2017-3045][cve-2017-3045], a palette-box information leak. Foxit: CVE-2020-8847.
  - Kakadu, through Nitro Pro: [CVE-2020-6112][cve-2020-6112].
- **Limits T.800 sets** ([T.800][t800]):
  - Csiz ≤ 16,384; XRsiz, YRsiz 1–255; depth 1–38 (Tables A.9, A.11).
  - Isot ≤ 65,534, so at most 65,535 tiles; TPsot ≤ 254 (Table A.5).
  - Layers ≤ 65,535 (Table A.14); decomposition levels ≤ 32 (Table A.15); code-block exponents 2–10, sum ≤ 12 (Table A.18).
  - Guard bits ≤ 7 (Table A.28), so at most 37 magnitude bit-planes (Eq. E-2, my derivation).
  - `pclr`: ≤ 1,024 entries, ≤ 255 columns (Table I.12).
- **Limits implementations add:**
  - **OpenJPEG:** precision ≤ 31, not 38; at most 33 resolutions, 97 bands, 32 POCs; no memory cap ([j2k.c][oj-j2k] L2289–2295, L10969–10977; [openjpeg.h][oj-h] L154–155). Its OSS-Fuzz harness only limits the decoded window ([opj_decompress_fuzzer_J2K.cpp][oj-fuzz] L153–195).
  - **pdfium:** dictionary sizes ≤ 0x1FFFF; its fuzzer caps 4,096 pixels, 16 channels, 64 MiB of samples ([pdf_jpx_fuzzer_common.cc][pf-fuzz] L21–63).
  - **Grok:** precision ≤ 16, 30 bit-planes ([CodeStreamLimits.h][grok-limits] L26–39).
  - **JasPer:**
    - a global memory cap: half of physical memory, or 1 GiB by default ([jas_init.c][jas-init] L517–523; [CMakeLists.txt][jas-cmake] L160–161);
    - a `max_samples` option: image, tile and total samples ([jpc_dec.c][jas-dec] L1350–1437).
- **Fuzzing.** OpenJPEG is in OSS-Fuzz with J2K and JP2 targets ([project.yaml][ossfuzz-oj] L7–14); pdfium has `pdf_jpx_fuzzer`.

---

## 4. What redaction tools do with JPX images

- **MuPDF and PyMuPDF** (AGPL-3.0):
  - **Fully covered** images are dropped ([pdf-clean.c][mu-clean] L876–902).
  - **Partly covered** images are decoded to a pixmap, the covered rectangle filled white (or 0 in subtractive spaces) with alpha 255, and stored again (L641–760). Nothing is specific to JPX.
  - Images inside patterns, soft masks and Type 3 fonts are not redacted (L1120–1151).
  - **(tested, PyMuPDF 2.2):**
    - **What is written:** each redacted JPX became raw 8-bit samples with no `/Filter`, under a MuPDF ICC space. The original JPX object stayed in the file unless saved with `garbage`; with `deflate` the new image was Flate.
    - **Opacity:** an RGBA JPX gave an `/SMask`, with SMaskInData 1 and also without SMaskInData. Pictures pdfium, pdf.js and Ghostscript had shown opaque became transparent in every viewer.
    - **Depth:** 16-bit became 8-bit. A palette image under Indexed kept its indices.
  - PyMuPDF's documentation: "the new, modified PNG image currently is **stored uncompressed**" ([page.rst][pm-page-rst] L336–359).
- **iText pdfSweep** (AGPL-3.0 or commercial):
  - JPXDecode is in `NOT_SUPPORTED_FILTERS_FOR_DIRECT_CLEANUP` ([PdfCleanUpFilter.java][sw-filter] L96–114). A partly covered image goes to `CleanUpImageUtil`, which first calls Commons Imaging's `getImageInfo` ([CleanUpImageUtil.java][sw-img] L65–78).
  - Commons Imaging 1.0-alpha1 has no JPEG 2000 parser ([ImageFormats.java][ci-formats] L22–44). The JDK has no JPEG 2000 reader either ([javax.imageio][jdk-imageio]).
  - The resulting exception is not caught ([PdfCleanUpProcessor.java][sw-proc] L806–865), so the clean-up of such a page fails (inference, not run). SMaskInData is copied with the comment "will likely lose meaning after image conversion" (L852–855).
- **Apryse:** "that portion of the image or path data is destroyed and is not hidden with clipping or image masks" ([Apryse redaction][apryse-redact]); nothing on formats.
- **Foxit:** "Double-click an image to mark an entire image" ([Foxit Mark for Redaction][foxit-mark]).
- **Adobe:** helpx pages could not be fetched (section 9.7).
- **Tools that rasterise:**
  - pdf-redact-tools (GPL-3.0, archived) renders every page to PNG at 128 dpi ([pdf-redact-tools][prt] L52–60).
  - Stirling-PDF draws boxes, and removes content only by rasterising pages at 300 dpi ([ManualRedactionService.java][stirling-manual] L58–116; [PdfUtils.java][stirling-pdfutils] L428–460).
  - OCRmyPDF's `--mode force` rasterises, "destroying redacted information" ([advanced.md][ocr-advanced] L120–125).
- **Apache PDFBox** (Apache-2.0) reads JPX only through JAI Image I/O's JPEG 2000 plug-in and cannot write it ([JPXFilter.java][pdfbox-jpx] L116–137, L209–213).
  - That plug-in's JJ2000 licence grants nothing "for non JPEG 2000 Standard conforming products" ([LICENSE-JJ2000.txt][jai-license] L1–28).
  - Its README says "NO FURTHER DEVELOPMENT" ([README][jai-readme] L9–33).
- **pdfcpu** marks JPXDecode "TODO" ([filter.go][pdfcpu-filter] L37–43).

---

## 5. Writing the result

### 5.1 Sizes (tested)

- **Method.** Decoded with OpenJPEG through Pillow; a band of 20% × 6% of the image set to white; then encoded each way.
  - **Flate:** zlib level 9.
  - **PNG-predicted Flate:** the IDAT size of Pillow's optimized PNG, the stream a PDF holds with `/Predictor 15`.
  - **Lossless JPX:** Pillow's 5-3 with 6 resolutions.
  - **Lossy JPX:** 9-7 at the original's size.
  - **JPEG:** libjpeg at quality 95.
- Ratios are to the original JPX stream.

| Image | Producer, coding | Size | JPX | Flate | PNG Flate | 5-3 lossless | 9-7 at same size (PSNR vs decoded source) | JPEG q95 |
|---|---|---|---|---|---|---|---|---|
| `issue19319` x112 | InDesign, 9-7 | 1798 × 1175 RGB | 220,907 | 19.0 | 10.1 | 7.4 | 1.0 (40.5 dB) | 2.5 |
| `issue17289` x38 | Kakadu 6.2, 9-7 | 2418 × 3234 RGB | 1,408,314 | 8.2 | 6.9 | 6.5 | 1.0 (32.0) | 2.0 |
| `issue13051` x24 | Kakadu 7.9 (HathiTrust), 9-7 | 1809 × 2867 grey | 191,497 | 6.6 | 6.5 | 6.0 | 1.0 (40.9) | 5.7 |
| `issue9650` x20 | LuraTech, 9-7 | 3307 × 4676 grey | 171,821 | 28.5 | 22.1 | 17.4 | 1.0 (40.6) | 15.3 |
| `issue11004` x1 | `AVLT`, 5-3 | 2480 × 3507 RGB | 130,459 | 33.3 | 34.1 | 38.9 | 1.0 (20.0) | 17.4 |
| `issue12579` x21 | OpenJPEG, 5-3, 2 layers | 692 × 979 RGB | 81,182 | 5.4 | 5.5 | 4.9 | 1.0 (29.5) | 2.3 |
| `bug1749563` x10 | Photoshop, 9-7 | 1190 × 1683 RGB | 33,435 | 6.5 | 4.4 | 4.2 | 1.0 (60.4) | 2.0 |
| `issue12752` x11 | RICOH scanner, 5-3 | 1752 × 1240 RGB | 44,836 | 22.5 | 13.8 | 12.0 | 1.0 (34.3) | 5.6 |
| `worldjournal…` x30 | Kakadu 8.0 (IA background) | 2430 × 3717 RGB | 308,803 | 42.4 | 26.2 | 21.4 | 1.0 (33.9) | 6.4 |
| IA 2008 book, x104 | LuraTech (IA background) | 1999 × 3363 RGB | 27,852 | 177 | 92.3 | 74.0 | 1.0 (43.2) | 19.9 |
| `issue7802` x6 | Kakadu 7.1, 9-7 | 3433 × 4769 grey | 87,262 | 38.3 | 30.2 | 24.0 | 1.0 (46.1) | 17.1 |
| `bug1199237` x109 | iText service, 9-7, 20 tiles | 1269 × 952 RGB | 321,856 | 9.1 | 7.7 | 6.6 | 1.0 (28.9) | 2.5 |

- **Lossless formats:**
  - **Flate:** 5.4–177 times the JPX, median 21.
  - **PNG-predicted Flate:** 4.4–92, median 12. That is 0.52–1.02 of plain Flate (median 0.79).
  - **Lossless 5-3 JPX:** 4.2–74, median 9.7; 0.73–1.14 of PNG Flate (median 0.87).
- **Lossy formats:**
  - **9-7 at the same size:** keeps the size but changes the whole picture: 20 to 60 dB against what viewers showed before.
  - **JPEG q95:** 2.0–20 times, and lossy as well.
- **Scanned pages.** The Internet Archive's and LuraTech's scans grow most (22–92 times): their backgrounds are smooth layers coded at 100–700:1 (inference).

### 5.2 Which format

- **PNG-predicted Flate is exact, PDF/A-safe and read the same way everywhere.**
  - `ImageRedaction.ClearSamples` writes plain Flate today. Adding PNG row filters to its writer saves a median 21% on these images, and on every other format it writes (inference).
- **A lossless 5-3 JPX writer is the size option.**
  - It saves a median 13% over PNG Flate and needs an encoder: MQ coder, the three coding passes, tag trees, packet headers.
  - The MQ coder and its Qe table are the ones JBIG2 uses (T.800 Annex C, Table C.2), so PdfOmnibus's `MqDecoder` has a counterpart to write (inference).
  - Writing JPX brings back §6.2.8.3 of PDF/A and section 2.3's depth and colour questions.
  - If PdfOmnibus writes it anyway, keep to what every engine read identically in section 2.3 (inference from those tests):
    - 8-bit samples (16-bit ones come out ±1 apart between engines);
    - 1, 3 or 4 components, none sub-sampled or signed;
    - an explicit `/ColorSpace`, no `/Decode`;
    - 5-3 with every pass;
    - opacity in a separate `/SMask`, not in the data;
    - a JP2 file with one `colr` box (16, 17 or 12) and TNsot right, or 0.
- **No lossy re-encoding.** It changes every pixel outside the area, against #172's "keeps every pixel outside the areas". It would also put the new picture's coding noise on top of the old (inference).

### 5.3 The image dictionary written

- `/Filter /FlateDecode`.
- `/DecodeParms << /Predictor 15 /Colors n /BitsPerComponent b /Columns w >>`, where `b` is the written depth.
- `/BitsPerComponent` 8, or 16 for 9–16-bit sources; the index depth (1, 2, 4 or 8) under Indexed.
- `/ColorSpace`: the dictionary's own, else from the JPX `colr` box (section 9.4).
- An opacity channel becomes a separate `/SMask` (section 9.4).
- Drop `/SMaskInData`, the filters before JPXDecode and their `DecodeParms`.

---

## 6. Test data, encoders and oracles

### 6.1 The conformance codestreams (T.803)

- **What T.803 says.** T.803 (02/2024) "contains a normative electronic attachment with the codestreams", from the ITU or from ISO ([T.803][t803], front matter; clause 7 "Copyright"). Annex G lists `file1.jp2` to `file9.jp2` with a peak tolerance of 4.
- **ISO's terms.** ISO's download is `electronic_insert.zip` (125 MB). Its terms permit use "in their original format without any modifications for the purposes specified in their respective ISO standard(s)" ([ISO electronic insert][iso-insert]).
- **The openjpeg-data mirror.** openjpeg-data mirrors p0_01–p0_16, p1_01–p1_07 and file1–file9 in `input/conformance`, under a COPYRIGHT file ([COPYRIGHT][ojd-copyright]):
  - "Copyright holders agree not to assert … for use in hardware or software products claiming conformance to or testing conformance to the JPEG 2000 Standard … No right to these files is granted for non JPEG 2000 Standard uses … This copyright notice must be included in all copies."
- **So:** fine for tests, not an MIT licence. Download at test time from a pinned openjpeg-data commit and check SHA-256 (inference).
- **openjpeg-data declares no licence at all** ([README.md][ojd-readme]). Its 259 `input/nonregression` files are bug reports and fuzz cases ([README.txt][ojd-nonreg]).
  - OpenJPEG's [test_suite.ctest.in][oj-suite] lists them: 87 decodes that must fail, and others checked against [md5refs.txt][oj-md5].
  - They are useful for the decoder's robustness tests, downloaded the same way.

### 6.2 pdf.js test files

- **Local** (Apache-2.0 repository; 25 images): `bug_jpx.pdf`, `jp2k-resetprob.pdf`, `jpx_numcomps.pdf`, `jpx_smaskindata.pdf`, `jpx_subsampling.pdf`, `red_stamp.pdf`, `issue3371.pdf` (password `ELXRTQWS`), `issue12213.pdf`, `issue19326.pdf`. `perf_codecs_jpx.pdf` is in the manifest but not in PdfOmnibus's corpus copy.
- **Linked, with JPX (tested):** `bug865858`, `bug1199237`, `bug1659412`, `bug1737260`, `bug1749563`, `bug1901253` (10200 × 14031, ABBYY), `isssue18194`, `issue7802`, `issue9650`, `issue11004`, `issue11306`, `issue11518`, `issue12213.1`, `issue12579`, `issue12752`, `issue13051`, `issue14301`, `issue15220`, `issue16454`, `issue16782`, `issue17289`, `issue18896`, `issue19319`, `issue19954`.
  - These carry no licence; download them, as the corpus does.

### 6.3 Encoders for fixtures

- **opj_compress 2.5.4** ([opj_compress.c][oj-compress] L93–330):
  - `-r` (rates) or `-q` (PSNR) per layer; `-n` resolutions; `-b` code-block size (≤ 64 × 64); `-c` precincts; `-t` tiles; `-p` progression; `-POC`.
  - `-SOP`, `-EPH`, `-PLT`, `-TLM`, `-TP R|L|C` tile-parts.
  - `-M` code-block styles: 1 bypass, 2 reset, 4 termination on each pass, 8 vertically causal, 16 predictable termination, 32 segmentation symbols.
  - `-ROI c=,U=` (a component up-shift), `-d` and `-T` offsets, `-I` 9-7, `-mct 0|1|2`.
  - `-F w,h,n,depth,{s,u}@dx×dy:…` raw input with per-component sub-sampling, which `mkcases.py` used **(tested)**.
  - It writes no PPM or PPT. PdfOmnibus's `make_jpx_fixtures.py` already moves headers there itself.
- **Pillow** ([image-file-formats.rst][pil-docs] L739–839):
  - `quality_mode`, `quality_layers`, `num_resolutions`, `codeblock_size`, `precinct_size`, `irreversible`, `mct`, `progression`, `tile_size`, `offset`, `tile_offset`, `signed` (9.4.0), `no_jp2`, `comment`, `plt`, `xml`/`xmp` (13.1.0).
- **Hand-made JP2 boxes** (`mkcases.py`, section 8) cover what no encoder writes: `pclr` with `cmap`, `cdef` order and opacity first, sYCC, a second `jp2c`, `xml`/`uuid`, and a signed bit set in SIZ.
  - Acrobat's TNsot error is one byte per SOT.
- **Grok** (AGPL-3.0) and Kakadu's demo binaries can be run as tools but not shipped. Kakadu's are "for demonstration purposes only" ([Kakadu downloads][kakadu-dl]).

### 6.4 Oracles

- **pdfium, through pypdfium2:** `PdfImage.get_bitmap(render=False)` returns its decoded and colour-converted image **(tested)**. It aborts the process on JPX image masks and some colour-space mismatches, so run it in a child process.
- **MuPDF, through PyMuPDF:** `Pixmap(doc, xref)` gives MuPDF's image with its alpha **(tested)**.
- **pdf.js:** pdfjs-dist's `JpxImage.decode` or the page's image objects **(tested)**.
- **OpenJPEG's opj_decompress:** native-precision samples, the reference for exact tests. It needs `-allow-partial` to see what non-strict decoding keeps.
- **Not independent of OpenJPEG:** all five PDF engines run OpenJPEG; Grok incorporates OpenJPEG's code ([LICENSE][grok-license] L678–690); the `jpeg2k` crate wraps a port of it.
- **Independent decoders:**
  - JasPer (exact on 5-3, ±9 on 9-7, refuses Acrobat's TNsot);
  - FFmpeg's native decoder (LGPL, [jpeg2000dec.c][ffmpeg-j2k]);
  - hayro-jpeg2000 (MIT/Apache, [README][hayro-j2k]).
  - jpeg.org lists OpenJPEG, JasPer and JJ2000 as reference software ([jpeg.org][jpeg-org-sw]). FFmpeg and hayro were not run.

---

## 7. The planned design against the evidence

| Point of the plan | Verdict | Evidence |
|---|---|---|
| Decode JP2 and raw codestreams | Confirmed; raw codestreams are common enough (1 real file, 18 images) and every viewer reads them | §1.1, §1.4 |
| Packets, all progression orders, precincts, layers, every code-block style | Confirmed; real files need tiles, layers, RLCP/LRCP/RPCL, SOP/EPH and five styles; PPM, PPT, POC and RGN appear only in conformance data | §1.4 |
| (not in the plan) Acrobat's TNsot | **Add: don't validate TNsot** (98 images) | §2.4 |
| 9-7 | Confirmed, **in float32 as OpenJPEG does**, to match what viewers show | §2.2, §2.5 |
| Sub-sampled components, palettes, `cdef`, opacity, SMaskInData | Decode them, but **refuse in redaction where viewers differ** | §2.3 |
| Redact pixel by pixel | Confirmed for lossless sources; **lossy sources leave traces outside the area: add a margin and say so** | §3.2 |
| Write again "as the note says" | **Flate with PNG predictors**, not JPX | §5 |
| Two images differing only in the areas give the same image | **Holds only for lossless sources.** For lossy ones, test that the output depends only on the decoded samples outside the cleared region | §3.2 |
| Corpus check | Confirmed; 25 corpus images, plus the linked ones when downloaded | §1.4, §6.2 |

---

## 8. Method

- **Standards.**
  - ISO 32000-1 from Adobe's free copy, read with `pdftotext`. PDF 2.0's Table 87 from the pdf-raku extraction, commit `df304246`.
  - ITU-T T.800 (06/2019), T.801 (06/2021 and 08/2002) and T.803 (02/2024) from itu.int. The current T.800 (07/2024) and T.801 (08/2023) would not download.
  - veraPDF profiles at `fc5a92f2`.
- **Source code** read at fixed commits (partly by helper agents, whose citations I spot-checked):
  - pdf.js `9d95b376` and `2e945113`, pdf.js.openjpeg `266c1f21`;
  - OpenJPEG `8314119b` and v2.5.4 `6c4a29b0`;
  - pdfium `55c6fbbb`; poppler `e0dc1fe3` and `ce20cfbe`;
  - MuPDF `89d33741`, PyMuPDF `7d809f81`; Ghostscript `2cde312f`;
  - JasPer `5ce57f67`, Grok `f56fc8c3`;
  - pdfSweep `9cea41ec`, iText `9f57c252`, Commons Imaging `6f04ccc2`, PDFBox `6609e985`;
  - Stirling-PDF `5d96f73a`, OCRmyPDF `7b7707bc`, pdfcpu `a21a372d`, openjpeg-data `39524bd3`, OSS-Fuzz `8300007e`.
  - CVE counts from the NVD API on 2026-12-04.
- **Files:**
  - PdfOmnibus's corpus copy of pdf.js's test PDFs (v6.5.438), and the 282 of its 462 linked PDFs that still downloaded;
  - Govdocs1 threads 000–002 from digitalcorpora's S3 (726 PDFs);
  - 8 Internet Archive books: a 2008 `americana` book recoded by LuraDocument PDF 2.28, `yellowstonenatio217yell`, `wortedesnachrufe00stei`, `wotb_9381887`, `nicholsmosomanu1lauf`, `triadkicknetsam6keck`, `worldjournal19940721toro`, `worldjournal19951007toro`.
  - Kept outside the repository.
- **Tests:** Python and Node scripts in `output/jpx-research/scripts`, gitignored, not kept in the repository:
  1. **`extract_jpx.py`, `jpxinfo.py`, `survey.py`:** every JPXDecode image's bytes and dictionary; boxes, markers, SOT fields and features; the counts of section 1.4.
  2. **`mkcases.py`:** 47 cases in the container, from opj_compress 2.5.0 (raw `-F` input for low depths and sub-sampling) and hand-written JP2 boxes. **`build_pdfs.py`** wraps each in a one-page PDF.
  3. **Decoding:**
     - `decode_win.py`: pdfium `get_bitmap(render=False)` and page render in a child process; PyMuPDF `Pixmap(doc, xref)` and render; Pillow.
     - `pdfjs_decode.mjs`: pdf.js's image objects.
     - `decode_docker.py`: opj_decompress, grk_decompress, jasper, `pdftoppm`, `pdfimages -png`, Ghostscript `ppmraw` at 72 dpi, `mutool draw`.
     - `analyze.py` prints sample points.
  4. **`mkreal.py`:** 18 real images copied with their dictionaries into one-page PDFs (pypdf `clone`) and rendered by all engines.
  5. **`mktrunc.py`:** truncated, damaged and padded codestreams.
  6. **`bulk_docker.py`:** 355 real images through opj_decompress, Grok and JasPer.
  7. **`support.py`:** analysis and synthesis matrices of both wavelets for 1–6 levels.
  8. **`leak_test.py`:** section 3.2.
  9. **`sizes.py`:** section 5.1.
  10. **PyMuPDF `apply_redactions(images=PDF_REDACT_IMAGE_PIXELS)`** on six cases, saved plain and with `garbage=4, deflate=True`.
- **Not run:** Acrobat, Kakadu, FFmpeg, hayro, pdfSweep, xpdf; poppler and Ghostscript only in their Ubuntu 24.04 versions.
- **PdfOmnibus.** `src/PdfOmnibus/Redaction/ImageRedaction.cs` (JPXDecode in `Formats`) and, read only, `src/PdfOmnibus/Images/Jpx`, its decoder core done and the wavelets in progress.

---

## 9. Recommendation for PdfOmnibus

### 9.1 Decoder core

- **Input.**
  - A JP2 or JPX file: signature, `ftyp`, `jp2h` (`ihdr`, `bpcc`, every `colr`, `pclr`, `cmap`, `cdef`, `res `), and the first `jp2c`.
  - Or a raw codestream starting `FF4F FF51`.
  - Skip other boxes. Refuse fragment tables (`ftbl`) and compositing layer headers (`jplh`, `jpch`); none occur in the survey.
- **Markers.** SIZ, COD, COC, QCD, QCC, RGN, POC, PPM, PPT, SOT and SOD, plus SOP and EPH in packets. Skip TLM, PLM, PLT, CRG and COM.
- **Part 2 and HT.** Refuse Rsiz bit 15 or 14, CAP, and Part 2 markers (MCT, MCC, MCO, NLT, ATK, DCO, CBD, ADS, DFS). Part 2's decorrelation and NLT are in the JPX baseline but in no file seen.
- **Tile-parts.**
  - Don't validate TNsot: Acrobat's TPsot = TNsot is common (section 2.4). The current `JpxCodestream` already ignores it (read only).
  - A Psot of 0 runs to EOC.
  - A tile-part longer than the data, or a missing EOC, is truncation: decode it for display, but report it.
- **Code-blocks.**
  - The MQ decoder with T.800 Table C.2 (the same coder as JBIG2's).
  - All six styles: bypass is in no real file here, but opj_compress writes it (`-M 1`).
  - Bit-planes ≤ 37, passes ≤ 164 per packet (B.10.6).
- **Limits**, checked from SIZ and COD before allocating (section 3.5):
  - T.800's ranges, as typed errors, not assertions;
  - `/Width` × `/Height` and the SIZ size each ≤ a pixel cap;
  - total samples, tiles × components and code-blocks per tile capped;
  - precision ≤ 31 as OpenJPEG has, or ≤ 16 as Grok has, which covers every file seen;
  - `long` arithmetic, checked.
- **Tests:**
  - Each feature of section 1.4 decodes to opj_decompress's samples exactly for 5-3.
  - Fuzz cases from openjpeg-data's non-regression set, downloaded, must fail cleanly or decode.

### 9.2 Wavelets, components and colour

- **Dequantization:** none, derived and expounded. ROI max-shift (Annex H).
- **Wavelets:**
  - 5-3 exactly per Annex F.
  - 9-7 in float32 with OpenJPEG's lifting constants, `two_invK` scaling and `lrintf` rounding, matching viewers. Expect ±1 against other float orders and up to ±9 against JasPer.
- **Component transforms:** RCT and ICT on components 0–2 only when their sizes are equal (OpenJPEG's fix for CVE-2012-1499). Then DC shift and clamp.
- **Output at native precision and sign,** one plane per component. Display conversion to 8 bits belongs to the caller (section 2.2's differences).
- **JP2 interpretation:**
  - `pclr` through `cmap`, indices clamped. Skip it when the PDF `/ColorSpace` is Indexed, as every engine does.
  - `cdef` reorders colour channels and marks opacity.
  - Colour: the PDF `/ColorSpace` if present; else the `colr` box of highest PREC, with APPROX as tie-break (§7.4.9): enumerated 16, 17, 12, or the ICC profile.
  - sYCC → RGB (420, 422, 444) for display only.
- **Tests:** the pdf.js corpus images decode to pdfium's `get_bitmap` and MuPDF's Pixmap within ±1, once section 2.3's cases are excluded.

### 9.3 Redaction: refuse, remove the image whole, and say why

- **The rule.** Refuse where viewers disagree about what the image shows (section 2.3); the redaction would otherwise change some viewer's picture outside the areas.
- **Where one engine is simply wrong,** and the rewrite makes it agree with the others, accept and report. Examples: pdfium's double compositing of SMaskInData 1 alpha; Ghostscript without `/BitsPerComponent`.

Refuse:
- **Damage:**
  - any decoding error;
  - a missing EOC;
  - a tile-part longer than the data. Every engine draws such an image as nothing, so removing it changes no viewer's page **(tested)**.
- **Capabilities:** Part 2 or HT (section 9.1); compositing layers or fragments; `/ImageMask true` (pdfium aborts, the others disagree).
- **Size:** `/Width` or `/Height` ≠ the SIZ image size (pdfium crops a real scan, the others scale).
- **Components:**
  - any component with XRsiz or YRsiz ≠ 1;
  - signed components;
  - components of different depths;
  - a channel count, after palette and `cdef`, other than the colour space's, apart from the one accepted opacity channel below.
- **Depth:**
  - below 8 bits outside an Indexed space (4-bit white is 240 in pdfium, MuPDF, poppler, 255 in pdf.js, Ghostscript; 3 real images in 2 files);
  - above 16 bits.
  - Depths 9–16 differ only by rounding (±1) and are accepted.
- **Colour:**
  - an enumerated space other than 16, 17 and 12 (sYCC and e-sYCC: pdf.js doesn't convert under a `/ColorSpace`, poppler never does);
  - a `colr` ICC or vendor box chosen when `/ColorSpace` is absent (pdfium and pdf.js drop ICC, MuPDF and Ghostscript apply it);
  - a palette under a `/ColorSpace` that is not Indexed and whose component count differs from the palette's columns.
  - None of these occurs in the survey: 0 images.
- **Opacity:**
  - SMaskInData 2 or a premultiplied channel (`cdef` type 2);
  - more than one opacity channel, or one tied to a colour (Asoc ≠ 0);
  - an opacity channel when SMaskInData is 0 or absent (MuPDF shows it, the others don't);
  - SMaskInData ≠ 0 together with `/SMask`, which ISO 32000-1 forbids (pdf.js and Ghostscript use `/SMask`, pdfium and MuPDF the data).
  - `issue11306`, which marks one channel both type 1 and type 2, is refused by this rule.
- **/Decode:**
  - non-default without `/ColorSpace` (MuPDF and poppler apply it, pdfium and pdf.js don't);
  - non-default on a raw codestream (pdfium draws it black or white).
  - With `/ColorSpace` and a JP2 file, every engine applies it **(tested)**: keep it.
- **The stream:** filters after JPXDecode. Filters before it are decoded first (FlateDecode and ASCII85Decode occur).

Accept and clear:
- Decode at full resolution, every layer.
- Set each reached pixel to the paper, as `ClearSamples` does.
- **SMaskInData 1, with one unpremultiplied opacity channel for the whole image (`cdef` type 1, Asoc 0):** clear the reached pixels in both planes, the opacity ones to transparent, and write the opacity as `/SMask`. Every engine then draws the same picture **(tested)**. Report that pdfium showed semi-transparent pixels lighter before.
- **Lossy sources** (9-7, or 5-3 with any code-block's passes stopping above bit-plane 0, or an ROI shift):
  - clear a margin around each area as well;
  - report "the image was compressed lossily: pixels near the area keep traces of what was there".
  - Default margin: 8 pixels. From section 3.2 it removes the part where the mean trace is 2.4–12.7 levels (inference).
  - Offer the margin as an option. Offer too a strict policy that removes lossy JPX images whole, as today (section 9.7).
- **Lossless sources:** clear exactly the reached pixels.
- **Report:** per image, pixels cleared, the margin, and what was dropped. That includes metadata boxes (EXIF, XMP, `xml`), COM text, data after EOC, other codestreams, components no viewer showed, and an opacity channel turned into `/SMask`.

### 9.4 What to write

- **The stream:** Flate with PNG predictors (`/Predictor 15`), filters chosen per row. Use this for every Flate image `ImageRedaction` writes, not just JPX.
- **Depth:**
  - 8 bits for 8-bit sources;
  - 16 for 9–16 bits, each sample shifted up by 16 − p;
  - under Indexed, the index depth, with the PDF palette as it was.
- **Colour space:** the dictionary's own; else DeviceRGB, DeviceGray or DeviceCMYK from enumerated 16, 17 or 12.
- **A JPX palette without an Indexed `/ColorSpace`:** write `/Indexed` with that palette (columns as the base space, entries as the lookup string). Every engine expands such a palette the same way **(tested)**.
- **Opacity:** `/SMask`, 8-bit `DeviceGray`, from the opacity channel scaled as the colour is.
- **Keep:** `/Decode` (when accepted), `/Intent`, `/Interpolate`, and the keys `ImageRedaction` keeps today.
- **Drop:** `/SMaskInData`, `/DecodeParms`, the filters before JPXDecode and `/Metadata`. Never copy a box or a codestream byte.
- **Later, optional:** a lossless 5-3 JPX writer, a median 13% smaller, within the limits of section 5.2.

### 9.5 Tests and fixtures

- **Fixtures.** Extend `tools/fixtures/make_jpx_fixtures.py` with the redaction cases. Each disagreeing case of section 2.3 becomes a refusal test, made the way `mkcases.py` made them:
  - sub-sampled components, signed, 1/2/4-bit grey;
  - sYCC under `/DeviceRGB`;
  - palette under `/DeviceGray`;
  - RGBA with SMaskInData 0, 2, and with `/SMask`;
  - `/Decode` without `/ColorSpace`; `/ImageMask`;
  - `/Width` ≠ SIZ; component-count mismatches;
  - EOC removed; cut at 30%, 60% and 90%.
- **Accepted cases:**
  - 8-bit grey, RGB, CMYK; 12 and 16-bit; Indexed with a 4-bit `pclr`;
  - a JPX palette without `/ColorSpace`; `cdef` reordering;
  - RGBA with SMaskInData 1; `/Decode` under a `/ColorSpace` in JP2;
  - Acrobat's TNsot (set TNsot one short in an opj codestream of 6 layers with `-TP L`);
  - data after EOC, `xml`, `uuid` with EXIF.
- **Independence:**
  - Two lossless sources that differ only inside the area give identical streams.
  - For lossy sources: the output outside the cleared region equals the decoded source exactly, and the output depends on nothing but those samples. Two codestreams that decode to the same samples outside the cleared region give identical streams.
- **The margin.** Every pixel within the margin shows the paper.
- **Oracles:**
  - opj_decompress for exact samples;
  - pdfium (child process) and MuPDF for what viewers show;
  - JasPer for 5-3 exactness;
  - the redacted PDF rendered in MuPDF, poppler and pdfium.
- **The corpus check.**
  - Decode the 25 corpus JPX images and compare with OpenJPEG.
  - Expected refusals: `jpx_subsampling` (4 sub-sampled), `jpx_numcomps` (count mismatches), `jpx_smaskindata` (3 with SMaskInData 2), `issue19326` (opacity with `/SMask`, 16-bit grey and alpha). Redact a band across each of the others.
  - With `--download`, the linked files add the Acrobat TNsot, LuraTech size-mismatch and iOS opacity cases.
- **Conformance data.** Download p0/p1 and file1–9 from a pinned openjpeg-data commit, with SHA-256; don't commit them (section 6.1).

### 9.6 What this changes in the plan

- **Write Flate with PNG predictors, not JPX** (section 5).
- **Add a margin and a lossy-source report;** the independence test holds only for lossless sources (section 3.2).
- **Refuse section 9.3's cases.** In the survey they cost 8 of 578 images, in 5 files: 3 below 8 bits, 2 whose `/Width` differs from SIZ, and 3 with an opacity channel the rules exclude. Today every partly covered JPX image is removed.
- **Keep the decoder tolerant of Acrobat's TNsot;** add it as a test.
- **Turn SMaskInData 1 into `/SMask`.**

### 9.7 Open points

1. **The lossy policy is a decision for the user.**
   - Section 3.2 shows that no rewrite removes all traces from a lossy source.
   - Options: a margin with a report (recommended), a strict option that removes lossy JPX images whole as today, or both.
   - The 8-pixel default rests on two pictures and OpenJPEG's encoder. Kakadu's rate control was not measured.
2. **Acrobat and Kakadu were not run.** Acrobat's JPEG 2000 engine is unknown, and Adobe's help pages could not be fetched.
3. **PDF 2.0's prose of §7.4.9** was not available; only its Table 87.
4. **poppler and Ghostscript were tested only at 24.02 and 10.02.1.**
   - poppler's garbled RGBA, and Ghostscript's misreading without `/BitsPerComponent`, may be fixed in current releases.
   - pdftoppm's renders were 1–3 levels darker than its decoded samples, for a Flate image too: rendering, not JPX.
5. **pdfium's aborts** (libc++ hardening on JPX image masks, and an exit on 3 components under `/DeviceCMYK`) come from pypdfium2's build. Chrome's build was not checked.
6. **pdf.js's reduced-resolution decode** of a 2028 × 3319 image under Node was observed, not traced to its cause. It does not affect redaction.
7. **The far-field trace (section 3.2)** was measured, not attacked. Whether it identifies content in practice is not shown.
8. **JasPer's 9-7 differences** are put down to fixed-point arithmetic from its results; I did not read its wavelet code.

## 10. What PdfOmnibus chose

Decided while building it:

- **The lossy policy (open point 1): the recommended default.**
  - A lossily coded image loses the 8 pixels around each area as well, and the report says that faint traces stay beyond them.
  - `RedactionCleanup.LossyJpeg2000Margin` sets the margin, and `RemoveLossyJpeg2000Images` removes such images whole.
  - "Lossy" means the 9-7 wavelet, quantization, an ROI shift, or a code-block whose passes stop above its last bit-plane (`JpxDecoding.Lossy`).
- **Flate with PNG predictors** for every image redaction writes with Flate (section 9.4).
  - A lossless 5-3 JPX writer was built and checked against OpenJPEG: all 58 fixtures coded again decoded to the same samples.
  - It was then left out of the repository: section 5.2's 13% didn't outweigh PDF/A and the colour questions.
- **A JP2 palette under a PDF Indexed space is refused,** as pdfium draws it black (section 2.3). That also removes `issue12213`'s image, which section 9.5 didn't list.
- **Cut-short data** decodes as non-strict OpenJPEG decodes it, with corrupted code-blocks dropped, so CorpusCheck can still compare it. Redaction refuses it, since no engine draws it.
- **The decoder matches OpenJPEG to the sample,** 9-7 included, on 57 fixtures and on 23 of the 24 corpus images. The 24th is pdf.js's `bug_jpx.pdf`, which corrupts OpenJPEG 2.5.3's heap; PdfOmnibus's samples match pdfium's there.
- **Across a band of each corpus image:** 12 are cleared (5 lossy, with the margin) and 12 removed whole.
  - The 12 removed, by the reasons of section 9.3: 4 sub-sampled, 3 /SMaskInData 2, 3 channel-count mismatches, 1 opacity channel /SMaskInData leaves out, 1 palette under Indexed.

<!-- Link definitions -->
[iso32000-1]: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
[iso2-t87]: https://github.com/pdf-raku/PDF-ISO_32000_2-raku/blob/df30424692e87c837b0dfe63dace9621ac18d69e/resources/ISO_32000_2/Table_87-Additional_entries_specific_to_an_image_dictionary.json
[t800]: https://www.itu.int/rec/T-REC-T.800-201906-S/en
[t801]: https://www.itu.int/rec/T-REC-T.801-202106-S/en
[t801-2002]: https://www.itu.int/rec/T-REC-T.801-200208-S/en
[t803]: https://www.itu.int/rec/T-REC-T.803-202402-I/en
[vera-jpx]: https://github.com/veraPDF/veraPDF-validation-profiles/tree/fc5a92f2f8019232cc8890598a0f3a635588283f/PDF_A/2b/6.2%20Graphics/6.2.8%20Images/6.2.8.3%20JPEG2000
[pj-17946]: https://github.com/mozilla/pdf.js/pull/17946
[pj-19329]: https://github.com/mozilla/pdf.js/pull/19329
[pj-19525]: https://github.com/mozilla/pdf.js/pull/19525
[pj-19893]: https://github.com/mozilla/pdf.js/pull/19893
[pj-22169]: https://github.com/mozilla/pdf.js/pull/22169
[pj-jpx]: https://github.com/mozilla/pdf.js/blob/9d95b376813783755dee7c8ead636352f2b88b53/src/core/jpx.js
[pj-image]: https://github.com/mozilla/pdf.js/blob/9d95b376813783755dee7c8ead636352f2b88b53/src/core/image.js
[pj-eval]: https://github.com/mozilla/pdf.js/blob/9d95b376813783755dee7c8ead636352f2b88b53/src/core/evaluator.js
[pj-resizer]: https://github.com/mozilla/pdf.js/blob/9d95b376813783755dee7c8ead636352f2b88b53/src/core/image_resizer.js
[pj-manifest]: https://github.com/mozilla/pdf.js/blob/9d95b376813783755dee7c8ead636352f2b88b53/test/test_manifest.json
[pj-old]: https://github.com/mozilla/pdf.js/blob/2e945113302ec7568071667c0fc74bd2b18c918a/src/core/jpx.js
[pjo-decoder]: https://github.com/mozilla/pdf.js.openjpeg/blob/266c1f2169db6fcb3edd915c8f40ded9d71be13f/src/decoder.c
[pjo-compile]: https://github.com/mozilla/pdf.js.openjpeg/blob/266c1f2169db6fcb3edd915c8f40ded9d71be13f/compile.sh
[pjo-docker]: https://github.com/mozilla/pdf.js.openjpeg/blob/266c1f2169db6fcb3edd915c8f40ded9d71be13f/Dockerfile
[pf-readme]: https://pdfium.googlesource.com/pdfium/+/55c6fbbb294852757509204aaca66e5b0d246738/third_party/libopenjpeg/README.pdfium
[pf-cjpx]: https://pdfium.googlesource.com/pdfium/+/55c6fbbb294852757509204aaca66e5b0d246738/core/fxcodec/jpx/cjpx_decoder.cpp
[pf-dib]: https://pdfium.googlesource.com/pdfium/+/55c6fbbb294852757509204aaca66e5b0d246738/core/fpdfapi/page/cpdf_dib.cpp
[pf-conv]: https://pdfium.googlesource.com/pdfium/+/55c6fbbb294852757509204aaca66e5b0d246738/core/fpdfapi/page/jpx_decode_conversion.cpp
[pf-fuzz]: https://pdfium.googlesource.com/pdfium/+/55c6fbbb294852757509204aaca66e5b0d246738/testing/fuzzers/pdf_jpx_fuzzer_common.cc
[pp-jpx]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/e0dc1fe37e9aa671d65d531b21f2b3bc9d526a77/poppler/JPEG2000Stream.cc
[pp-gfx]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/e0dc1fe37e9aa671d65d531b21f2b3bc9d526a77/poppler/Gfx.cc
[pp-remove]: https://gitlab.freedesktop.org/poppler/poppler/-/commit/097554169bad115d1710a0528bff1fa96052bac1
[pp-oldjpx]: https://gitlab.freedesktop.org/poppler/poppler/-/blob/ce20cfbeea33bdff08600d2490488eb9b33c33aa/poppler/JPXStream.cc
[mu-loadjpx]: https://github.com/ArtifexSoftware/mupdf/blob/89d33741015848d0cafdd67bf9048aaf50b89de2/source/fitz/load-jpx.c
[mu-clean]: https://github.com/ArtifexSoftware/mupdf/blob/89d33741015848d0cafdd67bf9048aaf50b89de2/source/pdf/pdf-clean.c
[mu-oj]: https://github.com/ArtifexSoftware/thirdparty-openjpeg/commit/957029eb875eee1118743f200cb86da9d8289de2
[pm-page-rst]: https://github.com/pymupdf/PyMuPDF/blob/7d809f8194819b4150d05c0290d7fac1af87c0b0/docs/page.rst
[gs-sjpx]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/base/sjpx_openjpeg.c
[gs-pdfimage]: https://github.com/ArtifexSoftware/ghostpdl/blob/2cde312f4554b42da25436671ac79ae75818363f/pdf/pdf_image.c
[adobe-notices]: https://www.adobe.com/products/eula/third_party-archive.html
[oj-readme]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/README.md
[oj-j2k]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/lib/openjp2/j2k.c
[oj-jp2]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/lib/openjp2/jp2.c
[oj-dwt]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/lib/openjp2/dwt.c
[oj-tcd]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/lib/openjp2/tcd.c
[oj-t2]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/lib/openjp2/t2.c
[oj-h]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/lib/openjp2/openjpeg.h
[oj-color]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/bin/common/color.c
[oj-convert]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/src/bin/jp2/convert.c
[oj-compress]: https://github.com/uclouvain/openjpeg/blob/6c4a29b00211eb0430fa0e5e890f1ce5c80f409f/src/bin/jp2/opj_compress.c
[oj-suite]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/tests/nonregression/test_suite.ctest.in
[oj-md5]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/tests/nonregression/md5refs.txt
[oj-fuzz]: https://github.com/uclouvain/openjpeg/blob/8314119b067c0fc77834731168daaebd379fdb12/tests/fuzzers/opj_decompress_fuzzer_J2K.cpp
[oj-fix1]: https://github.com/uclouvain/openjpeg/commit/734d57d5f7842aa7c2c9f36d62131ab4d8bd6c87
[oj-fix2]: https://github.com/uclouvain/openjpeg/commit/3fbe71369019df0b47c7a2be4fab8c05768f2f32
[oj-fix3]: https://github.com/uclouvain/openjpeg/commit/024b8407392cb0b82b04b58ed256094ed5799e04
[oj-fix4]: https://github.com/uclouvain/openjpeg/commit/28094e1ebfa420f9a0bdc7a11b8d4ee5f154db35
[oj-fix5]: https://github.com/uclouvain/openjpeg/commit/7bd884f8750892de4f50bf4642fcfbe7011c6bdf
[oj-1178]: https://github.com/uclouvain/openjpeg/issues/1178
[oj-1472]: https://github.com/uclouvain/openjpeg/issues/1472
[ojd-copyright]: https://github.com/uclouvain/openjpeg-data/blob/39524bd3a601d90ed8e0177559400d23945f96a9/input/conformance/COPYRIGHT
[ojd-readme]: https://github.com/uclouvain/openjpeg-data/blob/39524bd3a601d90ed8e0177559400d23945f96a9/README.md
[ojd-nonreg]: https://github.com/uclouvain/openjpeg-data/blob/39524bd3a601d90ed8e0177559400d23945f96a9/input/nonregression/README.txt
[iso-insert]: https://standards.iso.org/iso-iec/15444/-4/ed-4/en/
[jas-license]: https://github.com/jasper-software/jasper/blob/5ce57f67e0011e0d2483992a5d77a092b1b64eb7/LICENSE.txt
[jas-init]: https://github.com/jasper-software/jasper/blob/5ce57f67e0011e0d2483992a5d77a092b1b64eb7/src/libjasper/base/jas_init.c
[jas-cmake]: https://github.com/jasper-software/jasper/blob/5ce57f67e0011e0d2483992a5d77a092b1b64eb7/CMakeLists.txt
[jas-dec]: https://github.com/jasper-software/jasper/blob/5ce57f67e0011e0d2483992a5d77a092b1b64eb7/src/libjasper/jpc/jpc_dec.c
[grok-license]: https://github.com/GrokImageCompression/grok/blob/f56fc8c32fa8db1340353ef3511a73eaf11fcc8c/LICENSE
[grok-limits]: https://github.com/GrokImageCompression/grok/blob/f56fc8c32fa8db1340353ef3511a73eaf11fcc8c/src/lib/core/codestream/CodeStreamLimits.h
[ossfuzz-oj]: https://github.com/google/oss-fuzz/blob/8300007e434fe316ea185a98dac0bc5c0db40b54/projects/openjpeg/project.yaml
[cve-2016-8332]: https://www.cve.org/CVERecord?id=CVE-2016-8332
[cve-2016-5139]: https://www.cve.org/CVERecord?id=CVE-2016-5139
[cve-2020-6851]: https://www.cve.org/CVERecord?id=CVE-2020-6851
[cve-2016-9112]: https://www.cve.org/CVERecord?id=CVE-2016-9112
[cve-2016-1626]: https://www.cve.org/CVERecord?id=CVE-2016-1626
[cve-2021-3575]: https://www.cve.org/CVERecord?id=CVE-2021-3575
[cve-2016-1651]: https://www.cve.org/CVERecord?id=CVE-2016-1651
[cve-2025-54874]: https://www.cve.org/CVERecord?id=CVE-2025-54874
[cve-2019-6988]: https://www.cve.org/CVERecord?id=CVE-2019-6988
[cve-2023-39328]: https://www.cve.org/CVERecord?id=CVE-2023-39328
[cve-2021-3272]: https://www.cve.org/CVERecord?id=CVE-2021-3272
[cve-2017-2820]: https://www.cve.org/CVERecord?id=CVE-2017-2820
[cve-2018-8100]: https://www.cve.org/CVERecord?id=CVE-2018-8100
[cve-2014-1275]: https://www.cve.org/CVERecord?id=CVE-2014-1275
[cve-2017-3045]: https://www.cve.org/CVERecord?id=CVE-2017-3045
[cve-2020-6112]: https://www.cve.org/CVERecord?id=CVE-2020-6112
[sw-filter]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpFilter.java
[sw-img]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/util/CleanUpImageUtil.java
[sw-proc]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpProcessor.java
[ci-formats]: https://github.com/apache/commons-imaging/blob/6f04ccc2cf8c867298579c355c6d88fd74da3e7b/src/main/java/org/apache/commons/imaging/ImageFormats.java
[jdk-imageio]: https://docs.oracle.com/en/java/javase/21/docs/api/java.desktop/javax/imageio/package-summary.html
[apryse-redact]: https://docs.apryse.com/web/guides/features/redaction/redact
[foxit-mark]: https://www.foxit.com/resource-hub/user-guide/foxit-pdf-editor-for-windows/mark-for-redaction/
[prt]: https://github.com/freedomofpress/pdf-redact-tools/blob/a927f81fa30fd4245a3e9d3fff1b3cbd20f1e254/pdf-redact-tools
[stirling-manual]: https://github.com/Stirling-Tools/Stirling-PDF/blob/5d96f73ab1fb2af338ebe1ac10b7ca933950def1/app/core/src/main/java/stirling/software/SPDF/controller/api/security/ManualRedactionService.java
[stirling-pdfutils]: https://github.com/Stirling-Tools/Stirling-PDF/blob/5d96f73ab1fb2af338ebe1ac10b7ca933950def1/app/common/src/main/java/stirling/software/common/util/PdfUtils.java
[ocr-advanced]: https://github.com/ocrmypdf/OCRmyPDF/blob/7b7707bcc35b3edc246123c555f78f5230b90bcf/docs/advanced.md
[pdfbox-jpx]: https://github.com/apache/pdfbox/blob/6609e9856f7ef435fb15052651a34412de385fa9/pdfbox/src/main/java/org/apache/pdfbox/filter/JPXFilter.java
[jai-license]: https://github.com/jai-imageio/jai-imageio-jpeg2000/blob/7ff8cc5f72d17f537585382576ebaace65e53379/LICENSE-JJ2000.txt
[jai-readme]: https://github.com/jai-imageio/jai-imageio-jpeg2000/blob/7ff8cc5f72d17f537585382576ebaace65e53379/README.md
[pdfcpu-filter]: https://github.com/pdfcpu/pdfcpu/blob/a21a372de6864eccd9e554df63c7950dfd1a4b47/pkg/filter/filter.go
[pil-docs]: https://github.com/python-pillow/Pillow/blob/f5fbe13299e772d1af2612364faced99b01e5e22/docs/handbook/image-file-formats.rst
[kakadu-dl]: https://kakadusoftware.com/documentation-downloads/downloads/
[ffmpeg-j2k]: https://github.com/FFmpeg/FFmpeg/blob/c707d0ca3164d6abd6dca3df97304d6feef0faf4/libavcodec/jpeg2000dec.c
[hayro-j2k]: https://github.com/LaurenzV/hayro/blob/2caf278738c21e9209e1f32b7e35dd89a0cd044a/hayro-jpeg2000/README.md
[jpeg-org-sw]: https://jpeg.org/jpeg2000/software.html
[pl-jpeg]: jpeg-redaction.md
