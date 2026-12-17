# JPEG images in redaction: what others do, how it fails, what PDF readers accept

**As of 2026-12-03.** Every claim links to a primary source: a standard, a tool's source code or documentation, a paper, or a CVE record.
Claims I worked out but that no source states are marked **(inference)**. Behaviours checked with a small program are marked **(tested)**: Pillow 12.2.0 and 13.0.0 (libjpeg-turbo), ImageMagick 7.1.1-36, PyMuPDF 2.2 with MuPDF 1.28.6 and jpeglib 1.0.2, on Windows (section 8). Points I could not confirm are listed in section 9.6.

Purpose: what to know before redacting JPEG images (Phase 26 of the [roadmap](../../ROADMAP.md)).

Licences: MuPDF and pdfSweep are AGPL or commercial; this note describes their behaviour and does not copy their code. libjpeg-turbo (IJG and BSD-3-Clause), pdf.js (Apache-2.0), pdfium (BSD-3-Clause) and Pillow (MIT-CMU) are described from their code.

---

## Top findings

1. **The planned design holds in outline, with one change.**
   - jpegtran's `-wipe` and a medical-imaging tool already redact JPEG in the coefficient domain and keep every other block bit for bit (section 3).
2. **Change: clear whole blocks; don't re-encode the blocks on an area's edge.**
   - A pixel kept in a block that straddles the area was decoded from coefficients that depend on all 64 samples of the block, the removed ones included.
   - Ho and Chang identified redacted content from such blocks, and name "removing the whole 8 × 8 pixel block" as the countermeasure (section 4.3).
   - An edge block at the image's right or bottom edge also keeps padding samples that the encoder copied from the edge pixels (section 4.5).
3. **Neither AGPL tool keeps JPEG as JPEG coefficients.**
   - MuPDF decodes the image, clears a rectangle and stores raw samples; Flate comes only if the save deflates **(tested)**.
   - pdfSweep re-encodes the whole image as JPEG at quality 1.0 through Java's ImageIO, which can't read CMYK JPEG (section 2).
4. **Copies of the picture travel in markers and after the end of the image.**
   - These are EXIF thumbnails (CVE-2005-0406), JFIF and JFXX thumbnails, Photoshop and XMP thumbnails, MPF previews and other trailers, and bytes left after EOI (acropalypse).
   - jpegtran's `-copy all` copies thumbnails "as-is; they will not be transformed" (section 4.1, 4.2).
5. **Don't keep the block's average.**
   - DicomCleaner first kept each redacted block's DC ("the average color of the block").
   - Its author changed to "a consistent mid-gray value" because that "was sometimes not sufficient to actually obscure the readability of the text" (section 3.2). A DC-only block of the paper's colour is right.
6. **Refusing arithmetic, 12-bit, lossless and hierarchical JPEG costs little.**
   - ISO 32000-1 allows baseline and progressive JPEG with one byte per component.
   - pdf.js decodes neither arithmetic nor 12-bit JPEG, and Chrome's pdfium build has arithmetic decoding switched off (sections 1.1, 5).
7. **Pillow writes nearly every test input (tested).**
   - It writes progressive files, 4:4:4/4:2:2/4:2:0 sampling, restart markers (10.2.0 and later), CMYK with Adobe's marker and inverted samples, RGB without a transform, and 16-bit tables (SOF1).
   - ImageMagick writes arithmetic and YCCK files. jpeglib reads coefficients for comparison (section 6).

---

## 1. DCTDecode in PDF

### 1.1 Which JPEG PDF allows

- **ISO 32000-1 §7.4.8.**
  - DCTDecode "decodes grayscale or colour image data that has been encoded in the JPEG baseline format"; "Each component value shall occupy a byte" ([ISO 32000-1][iso32000-1] p. 34).
  - "beginning with PDF 1.3, the DCTDecode filter shall support the progressive JPEG extension" (p. 35).
  - NOTE 5: "There is no benefit to using progressive JPEG for stream data that is embedded in a PDF file" (p. 35).
- **Table 89.** A "DCTDecode filter shall always deliver 8-bit samples", and `ColorSpace` is required for every image except JPX ones ([ISO 32000-1][iso32000-1] pp. 206–207).
- **Adobe's rules apply.** "PDF DCT Encoding shall exactly follow those rules established by Adobe for PostScript" (Table 13, footnote a), meaning Technical Note #5116.
  - Its DCTDecode "will decode any JPEG Baseline DCT or Extended sequential DCT compressed image". "SOF0, SOF1, DHT, RSTm, EOI, SOS, DQT, DRI, and COM markers are properly decoded". APPn markers are "skipped over harmlessly except for the Adobe reserved marker" ([TN 5116][tn5116] §6, p. 8).
  - "These markers are not decoded: SOF2-SOF15, DAC, DNL, DHP, EXP" (§6, p. 8). The note dates from 1992; progressive came with PDF 1.3.
- **T.81's coding processes** ([T.81][t81] §4.11, Table 1, p. 22):
  - baseline: 8-bit samples, sequential, Huffman, "2 AC and 2 DC tables";
  - extended: 8- or 12-bit, sequential or progressive, Huffman or arithmetic, 4 tables of each;
  - lossless and hierarchical processes besides.
- **Table limits.** For quantization tables, "Pq shall be zero for 8 bit sample precision P" ([T.81][t81] B.2.4.1, p. 40). A baseline Huffman table number is 0 or 1 (Table B.5, p. 41).
- **So PDF's JPEG is SOF0, SOF1 or SOF2 with 8-bit samples (inference from the above).** Arithmetic coding (SOF9–11), 12-bit samples, lossless (SOF3) and hierarchical (SOF5–7, SOF13–15) JPEG are outside ISO 32000-1.

### 1.2 ColorTransform and Adobe's APP14 marker

- **ISO 32000-1, Table 13** ([ISO 32000-1][iso32000-1] p. 35):
  - `ColorTransform` 0 is "No transformation".
  - 1 means "RGB values shall be transformed to YUV before encoding and from YUV to RGB after decoding". For four components it means CMYK to and from YUVK. It is ignored for one or two components.
  - "If the encoding algorithm has inserted the Adobe-defined marker code … the value of this dictionary entry shall be ignored."
  - Without both, the default "shall be 1 if the image has three components and 0 otherwise".
- **ISO 32000-2.** I did not have the standard. An extraction of PDF 2.0's Table 13 has the same rules with "YCbCr" for "YUV", and names the marker "X'FFEE, sometimes called 'APPE' or 'APP14'" ([PDF 2.0 Table 13 extract][iso2-t13]).
- **The marker** ([TN 5116][tn5116] §18, p. 27):
  - It is 14 bytes long: "Adobe", a two-byte version, two-byte "flags0" and "flags1", and a "One-byte color transform code".
  - Flags0's 0x8000 bit means "Encoder used Blend=1 downsampling". "1 bits in flags1 pass information essential for decoding."
  - "more bytes can be added to the marker."
- **The transforms** ([TN 5116][tn5116] §13, pp. 18–19):
  - RGB to YCC uses the CCIR 601 equations.
  - CMYK to YCCK applies the same equations "on R = (255-C), G = (255-M), and B = (255-Y)", with "K … passed through unchanged".
- **How decoders choose.** They don't all choose the same way:
  - **libjpeg guesses from markers, then component IDs.**
    - For three components: JFIF means YCbCr, ahead of an APP14 marker; APP14 transform 0 means RGB, 1 means YCbCr.
    - Without either, IDs 1, 2, 3 mean YCbCr and IDs `'R'`, `'G'`, `'B'` mean RGB ([jdapimin.c][ljt-jdapimin] L150–192).
    - For four components: APP14 0 means CMYK, 2 means YCCK, and no marker means CMYK (L195–214).
  - **MuPDF applies the PDF rule.** The default is 1 for three components; the "Adobe APP marker overrides ColorTransform from PDF" ([filter-dct.c][mu-dct] L254–279).
  - **pdf.js** checks the APP14 transform first, then `ColorTransform` 0, then IDs `R`, `G`, `B`; otherwise it converts three components ([jpg.js][pdfjs-jpg] L1105–1135).
  - **pdfium** leaves the decision to libjpeg when APP14 is present, and keeps three components as stored when there is no transform ([libjpeg_scanline_decoder.cpp][pdfium-libjpeg] L120–126). Its `ColorTransform` default is 1 whatever the component count ([cpdf_dib.cpp][pdfium-dib] L566–569).
- **Consequence (inference).** A rewritten file must keep these:
  - whether the source had a JFIF APP0 and an Adobe APP14;
  - the APP14 transform byte;
  - the component IDs;
  - the stream's `DecodeParms`.

  Otherwise a reader may change its YCbCr-or-RGB decision, and every colour outside the area changes.

### 1.3 Inverted CMYK and `/Decode [1 0 1 0 1 0 1 0]`

- **Photoshop's convention.** "Adobe Photoshop writes inverted data in CMYK JPEG files: 0 represents 100% ink coverage, rather than 0% ink as you'd expect", and libjpeg leaves the inversion to the application ([libjpeg.txt][ljt-libjpeg] L1601–1615).
- **PDFs invert with the Decode array.**
  - MuPDF's DCT filter says: "For JPEG images embedded in PDF files, the CMYK data is normal. For JPEG images created by Photoshop, the CMYK data is inverted" ([filter-dct.c][mu-dct] L195–198).
  - When MuPDF embeds a JPEG file it sets `invert_cmyk` ([image.c][mu-fzimage] L1557–1561). It then writes `/Decode [1 0 1 0 1 0 1 0]` for four components ([pdf-image.c][mu-image] L589–606). **(tested):** PyMuPDF inserting a Pillow CMYK JPEG wrote exactly that array.
  - iText marks a JPEG with an "Adobe" APP14 as inverted, and then writes the same array for any image that has neither 1 nor 3 components ([JpegImageHelper.java][it-jpeg] L160–170, L226–238).
- **pdf.js doesn't invert; `/Decode` does.**
  - Its JPEG decoder returns the stored samples, with YCCK turned back into CMYK ([jpg.js][pdfjs-jpg] L1163–1175, L1193–1235). The image code applies `/Decode` ([image.js][pdfjs-image] L331–341, L537–560).
  - The decoder used to invert CMYK by default when the data did not come from a PDF. That code went in [b1511e5][pdfjs-b1511] (2026-08-21) and [75ceea3][pdfjs-75cee] (2026-11-04).
  - The removed comment read "In PDF files, JPEG images with CMYK colour spaces are usually inverted (this can be observed by extracting the raw image data)".
- **Pillow follows the convention.** It writes CMYK with raw mode `CMYK;I` ("assume adobe conventions") and reads Adobe CMYK the same way ([JpegImagePlugin.py][pil-plugin] L631, L398–399).
  - **(tested):** a no-ink CMYK image saved by Pillow 12.2.0 has an APP14 with transform 0, component IDs `C`, `M`, `Y`, `K`, and stored samples of 255. Pillow reads it back as (0, 0, 0, 0).
- **The paper, in stored component values (inference from Table 13 and [TN 5116][tn5116] §13).** It goes through `/Decode` first, as `ImageRedaction.Paper` already does, then through the JPEG transform:

| Image | Paper as stored in the JPEG |
|---|---|
| DeviceGray | 255 |
| DeviceRGB, transformed (YCbCr) | Y 255, Cb 128, Cr 128 |
| DeviceRGB, not transformed | 255, 255, 255 |
| DeviceCMYK, no `/Decode`, APP14 0 or none | 0, 0, 0, 0 |
| DeviceCMYK, `/Decode [1 0 …]`, APP14 0 (Photoshop) | 255, 255, 255, 255 |
| DeviceCMYK, `/Decode [1 0 …]`, APP14 2 (YCCK) | Y 0, Cb 128, Cr 128, K 255 |
| DeviceCMYK, no `/Decode`, APP14 2 | Y 255, Cb 128, Cr 128, K 0 |

- **A flat block's DC.**
  - The forward DCT of a block of level v gives S(0,0) = 8 × (v − 128). Quantized, that is round(S / Q0). A decoder shows 128 + Sq × Q0 / 8, clamped to 0..255 ([T.81][t81] A.3.1, A.3.3, A.3.4).
  - 128 comes out exactly. For 0 and 255, rounding away from 128 lets the clamp give the exact value **(inference)**.
  - Example: with Q0 = 50, rounding 1016 / 50 to nearest gives 20, which shows 253; rounding up to 21 shows 255.

---

## 2. What the AGPL tools do with JPEG

### 2.1 MuPDF

Read at [MuPDF][mu-repo] `master` commit `e4f61c83` (2026-12-02).

- **One path for every image.** With `PDF_REDACT_IMAGE_PIXELS`, the default in C and in PyMuPDF, every drawn image goes to `pdf_redact_image_filter_pixels`, whatever its filter ([pdf-clean.c][mu-clean] L1123, L1145–1150).
- **Fully covered images** are dropped (L876–902).
- **Otherwise the whole image is decoded to a pixmap** (L653). For DCT that goes through libjpeg, honouring `ColorTransform` and APP14 ([filter-dct.c][mu-dct] L254–279). A Separation image is converted to CMYK, and other non-device spaces to RGB ([pdf-clean.c][mu-clean] L669–677).
- **No block handling.**
  - The bounding box of each redaction quad, in image space and rounded outward, is set to 0 (subtractive spaces) or 255 (L719–740).
  - A mask is set opaque there (L743–756).
- **The result is stored raw.**
  - `fz_new_image_from_pixmap` makes an image without a compressed buffer ([pdf-clean.c][mu-clean] L950–960; [image.c][mu-fzimage] L1245–1261, L1387–1392).
  - `pdf_add_image` therefore writes raw 8-bit samples with no `/Filter` ([pdf-image.c][mu-image] L571–572, L705–813).
  - PyMuPDF's documentation: "a new image of format PNG is created … the new, modified PNG image currently is **stored uncompressed**" ([page.rst][pm-page-rst] L359).
- **(tested)** PyMuPDF 2.2 with MuPDF 1.28.6, redacting part of a 64 × 48 JPEG:
  - The RGB image became 9,216 bytes of raw samples with no `/Filter`.
  - The CMYK image, which had `/Decode [1 0 1 0 1 0 1 0]`, became 12,288 bytes with no `/Filter` and no `/Decode`: the inversion went into the samples.
  - Saving with `deflate=True` gave `/FlateDecode`.
- **JPEG recompression is a separate feature.** MuPDF can recompress images to JPEG ([pdf-image-rewriter.c][mu-rewriter] L398–440). Its redaction code doesn't call it (inference from [pdf-clean.c][mu-clean]).

### 2.2 iText pdfSweep

Read at [pdfSweep][sw-repo] `develop` commit `9cea41ec`; iText kernel at `a32096e7`.

- **DCT is never cleaned in place.** DCTDecode, JBIG2Decode and JPXDecode are excluded from direct cleaning ([PdfCleanUpFilter.java][sw-filter] L96–97, L108–114, L517–531).
- **The JPEG bytes are re-encoded whole.**
  - `getImageBytes` returns the DCT data undecoded ([PdfImageXObject.java][it-xobj] L210–240, L359–371).
  - `CleanUpImageUtil` reads JPEG with `ImageIO.read` (L112–122) and fills each area's rectangle with white (L53, L86–102).
  - It writes the image with ImageIO's JPEG writer, in `MODE_EXPLICIT` at quality 1.0, and an `IIOImage` without metadata ([CleanUpImageUtil.java][sw-img] L124–167).
- **Edges.** Bounds are rounded inward ([CleanUpHelperUtil.java][sw-help] L46–59), so a pixel only partly in the area keeps its value **(inference, as in [redaction.md][pl-redaction] §2.4)**.
- **What Java's JPEG plug-in does** ([JDK JPEG metadata][jdk-jpeg]):
  - "CMYK and YCCK images are currently not supported." "An exception is thrown if an attempt is made to read an image in an unsupported jpeg colorspace as a `BufferedImage`."
  - Without metadata, "RGB images are converted to YCbCr, subsampled in the chrominance channels by half both vertically and horizontally, and written with a JFIF `APP0` marker segment."
- **Consequences (inference, not run):**
  - every block of the image is coded again, with 4:2:0 chroma whatever the source had;
  - the source's APPn markers are dropped;
  - a CMYK JPEG raises `CleanupImageHandlingUtilException`, which no pdfSweep class catches ([PdfCleanUpFilter.java][sw-filter] L443–468).
- **The source's `/Decode`** is copied onto the new image ([PdfCleanUpProcessor.java][sw-proc] L857–859).

---

## 3. Redaction in the coefficient domain elsewhere

### 3.1 jpegtran `-wipe` (libjpeg-turbo)

Read at [libjpeg-turbo][ljt-repo] `main` commit `5b2e0e92`.

- **The option.** `-wipe WxH+X+Y` will "Wipe (gray out) a rectangular region" ([jpegtran.1][ljt-jpegtran1] L221–226).
  - With `f` ("flatten"), the region is "filled with the average of adjacent blocks". With `r` ("reflect"), it is filled "with repeated reflections of the outside region" (L228–234).
- **History.** It appeared in IJG libjpeg 9a, 2014 ([change.log][ljt-ijgchange] L36–38). libjpeg-turbo has it since 2.1 beta1 ([ChangeLog.md][ljt-changelog] L1213, L1324–1326).
- **Granularity: whole iMCUs.**
  - The region's corner moves to the iMCU boundary above and left ([transupp.c][ljt-transupp] L1848–1849). Its size is rounded up "to cover the requested" region (L1823–1830).
  - For a colour image an iMCU is one MCU: 8·Hmax × 8·Vmax pixels, 16 × 16 for 4:2:0.
- **The fill.**
  - `do_wipe` sets every coefficient of every block in the region to zero, in each component, with the region scaled by the component's sampling factors. Its comment: "fill with zero (neutral gray)" (L633–665).
  - A zero DC decodes to level 128 (section 1.3).
  - `do_flatten` zeroes the blocks too, then sets their DC to the mean of the DCs of the blocks left and right of the region (L668–715). `do_reflect` copies blocks from outside (L718–786).
- **Everything else is copied.**
  - `jpeg_copy_critical_parameters` copies the quantization tables, and each component's ID, sampling factors and table number ([jctrans.c][ljt-jctrans] L71–161). The coefficient arrays pass through.
  - Dummy blocks are made anew on output: "all zeroes in the AC entries, DC entries equal to previous block's DC value" (L338–352).
- **Markers.**
  - libjpeg writes its own JFIF APP0 with "No thumbnail image" ([jcmarker.c][ljt-jcmarker] L355–385), or its own APP14 with version 100, flags 0 and a transform from the colour space (L390–432). It picks between them from the colour space it guessed ([jctrans.c][ljt-jctrans] L95–100; [jcparam.c][ljt-jcparam] L333–411).
  - The default is `-copy comments`. `-copy all` "preserves miscellaneous markers … such as JFIF thumbnails, Exif data, and Photoshop settings … this option will copy thumbnails as-is; they will not be transformed" ([jpegtran.1][ljt-jpegtran1] L270–289).
  - Only duplicates of JFIF and Adobe are skipped ([transupp.c][ljt-transupp] L2495–2537). A JFXX APP0 doesn't start with "JFIF", so `-copy all` copies it **(inference from L2517–2525)**.
- **Restart markers.** jpegtran writes none by default, "even if the source file contains them" ([usage.txt][ljt-usage] L657–660).

### 3.2 DicomCleaner: block-selective redaction of medical JPEG

- **The paper.** Clunie and Gebow: "The irreversible (lossy) JPEG compression scheme works on small blocks of the image independently, hence, redaction can selectively be confined only to those blocks containing identifying text, leaving all other blocks unchanged" ([Clunie & Gebow 2015][clunie], abstract).
- **The tool's documentation** ([DicomCleaner usage][dicomcleaner]):
  - Baseline 8-bit JPEG is "treated specially, and are not decompressed".
  - "only those 8x8 blocks that are to be blacked out are affected, and all other 8x8 blocks are untouched. A side effect is to increased the blacked out regions in size to align with block boundaries."
  - "rather than black being used as the replacement value, the average color of the block is used (current DC coefficient value)."
- **The author's later change.** In 2025 he wrote that the resulting pixelation "was sometimes not sufficient to actually obscure the readability of the text, so I changed to a more complex solution that uses a consistent mid-gray value" ([DICOM forum, 2025-10-15][dicomforum]).
- **What PdfOmnibus takes from it (inference).** Align the region to blocks, don't code edge blocks again, and fill with a value that doesn't depend on the source.

---

## 4. How JPEG redactions fail

### 4.1 Thumbnails and previews in markers

- **The CVE.** CVE-2005-0406: "image processing software that modifies JPEG images might not modify the original EXIF thumbnail, which could lead to an information leak of potentially sensitive visual information that had been removed from the main JPEG image" ([CVE-2005-0406][cve-2005-0406]).
  - The advisory behind it lists "2003-07-xx tech.tv moderator incident - private parts in the thumbnail" ([RedTeam rt-sa-2005-008][redteam]).
- **The 2003 bug report** ([GNOME bug 118262][gnome-118262], 2003-07-25):
  - Someone had extracted "the Photoshop-written thumbnails" from cropped JPEGs, "which show the un-cropped image". A GIMP developer "Confirmed that this is a standard exif thumbnail".
  - Another replied: "the support of saving unchanged exif is then actually a security problem."
- **A crawl** ([Murdoch & Dornseif, 21C3 2004][murdoch]):
  - "Picture was cropped, thumbnail remains uncropped" (slide 35).
  - "Applications usually are leaving unknown EXIF headers (thumbnails?) untouched" (slide 38).
  - Of 372,105 crawled files, 69,603 had thumbnails (18.7%), and 6,441 were flagged "interesting" (slide 47). They include "Cropping", "People removing their friends" and "Identity Hiding" (slides 49–50).
- **Where copies of the picture live:**
  - EXIF: the 1st IFD may hold a thumbnail "as a JPEG stream (from SOI to EOI)" inside APP1 ([Exif 2.32][exif232] §4.5.8, pp. 22–23).
  - JFIF APP0: `Xthumbnail`, `Ythumbnail` and "(RGB)n … Packed (24-bit) RGB values for the thumbnail pixels" ([JFIF 1.02][jfif] p. 6).
  - JFXX APP0: a thumbnail "coded using JPEG", or stored with 1 or 3 bytes per pixel (p. 7).
  - Photoshop image resources 1033 and 1036 are thumbnails ([Photoshop file format][ps-spec], "Image Resource IDs"), stored in JPEG's APP13 ([ExifTool JPEG tags][et-jpeg]).
  - XMP: `xmp:Thumbnails` with `ThumbnailImage`, and extended XMP spread over several APP1 segments ([ExifTool XMP tags][et-xmp]).
  - MPF: APP2 "MPF" images are "stored as a JPEG trailer"; the first "Large Thumbnail" is extracted as `PreviewImage` ([ExifTool MPF tags][et-mpf]).
  - Others: APP2 and APP3 preview images, and trailers after EOI (Samsung, Google, embedded video, and more) ([ExifTool JPEG tags][et-jpeg]).
- **Markers also change rendering.** pdf.js blanks the EXIF block before using the browser's decoder, so that "a non-default EXIF orientation won't cause the image to be rotated" ([jpeg_stream.js][pdfjs-stream] L172–180).

### 4.2 Data after the end of the image

- **Android.** CVE-2023-21036 (Pixel Markup) is "a possible failure to truncate images" ([CVE-2023-21036][cve-2023-21036]).
  - The edited file was opened without `O_TRUNC`, so the end of the original stayed after the new image ([Buchanan, "Exploiting aCropalypse"][acropalypse]; PNG).
- **Windows.** CVE-2023-28303 is the Windows Snipping Tool's information disclosure ([CVE-2023-28303][cve-2023-28303]). BleepingComputer reports the same behaviour with JPG files ([BleepingComputer][bleeping]).
- **What it means here (inference).** A file PdfOmnibus writes from scratch ends at its own EOI. Nothing after the source's EOI is kept.

### 4.3 Residual information in partly covered blocks

- **The paper.** Ho and Chang: lossy compression "spreads" each pixel "to its surroundings … Hence, information of the original pixels might not be completely purged by replacing pixels in the compressed image". It "can be exploited when the content has low entropy" ([Ho & Chang, IH 2008][ho-chang], abstract).
- **The experiment** (§4.1, Fig. 3, pp. 8–9):
  - They take an 8 × 8 block compressed at quality q1, redact some columns, and compress it again at q2. An adversary then picks the original among two templates.
  - Success "improves almost linearly" with higher q2, and "falls to 0.5" at smaller q2.
- **Their countermeasure.** "Since JPEG quantizes the block independently, by removing the whole 8 × 8 pixel block, all compression artifacts will be purged" (§5, p. 13).
- **Applied to the planned edge path (inference).**
  - Re-encoding an edge block with the source's tables is their case with q2 = q1: between the two regimes, and not shown to be safe.
  - In general, each sample kept in a straddling block is a function of all 64 coefficients, so of the removed samples too.
  - A block wholly outside the area depends only on its own samples ([T.81][t81] A.3.3).

### 4.4 Keeping the block average

- Keeping each redacted block's DC leaves an 8 × 8 mosaic. DicomCleaner's author dropped it because text stayed readable (section 3.2).
- Mosaicked text has been recovered automatically ([redaction.md][pl-redaction] §5, Hill et al.).

### 4.5 Padding samples and dummy blocks

- **What T.81 asks of encoders.**
  - They "shall extend" a component to whole blocks. For interleaved scans they also add whole blocks until the count is a multiple of Hi and Vi.
  - "It is recommended that any incomplete MCUs be completed by replication of the right-most column and the bottom line of each component" ([T.81][t81] A.2.4, p. 26).
- **libjpeg follows the recommendation.**
  - It replicates the right column and the bottom row ([jcsample.c][ljt-jcsample] L95–112; [jcprepct.c][ljt-jcprepct] L117).
  - It gives a dummy block a zero AC and the "DC entries equal to previous block's DC value" ([jccoefct.c][ljt-jccoefct] L160–168, L304–331).
- **Consequences (inference).**
  - A padding sample is a copy of an edge pixel. A dummy block carries the 8 × 8 average of the last real block in its row.
  - Decoders don't show either, but both are in the file.
  - When redacted pixels touch the right or bottom edge, a rewrite that keeps padding samples or the source's dummy blocks keeps an approximation of them.

### 4.6 Progressive JPEG

- **No documented failure.** I found no redaction failure specific to progressive scans. Hofer and Böhme's 2023 study of progressive JPEG in information hiding and forensics was not read (section 9.6).
- **The mechanism (inference).**
  - A progressive file spreads each block's coefficients over several scans: the DC scan may be interleaved, "All other scans shall have only one component" ([T.81][t81] G.1.1.1.1).
  - A tool that changes some scans leaves the others. Decoding every scan to final coefficients and writing one sequential scan avoids this.
- **(tested):** Pillow saved one image as baseline and as progressive, both at quality 80 with 4:2:0. jpeglib read the same quantized coefficients from both files.

---

## 5. Which JPEG processes readers decode

| Reader | Sequential (SOF0/1) | Progressive (SOF2) | Arithmetic | 12-bit | Lossless, hierarchical |
|---|---|---|---|---|---|
| pdf.js `jpg.js` | yes | yes | no | no | no |
| pdfium (Chrome build, libjpeg-turbo 3.1.0) | yes | yes | no | no (inference) | lossless not checked, hierarchical no |
| MuPDF (IJG libjpeg 10) | yes | yes | yes | not checked | not checked |
| libjpeg-turbo (upstream default) | yes | yes | yes (since 1.1) | yes (separate API, since 3.0) | lossless yes (since 3.0), hierarchical no |

- **pdf.js.**
  - It parses SOF0, SOF1 and SOF2 ([jpg.js][pdfjs-jpg] L854–900). Any other frame marker ends in "unknown marker" (L993–1020).
  - "NOTE: only 8-bit JPEG images are supported in this decoder" (L159).
  - It uses the browser's decoder only for SOF0–2 with one or three components and no `ColorTransform` 0 ([jpeg_utils.js][pdfjs-utils] L133–158; [jpeg_stream.js][pdfjs-stream] L130–201).
- **pdfium.**
  - It builds with libjpeg-turbo by default ([third_party/BUILD.gn][pdfium-third] L324–347), pinned to Chromium's copy ([DEPS][pdfium-deps] L181, L474–476). That copy is libjpeg-turbo 3.1.0 ([README.chromium][cr-ljt-readme]).
  - In that copy, `C_ARITH_CODING_SUPPORTED` and `D_ARITH_CODING_SUPPORTED` are commented out ([jconfig.h][cr-ljt-jconfig] L13, L16), and `jdarith.c` isn't compiled ([BUILD.gn][cr-ljt-build]).
  - Valid JPEG depths are 1, 2, 4, 8 and 16 bits ([cpdf_image.cpp][pdfium-image] L50–57). libjpeg-turbo's 8-bit API refuses other precisions ([jdapistd.c][ljt-jdapistd] L200–201).
  - An optional decoder in Rust (zune-jpeg) sits behind `pdf_enable_rust_jpeg` ([pdfium.gni][pdfium-gni] L65–67; [rust_jpeg_ffi.rs][pdfium-rust] L5–7). Not checked.
- **MuPDF.** It bundles IJG libjpeg "10 25-Jan-2026" ([jversion.h][mu-ijg-ver] L12), compiled with `jdarith.c` ([Makelists][mu-makelists] L200) and `D_ARITH_CODING_SUPPORTED` ([jmorecfg.h][mu-ijg-cfg] L406).
- **libjpeg-turbo.**
  - It never decodes hierarchical JPEG ([jdmarker.c][ljt-jdmarker] L1025–1034).
  - Arithmetic decoding came in 1.1 ([ChangeLog.md][ljt-changelog] L2808, L2833). 12-bit and lossless came through separate entry points in 3.0 (L829, L935–958).
  - It refuses sampling ratios that aren't whole numbers: `JERR_FRACT_SAMPLE_NOTIMPL` ([jdsample.c][ljt-jdsample] L551–557).
  - Its own usage notes warn that "arithmetic-coded JPEG is not yet widely implemented, so many decoders will be unable to handle an arithmetic-coded JPEG file at all" ([usage.txt][ljt-usage] L216–219).
- **Conclusion (inference).** An arithmetic-coded or 12-bit JPEG in a PDF already fails in pdf.js and in Chrome. Removing such an image whole and reporting it loses little.

---

## 6. Pillow (and helpers) as a test reference

- **Documented save options** ([image-file-formats.rst][pil-docs]):
  - Pillow "writes standard and progressive JFIF files" (L523–524).
  - `subsampling`: `keep`, `4:4:4`, `4:2:2`, `4:2:0`, or 0, 1, 2 (L642–651). `4:1:1` is silently mapped to 4:2:0 ([JpegImagePlugin.py][pil-plugin] L706–709).
  - `restart_marker_blocks` and `restart_marker_rows`: "emit a restart marker whenever the specified number of MCU blocks [rows] has been produced". Both "versionadded:: 10.2.0" (L653–663).
  - `keep_rgb` (10.2.0) stores RGB without the YCbCr conversion (L632–640).
  - `qtables` (2.5.0) takes one to four tables of 64 values (L665–680).
  - There are also `optimize`, `progressive`, `icc_profile`, `exif`, `xmp` (11.0.0) and `comment` (9.4.0).
- **From the source.**
  - CMYK is written as `CMYK;I` ([JpegImagePlugin.py][pil-plugin] L626–633).
  - An undocumented `smooth` option reaches libjpeg's `smoothing_factor` (L816–831; [JpegEncode.c][pil-encode] L252–258). Its default is 0 ([libjpeg.txt][ljt-libjpeg] L1178–1181).
  - `keep_rgb` calls `jpeg_set_colorspace(JCS_RGB)` ([JpegEncode.c][pil-encode] L150–170). libjpeg then writes APP14 and IDs `R`, `G`, `B` ([jcparam.c][ljt-jcparam] L367–372).
- **(tested)** What Pillow 12.2.0 wrote for a 40 × 24 image:

| Option | Result |
|---|---|
| default | JFIF APP0 (0 × 0 thumbnail), SOF0, Y 2×2 and Cb, Cr 1×1, 2 tables |
| `subsampling=0` / `1` / `2` | Y 1×1 / 2×1 / 2×2 |
| `progressive=True` | SOF2, 10 scans with spectral selection and successive approximation |
| `restart_marker_blocks=1` | DRI 1, 5 RSTn markers |
| `restart_marker_rows=1` | DRI 3 (one MCU row), 1 RSTn marker |
| `keep_rgb=True` | no JFIF, APP14 transform 0, IDs 82, 71, 66 (`R`, `G`, `B`) |
| CMYK | APP14 transform 0, IDs `C`, `M`, `Y`, `K`, samples inverted |
| `qtables` with values 300 | DQT Pq = 1, SOF1 (libjpeg prints "Caution: quantization tables are too coarse for baseline JPEG") |

- **What Pillow can't write:** arithmetic coding, YCCK, 12-bit, lossless, non-interleaved baseline scans, sampling other than 4:4:4, 4:2:2 and 4:2:0.
  - **(tested):** ImageMagick 7.1.1-36 writes SOF9 with a DAC segment (`-define jpeg:arithmetic-coding=true`). It writes APP14 transform 2 with four components (`-colorspace CMYK -define jpeg:colorspace=5`). Pillow decodes both. Its `-depth 12` still wrote 8-bit.
  - libjpeg-turbo's `cjpeg` writes 12-bit (`-precision 12`), lossless (`-lossless`) and arithmetic (`-arithmetic`) files ([usage.txt][ljt-usage] L170–219).
- **Reading coefficients.**
  - **(tested):** jpeglib 1.0.2 (MPL, [PyPI][jpeglib]) reads the quantized coefficients through libjpeg. It returns only real blocks: a 40 × 24 4:2:0 image gives Y 3 × 5 and Cb 2 × 3 blocks.
  - **(tested):** Pillow 13.0.0's `draft("YCbCr", size)` decodes without the colour conversion.

---

## 7. The planned design against the evidence

| Point of the plan | Verdict | Evidence |
|---|---|---|
| Decode to quantized coefficients, sequential and progressive Huffman | Confirmed; include SOF1 (8-bit, up to 4 tables) | §1.1; TN 5116 decodes SOF1 |
| Refuse arithmetic, 12-bit, lossless, hierarchical | Confirmed | §1.1, §5 |
| Fully covered block becomes a DC-only block of the paper | Confirmed; round extremes outward | §1.3, §3.2, §4.4 |
| Edge block decoded, area set to paper, coded again | **Changed: clear every block the area reaches, whole** | §4.3, §4.5 |
| Other blocks keep their coefficients bit for bit | Confirmed | §3.1; T.81 A.3.3 |
| Chroma sample cleared when its footprint touches the area | Confirmed, for any whole-number ratio; with whole blocks, the chroma block goes | §1.2; TN 5116 §14 allows factors 1 to 4 |
| Baseline file with the source's tables and sampling | Confirmed; SOF1 when a table has a step above 255 | T.81 B.2.4.1; [jcmarker.c][ljt-jcmarker] L500–553; §6 (tested) |
| Optimized Huffman tables (K.2) | Confirmed: two per class, component 0 and the rest; reserve the all-ones code | T.81 Table B.5, K.2 ("Reserving one code point guarantees that no code word can ever be all '1' bits", p. 144) |
| No restart markers | Confirmed | §3.1 |
| Keep only JFIF APP0 and Adobe APP14 | **Refined: write them anew, without a JFIF thumbnail; drop JFXX; write each only if the source had it; keep component IDs** | §1.2, §4.1 |
| (not in the plan) dummy blocks | **Add: make them anew after clearing** | §4.5 |
| (not in the plan) data after EOI | **Add: none** | §4.2 |

---

## 8. Method

- **Standards.**
  - ISO 32000-1 from Adobe's free copy, read with `pdftotext`. T.81 and JFIF 1.02 from w3.org. Exif 2.32 from cipa.jp.
  - Technical Note #5116 (24 November 1992) through the Internet Archive.
  - PDF 2.0's Table 13 from the pdf-raku extraction, commit `df304246`.
- **Source code**, fetched at fixed commits through GitHub and googlesource:
  - MuPDF `e4f61c83`, thirdparty-libjpeg `627faae3`, PyMuPDF `8622b27b`;
  - pdfSweep `9cea41ec`, iText `a32096e7`;
  - libjpeg-turbo `5b2e0e92`, pdf.js `1ddb90f6`, Pillow `ed0ca1c4`;
  - pdfium `98cc8bd1`, Chromium libjpeg_turbo `640f254a`.
- **Papers and reports.**
  - Ho and Chang from the author's page.
  - Murdoch and Dornseif's slides from cl.cam.ac.uk.
  - Clunie and Gebow: abstract only, through PubMed Central's API; the full text was not open.
  - CVE records from cve.org's API.
- **Tests**, Python scripts in a scratch directory, not kept in the repository:
  1. **Pillow 12.2.0.** Save a 40 × 24 RGB image with each option of section 6, a gray image, a no-ink CMYK image, and a gray image with 300-valued tables. List the markers. Read the CMYK samples with raw mode `CMYK` instead of `CMYK;I`.
  2. **ImageMagick 7.1.1-36.** Write arithmetic, 12-bit and YCCK files, list their markers, and decode them with Pillow.
  3. **PyMuPDF 2.2 (MuPDF 1.28.6) with Pillow 13.0.0.**
     - Insert a 64 × 48 RGB JPEG and a CMYK JPEG. Redact a rectangle with `images=PDF_REDACT_IMAGE_PIXELS`.
     - Read the new image's `/Filter`, `/Decode` and length. Save with and without `deflate`.
  4. **jpeglib 1.0.2.** Read the coefficients of a baseline and a progressive save of one random image.
- **PdfOmnibus.** `src/PdfOmnibus/Redaction/ImageRedaction.cs`, `src/PdfOmnibus/Images/Jpeg` and `tests/PdfOmnibus.Tests/JpegRedactionTests.cs`, from the working tree of 2026-12-03 (commit `d91c104`).

---

## 9. Recommendation for PdfOmnibus

### 9.1 Design

- **Decode** SOF0, SOF1 and SOF2 data with 8-bit samples to quantized coefficients: all scans, restart intervals, DNL refused.
- **Map the areas** to each component's sample grid.
  - Use the SOF's dimensions. Every reader stretches the decoded samples over the unit square: pdfium adopts the decoder's size ([cpdf_dib.cpp][pdfium-dib] L571–577), and pdf.js scales the frame ([jpg.js][pdfjs-jpg] L1061–1063).
  - A sample is reached when an area meets its footprint, (Hmax / Hc) × (Vmax / Vc) pixels, with some surface. This is the pixel rule PdfOmnibus already uses.
- **Clear whole blocks.**
  - Every block of a component that holds a reached sample becomes a DC-only block of the paper. Its AC coefficients are 0, and its DC is 8 × (paper − 128) / Q0, rounded away from 128 for 0 and 255.
  - Padding samples go with their block.
  - No block is coded again. The redaction path then needs no IDCT or FDCT.
  - The cost is up to 7 samples beyond the area on each side (15 pixels of chroma at 2× subsampling), which show the paper.
- **Keep every other real block** bit for bit.
- **Make dummy blocks anew after clearing:** AC 0, DC equal to the previous block's, as libjpeg does ([jctrans.c][ljt-jctrans] L338–352). Never copy them from the source.
- **Compute the paper** through `/Decode` and the JPEG transform (table in section 1.3). The transform is decided as in ISO 32000-1 Table 13: APP14 first, then `ColorTransform`, then the default.
- **Write the file.**
  - Use the source's quantization tables, component IDs, sampling factors and table numbers, and one interleaved sequential scan.
  - Use SOF0, or SOF1 when a table has a step above 255.
  - Build optimized Huffman tables (K.2), two per class. Write no restart markers and nothing after EOI.
  - Keep the stream's `DecodeParms` and `/Decode`.
- **Report the cleared region** per image: blocks cleared, and the region in pixels.

### 9.2 Refuse, remove the image whole, and say why

- **The coding process:** arithmetic (SOF9–11, DAC), lossless (SOF3, SOF7, SOF11, SOF15), hierarchical (SOF5–7, SOF13–15, DHP, EXP), and samples other than 8-bit.
- **The frame:** DNL, more than one frame, a component count that differs from the colour space's, and sampling ratios that aren't whole numbers.
- **The data:** truncated or damaged entropy-coded data.
- **The stream:** `/BitsPerComponent` other than 8 (Table 89), an Indexed colour space (indices coded lossily; inference), and DCTDecode that isn't the last filter.

### 9.3 Markers

- **JFIF APP0, only if the source had one.**
  - Copy the version, units and densities. Write a thumbnail size of 0 × 0 and no thumbnail bytes, as libjpeg does ([jcmarker.c][ljt-jcmarker] L355–385).
  - Drop any JFXX extension.
- **Adobe APP14, only if the source had one.** Copy its 12 bytes: "Adobe", version, flags0, flags1, transform. Drop any bytes after them.
- **Everything else goes:** APP1 (EXIF, XMP, extended XMP), APP2 (ICC, MPF, FlashPix, previews), APP3 to APP13, APP15, COM, and every byte after EOI.
- **Dropping ICC is safe.** `ColorSpace` is required for a DCT image (Table 89), and pdf.js reads only APP0 and APP14 ([jpg.js][pdfjs-jpg] L763–826). So the change doesn't alter rendering (inference).

### 9.4 Tests

- **Inputs.**
  - Pillow with a fixed seed, as [make_jpeg_fixtures.py][pl-fixtures] does: gray, RGB 4:4:4, 4:2:2 and 4:2:0, progressive, `restart_marker_blocks` and `restart_marker_rows` (Pillow 10.2.0 or later), `optimize`, `keep_rgb`, CMYK, and `qtables` above 255.
  - Sizes that aren't multiples of 8 or 16, to get padding and dummy blocks.
  - Markers spliced after SOI by hand, as the current test does: EXIF with a thumbnail, a JFIF APP0 with a 2 × 2 thumbnail, JFXX, APP13 with resource 1036, APP2 MPF, COM, and bytes after EOI.
  - Refusal cases from ImageMagick (SOF9, YCCK), `cjpeg -precision 12` and `-lossless`, or a patched SOF byte.
- **The result decodes.**
  - Pillow opens and loads it, with `LOAD_TRUNCATED_IMAGES` off, and gives the source's mode and size.
  - The marker list is exactly SOI, [APP0], [APP14], DQT, SOF0 or SOF1, DHT, one SOS and EOI.
  - The APP0 thumbnail is 0 × 0, and the APP14 transform equals the source's.
- **Coefficients, read with jpeglib (independent of PdfOmnibus).**
  - Every block equals the source's bit for bit, or is DC-only with the expected DC.
  - The set of cleared blocks equals the set the test computes from the area and the sampling factors.
- **Pixels, decoded by Pillow.**
  - Inside cleared luma blocks, luma is the paper's exactly.
  - Far from cleared chroma blocks (more than one chroma sample away, because of libjpeg's fancy upsampling; inference), pixels equal the source's decoded pixels.
  - For CMYK, Pillow's inverted reading shows no ink as (0, 0, 0, 0), and the PDF keeps `/Decode [1 0 1 0 1 0 1 0]`.
- **Independence, the test that covers every leak at once.**
  - Two sources that differ only inside the area must give identical files.
  - Make the sources as pixel images that differ inside the area, each encoded by Pillow. Use areas that are not block-aligned, and areas that touch the right and bottom edges of an image whose size isn't a multiple of the MCU.
  - Edge re-encoding, kept padding and copied dummy blocks would each make the files differ (inference).
- **Rendering.** The PDF renders in MuPDF and poppler, already in CI; pdf.js and pdfium if added. Every pixel inside each area shows the overlay or the paper.

### 9.5 What this changed in PdfOmnibus's first version

The first version, written before this note, differed from section 9.1 in three ways. PdfOmnibus follows 9.1 and 9.3
instead:

- **Edge blocks were coded again.** A block partly in an area was decoded, the reached samples set, and coded again,
  its padding samples kept (section 4.3, 4.5). Now every block holding a reached sample is cleared whole.
- **Dummy blocks passed through.** The decoder keeps whole MCUs and the writer wrote the source's dummy blocks, so a
  redacted block at the right or bottom edge kept its DC there. Now they are made anew after clearing.
- **The JFIF and Adobe segments were copied whole,** a JFIF thumbnail and any bytes after Adobe's twelve with them.
  Now they are written anew (section 9.3).

### 9.6 Open points

1. **Exact edges as an option.**
   - Should PdfOmnibus offer the planned edge re-encoding as an opt-in, for small images drawn large, where 7 samples are visible?
   - If so, it should clear padding samples too, and the report should say that the edge blocks keep residual information (§4.3).
2. **Encoders that filter across chroma footprints.** libjpeg's `smoothing_factor` and Adobe's Blend mode mix more than the footprint before downsampling ([jcsample.c][ljt-jcsample] L312–335; [TN 5116][tn5116] §14). Widening the reach by one chroma sample would cover them (inference). It is not needed for libjpeg's default of no smoothing.
3. **ISO 32000-2** was read only through the Table 13 extraction.
4. **pdfSweep** was not run: the CMYK failure and the 4:2:0 output are inferred from code and the JDK documentation.
5. **pdfium's Rust decoder**, MuPDF's 12-bit support and the browser decoders behind pdf.js were not checked.
6. **Hofer and Böhme (2023)** on progressive JPEG was not read. I found no failure specific to progressive scans.
7. **Clunie and Gebow (2015)** was read in abstract only. How DicomCleaner handles chroma and dummy blocks is not known.
8. **The DC rounding rule for extremes** (§1.3) follows from the clamp in decoders. I did not test it against pdf.js and pdfium.

<!-- Link definitions -->
[iso32000-1]: https://opensource.adobe.com/dc-acrobat-sdk-docs/pdfstandards/PDF32000_2008.pdf
[iso2-t13]: https://github.com/pdf-raku/PDF-ISO_32000_2-raku/blob/df30424692e87c837b0dfe63dace9621ac18d69e/resources/ISO_32000_2/Table_13-Optional_parameter_for_the_DCTDecode_filter.json
[tn5116]: https://web.archive.org/web/2006/http://partners.adobe.com/public/developer/en/ps/sdk/5116.DCT_Filter.pdf
[t81]: https://www.w3.org/Graphics/JPEG/itu-t81.pdf
[jfif]: https://www.w3.org/Graphics/JPEG/jfif3.pdf
[exif232]: https://www.cipa.jp/std/documents/e/DC-X008-Translation-2019-E.pdf
[mu-repo]: https://github.com/ArtifexSoftware/mupdf/tree/e4f61c832779ab96b9264f9362e1f394c9cd05e0
[mu-clean]: https://github.com/ArtifexSoftware/mupdf/blob/e4f61c832779ab96b9264f9362e1f394c9cd05e0/source/pdf/pdf-clean.c
[mu-image]: https://github.com/ArtifexSoftware/mupdf/blob/e4f61c832779ab96b9264f9362e1f394c9cd05e0/source/pdf/pdf-image.c
[mu-fzimage]: https://github.com/ArtifexSoftware/mupdf/blob/e4f61c832779ab96b9264f9362e1f394c9cd05e0/source/fitz/image.c
[mu-dct]: https://github.com/ArtifexSoftware/mupdf/blob/e4f61c832779ab96b9264f9362e1f394c9cd05e0/source/fitz/filter-dct.c
[mu-rewriter]: https://github.com/ArtifexSoftware/mupdf/blob/e4f61c832779ab96b9264f9362e1f394c9cd05e0/source/pdf/pdf-image-rewriter.c
[mu-makelists]: https://github.com/ArtifexSoftware/mupdf/blob/e4f61c832779ab96b9264f9362e1f394c9cd05e0/Makelists
[mu-ijg-ver]: https://github.com/ArtifexSoftware/thirdparty-libjpeg/blob/627faae398468d5d11e3d694dc325432f734b5c4/jversion.h
[mu-ijg-cfg]: https://github.com/ArtifexSoftware/thirdparty-libjpeg/blob/627faae398468d5d11e3d694dc325432f734b5c4/jmorecfg.h
[pm-page-rst]: https://github.com/pymupdf/PyMuPDF/blob/8622b27b7b7af232a10e2ff281e8db4b9c9e1a2b/docs/page.rst
[sw-repo]: https://github.com/itext/itext-pdfsweep-java/tree/9cea41ec844a9be256a7e1716a2a188a2333d8c7
[sw-img]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/util/CleanUpImageUtil.java
[sw-filter]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpFilter.java
[sw-proc]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/PdfCleanUpProcessor.java
[sw-help]: https://github.com/itext/itext-pdfsweep-java/blob/9cea41ec844a9be256a7e1716a2a188a2333d8c7/src/main/java/com/itextpdf/pdfcleanup/util/CleanUpHelperUtil.java
[it-jpeg]: https://github.com/itext/itext-java/blob/a32096e7d17b3fe7709f580e20ee71aa265529e1/io/src/main/java/com/itextpdf/io/image/JpegImageHelper.java
[it-xobj]: https://github.com/itext/itext-java/blob/a32096e7d17b3fe7709f580e20ee71aa265529e1/kernel/src/main/java/com/itextpdf/kernel/pdf/xobject/PdfImageXObject.java
[jdk-jpeg]: https://docs.oracle.com/en/java/javase/21/docs/api/java.desktop/javax/imageio/metadata/doc-files/jpeg_metadata.html
[ljt-repo]: https://github.com/libjpeg-turbo/libjpeg-turbo/tree/5b2e0e9269f1fff760d867be97b7ba5f79188227
[ljt-transupp]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/transupp.c
[ljt-jpegtran1]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/doc/jpegtran.1
[ljt-changelog]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/ChangeLog.md
[ljt-ijgchange]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/doc/change.log
[ljt-jctrans]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jctrans.c
[ljt-jccoefct]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jccoefct.c
[ljt-jcsample]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jcsample.c
[ljt-jcprepct]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jcprepct.c
[ljt-jcmarker]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jcmarker.c
[ljt-jcparam]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jcparam.c
[ljt-jdapimin]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jdapimin.c
[ljt-jdapistd]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jdapistd.c
[ljt-jdmarker]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jdmarker.c
[ljt-jdsample]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/src/jdsample.c
[ljt-libjpeg]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/doc/libjpeg.txt
[ljt-usage]: https://github.com/libjpeg-turbo/libjpeg-turbo/blob/5b2e0e9269f1fff760d867be97b7ba5f79188227/doc/usage.txt
[pdfjs-jpg]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/jpg.js
[pdfjs-stream]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/jpeg_stream.js
[pdfjs-utils]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/jpeg_utils.js
[pdfjs-image]: https://github.com/mozilla/pdf.js/blob/1ddb90f674175e55e1eb453548993e360418e213/src/core/image.js
[pdfjs-b1511]: https://github.com/mozilla/pdf.js/commit/b1511e56408daa3ee952b211dea258e992f4b1a6
[pdfjs-75cee]: https://github.com/mozilla/pdf.js/commit/75ceea3a0f35eaf17d9d55750d1b972bdc1353c9
[pdfium-dib]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fpdfapi/page/cpdf_dib.cpp
[pdfium-image]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fpdfapi/page/cpdf_image.cpp
[pdfium-libjpeg]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jpeg/libjpeg_scanline_decoder.cpp
[pdfium-rust]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/core/fxcodec/jpeg/rust_jpeg_ffi.rs
[pdfium-gni]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/pdfium.gni
[pdfium-third]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/third_party/BUILD.gn
[pdfium-deps]: https://pdfium.googlesource.com/pdfium/+/98cc8bd132c4fc7d2e8d2ffce7b231d7a0276474/DEPS
[cr-ljt-jconfig]: https://chromium.googlesource.com/chromium/deps/libjpeg_turbo/+/640f254ad0fa03f6b1f29f89b7dd9366f2f6e533/src/jconfig.h
[cr-ljt-build]: https://chromium.googlesource.com/chromium/deps/libjpeg_turbo/+/640f254ad0fa03f6b1f29f89b7dd9366f2f6e533/BUILD.gn
[cr-ljt-readme]: https://chromium.googlesource.com/chromium/deps/libjpeg_turbo/+/640f254ad0fa03f6b1f29f89b7dd9366f2f6e533/README.chromium
[pil-plugin]: https://github.com/python-pillow/Pillow/blob/ed0ca1c4ccb01c3339aaef1e3a686ce88dff042d/src/PIL/JpegImagePlugin.py
[pil-encode]: https://github.com/python-pillow/Pillow/blob/ed0ca1c4ccb01c3339aaef1e3a686ce88dff042d/src/libImaging/JpegEncode.c
[pil-docs]: https://github.com/python-pillow/Pillow/blob/ed0ca1c4ccb01c3339aaef1e3a686ce88dff042d/docs/handbook/image-file-formats.rst
[jpeglib]: https://pypi.org/project/jpeglib/
[cve-2005-0406]: https://www.cve.org/CVERecord?id=CVE-2005-0406
[redteam]: https://redteam-pentesting.de/en/advisories/rt-sa-2005-008
[gnome-118262]: https://bugzilla.gnome.org/show_bug.cgi?id=118262
[murdoch]: https://www.cl.cam.ac.uk/~sjm217/talks/ccc04_hiddendata.pdf
[ps-spec]: https://www.adobe.com/devnet-apps/photoshop/fileformatashtml/
[et-jpeg]: https://exiftool.org/TagNames/JPEG.html
[et-xmp]: https://exiftool.org/TagNames/XMP.html
[et-mpf]: https://exiftool.org/TagNames/MPF.html
[cve-2023-21036]: https://www.cve.org/CVERecord?id=CVE-2023-21036
[cve-2023-28303]: https://www.cve.org/CVERecord?id=CVE-2023-28303
[acropalypse]: https://www.da.vidbuchanan.co.uk/blog/exploiting-acropalypse.html
[bleeping]: https://www.bleepingcomputer.com/news/microsoft/windows-11-snipping-tool-privacy-bug-exposes-cropped-image-content/
[ho-chang]: https://www.comp.nus.edu.sg/~changec/publications/2008_IH_Residual_Information_Redacted_Image.pdf
[clunie]: https://doi.org/10.1117/1.JMI.2.1.016501
[dicomcleaner]: https://dclunie.com/pixelmed/software/webstart/DicomCleanerUsage.html
[dicomforum]: https://groups.google.com/g/dicomforum/c/ApFqCRtXtjQ
[pl-redaction]: redaction.md
[pl-fixtures]: ../../tools/fixtures/make_jpeg_fixtures.py
