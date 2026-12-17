"""Generates small OpenType test fonts with CFF outlines, whose every glyph, width and mapping is known.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_cff_fonts.py

Writes to tests/PdfOmnibus.Tests/Fixtures/fonts:
    PdfLibTestCff-Regular.otf   name-keyed CFF, 1000 units per em
    PdfLibTestCff-Em2048.otf    the same at 2048 units per em, so the CFF has a FontMatrix
    PdfLibTestCid-Regular.otf   CID-keyed CFF: two Font DICTs, FDSelect, a charset whose CIDs aren't the glyph IDs
    PdfLibTest-Regular.otf      name-keyed CFF named as PdfLibTest-Regular.ttf is: one font installed as both

Drawn here with fontTools, so the fonts carry no third-party license. They hold what PdfOmnibus's CFF code has to
handle: charstrings that call local and global subroutines (B calls a local one, a a global one), an empty glyph
(space), a character outside the Basic Multilingual Plane (U+1F600) and a kern table. Timestamps are fixed, so
the output is the same on every run.
"""
from pathlib import Path

from fontTools.cffLib import FDArrayIndex, FDSelect, FontDict, GlobalSubrsIndex, PrivateDict, SubrsIndex
from fontTools.fontBuilder import FontBuilder
from fontTools.misc.psCharStrings import T2CharString
from fontTools.ttLib import TTFont, newTable
from fontTools.ttLib.tables._k_e_r_n import KernTable_format_0

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "fonts"
FIXED_TIME = 3_600_000_000  # seconds since 1904-01-01, the OpenType epoch

GLYPHS = [".notdef", "space", "A", "B", "a", "smile"]
CHARACTERS = {0x20: "space", 0x41: "A", 0x42: "B", 0x61: "a", 0x1F600: "smile"}
ADVANCES = {".notdef": 500, "space": 250, "A": 600, "B": 550, "a": 500, "smile": 800}
KERNING = {("A", "a"): -40, ("B", "A"): -30}
BIAS = 107  # Type 2 subroutine numbers are biased by 107 when there are fewer than 1240 subroutines


def scaled(points, scale):
    return [(round(x * scale), round(y * scale)) for x, y in points]


def polygon(points):
    """rmoveto to the first point, rlineto through the rest: the Type 2 program of a closed polygon."""
    program, (x0, y0) = [points[0][0], points[0][1], "rmoveto"], points[0]
    for x, y in points[1:]:
        program += [x - x0, y - y0, "rlineto"]
        x0, y0 = x, y
    return program


def outlines(scale):
    """Each glyph's program, starting with its width (the same as in hmtx), and the subroutines B and a call."""
    a_box = scaled([(50, 0), (50, 500), (450, 500), (450, 0)], scale)
    b_box = scaled([(60, 0), (60, 700), (490, 700), (490, 0)], scale)
    local = polygon(b_box)[3:] + ["return"]  # the box's sides, after the moveto in B itself
    glob = polygon(a_box)[3:] + ["return"]
    programs = {
        ".notdef": polygon(scaled([(50, 0), (50, 700), (450, 700), (450, 0)], scale)) + ["endchar"],
        "space": ["endchar"],
        "A": polygon(scaled([(20, 0), (300, 700), (580, 0)], scale)) + ["endchar"],
        "B": [b_box[0][0], b_box[0][1], "rmoveto", 0 - BIAS, "callsubr", "endchar"],
        "a": [a_box[0][0], a_box[0][1], "rmoveto", 0 - BIAS, "callgsubr", "endchar"],
        "smile": polygon(scaled([(100, 0), (0, 400), (400, 800), (800, 400), (700, 0)], scale)) + ["endchar"],
    }
    # The width goes before the first operator's operands (nominalWidthX is 0), as Type 2 charstrings carry it.
    return {glyph: [round(ADVANCES[glyph] * scale)] + program for glyph, program in programs.items()}, local, glob


def kern_table(scale, rename):
    kern = newTable("kern")
    kern.version = 0
    subtable = KernTable_format_0()
    subtable.coverage = 0x01
    subtable.tupleIndex = 0
    subtable.kernTable = {(rename[left], rename[right]): round(value * scale) for (left, right), value in KERNING.items()}
    kern.kernTables = [subtable]
    return kern


def build(name, units_per_em=1000, cid=False, family=None):
    scale = units_per_em / 1000
    order = GLYPHS if not cid else [".notdef"] + [f"cid{c:05d}" for c in (1, 34, 35, 66, 120)]
    rename = dict(zip(GLYPHS, order))
    programs, local, glob = outlines(scale)

    builder = FontBuilder(units_per_em, isTTF=False)
    builder.setupGlyphOrder(order)
    builder.setupCharacterMap({code: rename[glyph] for code, glyph in CHARACTERS.items()})
    builder.setupCFF(name, {"FullName": name}, {rename[g]: T2CharString(program=list(p)) for g, p in programs.items()}, {})
    builder.setupHorizontalMetrics({rename[g]: (round(w * scale), 0) for g, w in ADVANCES.items()})
    builder.setupHorizontalHeader(ascent=round(800 * scale), descent=round(-200 * scale))
    family = family or ("PdfLib Test CFF" if not cid else "PdfLib Test CID")
    builder.setupNameTable({"familyName": family, "styleName": "Regular", "fullName": f"{family} Regular",
                            "psName": name, "uniqueFontIdentifier": name})
    builder.setupOS2(sTypoAscender=round(800 * scale), sTypoDescender=round(-200 * scale), usWinAscent=round(800 * scale),
                     usWinDescent=round(200 * scale), usWeightClass=400, sCapHeight=round(700 * scale), sxHeight=round(500 * scale))
    builder.setupPost()
    builder.font["kern"] = kern_table(scale, rename)

    cff = builder.font["CFF "].cff
    top = cff.topDictIndex[0]
    globals_ = GlobalSubrsIndex()
    globals_.append(T2CharString(program=glob))
    cff.GlobalSubrs = globals_
    top.GlobalSubrs = globals_
    if not cid:
        subrs = SubrsIndex()
        subrs.append(T2CharString(program=local))
        top.Private.Subrs = subrs
    else:
        # Two Font DICTs: glyphs 0 to 2 in the first, 3 to 5 in the second, each with its own Private DICT. The second
        # holds the local subroutine B (glyph 3) calls. No FontMatrix in either, as in CID-keyed fonts from Adobe's
        # tools: a Font DICT's FontMatrix replaces the default one in some readers and multiplies it in others.
        fd_array = FDArrayIndex()
        for index in range(2):
            font_dict = FontDict()
            font_dict.Private = PrivateDict()
            font_dict.Private.BlueValues = [-10, 0, 700, 710] if index == 0 else [-12, 0, 500, 512]
            if index == 1:
                subrs = SubrsIndex()
                subrs.append(T2CharString(program=local))
                font_dict.Private.Subrs = subrs
            fd_array.append(font_dict)
        top.FDArray = fd_array
        select = FDSelect()
        select.format = 3
        select.gidArray = [0, 0, 0, 1, 1, 1]
        top.FDSelect = select
        top.ROS = ("Adobe", "Identity", 0)
        top.CIDCount = 121
        top.rawDict.pop("Private", None)
        if "Private" in top.__dict__:
            del top.__dict__["Private"]
    for index, glyph in enumerate(order):
        charstring = top.CharStrings[glyph]
        charstring.globalSubrs = globals_
        charstring.private = top.FDArray[top.FDSelect.gidArray[index]].Private if cid else top.Private

    head = builder.font["head"]
    head.created = head.modified = FIXED_TIME
    builder.font.recalcTimestamp = False
    return builder.font


OUT.mkdir(parents=True, exist_ok=True)
for file, font in {
    "PdfLibTestCff-Regular.otf": build("PdfLibTestCff-Regular"),
    "PdfLibTestCff-Em2048.otf": build("PdfLibTestCff-Em2048", 2048),
    "PdfLibTestCid-Regular.otf": build("PdfLibTestCid-Regular", cid=True),
    "PdfLibTest-Regular.otf": build("PdfLibTest-Regular", family="PdfLib Test"),
}.items():
    path = OUT / file
    font.save(path)
    check = TTFont(path)  # read it back: the CFF must decompile, and every glyph draw
    cff = check["CFF "].cff
    for glyph in check.getGlyphOrder():
        cff.topDictIndex[0].CharStrings[glyph].decompile()
    print(f"{file}  {path.stat().st_size} bytes, CID-keyed: {hasattr(cff.topDictIndex[0], 'ROS')}")
