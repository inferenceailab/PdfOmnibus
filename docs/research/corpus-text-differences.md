# Text extraction: where PdfOmnibus and pypdf differ on the corpus

What PdfOmnibus's text extraction gets right and wrong on pdf.js's test files (tag v6.5.438), and why.

**How it was measured:**
- `tools/corpus/compare_text.py` compares PdfOmnibus's text with pypdf 7.2.0's, whitespace aside and in any order.
- Each file whose characters were less than 95% alike was also read with poppler's `pdftotext` and MuPDF's `mutool draw -F txt`, to see which reader is right.
- pypdf is the CI's reference because it runs anywhere, but it is often wrong in these cases: it prints raw codes or glyph names where the font gives no text.

**Before and after the fixes below,** in a local run where pypdf reads 859 of the 873 files PdfOmnibus reads:

| | Before | After |
|---|---|---|
| Same characters as pypdf | 757 | 770 |
| 95% or more alike | 7 | 4 |
| Further apart | 95 | 85 |

## Fixed: 16 files

| Cause | Files |
|---|---|
| An embedded Type 1 program's built-in encoding was ignored, and StandardEncoding taken instead. TeX's Computer Modern fonts put ligatures and math symbols where StandardEncoding has none: "ﬁeld" read as "eld", "10.80" as "10:80". | issue6231_1, issue6901, issue8844, issue12504, issue14565, issue2833, bug859204 |
| `/ToUnicode /Identity-H`, a name rather than a CMap stream, gave no text. pdf.js and poppler read it as codes that are their own Unicode. | bug1650302_reduced, issue4402_reduced, issue11915, issue12418_reduced |
| Flate data whose zlib checksum is wrong lost everything. .NET's `ZLibStream` throws before handing over what it inflated; viewers don't check the checksum. | issue11651, issue13316_reduced |
| Zapf Dingbats' glyph names (`a1` to `a191`) were used for every font. TeX's bitmap Type 3 fonts name each glyph "a" and its code, which came out as arrows and stars. | french_diacritics, issue918 |
| A bare `-` in a `TJ` array lost the whole text object. Viewers read it as 0. | bug1953099 |

## Still different: 85 files

### pypdf is the one that differs: 63 files
PdfOmnibus's text agrees with poppler's or MuPDF's (95% or more alike); pypdf's doesn't.
- **Mostly,** pypdf prints glyph names (`/g0035`, `/LW010000`) or raw codes where a font has no Unicode mapping.
- **The rest** are reading-order or spacing differences, where pypdf keeps content order.

arial_unicode_en_cidfont, bug1011159, bug1027533, bug1028735, bug1146106, bug1151216, bug911034,
cff_bluescale_small_zones, complex_ttf_font, ContentStreamCycleType3insideType3, ContentStreamNoCycleType3insideType3,
issue2128r, issue2176, issue2537r, issue2884_reduced, issue3323, issue3405r, issue3521, issue4304, issue5010,
issue5070, issue5256, issue5377, issue5701, issue5954, issue7696, issue7769, issue7901, issue9534_reduced,
issue9655_reduced, issue10640, issue11016_reduced, issue11131_reduced, issue11403_reduced, issue11555,
issue11768_reduced, issue13147, issue13343, issue14999_reduced, issue15516_reduced, issue16176, issue16538,
issue18117, issue19695, issue20232, issue20453, issue_cff_unsigned_bbox, noembed-eucjp, noembed-identity,
noembed-identity-2, noembed-jis7, noembed-sjis, perf_text_cff_embedded_variants, perf_text_type3_bitmap,
perf_text_type3_vector, PDFJS-7562-reduced, SimFang-variant, simpletype3font, Type3WordSpacing, vertical,
XiaoBiaoSong, 90ms_rksj_h_sample, issue4402_reduced (fixed above; pypdf still differs)

### No reader can know the text: 13 files
- **Composite fonts that aren't embedded, with no ToUnicode,** whose codes are glyph numbers of a font the file doesn't contain.
  - pypdf and poppler print the codes as characters.
  - MuPDF guesses with its own substitute fonts' glyph numbers, and gets some right.
  - PdfOmnibus gives no text rather than wrong text.
  - Files: issue11242_reduced, issue11578_reduced, issue15441, issue15443, issue15594_reduced, issue15977_reduced, issue19550, issue4722, issue9915_reduced.
- **issue5801:** its "ToUnicode" is the Identity-H CMap itself, which maps codes to glyphs, not to text. PdfOmnibus reads no text from it; the others print the codes.
- **issue11549_reduced, font_ascent_descent, issue19802:**
  - fonts with neither ToUnicode nor usable glyph names
  - each reader prints something different, and none of it is the text

### The others read less than PdfOmnibus: 3 files
- **crypt_filters:** encrypted with crypt filters. Neither poppler nor MuPDF decrypts it; PdfOmnibus and pypdf do.
- **bug859204, issue14953:** poppler and MuPDF give no text, and PdfOmnibus and pypdf agree.

### PdfOmnibus differs, with reason: 6 files
- **issue3566:** a CFF (Type1C) program whose built-in encoding PdfOmnibus doesn't read yet. Reading it would need a CFF parser; for Type 1 programs this was fixed.
- **sci-notation:** a number in scientific notation (`1e2`) as an operand. PdfOmnibus reads the text shown with it; the others drop that text.
- **issue4550, bug1365930:** a few characters of fonts without ToUnicode differ (poppler and MuPDF don't agree either).
- **issue13916:** a Type 3 font without glyph names that the readers decode three different ways.
- **perf_text_cjk_nonembedded:** CJK text in a predefined CMap other than Identity, which PdfOmnibus reads as two-byte codes without mapping them to Unicode (PdfOmnibus doesn't carry Adobe's CJK CMaps).
