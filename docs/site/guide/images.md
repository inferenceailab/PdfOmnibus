# Images

`PdfImage` makes an image from a file or from pixels; `DrawImage` places it on a page at any size. An image used
on several pages, or several times on one, is stored once.

## From files

- **JPEG** (baseline and progressive, gray, RGB and CMYK) goes into the PDF as it is: no decoding, no quality lost.
- **PNG** (gray, RGB, palette, 16-bit, interlaced) is decoded; transparency becomes a soft mask, so what is under
  the image shows through.

[!code-csharp[](../../snippets/Images.cs#files)]

The four numbers are the bottom-left corner and the size on the page, in points. To keep an image's proportions,
scale both by the same factor: `image.Width` and `image.Height` are its size in pixels.

## From pixels

Pixels you computed, as bytes: gray (one per pixel), RGB (three) or CMYK (four), row by row from the top.

[!code-csharp[](../../snippets/Images.cs#pixels)]

An alpha channel, one byte per pixel, can be given too: it becomes the image's soft mask.

## In gray

`ToGrayscale` gives the image in gray, for output in black and white:

[!code-csharp[](../../snippets/Images.cs#gray)]

A color JPEG keeps its brightness as it was compressed, with no quality lost, and only drops its colors.
