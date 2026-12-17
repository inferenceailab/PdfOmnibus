"""Generates small TrueType test fonts whose every glyph, width and mapping is known.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_fonts.py

Writes to tests/PdfOmnibus.Tests/Fixtures/fonts:
    PdfLibTest-Regular.ttf, PdfLibTest-Bold.ttf, PdfLibTest.ttc holding both,
    and PdfLibTest-Em2048.ttf (2048 units per em).

Drawn here with fontTools, so the fonts carry no third-party license. They exercise what PdfOmnibus's
TrueType code has to handle: simple glyphs, an empty glyph (space), a composite glyph (Aacute is
A plus acute), a character outside the Basic Multilingual Plane (U+1F600), which needs cmap
format 12 next to format 4, and kern tables in both headers PdfOmnibus reads: Microsoft's (Regular,
with a cross-stream subtable that must be ignored) and Apple's (Em2048). Bold has no kern table.
Timestamps are fixed, so the output is the same on every run.
"""
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import TTCollection, TTFont, newTable
from fontTools.ttLib.tables._k_e_r_n import KernTable_format_0

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "fonts"
FIXED_TIME = 3_600_000_000  # seconds since 1904-01-01, the TrueType epoch

GLYPH_ORDER = [".notdef", "space", "A", "B", "a", "acute", "Aacute", "smile"]
CHARACTERS = {0x20: "space", 0x41: "A", 0x42: "B", 0x61: "a", 0xB4: "acute", 0xC1: "Aacute", 0x1F600: "smile"}


def polygon(*points):
    pen = TTGlyphPen(None)
    pen.moveTo(points[0])
    for point in points[1:]:
        pen.lineTo(point)
    pen.closePath()
    return pen


# Kerning pairs in font units: negative moves the right glyph closer.
KERNING = {("A", "a"): -40, ("B", "A"): -30, ("A", "smile"): 25}


def kern_subtable(pairs, coverage, apple=False):
    subtable = KernTable_format_0(apple=apple)
    subtable.coverage = coverage
    subtable.tupleIndex = 0
    subtable.kernTable = pairs
    return subtable


def kern_table(style, units_per_em):
    """Microsoft's kern header (version 0) or Apple's (version 1.0); both hold format 0 pair lists."""
    kern = newTable("kern")
    if style == "Em2048":
        # Apple: coverage is the flags byte; 0 means horizontal, not cross-stream, no variation.
        kern.version = 1.0
        scale = units_per_em / 1000
        kern.kernTables = [kern_subtable({pair: round(value * scale) for pair, value in KERNING.items()}, 0, apple=True)]
    else:
        # Microsoft: coverage bit 0 = horizontal, bit 2 = cross-stream. The second subtable moves
        # glyphs up and down, not closer, so it must not change any width.
        kern.version = 0
        kern.kernTables = [kern_subtable(KERNING, 0x01), kern_subtable({("A", "B"): 999}, 0x01 | 0x04)]
    return kern


def build(style, extra_width, weight, units_per_em=1000):
    glyphs = {
        ".notdef": polygon((50, 0), (50, 700), (450, 700), (450, 0)).glyph(),
        "space": TTGlyphPen(None).glyph(),
        "A": polygon((20, 0), (300, 700), (580, 0)).glyph(),
        "B": polygon((60, 0), (60, 700), (490, 700), (490, 0)).glyph(),
        "a": polygon((50, 0), (50, 500), (450, 500), (450, 0)).glyph(),
        "acute": polygon((100, 0), (200, 150), (250, 150)).glyph(),
        "smile": polygon((100, 0), (0, 400), (400, 800), (800, 400), (700, 0)).glyph(),
    }
    composite = TTGlyphPen(glyphs)  # the glyph set, so the pen can check that the components exist
    composite.addComponent("A", (1, 0, 0, 1, 0, 0))
    composite.addComponent("acute", (1, 0, 0, 1, 150, 650))
    glyphs["Aacute"] = composite.glyph()

    advances = {".notdef": 500, "space": 250, "A": 600, "B": 550, "a": 500, "acute": 300, "Aacute": 600, "smile": 800}

    builder = FontBuilder(units_per_em, isTTF=True)
    builder.setupGlyphOrder(GLYPH_ORDER)
    builder.setupCharacterMap(CHARACTERS)
    builder.setupGlyf(glyphs)
    glyf = builder.font["glyf"]
    builder.setupHorizontalMetrics(
        {name: (advance + (extra_width if name != "space" else 0), getattr(glyf[name], "xMin", 0))
         for name, advance in advances.items()})
    builder.setupHorizontalHeader(ascent=800, descent=-200)
    builder.setupNameTable({
        "familyName": "PdfLib Test",
        "styleName": style,
        "fullName": f"PdfLib Test {style}",
        "psName": f"PdfLibTest-{style}",
        "uniqueFontIdentifier": f"PdfLibTest-{style}",
    })
    builder.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200,
                     usWeightClass=weight, sCapHeight=700, sxHeight=500)
    builder.setupPost()

    if style != "Bold":
        builder.font["kern"] = kern_table(style, units_per_em)

    head = builder.font["head"]
    head.created = head.modified = FIXED_TIME
    head.macStyle = 1 if weight >= 700 else 0
    builder.font.recalcTimestamp = False
    return builder.font


OUT.mkdir(parents=True, exist_ok=True)
# Em2048: the same glyphs in a font with 2048 units per em, like many Windows fonts, so that
# scaling widths to PDF's 1000 units per em is tested with a factor other than 1.
fonts = {"Regular": build("Regular", 0, 400), "Bold": build("Bold", 50, 700), "Em2048": build("Em2048", 0, 400, 2048)}
for style, font in fonts.items():
    path = OUT / f"PdfLibTest-{style}.ttf"
    font.save(path)
    print(f"{path.name}  {path.stat().st_size} bytes")

collection = TTCollection()
collection.fonts = [TTFont(OUT / "PdfLibTest-Regular.ttf"), TTFont(OUT / "PdfLibTest-Bold.ttf")]
for font in collection.fonts:
    font.recalcTimestamp = False
collection.save(OUT / "PdfLibTest.ttc")
print(f"PdfLibTest.ttc  {(OUT / 'PdfLibTest.ttc').stat().st_size} bytes")
