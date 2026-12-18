# Redaction

Redaction removes content from a PDF, rather than drawing a box over it. Text, images and drawings in the areas you
mark leave the file, and a box shows where they were. It takes two steps: mark what is to go, then apply the marks.
Between the two, the marked file can go to someone to review.

## Marking

[!code-csharp[](../../snippets/RedactionGuide.cs#mark)]

- **`MarkForRedaction`** finds text among the page's letters, as `MarkText` does, invisible text included. It marks
  every place the page shows it: one redaction mark per place, one quadrilateral per line.
- **`AddRedaction`** marks a rectangle or quadrilaterals, whatever is drawn there.
- **The marks** are redaction annotations (ISO 32000-1, 12.5.6.23). Viewers show them as red outlines, and Acrobat
  and other tools can apply them too. PdfOmnibus applies the marks other tools made, the same way.
- **`RedactionOptions`** says what the area shows once applied:
  - its fill, black by default, or none;
  - overlay text, such as "Withheld", with its size, color and alignment, once or repeated;
  - who marked it and why.

## Applying

[!code-csharp[](../../snippets/RedactionGuide.cs#apply)]

`ApplyRedactions` removes, from each page:
- **Text:** every glyph an area reaches, including invisible text such as an OCR layer. "Reaches" means the inner
  80% of the glyph's box, so the line above, whose box may dip into the area, keeps its letters.
- **Drawings:** paths are cut at the areas' edges, and what lies outside stays.
- **Images:** the pixels an area reaches are cleared to the paper's color. An image an area covers goes whole.
  - A JPEG image is changed in its compressed 8×8 blocks, as jpegtran wipes a region. Every block the area reaches
    becomes, whole, a block of the paper's color, and every other block keeps its data, so the rest of the photo loses
    nothing more to compression.
  - Whole blocks, because a pixel kept in a block that is partly in the area still carries traces of what was removed.
    Up to 7 pixels past the area's edge show the paper, and up to 15 pixels lose their color where color is stored at
    half resolution. A mark's fill, black by default, covers only the area itself.
  - The JPEG is written anew, without the original's EXIF data (which can hold a thumbnail of the whole picture), XMP,
    ICC profile or comments.
  - A CCITT fax image, the usual coding of scans and faxes in one bit a pixel, loses exactly the pixels the area
    reaches. It is decoded, cleared and coded again as Group 4 from its pixels alone, so it stays about as small as the
    scan was and nothing of the original coding remains.
  - A JBIG2 image loses exactly the pixels the area reaches too, and is written as CCITT Group 4. Scanners often code
    JBIG2 pages as symbols of a dictionary several pages share, and that dictionary holds the shapes of what was
    redacted. So every other image that shares it is coded anew as Group 4, every pixel as it was, and the dictionary
    goes when the file is saved. If one of them can't be, the report says the dictionary stays with it.
  - A JPEG 2000 image is decoded as viewers decode it, loses the pixels the area reaches, and is written with Flate.
    Nothing of its data stays: not its codestream, whose wavelet spreads each value over a couple of hundred pixels,
    nor its metadata boxes (EXIF, XMP).
  - A JPEG 2000 image coded lossily, as most scans and photos are, already carries faint traces of what was in the area
    in the pixels around it. So the 8 pixels around each area are cleared too, and the report says so.
    `RedactionCleanup.LossyJpeg2000Margin` sets that margin; `RedactionCleanup.RemoveLossyJpeg2000Images` removes such
    images whole instead, which is the only way to remove every trace.
- **Forms (XObjects):** a form that draws in an area is replaced by a redacted copy. Other pages that use it keep the
  original.
- **Annotations and fields:** annotations in an area go, with their popups and replies. A form field with a widget in
  an area goes whole, with its value.
- **What describes the content:** thumbnails, private creator data, and the structure tree's alternate text for the
  removed content.

The text after a gap stays where it was. Each area is then filled and its overlay text drawn, and the marks go.

`PdfPage.ApplyRedactions` applies one page's marks. `PdfDocument.ApplyRedactions` applies them all, then:
- cleans what `RedactionCleanup` asks for:
  - metadata, attachments (including associated files such as invoice XML) and JavaScript (including chained
    actions), when you ask;
  - bookmark titles that hold removed text, by default;
- searches what stays for the removed text: other pages' text, annotations, form values, metadata, bookmarks,
  scripts.

The report's warnings say where the removed text still is, so you can mark it too.

`PdfDocument.Sanitize` does the same cleanup on its own, without applying marks: to take the metadata, attachments
and JavaScript out of a document you share.

[!code-csharp[](../../snippets/RedactionGuide.cs#sanitize)]

If PdfOmnibus cannot decode a marked page's content or a form it needs to inspect, `ApplyRedactions` throws.
Earlier pages may already have changed. Discard that document and reopen the original before retrying.

**Save the whole file** with `Save`. Once redactions were applied or a cleanup removed content, it leaves out every
object nothing uses, where removed content may linger. `SaveIncremental` refuses, as it would keep the original file in the new one.

## What redaction can't hide yet

- **The width of what was removed.** Each gap keeps the width of the text that went, and so does its box. A width
  can tell one name from another: researchers recovered hundreds of redacted names this way (Bland et al., PoPETs
  2023). Where it matters, redact whole lines:

  [!code-csharp[](../../snippets/RedactionGuide.cs#lines)]

- **Faint traces around an area in a lossy JPEG 2000 image.** Beyond the 8-pixel margin, the rest of such an image
  still varies slightly with what the area held. Use `RemoveLossyJpeg2000Images` where that matters.
- **Images viewers show differently** are removed whole when an area reaches them, so the redaction changes no
  viewer's picture outside the areas. These are JPEG images PdfOmnibus doesn't decode (arithmetic-coded, 12-bit, lossless
  or hierarchical ones), CCITT and JBIG2 images coded in a way viewers show differently (fewer rows than the image's
  height, missing end-of-line codes, JBIG2 features one viewer's decoder gets wrong), and JPEG 2000 images whose
  colours, opacity or sizes viewers read differently (sub-sampled or signed components, depths below 8 bits,
  premultiplied opacity, a size other than the dictionary's), all of them rare. The report says why.
- **Fonts:** a font other text still uses keeps the shapes of the glyphs that were removed. The report names it.
- **Attachments** aren't searched. `RemoveAttachments` removes them.

The [Redaction sample](https://github.com/inferenceailab/PdfOmnibus/blob/main/samples/Redaction/Program.cs) redacts a
letter: a name, an account number and a signature, the address label on a JPEG photo, a name and signature on a
scanned page in CCITT, a name and account number on a two-page JBIG2 statement whose pages share their symbols, and
a name and member number on a library card scanned in colour as JPEG 2000. CI checks that pypdf, poppler and MuPDF
extract none of it and that
the decompressed file doesn't hold it; the areas must render dark, and the rest of the page as before. How redaction
works elsewhere, and how it has failed:
[the research note](https://github.com/inferenceailab/PdfOmnibus/blob/main/docs/research/redaction.md).
