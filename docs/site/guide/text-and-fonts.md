# Text and fonts

## Fonts

- **The 14 standard fonts** (`StandardFont`): Helvetica, Times and Courier in four styles each, Symbol and
  ZapfDingbats. Viewers have them, so nothing is embedded; their text is Western European (WinAnsi), and Symbol and
  ZapfDingbats have their own characters.
- **Embedded fonts** (`PdfFont`): any OpenType font, with TrueType outlines (.ttf, .ttc) or CFF outlines (.otf),
  from a file or bytes. PdfOmnibus keeps only the glyphs the document uses and adds a ToUnicode map, so the text copies
  and searches as it reads. Variable fonts with CFF2 outlines aren't supported: use one of their static instances.

The standard fonts come with Adobe's metrics, so text can be measured exactly:

[!code-csharp[](../../snippets/TextAndFonts.cs#measuring)]

Embedding, from bytes or through a `FontRegistry` that finds fonts by family and style (the same registry serves
PDF/A, which needs every font embedded):

[!code-csharp[](../../snippets/TextAndFonts.cs#embedding)]

A `SystemFontResolver` finds the fonts installed on the machine the same way, by the family and style their own
tables give, .otf fonts included. Output then depends on what is installed, so keep it for documents where the
machine's fonts are the point.

## Paragraphs

`TextBlock.Create` breaks text into lines of a width, where Unicode's line breaking rules (UAX #14) allow; a word
longer than a line breaks between characters. `TextStyle` sets the font and size, alignment, line and paragraph
spacing and kerning; `DrawText` draws the block with its top-left corner where you say.

[!code-csharp[](../../snippets/TextAndFonts.cs#paragraphs)]

- **Height:** `block.Height` is how much room it took, to place what comes next.
- **Kerning** comes from the font, as HarfBuzz applies it: the pairs of its GPOS table's `kern` feature, or its `kern`
  table when GPOS has none. Fonts like Noto Sans that kern only through GPOS are kerned without the shaping package.
- **Fallback fonts:** `TextStyle.Fallbacks` lists fonts to use for characters the main font lacks, so one style
  can set text in several scripts.
- **Right-to-left text** is ordered by the bidirectional algorithm (UAX #9) on its own; Arabic also needs shaping.

## Mixed styles

`RichTextBlock` breaks a paragraph whose words change font, size, color or underline. Spans of different sizes
share each line's baseline.

[!code-csharp[](../../snippets/TextAndFonts.cs#rich-text)]

Mixed styles run left to right, one glyph per character; shaping and right-to-left text need `TextBlock`. The
[layout engine](layout.md) uses `RichTextBlock` for its text.

## Shaping

Scripts like Arabic, Devanagari and Hebrew need shaping: letters that join, marks placed on letters, vowel signs
reordered. The `PdfOmnibus.Shaping.HarfBuzz` package plugs HarfBuzz in as the style's shaper; PdfOmnibus itself
stays free of native libraries. HarfBuzz also does what PdfOmnibus's own kerning leaves out: ligatures, contextual
kerning, and kerning across a combining mark.

[!code-csharp[](../../snippets/TextAndFonts.cs#shaping)]
