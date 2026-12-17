"""Writes the Unicode data PdfOmnibus's bidirectional algorithm (UAX #9) needs, from the Unicode Character Database.

Download these files of one Unicode version into a folder (https://www.unicode.org/Public/UCD/latest/ucd/):
    extracted/DerivedBidiClass.txt, BidiBrackets.txt, BidiMirroring.txt, PropertyValueAliases.txt,
    BidiTest.txt, BidiCharacterTest.txt
and the license, https://www.unicode.org/license.txt. Then, from the repository root:
    python tools/generate/make_bidi_data.py <folder>

Writes:
    src/PdfOmnibus/Text/BidiData.txt, three kinds of lines:
        c 0041 L       a run of code points with the same Bidi_Class, from this one to the next "c" line's
        b 0028 0029 o  a paired bracket (BD14, BD15): the bracket, its pair, o(pen) or c(lose)
        m 0028 0029    Bidi_Mirroring_Glyph (rule L4): the glyph a right-to-left "(" is drawn with
    tests/PdfOmnibus.Tests/Fixtures/unicode/BidiTest.txt.gz and BidiCharacterTest.txt.gz
        Unicode's conformance tests, gzipped.
"""
import gzip
import re
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "src" / "PdfOmnibus" / "Text" / "BidiData.txt"
TESTS = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "unicode"
SIZE = 0x110000


def fields(line):
    return [part.strip() for part in line.split("#", 1)[0].split(";")]


def points(text):
    first, _, last = text.partition("..")
    return int(first, 16), int(last or first, 16)


folder = Path(sys.argv[1])
version = re.search(r"-(\d+\.\d+\.\d+)\.txt", (folder / "DerivedBidiClass.txt").read_text(encoding="utf-8").splitlines()[0]).group(1)

# Long value names ("Right_To_Left") to the short ones the data lines use ("R").
short = {}
for line in (folder / "PropertyValueAliases.txt").read_text(encoding="utf-8").splitlines():
    parts = fields(line)
    if parts[0] == "bc":
        short[parts[2]] = parts[1]

# Defaults from the "# @missing:" lines, in order (later ones are more specific), then the data lines.
classes = [None] * SIZE
text = (folder / "DerivedBidiClass.txt").read_text(encoding="utf-8")
for line in text.splitlines():
    if line.startswith("# @missing:"):
        first_last, value = fields(line.removeprefix("# @missing:"))[:2]
        first, last = points(first_last)
        classes[first:last + 1] = [short.get(value, value)] * (last - first + 1)
for line in text.splitlines():
    parts = fields(line)
    if len(parts) >= 2 and parts[0]:
        first, last = points(parts[0])
        classes[first:last + 1] = [parts[1]] * (last - first + 1)
assert None not in classes

lines, previous = [], None
for code_point, value in enumerate(classes):
    if value != previous:
        lines.append(f"c {code_point:04X} {value}")
        previous = value
runs = len(lines)

for line in (folder / "BidiBrackets.txt").read_text(encoding="utf-8").splitlines():
    parts = fields(line)
    if len(parts) >= 3 and parts[0]:
        lines.append(f"b {parts[0]} {parts[1]} {parts[2]}")
brackets = len(lines) - runs

for line in (folder / "BidiMirroring.txt").read_text(encoding="utf-8").splitlines():
    parts = fields(line)
    if len(parts) >= 2 and parts[0]:
        lines.append(f"m {parts[0]} {parts[1]}")
mirrors = len(lines) - runs - brackets

license_lines = [f"# {line}".rstrip() for line in (folder / "license.txt").read_text(encoding="utf-8").splitlines()]
header = [
    f"# Unicode {version} data for the bidirectional algorithm (UAX #9). Lines: c (Bidi_Class runs),",
    "# b (paired brackets), m (mirrored glyphs); see tools/generate/make_bidi_data.py. Generated from the",
    "# Unicode Character Database: DerivedBidiClass.txt, BidiBrackets.txt and BidiMirroring.txt, under the",
    "# Unicode license:",
    "#",
    *license_lines,
]
OUT.write_text("\n".join(header + lines) + "\n", encoding="utf-8", newline="\n")
print(f"{OUT.relative_to(ROOT)}: {runs} runs, {brackets} brackets, {mirrors} mirrors, {OUT.stat().st_size} bytes, Unicode {version}")

TESTS.mkdir(parents=True, exist_ok=True)
for name in ("BidiTest.txt", "BidiCharacterTest.txt"):
    with open(folder / name, "rb") as source, gzip.GzipFile(TESTS / f"{name}.gz", "wb", mtime=0) as target:
        shutil.copyfileobj(source, target)
    print(f"{(TESTS / (name + '.gz')).relative_to(ROOT)}: {(TESTS / (name + '.gz')).stat().st_size} bytes")
