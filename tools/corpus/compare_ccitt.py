"""Compares the CCITT fax images PdfOmnibus decoded from the corpus with what libtiff decodes from them.

    dotnet run --project tools/corpus/CorpusCheck -- corpus tools/corpus/corpus.json --ccitt output/ccitt
    python tools/corpus/compare_ccitt.py output/ccitt

CorpusCheck --ccitt keeps each image's data (<name>.bin), its /DecodeParms and /Height (.json) and the samples PdfOmnibus
decoded (.raw). Here each is put in a TIFF file, which libtiff (through Pillow) decodes, wherever TIFF can say how it
is coded: Group 4 (K < 0) without byte alignment, Group 3 (K >= 0) with EOLs, Modified Huffman (K 0, no EOLs, rows
starting on a byte). The rest is listed as not compared. Exit code 1 when any compared image differs.
"""
import io
import json
import struct
import sys
from pathlib import Path

from PIL import Image


def tiff(data, width, height, compression, t4options=0):
    """A one-strip TIFF around coded data, white 0 (PhotometricInterpretation 0)."""
    entries = [(256, 4, width), (257, 4, height), (258, 3, 1), (259, 3, compression), (262, 3, 0), (266, 3, 1),
               (273, 4, 0), (277, 3, 1), (278, 4, height), (279, 4, len(data))]
    if compression == 3:
        entries.append((292, 4, t4options))
    if compression == 4:
        entries.append((293, 4, 0))
    start = 8 + 2 + 12 * len(entries) + 4
    entries = [(tag, kind, start if tag == 273 else value) for tag, kind, value in entries]
    ifd = struct.pack("<H", len(entries)) + b"".join(
        struct.pack("<HHI", tag, kind, 1) + (struct.pack("<HH", value, 0) if kind == 3 else struct.pack("<I", value))
        for tag, kind, value in entries) + struct.pack("<I", 0)
    return b"II*\0" + struct.pack("<I", 8) + ifd + data


def compression(p):
    """TIFF's Compression and T4Options for the parameters, or None where TIFF can't say it."""
    if p["K"] < 0:
        return None if p["EncodedByteAlign"] else (4, 0)
    if p["EndOfLine"]:
        return 3, (1 if p["K"] > 0 else 0) | (4 if p["EncodedByteAlign"] else 0)
    if p["K"] == 0 and p["EncodedByteAlign"]:
        return 2, 0
    return None


def main(folder):
    compared = same = 0
    skipped = []
    for meta in sorted(Path(folder).glob("*.json")):
        p = json.loads(meta.read_text(encoding="utf-8"))
        raw = meta.with_suffix(".raw")
        coding = compression(p)
        if coding is None or not raw.exists():
            skipped.append(f"{meta.stem} (K {p['K']}, EndOfLine {p['EndOfLine']}, EncodedByteAlign {p['EncodedByteAlign']})")
            continue
        width, ours = p["Columns"], raw.read_bytes()
        stride = (width + 7) // 8
        rows = len(ours) // stride
        image = Image.open(io.BytesIO(tiff(meta.with_suffix(".bin").read_bytes(), width, rows, *coding)))
        try:
            image.load()
        except OSError as error:
            print(f"{meta.stem}: libtiff can't decode it ({error})")
            compared += 1
            continue
        theirs = image.convert("1").tobytes()  # 1 white
        if p["BlackIs1"]:
            pad = (0xFF << (8 - width % 8)) & 0xFF if width % 8 else 0xFF
            theirs = bytes((~b & pad if i % stride == stride - 1 else ~b) & 0xFF for i, b in enumerate(theirs))
        compared += 1
        if theirs == ours:
            same += 1
        else:
            wrong = sum(1 for r in range(rows) if theirs[r * stride:(r + 1) * stride] != ours[r * stride:(r + 1) * stride])
            print(f"{meta.stem}: {wrong} of {rows} rows differ from libtiff's")
    print(f"{compared} compared with libtiff, {same} the same; {len(skipped)} not compared (TIFF can't say how they're coded):")
    for name in skipped:
        print(f"  {name}")
    return 0 if same == compared else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
