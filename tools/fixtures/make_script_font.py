"""Generates a small TrueType test font with one letter from each of several scripts.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_script_font.py

Writes tests/PdfOmnibus.Tests/Fixtures/fonts/PdfOmnibusTestScripts-Regular.ttf.

Form fields fall back to such a font for text their own font can't show. Two Chinese characters and a Cyrillic
letter are text a field can draw one glyph per character; the Hebrew, Arabic, Devanagari and Thai letters are text
that needs right-to-left order or shaping, which fields leave to viewers even when the font has the glyphs.
Drawn here with fontTools, so the font carries no third-party license; timestamps are fixed, so the output is the
same on every run.
"""
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.ttGlyphPen import TTGlyphPen

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "fonts"
FIXED_TIME = 3_600_000_000  # seconds since 1904-01-01, the TrueType epoch

# Glyph name: (character, advance width)
LETTERS = {
    "space": (0x20, 250),
    "A": (0x41, 600),
    "li": (0x674E, 1000),     # 李, CJK
    "lei": (0x96F7, 1000),    # 雷, CJK
    "zhe": (0x0416, 700),     # Ж, Cyrillic
    "alef": (0x05D0, 600),    # א, Hebrew: right to left
    "beh": (0x0628, 600),     # ب, Arabic: right to left, joins its neighbors
    "ka": (0x0915, 600),      # क, Devanagari: needs shaping
    "kokai": (0x0E01, 600),   # ก, Thai: marks need placing
}


def box(left, right, top):
    pen = TTGlyphPen(None)
    pen.moveTo((left, 0))
    pen.lineTo((left, top))
    pen.lineTo((right, top))
    pen.lineTo((right, 0))
    pen.closePath()
    return pen.glyph()


glyphs = {".notdef": box(50, 450, 700)}
advances = {".notdef": 500}
for name, (_, advance) in LETTERS.items():
    glyphs[name] = TTGlyphPen(None).glyph() if name == "space" else box(50, advance - 50, 700)
    advances[name] = advance

builder = FontBuilder(1000, isTTF=True)
builder.setupGlyphOrder(list(glyphs))
builder.setupCharacterMap({code: name for name, (code, _) in LETTERS.items()})
builder.setupGlyf(glyphs)
glyf = builder.font["glyf"]
builder.setupHorizontalMetrics({name: (advance, getattr(glyf[name], "xMin", 0)) for name, advance in advances.items()})
builder.setupHorizontalHeader(ascent=880, descent=-120)
builder.setupNameTable({
    "familyName": "PdfOmnibus Test Scripts",
    "styleName": "Regular",
    "fullName": "PdfOmnibus Test Scripts Regular",
    "psName": "PdfOmnibusTestScripts-Regular",
    "uniqueFontIdentifier": "PdfOmnibusTestScripts-Regular",
})
builder.setupOS2(sTypoAscender=880, sTypoDescender=-120, usWinAscent=880, usWinDescent=120,
                 usWeightClass=400, sCapHeight=700, sxHeight=500)
builder.setupPost()
head = builder.font["head"]
head.created = head.modified = FIXED_TIME
builder.font.recalcTimestamp = False

OUT.mkdir(parents=True, exist_ok=True)
path = OUT / "PdfOmnibusTestScripts-Regular.ttf"
builder.font.save(path)
print(f"{path.name}  {path.stat().st_size} bytes")
