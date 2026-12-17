# Kerning from GPOS: what HarfBuzz applies and what PdfOmnibus reads

**As of 2026-12-03.**
- Claims about the format link to the OpenType specification, and claims about HarfBuzz to its source.
- Font surveys were run with fontTools 4.69 and uharfbuzz 0.57 (HarfBuzz 14) and are marked **(tested)**.

**Purpose:** what to know before reading GPOS pair kerning from the font, for:
- kerning in measuring, layout and drawing.
- HTML `font-kerning` and the WeasyPrint comparison.

---

## Top findings

1. **Many modern fonts keep their kerning only in GPOS.**
   - Noto Sans has no `kern` table: its 1,500 kerned pairs among Latin, Greek and Cyrillic letters, digits and punctuation are all in GPOS **(tested)**.
   - Before this, PdfOmnibus read only the `kern` table, so text set in such fonts wasn't kerned without PdfOmnibus.Shaping.HarfBuzz. This was the largest gap left against WeasyPrint ([html-to-pdf.md](html-to-pdf.md), "Measured against WeasyPrint").
2. **HarfBuzz reads one or the other, never both.**
   - The `kern` table is a fallback. HarfBuzz uses it only when GPOS has no `kern` feature for the text's script ([hb-ot-shape.cc][hb-shape], `hb_ot_shape_planner_t::compile`: `needs_kerning = !has_gpos_kern || !plan.apply_gpos`).
   - Liberation, Arial, Times New Roman, Calibri and Verdana have both tables, and GPOS gives the same Latin kerning as their `kern` table **(tested)**.
   - Segoe UI's two tables differ, and HarfBuzz follows GPOS: for example `"r` is −51 in the `kern` table and 0 in GPOS **(tested)**.
3. **Plain pair kerning is almost all of it.**
   - In every font surveyed, Latin kerning is pair adjustment (lookup type 2): glyph pairs (format 1) and classes (format 2), sometimes inside extension lookups (type 9).
   - The contextual lookups in some `kern` features are for marks: Noto Sans has one rule for marks after a dotless i before a closing bracket. Microsoft's fonts have contextual mark placement in their Arabic `kern` feature **(tested)**.
4. **PdfOmnibus now matches HarfBuzz on every pair checked.**
   - The check covered letters, digits and punctuation in six fonts in the repository, about 120,000 pairs, of which about 3,600 are kerned (`GposKerningTests`).
   - Eleven installed Windows fonts match HarfBuzz on every pair too (section 5).

## 1. The tables

From the OpenType specification ([GPOS][gpos], [common table formats][common], [GDEF][gdef]):

| Table | What PdfOmnibus reads from it |
|---|---|
| GPOS header | ScriptList, FeatureList, LookupList offsets (versions 1.0 and 1.1; FeatureVariations ignored) |
| ScriptList → Script → LangSys | the default language system of each script: its required feature and feature indices |
| FeatureList | the first feature tagged `kern` in that language system, and its lookup indices |
| LookupList → Lookup | type, flags, subtables, mark filtering set; type 9 (extension) unwrapped to the type it holds |
| PairPos format 1 | Coverage of first glyphs → PairSet of (second glyph, value record 1, value record 2), sorted by second glyph |
| PairPos format 2 | Coverage of first glyphs; ClassDef for first glyphs and for second glyphs; a value record pair per class pair |
| ValueRecord | XAdvance of the first glyph's record; the other fields are measured to step over them |
| GDEF | glyph classes (base, ligature, mark), mark attachment classes, mark glyph sets: what lookup flags skip |

## 2. How HarfBuzz applies them

- **Script.**
  - HarfBuzz takes the lookups of the text's script.
  - If the font doesn't list that script, it falls back to `DFLT`, then `dflt`, then `latn` ([hb-ot-layout.cc][hb-layout], `hb_ot_layout_table_select_script`).
  - Within the script, it uses the default language system when no language is given.
- **Lookups add up.**
  - A feature's lookups are applied one after another, in lookup list order.
  - Each lookup's adjustment adds to the ones before it ([GPOS][gpos], "Lookup type 2").
- **Subtables stop at the first that applies.**
  - A format 1 subtable applies when it lists the pair.
  - A format 2 subtable applies whenever its coverage holds the first glyph, even if the second glyph is in class 0 and the value is zero. Its `apply()` returns true in that case ([PairPosFormat2.hh][hb-pair2]), so the subtables after it aren't tried. Font compilers split class kerning into subtables with disjoint first glyphs for this reason.
- **Flags skip glyphs.**
  - A lookup can ignore base glyphs, ligatures or marks, by GDEF glyph class.
  - It can also take only marks of one attachment class, or only marks in a mark filtering set; the filtering set wins over the attachment class.
  - HarfBuzz pairs a glyph with the next glyph the lookup doesn't skip.
- **Right to left.**
  - Pairs are listed in logical order: the first glyph is the one read first, which is on the right.
  - Fonts give right-to-left pairs an XPlacement equal to the XAdvance (NotoSansHebrew and Liberation's Hebrew lookup have value format 5 **(tested)**). That moves the first glyph toward the second, which is to its left.
- **Other default features.**
  - HarfBuzz applies `dist`, `curs`, `mark`, `mkmk`, `abvm` and `blwm` whether or not kerning is on ([hb-ot-shape.cc][hb-shape], `horizontal_features[]` and `common_features[]`).
  - Turning kerning off turns off only `kern`.

## 3. What PdfOmnibus does

`GposKerning` (src/PdfOmnibus/Fonts/TrueType) reads the tables when a font is parsed. `TrueTypeFont.GetKerning(left, right)` gives a pair's kerning in font units, which every part of PdfOmnibus that kerns reads through `Font.GetKerning`.

- **Which script.**
  - Kerning is asked for one pair of glyphs at a time, without the text's script, so the scripts are tried in turn.
  - The first is the one HarfBuzz picks for Latin text: `latn`, else `DFLT`, else `dflt`. The others follow, and `DFLT` comes last.
  - The first script whose `kern` lookups cover the first glyph gives the kerning.
  - Fonts either give every script the same lookups, or give a script lookups for its own letters, so this is the text's script's lookups **(inference, tested on the fonts in section 5)**.
- **GPOS or the `kern` table, as HarfBuzz decides it.**
  - When the script HarfBuzz picks for Latin text has a `kern` feature, the `kern` table isn't used (`TrueTypeFont.KernsFromGpos`). That stays true even when that feature has only contextual lookups, which PdfOmnibus doesn't apply.
  - Otherwise, a pair that no script's lookups cover comes from the `kern` table.
- **The value is the first glyph's XAdvance.**
  - This is the change to the distance between the two glyphs in left-to-right text.
  - In right-to-left text it is the same, given the XPlacement convention in section 2.
- **Right-to-left text in the default shaper.**
  - `DefaultTextShaper` reverses a right-to-left run before kerning it, so it looks each pair of adjacent glyphs up right glyph first, in reading order (`TrueTypeFont.GetKerning(left, right, rightToLeft)`).
  - It adds the value to the left glyph's advance. HarfBuzz instead moves the right glyph by its placement and advance, which puts both glyphs in the same places.
  - The `kern` table is still read left to right, as before.
- **Pairs are remembered.**
  - Each font keeps 4,096 slots of pairs it has looked up, one 64-bit value each, read and written whole, so fonts can be measured from several threads without a lock.
  - Measuring kerned text in Noto Sans takes about 50 ns a character with the slots and 290 ns without them **(tested)**. Kerning from a `kern` table costs about the same (Tahoma, about 40 ns), and unkerned text about 15 ns.
- **A damaged table doesn't break the font.**
  - Every array is checked against the table's length when it is read. A table that fails gives no GPOS kerning, and the `kern` table stands.
  - A damaged GDEF table means no glyph is skipped.

## 4. Left out, for PdfOmnibus.Shaping.HarfBuzz

| What | Why left out | Effect |
|---|---|---|
| Contextual positioning (types 7 and 8) | Needs a glyph sequence, not a pair | In the fonts surveyed, marks only (finding 3) |
| Kerning across a skipped mark | PdfOmnibus pairs adjacent glyphs | `A` + combining acute + `V` loses its A·V kerning; HarfBuzz composes most such pairs into one glyph first |
| `dist` and the mark features | Not kerning, and on by default only in HarfBuzz | The test font's `dist` pair B·B is 50 in HarfBuzz, 0 in PdfOmnibus |
| Placements other than right to left, and Y adjustments | No Latin font surveyed has them | none |
| Device tables, variation indexes, FeatureVariations | Hinting and variable fonts; PdfOmnibus embeds static instances | none |
| Glyph classes from Unicode when GDEF has none | Kerning is asked for glyphs, not characters | A mark in a font without GDEF isn't skipped |

## 5. How it was checked

- **Test fonts.**
  - `tools/fixtures/make_gpos_fonts.py` compiles a feature file with fontTools' feaLib into `PdfLibTestGpos-Regular.ttf`, which also has a `kern` table that GPOS must override, and `PdfLibTestGpos-NoKern.ttf`, whose GPOS has no `kern` feature.
  - Together they cover each case in sections 2 and 3. HarfBuzz kerns each pair as the tests expect.
- **Real fonts, every pair.**
  - The fonts were Noto Sans Regular and Bold, Liberation Sans Regular and Bold, Liberation Serif, and Noto Sans Hebrew.
  - Every pair of printable ASCII characters and some Latin-1, Greek, Cyrillic and Hebrew letters was shaped by HarfBuzz with and without kerning. The pair's kerning is how far the second glyph moves.
  - PdfOmnibus's `GetKerning` matches HarfBuzz to 10⁻⁶ on every pair (`GposKerningTests.Every_pair_kerns_as_HarfBuzz_kerns_it`).
- **Whole texts.**
  - Sentences in Noto Sans, Liberation Serif and Noto Sans Hebrew were shaped by `DefaultTextShaper` with kerning. Every glyph lands where HarfBuzz draws it, to 10⁻⁶ of a glyph unit (`GposKerningTests.The_default_shaper_kerns_text_where_HarfBuzz_puts_it`).
  - Looking the Hebrew pairs up left glyph first fails the test.
- **Antenna House (tested).**
  - Antenna House Formatter 7.0 kerns by GPOS too.
  - Lines in Noto Sans Bold and Liberation Sans, set by both formatters with kerning on, have every glyph within 0.03pt of each other. Kerning stays on by default in PdfOmnibus's XSL-FO formatter (`FoOptions.Kerning`).
- **Installed fonts (tested).**
  - The same pairs, plus Greek and Cyrillic letters, in eleven installed Windows fonts were checked with a scratch program: PdfOmnibus's `GetKerning` against HarfBuzz.
  - Every pair matches. The table also shows where HarfBuzz takes each font's Latin kerning from.

| Font | Tables | HarfBuzz's Latin kerning | Kerned pairs | PdfOmnibus differs |
|---|---|---|---|---|
| Arial, Arial Bold, Times New Roman | `kern` and GPOS | from GPOS, the same as the `kern` table | 277–288 | 0 |
| Calibri | `kern` and GPOS | from GPOS | 1,926 | 0 |
| Verdana | `kern` and GPOS | from GPOS | 526 | 0 |
| Segoe UI | `kern` and GPOS | from GPOS, 532 pairs differing from the `kern` table | 458 | 0 |
| Georgia | GPOS | from GPOS, whose `kern` lookup has no Latin pairs | 0 | 0 |
| Tahoma | `kern`, and GPOS with a `kern` feature for Arabic only | from the `kern` table | 648 | 0 |
| Trebuchet MS | `kern` and GPOS | from GPOS | 109 | 0 |
| Courier New, Consolas | GPOS, no Latin `kern` lookups | none | 0 | 0 |

[gpos]: https://learn.microsoft.com/en-us/typography/opentype/spec/gpos
[common]: https://learn.microsoft.com/en-us/typography/opentype/spec/chapter2
[gdef]: https://learn.microsoft.com/en-us/typography/opentype/spec/gdef
[hb-shape]: https://github.com/harfbuzz/harfbuzz/blob/main/src/hb-ot-shape.cc
[hb-layout]: https://github.com/harfbuzz/harfbuzz/blob/main/src/hb-ot-layout.cc
[hb-pair2]: https://github.com/harfbuzz/harfbuzz/blob/main/src/OT/Layout/GPOS/PairPosFormat2.hh
