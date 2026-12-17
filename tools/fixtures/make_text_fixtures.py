"""What pypdf extracts from the parser fixtures, for the text decoding tests: tests/PdfOmnibus.Tests/Fixtures/text.

Also writes text/encodings.pdf, one page per way a font maps codes to text (ISO 32000-1, 9.10), its fonts not
embedded (text extraction needs only the font dictionaries):
    1  Helvetica, WinAnsiEncoding: accents, an en dash, the euro sign
    2  Times-Roman, /Differences over StandardEncoding: germandbls, Euro, the fi and fl ligatures, Lslash
    3  Helvetica, MacRomanEncoding: udieresis, bullet, curly quotes
    4  Symbol, its own encoding: Greek letters
    5  ZapfDingbats, its own encoding: check marks
    6  Type0 with Identity-H and a ToUnicode CMap: bfchar, bfrange with a string and with an array, a ligature
    7  Type0 with UniGB-UCS2-H: the codes are UCS-2
    8  TrueType without /Encoding or /ToUnicode: the codes themselves

Run from the repository root:
    pip install "pypdf[crypto]==7.2.0"
    python tools/fixtures/make_text_fixtures.py

text.json holds, for each file, the text pypdf extracts from each page.
"""
import json
from pathlib import Path

from pypdf import PdfReader

FIXTURES = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures"
OUT = FIXTURES / "text"

TO_UNICODE = b"""/CIDInit /ProcSet findresource begin 12 dict begin begincmap
/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def /CMapName /Test-UCS def /CMapType 2 def
1 begincodespacerange <0000> <FFFF> endcodespacerange
2 beginbfchar <0001> <0048> <0005> <006600660069> endbfchar
2 beginbfrange <0002> <0003> <0065> <0004> <0004> [<006C>] endbfrange
endcmap CMapName currentdict /CMap defineresource pop end end"""

# (font dictionary, content); the fonts' numbers start at 20.
PAGES = [
    (b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
     b"(Caf\xe9 \x96 5 \x80 na\xefve)"),
    (b"<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding << /BaseEncoding /StandardEncoding /Differences [128 /germandbls /Euro /fi /fl /Lslash] >> >>",
     b"(Stra\x80e \x81 o\x82ce \x83y \x84od)"),
    (b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /MacRomanEncoding >>",
     b"(Gr\x9fn \xa5 \xd2quoted\xd3)"),
    (b"<< /Type /Font /Subtype /Type1 /BaseFont /Symbol >>",
     b"(abg p)"),
    (b"<< /Type /Font /Subtype /Type1 /BaseFont /ZapfDingbats >>",
     b"(34)"),
    (b"<< /Type /Font /Subtype /Type0 /BaseFont /TestFont /Encoding /Identity-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType2 /BaseFont /TestFont"
     b" /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 500 >>] /ToUnicode 40 0 R >>",
     b"<00010002000300040004000400050002>"),
    (b"<< /Type /Font /Subtype /Type0 /BaseFont /STSong-Light /Encoding /UniGB-UCS2-H /DescendantFonts [<< /Type /Font /Subtype /CIDFontType0 /BaseFont /STSong-Light"
     b" /CIDSystemInfo << /Registry (Adobe) /Ordering (GB1) /Supplement 2 >> >>] >>",
     b"<4E2D6587>"),
    (b"<< /Type /Font /Subtype /TrueType /BaseFont /NoEncoding /FirstChar 65 /LastChar 67 /Widths [600 600 600] >>",
     b"(ABC)"),
]


def encodings():
    objects = {1: b"<< /Type /Catalog /Pages 2 0 R >>"}
    kids = []
    for i, (font, text) in enumerate(PAGES):
        page, content, font_number = 3 + 2 * i, 4 + 2 * i, 20 + i
        stream = b"BT /F1 24 Tf 72 700 Td " + text + b" Tj ET"
        objects[page] = b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents %d 0 R /Resources << /Font << /F1 %d 0 R >> >> >>" % (content, font_number)
        objects[content] = b"<< /Length %d >>\nstream\n" % len(stream) + stream + b"\nendstream"
        objects[font_number] = font
        kids.append(b"%d 0 R" % page)
    objects[2] = b"<< /Type /Pages /Kids [" + b" ".join(kids) + b"] /Count %d >>" % len(PAGES)
    objects[40] = b"<< /Length %d >>\nstream\n" % len(TO_UNICODE) + TO_UNICODE + b"\nendstream"
    out, offsets = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n"), {}
    for number, body in sorted(objects.items()):
        offsets[number] = len(out)
        out += b"%d 0 obj\n" % number + body + b"\nendobj\n"
    size = max(objects) + 1
    xref = len(out)
    out += b"xref\n0 %d\n" % size
    for number in range(size):
        out += b"%010d 00000 n\r\n" % offsets[number] if number in offsets else b"0000000000 65535 f\r\n"
    out += b"trailer\n<< /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n" % (size, xref)
    return bytes(out)


OUT.mkdir(parents=True, exist_ok=True)
(OUT / "encodings.pdf").write_bytes(encodings())
files = {**{f"producers/{p.name}": None for p in sorted((FIXTURES / "producers").glob("*.pdf"))},
         "encrypted/r6-aes-256.pdf": "user", "text/encodings.pdf": None}
expected = {}
for name, password in files.items():
    reader = PdfReader(FIXTURES / name, password=password)
    expected[name] = [page.extract_text() for page in reader.pages]
    print(name, json.dumps(expected[name], ensure_ascii=False)[:160])
(OUT / "text.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
