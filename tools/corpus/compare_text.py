"""Compares the text samples/ExtractText wrote for the corpus with what pypdf extracts, whitespace aside.

    dotnet run --project samples/ExtractText -- corpus --output corpus-text
    pip install pypdf==7.2.0
    python tools/corpus/compare_text.py corpus-text corpus [--at-least <files>]

Spaces and line breaks are left out of the comparison: pypdf adds them by its own rules, in content order,
while PdfOmnibus puts the page in reading order. What's left is the decoded characters. Files PdfOmnibus or pypdf
can't read are counted apart. With --at-least, fails when fewer files than that come out the same, so CI sees
a decoding regression. Where the remaining differences come from, file by file:
docs/research/corpus-text-differences.md.
"""
import difflib
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

PYPDF = """
import sys
from pypdf import PdfReader
sys.stdout.reconfigure(encoding="utf-8")
print("\\f".join(page.extract_text() for page in PdfReader(sys.argv[1], strict=False).pages), end="")
"""


def bare(text):
    return "".join(c for c in text if not c.isspace())


def compare(txt, corpus):
    pdf = corpus / (txt.stem + ".pdf")
    try:
        result = subprocess.run([sys.executable, "-c", PYPDF, str(pdf)], capture_output=True, timeout=60)
    except subprocess.TimeoutExpired:
        return txt.stem, None
    if result.returncode != 0:
        return txt.stem, None
    ours, theirs = bare(txt.read_text(encoding="utf-8-sig")), bare(result.stdout.decode("utf-8", "replace"))
    if ours == theirs:
        return txt.stem, 1.0
    # Order may differ (reading order against content order): compare the characters as multisets too.
    matcher = difflib.SequenceMatcher(None, sorted(ours[:20000]), sorted(theirs[:20000]), autojunk=False)
    return txt.stem, matcher.ratio()


texts, corpus = Path(sys.argv[1]), Path(sys.argv[2])
floor = int(sys.argv[sys.argv.index("--at-least") + 1]) if "--at-least" in sys.argv else None
with ThreadPoolExecutor(8) as pool:
    results = list(pool.map(lambda txt: compare(txt, corpus), sorted(texts.glob("*.txt"))))
scored = [(name, score) for name, score in results if score is not None]
same = sum(1 for _, score in scored if score == 1.0)
close = sum(1 for _, score in scored if 0.95 <= score < 1.0)
print(f"{len(results)} files PdfOmnibus read; pypdf read {len(scored)} of them.")
print(f"Same characters as pypdf: {same}; in another order or with small differences (95% or more alike): {close}; "
      f"further apart: {len(scored) - same - close}.")
for name, score in sorted(scored, key=lambda item: item[1])[:15]:
    if score < 0.95:
        print(f"  {score:5.2f}  {name}")
if floor is not None and same < floor:
    print(f"FAIL: {same} files the same as pypdf, fewer than {floor}.")
    sys.exit(1)
