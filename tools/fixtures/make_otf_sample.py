"""Makes the Fonts sample's .otf font: Noto Sans Regular's Latin, Greek and Cyrillic letters with CFF outlines.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_otf_sample.py

Writes samples/Fonts/assets/PdfLibSampleSans-Regular.otf. Noto Sans is under the SIL Open Font License (OFL.txt next
to it), which lets a modified version be shared under the same license; it is renamed, as the license asks of modified
fonts. The TrueType outlines are drawn into Type 2 charstrings (quadratic curves become cubic ones), the
widths and metrics are copied, and the timestamps are fixed, so the output is the same on every run.
"""
from pathlib import Path

from fontTools.fontBuilder import FontBuilder
from fontTools.pens.t2CharStringPen import T2CharStringPen
from fontTools.ttLib import TTFont

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "samples" / "Fonts" / "assets" / "NotoSans-Regular.ttf"
TARGET = ROOT / "samples" / "Fonts" / "assets" / "PdfLibSampleSans-Regular.otf"
FIXED_TIME = 3_600_000_000  # seconds since 1904-01-01, the OpenType epoch

# Printable ASCII, Latin-1, and the Greek and Cyrillic letters the sample's lines use.
CHARACTERS = (set(range(0x20, 0x7F)) | set(range(0xA0, 0x100)) | set(range(0x370, 0x400)) | set(range(0x400, 0x460))
              | {0x490, 0x491, 0x20AC, 0x2122, 0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2026, 0x3C0, 0x3A9})

source = TTFont(SOURCE)
cmap = {code: name for code, name in source.getBestCmap().items() if code in CHARACTERS}
order = [".notdef"] + sorted(set(cmap.values()) - {".notdef"}, key=source.getGlyphID)
glyphs = source.getGlyphSet()
metrics = {name: source["hmtx"][name] for name in order}

charstrings = {}
for name in order:
    pen = T2CharStringPen(metrics[name][0], glyphs)
    glyphs[name].draw(pen)
    charstrings[name] = pen.getCharString()

builder = FontBuilder(source["head"].unitsPerEm, isTTF=False)
builder.setupGlyphOrder(order)
builder.setupCharacterMap(cmap)
builder.setupCFF("PdfLibSampleSans-Regular", {"FullName": "PdfLib Sample Sans Regular", "FamilyName": "PdfLib Sample Sans", "Weight": "Regular"},
                 charstrings, {})
builder.setupHorizontalMetrics(metrics)
hhea = source["hhea"]
builder.setupHorizontalHeader(ascent=hhea.ascent, descent=hhea.descent, lineGap=hhea.lineGap)
builder.setupNameTable({
    "copyright": source["name"].getDebugName(0),
    "familyName": "PdfLib Sample Sans",
    "styleName": "Regular",
    "fullName": "PdfLib Sample Sans Regular",
    "psName": "PdfLibSampleSans-Regular",
    "uniqueFontIdentifier": "PdfLibSampleSans-Regular",
    "description": "Noto Sans Regular's Latin, Greek and Cyrillic letters with CFF outlines, for PdfLib's samples.",
    "licenseDescription": "This Font Software is licensed under the SIL Open Font License, Version 1.1.",
    "licenseInfoURL": "https://openfontlicense.org",
})
os2 = source["OS/2"]
builder.setupOS2(sTypoAscender=os2.sTypoAscender, sTypoDescender=os2.sTypoDescender, sTypoLineGap=os2.sTypoLineGap,
                 usWinAscent=os2.usWinAscent, usWinDescent=os2.usWinDescent, usWeightClass=os2.usWeightClass,
                 sCapHeight=os2.sCapHeight, sxHeight=os2.sxHeight, fsType=0)
builder.setupPost()
head = builder.font["head"]
head.created = head.modified = FIXED_TIME
builder.font.recalcTimestamp = False
builder.save(TARGET)
print(f"{TARGET.name}: {len(order)} glyphs, {TARGET.stat().st_size} bytes")
