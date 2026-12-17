"""Writes the Unicode data PdfOmnibus's line breaker (UAX #14) needs, from the Unicode Character Database.

Download these files of one Unicode version into a folder (https://www.unicode.org/Public/UCD/latest/ucd/):
    LineBreak.txt, EastAsianWidth.txt, extracted/DerivedGeneralCategory.txt,
    emoji/emoji-data.txt, auxiliary/LineBreakTest.txt
and the license, https://www.unicode.org/license.txt. Then, from the repository root:
    python tools/generate/make_line_break_data.py <folder>

Writes:
    src/PdfOmnibus/Text/LineBreakData.txt
        One line per run of code points that share the same values, from its first code point to
        the next line's: "0041 AL". After the class come the flags the rules need:
            EastAsian  East_Asian_Width is F, W or H (LB19a, LB30)
            Pi, Pf     a QU that is initial or final punctuation (LB15a, LB15b, LB19)
            ExtPictCn  an unassigned code point that is Extended_Pictographic (LB30b)
            Mark       an SA that is a mark, Mn or Mc (LB1 resolves it to CM, other SA to AL)
    tests/PdfOmnibus.Tests/Fixtures/unicode/LineBreakTest.txt.gz and license.txt
        The conformance test, gzipped (3 MB unpacked).
"""
import gzip
import re
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "src" / "PdfOmnibus" / "Text" / "LineBreakData.txt"
TESTS = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "unicode"
SIZE = 0x110000



def parse(text):
    points, value = (part.strip() for part in text.split(";")[:2])
    first, _, last = points.partition("..")
    return int(first, 16), int(last or first, 16), value


def read(path):
    """(first, last, value) for each data line: "0041..005A ; AL # ..." """
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        line = line.split("#", 1)[0].strip()
        if line:
            yield parse(line)


def missing(path):
    """The values of code points a file doesn't list, from its "# @missing: 0000..10FFFF; XX" lines (UAX #44, 4.2.10).
    The header comments describe defaults too, but only these lines are machine-readable and current."""
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        if line.startswith("# @missing:"):
            yield parse(line.removeprefix("# @missing:"))


def version(path):
    match = re.search(r"-(\d+\.\d+\.\d+)\.txt", Path(path).read_text(encoding="utf-8").splitlines()[0])
    return match.group(1) if match else "?"


def table(path):
    values = [None] * SIZE
    for first, last, value in [*missing(path), *read(path)]:
        values[first:last + 1] = [value] * (last - first + 1)
    return values


folder = Path(sys.argv[1])
line_break = table(folder / "LineBreak.txt")
east_asian = table(folder / "EastAsianWidth.txt")
category = table(folder / "DerivedGeneralCategory.txt")
assert None not in line_break and None not in east_asian, "a file has no @missing line"
category = [value or "Cn" for value in category]  # DerivedGeneralCategory lists Cn ranges but has no @missing line
pictographic = [False] * SIZE
for first, last, value in read(folder / "emoji-data.txt"):
    if value == "Extended_Pictographic":
        pictographic[first:last + 1] = [True] * (last - first + 1)


def entry(code_point):
    cls = line_break[code_point]
    flags = []
    if east_asian[code_point] in ("F", "W", "H"):
        flags.append("EastAsian")
    if cls == "QU" and category[code_point] in ("Pi", "Pf"):
        flags.append(category[code_point])
    if pictographic[code_point] and category[code_point] == "Cn":
        flags.append("ExtPictCn")
    if cls == "SA" and category[code_point] in ("Mn", "Mc"):
        flags.append("Mark")
    return " ".join([cls, *flags])


runs, previous = [], None
for code_point in range(SIZE):
    value = entry(code_point)
    if value != previous:
        runs.append(f"{code_point:04X} {value}")
        previous = value

license_lines = [f"# {line}".rstrip() for line in (folder / "license.txt").read_text(encoding="utf-8").splitlines()]
header = [
    f"# Unicode {version(folder / 'LineBreak.txt')} data for line breaking (UAX #14), one line per run of code points:",
    "# the run's first code point, its Line_Break class, then flags (see tools/generate/make_line_break_data.py).",
    "# Generated from the Unicode Character Database: LineBreak.txt, EastAsianWidth.txt,",
    "# DerivedGeneralCategory.txt and emoji-data.txt, under the Unicode license:",
    "#",
    *license_lines,
]
OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text("\n".join(header + runs) + "\n", encoding="utf-8", newline="\n")
print(f"{OUT.relative_to(ROOT)}: {len(runs)} runs, {OUT.stat().st_size} bytes, Unicode {version(folder / 'LineBreak.txt')}")

TESTS.mkdir(parents=True, exist_ok=True)
with open(folder / "LineBreakTest.txt", "rb") as source, gzip.GzipFile(TESTS / "LineBreakTest.txt.gz", "wb", mtime=0) as target:
    shutil.copyfileobj(source, target)
shutil.copyfile(folder / "license.txt", TESTS / "license.txt")
print(f"{(TESTS / 'LineBreakTest.txt.gz').relative_to(ROOT)}: {(TESTS / 'LineBreakTest.txt.gz').stat().st_size} bytes")
