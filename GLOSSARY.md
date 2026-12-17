# PdfOmnibus

A .NET library for PDF files, written from the ISO 32000 specification. It creates PDFs now; reading and editing come later.

## Language

**PDF object**:
One of the basic values a PDF file is built from: boolean, number, string, name, array, dictionary, stream or null (ISO 32000-1, 7.3).
_Avoid_: COS object (Adobe's original name; fine in comments, not in API names)

**Indirect object**:
A PDF object stored on its own in the file under an object number, so other objects can point at it.

**Reference**:
A pointer to an indirect object, written `5 0 R`.
_Avoid_: link, pointer

**Wrapper**:
A typed class that holds one PDF object and exposes its entries as named properties, keeping no data of its own.
_Avoid_: model, view, proxy

**Content stream**:
The stream that holds a page's drawing operators.
_Avoid_: page content (also means what the page shows)

**Stamp**:
What `PdfPage.Content` draws on a page of an opened file or an imported one: it goes on top of what the page shows, after the page's own content, which PdfOmnibus wraps in q/Q.
_Avoid_: overlay (PDF uses it for optional content), over content

**Underlay**:
What `PdfPage.Underlay` draws: it goes under everything else on the page, in a q/Q pair of its own, so the page's own content and the stamp cover it.
_Avoid_: background (also a page's fill color), under content

**Annotation**:
Something placed on a page apart from its content: a link, a note, a form field's widget. It lives in the page's annotation list, not in the content stream.

**Form field**:
A place on a page where readers enter a value: text, a check box, a radio group, a combo or list box. Fields form a tree; a field's full name joins the names on the way down with dots, as "address.city".
_Avoid_: control, input

**Widget**:
The annotation that shows a form field on a page. A field usually has one; a radio group has one per button, and a field shown on two pages has two.

**Appearance**:
What a viewer draws for an annotation: a small drawing of its own, apart from the page's content. A form field's value only shows once its widgets' appearances show it.

**Tagged PDF**:
A document that says what its content is, not only where it is drawn: a structure tree of headings, paragraphs, lists, tables and figures in reading order, each owning the content that shows it. Screen readers and reflow rely on it.

**Structure element**:
One node of the structure tree: a heading, a paragraph, a table cell, a figure. It owns the page content that shows it, and can describe it in words (alternate text).
_Avoid_: tag (the word for the marker in the content, and loosely for the element)

**Artifact**:
Page content that isn't part of the document's meaning, such as a page number, a rule or a background, marked so readers skip it.

**Destination**:
A place in the document to go to: a page and how to show it (whole page, a point at the top, a zoom). A named destination is a name the document maps to one, so links to it survive the target moving.
_Avoid_: anchor, bookmark (a bookmark is an outline entry that has a destination)

**Bookmark**:
An entry of the document outline, the tree a viewer shows in its sidebar: a title that goes to a destination, with child bookmarks that can be open or folded away.
_Avoid_: outline item (the spec's name; fine in comments and in the class name OutlineItem)

**Font**:
What text is set in: a standard font or an embedded font. Either kind knows its widths and line metrics, so text can be measured before it is drawn.

**Standard font**:
One of the 14 fonts every PDF viewer has built in (Helvetica, Times and Courier in four styles each, Symbol, ZapfDingbats), so the file doesn't carry them.
_Avoid_: base-14 font, core font (fine in comments)

**Embedded font**:
A font whose program is stored in the PDF file, usually only the glyphs the document uses (a subset).
_Avoid_: custom font

**Glyph space**:
The units of font metrics: 1000 per em. A glyph 500 units wide is 6 points wide at 12 points.

**Shaping**:
Turning text into the glyphs a font draws for it and where each goes: one glyph per character for simple scripts; ligatures, joined letters, reordered vowel signs and marks placed on letters for others.

**Cluster**:
The characters a group of glyphs stands for after shaping, named by the index of its first character. A ligature "fi" is one glyph for a two-character cluster; a Devanagari "कि" is two glyphs, drawn in the opposite order, for one cluster.

**Fallback font**:
A font tried when the chosen font has no glyph for a character, so text in several scripts can be set from one style.

**Embedding level**:
What the bidirectional algorithm (UAX #9) gives each character: even for left to right, odd for right to left, higher for text nested inside text of the other direction. A Hebrew word in an English sentence is at level 1; a number inside that Hebrew is at level 2.
_Avoid_: bidi level, direction level

**Logical order** and **visual order**:
The order characters are stored and read in, and the order their glyphs are drawn in, left to right. They differ for right-to-left text.

**Break opportunity**:
A position between two characters where a line may end, as Unicode's line breaking rules (UAX #14) decide. A mandatory break is one where a line must end, after a line separator.
_Avoid_: break point, wrap point

**Line height**:
The distance from one baseline to the next in single-spaced text: ascender − descender + line gap.
_Avoid_: leading (the PDF operator `TL` sets it, but typographers also use the word for the gap alone)

**Span**:
A run of text in one style: one font and size, one color. A paragraph in mixed styles is a list of spans.
_Avoid_: run (a glyph run is what shaping makes of text in one font)

**Layout element**:
A piece of a page that lays itself out: text, an image, a rule, or a container that arranges other elements (a column, a row, a table). Asked how much of it fits in a space, it says all, a part, or none; then it draws that much and remembers where it stopped.

**Page template**:
How every page of a laid-out document looks around its content: the page size and margins, a header and a footer.

**Header row**:
A table row that is drawn again at the top of each page the table continues on.
