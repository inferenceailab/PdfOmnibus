# Opening, editing and merging

`PdfDocument.Open` reads files other programs wrote: cross-reference tables and streams, object streams, every
standard filter, encrypted files (RC4 and AES, with `PdfOpenOptions.Password`), and broken ones, whose
cross-reference it rebuilds. What it had to repair is in `document.Warnings`; with `Strict = true` it refuses
instead.

## Editing

An opened document is edited like a new one: its metadata, its pages (added, removed, moved), bookmarks, page
labels. Removing a page updates the page label ranges and removes the page's form widgets. A field stays in the
form while it has widgets on other pages. Saving writes a new, complete file.

[!code-csharp[](../../snippets/Editing.cs#editing)]

## Merging and splitting

`ImportPages` copies pages from another document, with everything they use: fonts, images, links between them.
`ImportPageAsForm` copies a page as a form XObject instead, to draw on pages of your own at any size and as often as
you like with `ContentBuilder.DrawPage`: a letterhead behind your text, pages shown two to a sheet.
If you edit the source and import it again, the new copy reflects those edits. Earlier copies keep their original
content and resources.
Splitting is the same: a new document that imports the pages it needs.

[!code-csharp[](../../snippets/Editing.cs#merging)]

## Links to other files

A link or bookmark can open another PDF file, at a page (counted from 0) or at a name the file defines: a contents
file for chapters kept as files of their own. The path is relative to the folder of the file the link is in, and
written with "/" between its parts on every platform, so the files can move together.

[!code-csharp[](../../snippets/Editing.cs#links-to-files)]

Whether the other file opens is the viewer's choice. pdf.js turns such a link into a relative address
(`chapter-1.pdf#summary`), which its viewer follows when it knows where the document came from; MuPDF reads the file
and the place; PDFium reports them to the program that embeds it. Importing a page keeps its links to other files as
they are.

## Stamping

An opened page's `Content` draws on top of what the page shows, with resource names of its own: a watermark, a
footer, a stamp.

[!code-csharp[](../../snippets/Editing.cs#stamping)]

`Underlay` draws under everything else instead: a background, or a page number the page's own drawing may cover. It
comes first in the page's content, in a q/Q pair of its own, so nothing it sets reaches the rest of the page. A page
that paints an opaque background of its own, as scans and some printers' pages do, hides it.

[!code-csharp[](../../snippets/Editing.cs#underlay)]

## Incremental updates

`SaveIncremental` keeps the original bytes as they were and appends only the changes, as ISO 32000 allows. A
signed file needs this: a signature covers the bytes it signed, and a full save would rewrite them.

[!code-csharp[](../../snippets/Editing.cs#incremental)]
