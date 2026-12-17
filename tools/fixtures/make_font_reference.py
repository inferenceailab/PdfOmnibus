"""Writes what fontTools reads from each test font, as the reference for PdfOmnibus's TrueType parser.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_font_reference.py

For every font (each face of a .ttc separately) it records names and metrics, the glyph IDs and
widths of some sample characters, and three SHA-256 fingerprints that cover the whole font:
- cmapHash:    every (code point, glyph ID) pair of the best Unicode cmap, sorted by code point
- advanceHash: every glyph's advance width, in glyph order
- outlineHash: every glyph's raw bytes: from the glyf table, as loca slices them, or its charstring from the CFF
               table of an .otf font
The fingerprints are built the same way in the C# tests (FontReference in TrueTypeParserTests).

Fonts with CFF outlines also get "cff": whether the CFF is CID-keyed, each glyph's SID or CID (the charset), each
glyph's Font DICT (FDSelect), and how many global and local subroutines there are.

"kerning" lists every pair of the kern table that applies to horizontal text, as
[left glyph ID, right glyph ID, value in font units]: format 0 subtables only; Microsoft subtables
must be horizontal and neither minimum values nor cross-stream (an "override" subtable replaces
earlier values instead of adding to them), Apple subtables must not be vertical, cross-stream or
variation. Pairs in several subtables add up.
"""
import hashlib
import json
from pathlib import Path

from fontTools.ttLib import TTCollection, TTFont

FONTS = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "fonts"
SAMPLES = [0x20, 0x41, 0x61, 0x7A, 0xB4, 0xC1, 0xE9, 0x20AC, 0x3B1, 0x414, 0x1F600, 0xFFFF]


def sha256(chunks):
    digest = hashlib.sha256()
    for chunk in chunks:
        digest.update(len(chunk).to_bytes(4, "big"))
        digest.update(chunk)
    return digest.hexdigest()


def kerning(font):
    if "kern" not in font:
        return []
    kern = font["kern"]
    apple = kern.version == 1.0
    pairs = {}
    for subtable in kern.kernTables:
        if subtable.format != 0:
            continue
        coverage = subtable.coverage  # Microsoft: the flags byte; Apple: the flags byte
        if apple:
            usable, override = coverage & (0x80 | 0x40 | 0x20) == 0, False
        else:
            usable, override = coverage & 0x07 == 0x01, bool(coverage & 0x08)
        if not usable:
            continue
        for (left, right), value in subtable.kernTable.items():
            key = (font.getGlyphID(left), font.getGlyphID(right))
            pairs[key] = value if override else pairs.get(key, 0) + value
    return sorted([left, right, value] for (left, right), value in pairs.items())


def outlines(font):
    """Each glyph's raw outline bytes: a slice of glyf, or the charstring as the CFF table holds it."""
    if "CFF " in font:
        index = font["CFF "].cff.topDictIndex[0].CharStrings.charStringsIndex  # read from the file: bytecode is the raw charstring
        return [index[i].bytecode for i in range(len(font.getGlyphOrder()))]
    loca, raw_glyf = font["loca"], font.reader["glyf"]
    return [raw_glyf[loca[i]:loca[i + 1]] for i in range(len(font.getGlyphOrder()))]


def cff(font):
    top = font["CFF "].cff.topDictIndex[0]
    cid = hasattr(top, "ROS")
    strings = font["CFF "].cff.strings
    names = [0 if name == ".notdef" else int(name[3:]) if cid else strings.getSID(name) for name in top.charset]
    fd_dicts = top.FDArray if cid else [top]
    return {
        "cidKeyed": cid,
        "glyphNames": names,
        "fontDicts": [top.FDSelect[i] for i in range(len(top.charset))] if cid else [0] * len(top.charset),
        "globalSubrs": len(font["CFF "].cff.GlobalSubrs),
        "localSubrs": [len(getattr(fd.Private, "Subrs", [])) for fd in fd_dicts],
    }


def describe(font, file, face):
    order = font.getGlyphOrder()
    cmap = font.getBestCmap()
    glyph_id = {name: index for index, name in enumerate(order)}
    os2 = font["OS/2"]
    reference = {
        "file": file,
        "face": face,
        "familyName": font["name"].getDebugName(1),
        "subfamilyName": font["name"].getDebugName(2),
        "fullName": font["name"].getDebugName(4),
        "postScriptName": font["name"].getDebugName(6),
        "unitsPerEm": font["head"].unitsPerEm,
        "glyphCount": font["maxp"].numGlyphs,
        "indexToLocFormat": font["head"].indexToLocFormat,
        "boundingBox": [font["head"].xMin, font["head"].yMin, font["head"].xMax, font["head"].yMax],
        "macStyle": font["head"].macStyle,
        "ascender": font["hhea"].ascent,
        "descender": font["hhea"].descent,
        "lineGap": font["hhea"].lineGap,
        "weightClass": os2.usWeightClass,
        "fsType": os2.fsType,
        "capHeight": getattr(os2, "sCapHeight", 0),
        "xHeight": getattr(os2, "sxHeight", 0),
        "italicAngle": font["post"].italicAngle,
        "isFixedPitch": bool(font["post"].isFixedPitch),
        "cmapCount": len(cmap),
        "samples": {f"{cp:04X}": [glyph_id[cmap[cp]] if cp in cmap else 0,
                                  font["hmtx"][cmap[cp]][0] if cp in cmap else font["hmtx"][order[0]][0]]
                    for cp in SAMPLES},
        "cmapHash": sha256([cp.to_bytes(4, "big") + glyph_id[name].to_bytes(4, "big") for cp, name in sorted(cmap.items())]),
        "advanceHash": sha256([font["hmtx"][name][0].to_bytes(2, "big") for name in order]),
        "outlineHash": sha256(outlines(font)),
        "kerning": kerning(font),
    }
    if "CFF " in font:
        reference["cff"] = cff(font)
    return reference


references = []
for path in sorted(p for p in FONTS.rglob("*") if p.suffix in (".ttf", ".ttc", ".otf")):
    relative = path.relative_to(FONTS).as_posix()
    if path.suffix == ".ttc":
        for face, font in enumerate(TTCollection(path).fonts):
            references.append(describe(font, relative, face))
    else:
        references.append(describe(TTFont(path), relative, 0))

(FONTS / "reference.json").write_text(json.dumps(references, indent=1) + "\n", encoding="utf-8", newline="\n")
for reference in references:
    print(f"{reference['file']}#{reference['face']}: {reference['fullName']}, {reference['glyphCount']} glyphs, "
          f"{reference['cmapCount']} mapped characters")
