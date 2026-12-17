"""Generates small TrueType test fonts that kern through GPOS, with every pair known.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_gpos_fonts.py

Writes to tests/PdfOmnibus.Tests/Fixtures/fonts:
    PdfLibTestGpos-Regular.ttf  a GPOS kern feature, which the font's kern table must give way to
    PdfLibTestGpos-NoKern.ttf   the same GPOS without the kern feature, so its kern table counts

The kerning is written in the feature file below and compiled by fontTools' feaLib. It exercises what PdfOmnibus's GPOS
reader has to handle (OpenType spec, "GPOS"): pair positioning by glyph pairs (format 1) and by classes (format 2);
a lookup whose first subtable covering the first glyph decides, even with nothing for the pair; lookups adding up;
an extension lookup (type 9); lookup flags that skip marks, by GDEF class and by a mark filtering set; scripts with
lookups of their own; a right-to-left pair; and a feature other than kern (dist), which plain kerning leaves out.
Timestamps are fixed, so the output is the same on every run.
"""
from pathlib import Path

from fontTools.feaLib.builder import addOpenTypeFeaturesFromString
from fontTools.fontBuilder import FontBuilder
from fontTools.otlLib.builder import buildPairPosGlyphsSubtable, buildValue
from fontTools.pens.ttGlyphPen import TTGlyphPen
from fontTools.ttLib import newTable
from fontTools.ttLib.tables._k_e_r_n import KernTable_format_0

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "fonts"
FIXED_TIME = 3_600_000_000  # seconds since 1904-01-01, the TrueType epoch

ADVANCES = {
    ".notdef": 500, "space": 250, "A": 600, "B": 550, "C": 550, "V": 600, "a": 500, "period": 250,
    "acutecomb": 0, "gravecomb": 0, "alpha": 520, "alef": 560, "bet": 540,
}
CHARACTERS = {
    0x20: "space", 0x41: "A", 0x42: "B", 0x43: "C", 0x56: "V", 0x61: "a", 0x2E: "period",
    0x301: "acutecomb", 0x300: "gravecomb", 0x3B1: "alpha", 0x5D0: "alef", 0x5D1: "bet",
}

# What each pair is kerned by, in font units, is in tests/PdfOmnibus.Tests/GposKerningTests.cs; HarfBuzz agrees there.
FEATURES = """
languagesystem DFLT dflt;
languagesystem grek dflt;
languagesystem hebr dflt;
languagesystem latn dflt;

table GDEF {
    GlyphClassDef [A B C V a period alpha alef bet], , [acutecomb gravecomb], ;
} GDEF;

@ROUND = [B C];
@SMALL = [a period];
@TOPMARKS = [acutecomb];

lookup PAIRS {
    lookupflag IgnoreMarks;
    pos A V -80;
    pos A a -20;
    pos V A -60;
} PAIRS;

# Classes; make_font appends a glyph pair subtable for C V, which the class subtable, covering C, keeps from applying.
lookup CLASSES {
    lookupflag IgnoreMarks;
    pos @ROUND @SMALL -30;
} CLASSES;

lookup ADDED {
    pos A V -5;
    pos A acutecomb 15;
} ADDED;

lookup FILTERED {
    lookupflag UseMarkFilteringSet @TOPMARKS;
    pos B acutecomb 25;
    pos B gravecomb 35;
} FILTERED;

lookup GREEK useExtension {
    pos alpha alpha -50;
} GREEK;

lookup HEBREW {
    lookupflag IgnoreMarks;
    pos alef bet <-40 0 -40 0>;
} HEBREW;

lookup DISTANCE {
    pos B B 50;
} DISTANCE;

feature kern {
    script DFLT;
    lookup PAIRS;
    script latn;
    lookup PAIRS;
    lookup CLASSES;
    lookup ADDED;
    lookup FILTERED;
    script grek;
    lookup GREEK;
    script hebr;
    lookup HEBREW;
} kern;

feature dist {
    script latn;
    lookup DISTANCE;
} dist;
"""

# The kern table: what a font with a GPOS kern feature has HarfBuzz ignore.
KERN_TABLE = {("A", "V"): -999, ("B", "B"): -7}


def polygon(*points):
    pen = TTGlyphPen(None)
    pen.moveTo(points[0])
    for point in points[1:]:
        pen.lineTo(point)
    pen.closePath()
    return pen.glyph()


def kern_table():
    subtable = KernTable_format_0()
    subtable.coverage = 0x01  # horizontal
    subtable.tupleIndex = 0
    subtable.kernTable = dict(KERN_TABLE)
    kern = newTable("kern")
    kern.version = 0
    kern.kernTables = [subtable]
    return kern


def make_font(style, kern_feature):
    names = list(ADVANCES)
    glyphs = {name: polygon((40, 0), (40, 500), (max(advance - 40, 60), 500), (max(advance - 40, 60), 0))
              for name, advance in ADVANCES.items() if name != "space"}
    glyphs["space"] = TTGlyphPen(None).glyph()

    builder = FontBuilder(1000, isTTF=True)
    builder.setupGlyphOrder(names)
    builder.setupCharacterMap(CHARACTERS)
    builder.setupGlyf(glyphs)
    glyf = builder.font["glyf"]
    builder.setupHorizontalMetrics({name: (advance, getattr(glyf[name], "xMin", 0)) for name, advance in ADVANCES.items()})
    builder.setupHorizontalHeader(ascent=800, descent=-200)
    builder.setupNameTable({
        "familyName": "PdfLib Test GPOS",
        "styleName": style,
        "fullName": f"PdfLib Test GPOS {style}",
        "psName": f"PdfLibTestGpos-{style}",
        "uniqueFontIdentifier": f"PdfLibTestGpos-{style}",
    })
    builder.setupOS2(sTypoAscender=800, sTypoDescender=-200, usWinAscent=800, usWinDescent=200,
                     usWeightClass=400, sCapHeight=700, sxHeight=500)
    builder.setupPost()

    features = FEATURES if kern_feature else FEATURES[:FEATURES.index("feature kern")] + FEATURES[FEATURES.index("feature dist"):]
    addOpenTypeFeaturesFromString(builder.font, features)
    if kern_feature:
        # After the class subtable of CLASSES, a glyph pair subtable it shadows: C is covered there, so C V is 0.
        gpos = builder.font["GPOS"].table
        classes = next(lookup for lookup in gpos.LookupList.Lookup
                       if lookup.LookupType == 2 and any(getattr(s, "Format", 0) == 2 for s in lookup.SubTable))
        classes.SubTable.append(buildPairPosGlyphsSubtable(
            {("C", "V"): (buildValue({"XAdvance": -70}), None)}, builder.font.getReverseGlyphMap()))
        classes.SubTableCount = len(classes.SubTable)
    builder.font["kern"] = kern_table()

    head = builder.font["head"]
    head.created = head.modified = FIXED_TIME
    builder.font.recalcTimestamp = False
    return builder.font


OUT.mkdir(parents=True, exist_ok=True)
for style, kern_feature in (("Regular", True), ("NoKern", False)):
    path = OUT / f"PdfLibTestGpos-{style}.ttf"
    make_font(style, kern_feature).save(path)
    print(f"{path.name}  {path.stat().st_size} bytes")
