# Annotations and flattening

Annotations are what people add on top of a page: notes, highlights, shapes, stamps. PdfOmnibus reads the ones any tool
made, makes its own, and flattens them, and form fields, into the page.

## Text markup, notes and free text

[!code-csharp[](../../snippets/AnnotationsGuide.cs#markup)]

- **`MarkText`** finds the text among the page's letters, whatever the spacing between its words. It marks every
  place it is: one annotation per place, one quadrilateral per line. `AddTextMarkup` marks rectangles or
  quadrilaterals you give.
- **Text markup:** `Highlight` (the color multiplied over the page, so the text shows through), `Underline`,
  `StrikeOut` and `Squiggly`.
- **A note** is an icon that opens its text; `AddReply` answers a note, and viewers show the thread.
- **Free text** is written straight on the page, wrapped in its box, with a border and a background if you want one.
- **`MarkupOptions`:** author, subject, color, opacity, date, a name, and free text's font.

## Shapes, lines, ink and stamps

[!code-csharp[](../../snippets/AnnotationsGuide.cs#shapes)]

- **Squares and circles:** a border inside their rectangle, solid or dashed, and an interior color if given.
- **Lines and polylines** end in arrows, circles, squares, diamonds, butts or slashes, drawn along the line.
  Polygons close and fill.
- **Ink** is freehand drawing: a list of strokes, drawn round.
- **Stamps:** the 14 standard ones (Approved, Draft, Confidential, ...) as their words in a frame, or your own
  drawing: `AddStamp(x, y, width, height, content => ...)`.

Every annotation PdfOmnibus makes has its own appearance stream, so every viewer shows it the same, and it prints. PDF/A
accepts them; give the document a `FontResolver` for the fonts free text and stamps use.

## Reading annotations

[!code-csharp[](../../snippets/AnnotationsGuide.cs#read)]

`page.Annotations` lists every annotation of a page, whoever made it:
- type, rectangle, text, author, subject, dates, color, flags and opacity;
- text markup's quadrilaterals;
- the annotation a reply answers, and a note's replies and popup.

## Flattening

[!code-csharp[](../../snippets/AnnotationsGuide.cs#flatten)]

Flattening draws each appearance into its page's content where it showed, and removes the annotation, so nothing can
be changed and every viewer prints it alike.

- **`PdfForm.Flatten()`** handles the fields you name, or all fields except signatures by default. If a printable
  widget still needs the viewer to draw its value, the entire field stays editable. The form goes with its last field.
- **`PdfPage.FlattenAnnotations()`** takes every type but links, or the types you name.
- **`PdfDocument.Flatten()`** does both, on every page.
- **What a flattened page shows:** what printed. Hidden and non-printing annotations are removed without being drawn.
  An annotation without an appearance stays: there is nothing to draw it from.

## How they are checked

The [Annotations sample](https://github.com/inferenceailab/PdfOmnibus/blob/main/samples/Annotations/Program.cs) writes a
reviewed page and a filled form, the same document flattened, and a PDF/A-2b copy. CI checks them all:
- pypdf reads every annotation, and poppler draws each one.
- The flattened file renders like the original.
- veraPDF passes the PDF/A copy.
