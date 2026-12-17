# The layout engine

For documents whose content flows over pages: reports, invoices, letters. You describe the content; the engine
measures it, puts as much as fits on each page, and carries the rest over.

## Pages

`Compose` adds pages of a size to a document. The page builder sets the margins, the text style everything
inside starts from, and three slots: the header and footer, drawn on every page, and the content.

[!code-csharp[](../../snippets/LayoutGuide.cs#page)]

- **Page numbers:** `Text(p => …)` is made anew on each page, with the page's number and the page count. To know
  the count, the engine lays the document out once without drawing, then draws it.
- **Per page:** `PerPage` builds a slot's content for each page, to leave the header off the first one.
- **Text style:** `DefaultTextStyle` takes the style in force and returns a changed one: family, size, color,
  alignment.

## Content

Each slot takes one element, after any number of wrappers (padding, background, border, alignment, a fixed width
or height). Columns, rows and tables hold more.

[!code-csharp[](../../snippets/LayoutGuide.cs#content)]

- **Text:** a style for all of it (`Bold()`, `FontSize()`, `FontColor()`, `AlignRight()`), or spans in their own
  styles. Text breaks across pages by whole lines.
- **Columns** stack items with spacing; a column ends the page inside an item that fits in part.
- **Rows** share their width: `ConstantItem` a fixed width, `AutoItem` what the item needs, `RelativeItem` a
  share of the rest.
- **Tables** size their columns the same way. Cells can span columns and rows; header cells come back at the top
  of every page the table goes on to. A row that doesn't fit moves to the next page whole, unless a cell's text
  has to split.
- **Page breaks:** `PageBreak()` starts the next page.

## Elements

The builders make elements, which you can also use directly, or mix in through `Element()`: `Column`, `Row`,
`Table`, `TextElement`, `Padding`, `Background`, `Border`, `Align`, `Constrain`, `HorizontalRule`, `Spacer`,
`PageBreak`, `PerPage`. `LayoutRenderer` flows them onto pages.

[!code-csharp[](../../snippets/LayoutGuide.cs#elements)]

An element of your own derives from `LayoutElement`: `Measure` says how much of it fits in a space, `Draw` draws
that much and remembers where it stopped, `Reset` starts it over.
