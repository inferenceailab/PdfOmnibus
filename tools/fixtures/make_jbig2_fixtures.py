"""Generates JBIG2 test data, as PDF embeds it, and the samples it decodes to.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_jbig2_fixtures.py [--pdfs <folder>]

Writes to tests/PdfOmnibus.Tests/Fixtures/jbig2, for each case <case>.jb2 (the image's segments, as a PDF stream holds
them: no file header, the page associated with 1), <case>.globals.jb2 when the case has /JBIG2Globals, and
<case>.raw: the samples the JBIG2Decode filter gives (1 white, 0 black, rows padded to whole bytes, most significant
bit first). manifest.json lists the cases with their sizes. Writes to tests/PdfOmnibus.Tests/Fixtures/jbig2-redaction pairs
of images coded differently whose pixels differ only in the areas PAIR_AREAS gives, for the redaction tests. And writes
samples/Redaction/assets/statement.pdf, the scan the Redaction sample redacts part of: two pages of a (made-up) account
statement at 150 dpi, text in Liberation Sans (SIL OFL 1.1), coded as a scanner's JBIG2 symbol mode codes it, losslessly,
every page's components symbols of one dictionary the pages share through /JBIG2Globals.

The coder below is written from ITU-T T.88 (2018): the MQ arithmetic coder (Annex E), generic regions with the four
templates, adaptive pixels and typical prediction (6.2), MMR generic regions through the T.6 coder of
make_ccitt_fixtures.py, page information, striping and end of stripe, combination operators (7.4); integer and symbol
ID coding (Annex A), generic refinement with typical prediction (6.3), symbol dictionaries (direct, refined and
aggregated, 6.5) and text regions (6.4), arithmetic and with the standard Huffman tables (Annex B), pattern
dictionaries and halftone regions with skipping (6.6, 6.7). It is no part of PdfOmnibus, so a mistake in PdfOmnibus's decoder
doesn't hide in it. With --pdfs, each case is also written as a one-image PDF,
for tools/fixtures/check_jbig2_fixtures.py to have pdfium and pdf.js decode.

The pictures are those of make_ccitt_fixtures.py, drawn there; the output is the same on every run.
"""
import json
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import make_ccitt_fixtures as ccitt  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jbig2"
PAIRS = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jbig2-redaction"
SAMPLE = ROOT / "samples" / "Redaction" / "assets" / "statement.pdf"

# T.88, Table E.1: Qe, NMPS, NLPS, SWITCH for each of the 47 states.
QE = [
    (0x5601, 1, 1, 1), (0x3401, 2, 6, 0), (0x1801, 3, 9, 0), (0x0AC1, 4, 12, 0), (0x0521, 5, 29, 0),
    (0x0221, 38, 33, 0), (0x5601, 7, 6, 1), (0x5401, 8, 14, 0), (0x4801, 9, 14, 0), (0x3801, 10, 14, 0),
    (0x3001, 11, 17, 0), (0x2401, 12, 18, 0), (0x1C01, 13, 20, 0), (0x1601, 29, 21, 0), (0x5601, 15, 14, 1),
    (0x5401, 16, 14, 0), (0x5101, 17, 15, 0), (0x4801, 18, 16, 0), (0x3801, 19, 17, 0), (0x3401, 20, 18, 0),
    (0x3001, 21, 19, 0), (0x2801, 22, 19, 0), (0x2401, 23, 20, 0), (0x2201, 24, 21, 0), (0x1C01, 25, 22, 0),
    (0x1801, 26, 23, 0), (0x1601, 27, 24, 0), (0x1401, 28, 25, 0), (0x1201, 29, 26, 0), (0x1101, 30, 27, 0),
    (0x0AC1, 31, 28, 0), (0x09C1, 32, 29, 0), (0x08A1, 33, 30, 0), (0x0521, 34, 31, 0), (0x0441, 35, 32, 0),
    (0x02A1, 36, 33, 0), (0x0221, 37, 34, 0), (0x0141, 38, 35, 0), (0x0111, 39, 36, 0), (0x0085, 40, 37, 0),
    (0x0049, 41, 38, 0), (0x0025, 42, 39, 0), (0x0015, 43, 40, 0), (0x0009, 44, 41, 0), (0x0005, 45, 42, 0),
    (0x0001, 45, 43, 0), (0x5601, 46, 46, 0),
]


class MQEncoder:
    """T.88, E.2: INITENC, ENCODE (CODEMPS, CODELPS), RENORME, BYTEOUT and FLUSH, with each context's state index
    and MPS."""

    def __init__(self):
        self.a, self.c, self.ct = 0x8000, 0, 12
        self.out = [0]  # the byte before the data (BPST - 1), not written

    def encode(self, contexts, cx, bit):
        index, mps = contexts.get(cx, (0, 0))
        qe, nmps, nlps, switch = QE[index]
        self.a -= qe
        if bit == mps:
            if self.a & 0x8000 == 0:
                if self.a < qe:
                    self.a = qe
                else:
                    self.c += qe
                contexts[cx] = (nmps, mps)
                self.renorm()
            else:
                self.c += qe
        else:
            if self.a < qe:
                self.c += qe
            else:
                self.a = qe
            contexts[cx] = (nlps, 1 - mps if switch else mps)
            self.renorm()

    def renorm(self):
        while True:
            self.a = (self.a << 1) & 0xFFFF
            self.c <<= 1
            self.ct -= 1
            if self.ct == 0:
                self.byteout()
            if self.a & 0x8000:
                break

    def byteout(self):
        if self.out[-1] == 0xFF:
            self.out.append(self.c >> 20)
            self.c &= 0xFFFFF
            self.ct = 7
        elif self.c < 0x8000000:
            self.out.append(self.c >> 19)
            self.c &= 0x7FFFF
            self.ct = 8
        else:
            self.out[-1] += 1
            if self.out[-1] == 0xFF:
                self.c &= 0x7FFFFFF
                self.out.append(self.c >> 20)
                self.c &= 0xFFFFF
                self.ct = 7
            else:
                self.out.append(self.c >> 19)
                self.c &= 0x7FFFF
                self.ct = 8

    def flush(self):
        temp = self.c + self.a
        self.c |= 0xFFFF
        if self.c >= temp:
            self.c -= 0x8000
        self.c <<= self.ct
        self.byteout()
        self.c <<= self.ct
        self.byteout()
        if self.out[-1] != 0xFF:
            self.out.append(0xFF)
        self.out.append(0xAC)
        return bytes(b & 0xFF for b in self.out[1:])


# T.88, 6.2.5.3 (Figures 3 to 6): each template's fixed pixels, as (dx, dy, bit), and where its adaptive pixels go.
TEMPLATES = {
    0: ([(-1, 0, 0), (-2, 0, 1), (-3, 0, 2), (-4, 0, 3), (2, -1, 5), (1, -1, 6), (0, -1, 7), (-1, -1, 8), (-2, -1, 9),
         (1, -2, 12), (0, -2, 13), (-1, -2, 14)], [4, 10, 11, 15], [(3, -1), (-3, -1), (2, -2), (-2, -2)]),
    1: ([(-1, 0, 0), (-2, 0, 1), (-3, 0, 2), (2, -1, 4), (1, -1, 5), (0, -1, 6), (-1, -1, 7), (-2, -1, 8),
         (2, -2, 9), (1, -2, 10), (0, -2, 11), (-1, -2, 12)], [3], [(3, -1)]),
    2: ([(-1, 0, 0), (-2, 0, 1), (1, -1, 3), (0, -1, 4), (-1, -1, 5), (-2, -1, 6), (1, -2, 7), (0, -2, 8),
         (-1, -2, 9)], [2], [(2, -1)]),
    3: ([(-1, 0, 0), (-2, 0, 1), (-3, 0, 2), (-4, 0, 3), (1, -1, 5), (0, -1, 6), (-1, -1, 7), (-2, -1, 8),
         (-3, -1, 9)], [4], [(2, -1)]),
}
# 6.2.5.7: the context SLTP is coded in, for each template.
TYPICAL = {0: 0x9B25, 1: 0x0795, 2: 0x00E5, 3: 0x0195}


def generic(rows, width, template=0, at=None, tpgdon=False):
    """A generic region's arithmetic-coded data (6.2.5): every pixel in its template's context, rows equal to the one
    above coded as a single SLTP bit when TPGDON."""
    encoder = MQEncoder()
    code_generic(encoder, {}, rows, width, template, at, tpgdon)
    return encoder.flush()


def code_generic(encoder, contexts, rows, width, template=0, at=None, tpgdon=False):
    """Codes a bitmap with an encoder and contexts others share (a symbol dictionary's symbols, a halftone's planes)."""
    fixed, at_bits, default = TEMPLATES[template]
    at = at or default
    pixels = fixed + [(x, y, bit) for (x, y), bit in zip(at, at_bits)]
    contexts = contexts.setdefault(("GB", template), {})
    ltp = 0
    height = len(rows)

    def pixel(x, y):
        return 1 if 0 <= y < height and 0 <= x < width and rows[y][x] else 0

    for y in range(height):
        if tpgdon:
            typical = int(rows[y] == (rows[y - 1] if y else [False] * width))
            encoder.encode(contexts, TYPICAL[template], typical ^ ltp)
            ltp = typical
            if typical:
                continue
        for x in range(width):
            cx = 0
            for dx, dy, bit in pixels:
                cx |= pixel(x + dx, y + dy) << bit
            encoder.encode(contexts, cx, 1 if rows[y][x] else 0)


# A.2, Table A.1: the ranges of integer coding: the prefix bits, how many bits follow, from which value.
INTEGER_RANGES = [("0", 2, 0), ("10", 4, 4), ("110", 6, 20), ("1110", 8, 84), ("11110", 12, 340), ("11111", 32, 4436)]


def code_integer(encoder, contexts, procedure, value):
    """The integer encoding of A.2 in the procedure's contexts; None codes OOB (the sign 1 with the value 0)."""
    ctx = contexts.setdefault(procedure, {})
    prev = 1

    def bit(b):
        nonlocal prev
        encoder.encode(ctx, prev, b)
        prev = (prev << 1) | b if prev < 256 else (((prev << 1) | b) & 511) | 256

    sign, magnitude = (1, 0) if value is None else (int(value < 0), abs(value))
    prefix, bits, low = next(r for r in INTEGER_RANGES if r[0] == "11111" or magnitude < r[2] + (1 << r[1]))
    bit(sign)
    for b in prefix:
        bit(int(b))
    for i in range(bits - 1, -1, -1):
        bit(((magnitude - low) >> i) & 1)


def code_id(encoder, contexts, value, length):
    """The IAID encoding of A.3: the ID's bits, each in the context of the bits before it."""
    ctx = contexts.setdefault("IAID", {})
    prev = 1
    for i in range(length - 1, -1, -1):
        b = (value >> i) & 1
        encoder.encode(ctx, prev, b)
        prev = (prev << 1) | b


# 6.3.5.3: each refinement template's pixels of the bitmap being coded, then of the reference, most significant first;
# template 0's adaptive pixels (default (-1, -1) and (-1, -1)) after each list.
REFINEMENT = {
    0: ([(0, -1), (1, -1), (-1, 0)], [(0, -1), (1, -1), (-1, 0), (0, 0), (1, 0), (-1, 1), (0, 1), (1, 1)]),
    1: ([(-1, -1), (0, -1), (1, -1), (-1, 0)], [(0, -1), (-1, 0), (0, 0), (1, 0), (0, 1), (1, 1)]),
}
REFINEMENT_TYPICAL = {0: 0x0020, 1: 0x0008}


def code_refinement(encoder, contexts, rows, reference, dx=0, dy=0, template=0, at=((-1, -1), (-1, -1)), tpgron=False):
    """Generic refinement coding (6.3.5): each pixel in the context of its neighbours and of the reference's around it;
    with TPGRON, a row whose pixels all equal their uniform reference neighbourhoods, where they have one, says so."""
    own, other = REFINEMENT[template]
    if template == 0:
        own, other = own + [at[0]], other + [at[1]]
    ctx = contexts.setdefault(("GR", template), {})
    width, height = len(rows[0]) if rows else 0, len(rows)
    rh, rw = len(reference), len(reference[0]) if reference else 0

    def px(x, y):
        return 1 if 0 <= y < height and 0 <= x < width and rows[y][x] else 0

    def ref(x, y):
        return 1 if 0 <= y < rh and 0 <= x < rw and reference[y][x] else 0

    def uniform(x, y):
        values = {ref(x + i, y + j) for i in (-1, 0, 1) for j in (-1, 0, 1)}
        return values.pop() if len(values) == 1 else None

    ltp = 0
    for y in range(height):
        typical = 0
        if tpgron:
            typical = int(all(uniform(x - dx, y - dy) in (None, px(x, y)) for x in range(width)))
            encoder.encode(ctx, REFINEMENT_TYPICAL[template], typical ^ ltp)
            ltp = typical
        for x in range(width):
            if typical and uniform(x - dx, y - dy) is not None:
                continue
            cx = 0
            for ox, oy in own:
                cx = (cx << 1) | px(x + ox, y + oy)
            for ox, oy in other:
                cx = (cx << 1) | ref(x - dx + ox, y - dy + oy)
            encoder.encode(ctx, cx, px(x, y))


def segment(number, kind, data, page=1, referred=()):
    """A segment header (7.2) and its data: the short form of the referred-to segments, page association in a byte."""
    size = 1 if number <= 256 else 2 if number <= 65536 else 4
    header = struct.pack(">IB", number, kind) + bytes([(len(referred) << 5)])
    header += b"".join(n.to_bytes(size, "big") for n in referred) + bytes([page])
    return header + struct.pack(">I", len(data) if data is not None else 0xFFFFFFFF) + (data or b"")


def page_info(width, height, default_pixel=0, operator=0, stripe=0, override=False):
    """7.4.8: the page's size, 72 dpi both ways, its flags (the default pixel, the default combination operator, and
    whether regions may override it), striping (bit 15 and the most rows a stripe has)."""
    flags = (default_pixel << 2) | (operator << 3) | (int(override) << 6)
    striping = 0x8000 | stripe if stripe else 0
    return struct.pack(">IIIIBH", width, height, 72, 72, flags, striping)


def region_info(width, height, x=0, y=0, operator=0):
    return struct.pack(">IIIIB", width, height, x, y, operator)


def generic_segment(rows, width, x=0, y=0, operator=0, template=0, at=None, tpgdon=False, mmr=False):
    """A generic region segment's data (7.4.6): region information, flags, adaptive pixels, the coded region."""
    data = region_info(width, len(rows), x, y, operator) + bytes([int(mmr) | (template << 1) | (int(tpgdon) << 3)])
    if not mmr:
        at = at or TEMPLATES[template][2]
        data += b"".join(struct.pack(">bb", ax, ay) for ax, ay in at)
        return data + generic(rows, width, template, at, tpgdon)
    return data + ccitt.encode(rows, width, -1)


def code_text(encoder, contexts, instances, sizes, id_length, refine=False):
    """The text region coding of 6.4 with strips of one row, symbols placed by their top-left corner: a strip for each
    T, its first S from the last strip's, each next S from where the last symbol ended, OOB after each strip's last.
    `instances` are (id, x, y); `sizes` each symbol's (width, height)."""
    code_integer(encoder, contexts, "IADT", 0)  # STRIPT starts at 0
    strip_t = first_s = 0
    for t in sorted({y for _, _, y in instances}):
        code_integer(encoder, contexts, "IADT", t - strip_t)
        strip_t = t
        row = sorted((x, symbol) for symbol, x, y in instances if y == t)
        curs = None
        for x, symbol in row:
            if curs is None:
                code_integer(encoder, contexts, "IAFS", x - first_s)
                first_s = x
            else:
                code_integer(encoder, contexts, "IADS", x - curs)
            code_id(encoder, contexts, symbol, id_length)
            if refine:
                code_integer(encoder, contexts, "IARI", 0)
            curs = x + sizes[symbol][0] - 1
        code_integer(encoder, contexts, "IADS", None)


def classes(symbols):
    """Symbols in height classes (6.5.5): heights ascending, widths ascending within each; their order is their IDs."""
    order = sorted(range(len(symbols)), key=lambda i: (len(symbols[i]), len(symbols[i][0])))
    by_height = {}
    for i in order:
        by_height.setdefault(len(symbols[i]), []).append(i)
    return order, sorted(by_height.items())


def symbol_dictionary(symbols, template=0):
    """A direct-coded symbol dictionary (7.4.2, 6.5.8.1), every symbol exported; with the order its symbols get IDs in."""
    order, height_classes = classes(symbols)
    at = TEMPLATES[template][2]
    data = struct.pack(">H", template << 10) + b"".join(struct.pack(">bb", x, y) for x, y in at)
    data += struct.pack(">II", len(symbols), len(symbols))
    encoder, contexts = MQEncoder(), {}
    height = 0
    for h, members in height_classes:
        code_integer(encoder, contexts, "IADH", h - height)
        height, width = h, 0
        for i in members:
            code_integer(encoder, contexts, "IADW", len(symbols[i][0]) - width)
            width = len(symbols[i][0])
            code_generic(encoder, contexts, symbols[i], width, template, at)
        code_integer(encoder, contexts, "IADW", None)
    code_integer(encoder, contexts, "IAEX", 0)
    code_integer(encoder, contexts, "IAEX", len(symbols))
    return data + encoder.flush(), order


def refined_dictionary(inputs, made, template=0):
    """A refinement/aggregate-coded dictionary (6.5.8.2) on `inputs` exported symbols: each of `made` is ("refine",
    rows, input index) or ("aggregate", rows, [(id, x, y)]); every new symbol exported."""
    flags = 2 | (template << 12)
    data = struct.pack(">H", flags) + b"".join(struct.pack(">bb", *TEMPLATES[0][2][i]) for i in range(4))
    data += b"\xff\xff\xff\xff" if template == 0 else b""  # GRAT1 (-1, -1), GRAT2 (-1, -1)
    data += struct.pack(">II", len(made), len(made))
    encoder, contexts = MQEncoder(), {}
    id_length = (len(inputs) + len(made) - 1).bit_length()
    all_symbols = list(inputs)
    by_height = sorted(range(len(made)), key=lambda i: (len(made[i][1]), len(made[i][1][0])))
    height = width = None
    for i in by_height:
        kind, rows, how = made[i]
        if len(rows) != height:
            if height is not None:
                code_integer(encoder, contexts, "IADW", None)
            code_integer(encoder, contexts, "IADH", len(rows) - (height or 0))
            height, width = len(rows), 0
        code_integer(encoder, contexts, "IADW", len(rows[0]) - width)
        width = len(rows[0])
        if kind == "refine":
            code_integer(encoder, contexts, "IAAI", 1)
            code_id(encoder, contexts, how, id_length)
            code_integer(encoder, contexts, "IARDX", 0)
            code_integer(encoder, contexts, "IARDY", 0)
            code_refinement(encoder, contexts, rows, all_symbols[how], template=template)
        else:
            code_integer(encoder, contexts, "IAAI", len(how))
            sizes = [(len(s[0]), len(s)) for s in all_symbols]
            code_text(encoder, contexts, how, sizes, id_length, refine=True)
        all_symbols.append(rows)
    code_integer(encoder, contexts, "IADW", None)
    code_integer(encoder, contexts, "IAEX", len(inputs))
    code_integer(encoder, contexts, "IAEX", len(made))
    return data + encoder.flush(), [len(inputs) + i for i in by_height]


def text_region(instances, sizes, count, width, height, operator=0):
    """An arithmetic-coded text region (7.4.3) of `count` symbols, placed top-left."""
    flags = 1 << 4  # REFCORNER TOPLEFT, one-row strips, no refinement, OR
    data = region_info(width, height, 0, 0, operator) + struct.pack(">HI", flags, len(instances))
    encoder, contexts = MQEncoder(), {}
    code_text(encoder, contexts, instances, sizes, max(0, count - 1).bit_length())
    return data + encoder.flush()


def place(instances, symbols, width, height):
    """What a text region with these instances draws: the symbols ORed in place."""
    canvas = [[False] * width for _ in range(height)]
    for symbol, x, y in instances:
        combine(canvas, symbols[symbol], x, y, 0)
    return canvas


# B.5, the standard tables the Huffman cases use: (RANGELOW, PREFLEN, RANGELEN, code), the upper range last; OOB.
HUFFMAN = {
    1: [(0, 1, 4, 0x0), (16, 2, 8, 0x2), (272, 3, 16, 0x6), (65808, 3, 32, 0x7)],
    2: [(0, 1, 0, 0x0), (1, 2, 0, 0x2), (2, 3, 0, 0x6), (3, 4, 3, 0xE), (11, 5, 6, 0x1E), (75, 6, 32, 0x3E)],
    4: [(1, 1, 0, 0x0), (2, 2, 0, 0x2), (3, 3, 0, 0x6), (4, 4, 3, 0xE), (12, 5, 6, 0x1E), (76, 5, 32, 0x1F)],
    6: [(-2048, 5, 10, 0x1C), (-1024, 4, 9, 0x8), (-512, 4, 8, 0x9), (-256, 4, 7, 0xA), (-128, 5, 6, 0x1D), (-64, 5, 5, 0x1E),
        (-32, 4, 5, 0xB), (0, 2, 7, 0x0), (128, 3, 7, 0x2), (256, 3, 8, 0x3), (512, 4, 9, 0xC), (1024, 4, 10, 0xD)],
    8: [(-15, 8, 3, 0xFC), (-7, 9, 1, 0x1FC), (-5, 8, 1, 0xFD), (-3, 9, 0, 0x1FD), (-2, 7, 0, 0x7C), (-1, 4, 0, 0xA),
        (0, 2, 1, 0x0), (2, 5, 0, 0x1A), (3, 6, 0, 0x3A), (4, 3, 4, 0x4), (20, 6, 1, 0x3B), (22, 4, 4, 0xB), (38, 4, 5, 0xC),
        (70, 5, 6, 0x1B), (134, 5, 7, 0x1C), (262, 6, 7, 0x3C), (390, 7, 8, 0x7D), (646, 6, 10, 0x3D)],
    11: [(1, 1, 0, 0x0), (2, 2, 1, 0x2), (4, 4, 0, 0xC), (5, 4, 1, 0xD), (7, 5, 1, 0x1C), (9, 5, 2, 0x1D), (13, 6, 2, 0x3C),
         (17, 7, 2, 0x7A), (21, 7, 3, 0x7B), (29, 7, 4, 0x7C), (45, 7, 5, 0x7D), (77, 7, 6, 0x7E), (141, 7, 32, 0x7F)],
}
HUFFMAN_OOB = {2: (6, 0x3F), 8: (2, 0x1)}


def huffman(table, value):
    """A value's code in a standard table: its line's prefix, then the offset in the line's range."""
    if value is None:
        length, code = HUFFMAN_OOB[table]
        return format(code, f"0{length}b")
    for low, length, bits, code in HUFFMAN[table]:
        if low <= value < low + (1 << bits) or (bits == 32 and value >= low):
            return format(code, f"0{length}b") + (format(value - low, f"0{bits}b") if bits else "")
    raise ValueError(f"{value} isn't in table B.{table}")


def to_bytes(bits):
    bits += "0" * ((-len(bits)) % 8)
    return bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))


def huffman_dictionary(symbols):
    """A Huffman-coded symbol dictionary (7.4.2, 6.5.9): heights by B.4, widths by B.2, each height class's symbols in
    one uncompressed bitmap (BMSIZE 0 by B.1), every symbol exported (B.1)."""
    order, height_classes = classes(symbols)
    data = struct.pack(">HII", 1, len(symbols), len(symbols))
    bits, height = "", 0
    for h, members in height_classes:
        bits += huffman(4, h - height)
        height, width = h, 0
        for i in members:
            bits += huffman(2, len(symbols[i][0]) - width)
            width = len(symbols[i][0])
        bits += huffman(2, None) + huffman(1, 0)
        bits += "0" * ((-len(bits)) % 8)
        for y in range(h):
            row = "".join("1" if symbols[i][y][x] else "0" for i in members for x in range(len(symbols[i][0])))
            bits += row + "0" * ((-len(row)) % 8)
    bits += huffman(1, 0) + huffman(1, len(symbols))
    return data + to_bytes(bits), order


def huffman_text_region(instances, sizes, count, width, height):
    """A Huffman-coded text region (7.4.3): the symbol ID table every code L bits long, FS by B.6, DS by B.8, DT by
    B.11, one-row strips, placed top-left."""
    flags = 1 | (1 << 4)
    data = region_info(width, height) + struct.pack(">HHI", flags, 0, len(instances))
    length = max(1, (count - 1).bit_length())
    bits = "".join(format(1 if value == length else 0, "04b") for value in range(35))  # one run code, "0", for L
    bits += "0" * count
    bits += "0" * ((-len(bits)) % 8)
    bits += huffman(11, 1)  # STRIPT starts at -1
    strip_t, first_s = -1, 0
    for t in sorted({y for _, _, y in instances}):
        bits += huffman(11, t - strip_t)
        strip_t = t
        curs = None
        for x, symbol in sorted((x, symbol) for symbol, x, y in instances if y == t):
            bits += huffman(6, x - first_s) if curs is None else huffman(8, x - curs)
            if curs is None:
                first_s = x
            bits += format(symbol, f"0{length}b")
            curs = x + sizes[symbol][0] - 1
        bits += huffman(8, None)
    return data + to_bytes(bits)


def pattern_dictionary(patterns, template=0):
    """A pattern dictionary (7.4.4, 6.7): the patterns side by side, generic-coded with A1 one pattern to the left."""
    w, h = len(patterns[0][0]), len(patterns[0])
    collective = [[cell for pattern in patterns for cell in pattern[y]] for y in range(h)]
    at = [(-w, 0), (-3, -1), (2, -2), (-2, -2)][:4 if template == 0 else 1]
    return struct.pack(">BBBI", template << 1, w, h, len(patterns) - 1) + generic(collective, len(collective[0]), template, at)


def halftone_region(grid, grid_x, grid_y, step, width, height, levels, skip=False):
    """A halftone region (7.4.5, 6.6): the gray-scale image's bitplanes, Gray-coded, most significant first, generic-coded
    in shared contexts; the grid `step` pixels a cell."""
    bits = max(1, (levels - 1).bit_length())
    gw, gh = len(grid[0]), len(grid)
    flags = int(skip) << 3
    data = region_info(width, height) + bytes([flags]) + struct.pack(">IIiiHH", gw, gh, grid_x, grid_y, step * 256, 0)
    encoder, contexts = MQEncoder(), {}
    at = [(3, -1), (-3, -1), (2, -2), (-2, -2)]
    gray = [[v ^ (v >> 1) for v in row] for row in grid]
    for j in range(bits - 1, -1, -1):
        plane = [[bool((v >> j) & 1) for v in row] for row in gray]
        if skip:
            # Skipped cells are coded as 0 and left out of the coding (USESKIP).
            for m in range(gh):
                for n in range(gw):
                    x, y = (grid_x + n * step * 256) >> 8, (grid_y + m * step * 256) >> 8
                    if x + step <= 0 or x >= width or y + step <= 0 or y >= height:
                        plane[m][n] = False
        code_generic(encoder, contexts, plane, gw, 0, at) if not skip else code_skipped(encoder, contexts, plane, gw, at, grid_x, grid_y, step, width, height)
    return data + encoder.flush()


def code_skipped(encoder, contexts, plane, gw, at, grid_x, grid_y, step, width, height):
    """Generic coding with USESKIP (6.2.5.7): cells outside the region aren't coded and read as 0."""
    fixed, at_bits, _ = TEMPLATES[0]
    pixels = fixed + [(x, y, bit) for (x, y), bit in zip(at, at_bits)]
    ctx = contexts.setdefault(("GB", 0), {})
    gh = len(plane)
    for m in range(gh):
        for n in range(gw):
            x, y = (grid_x + n * step * 256) >> 8, (grid_y + m * step * 256) >> 8
            if x + step <= 0 or x >= width or y + step <= 0 or y >= height:
                continue
            cx = 0
            for dx, dy, bit in pixels:
                xx, yy = n + dx, m + dy
                cx |= (1 if 0 <= yy < gh and 0 <= xx < gw and plane[yy][xx] else 0) << bit
            encoder.encode(ctx, cx, 1 if plane[m][n] else 0)


def rows_of(image):
    return [[not image.getpixel((x, y)) for x in range(image.width)] for y in range(image.height)]


def samples(rows, width):
    """The filter's samples of a page whose pixels are `rows` (True black): 1 white, rows padded to bytes."""
    out = bytearray()
    for row in rows:
        bits = [0 if black else 1 for black in row] + [0] * ((-width) % 8)
        out += bytes(int("".join(map(str, bits[i:i + 8])), 2) for i in range(0, len(bits), 8))
    return bytes(out)


def combine(page, region, x0, y0, operator):
    """7.4.8.5 / 6.1: a region placed on the page, OR, AND, XOR, XNOR or REPLACE."""
    for y, row in enumerate(region):
        for x, value in enumerate(row):
            if 0 <= y0 + y < len(page) and 0 <= x0 + x < len(page[0]):
                old = page[y0 + y][x0 + x]
                page[y0 + y][x0 + x] = [old or value, old and value, old != value, old == value, value][operator]


def cases():
    page, noise = rows_of(ccitt.page()), rows_of(ccitt.noise())
    width, height = len(page[0]), len(page)
    found = {}

    def simple(name, rows, **coding):
        w, h = len(rows[0]), len(rows)
        found[name] = (segment(0, 48, page_info(w, h)) + segment(1, 38, generic_segment(rows, w, **coding))
                       + segment(2, 49, b""), None, rows)

    for template in range(4):
        simple(f"page-t{template}", page, template=template)
        simple(f"noise-t{template}", noise, template=template)
    simple("page-t0-at", page, at=[(4, -1), (-4, -1), (3, -2), (-5, -2)])
    simple("page-t1-at", page, template=1, at=[(-2, -2)])
    simple("page-t0-tpgdon", page, tpgdon=True)
    simple("page-t2-tpgdon", page, template=2, tpgdon=True)
    simple("noise-t1-tpgdon", noise, template=1, tpgdon=True)
    simple("page-mmr", page, mmr=True)
    simple("noise-mmr", noise, mmr=True)

    # A striped page of unknown height (7.4.8.2): a region and an end of stripe every 32 rows.
    data = segment(0, 48, page_info(width, 0xFFFFFFFF, stripe=32))
    number = 1
    for top in range(0, height, 32):
        band = page[top:top + 32]
        data += segment(number, 38, generic_segment(band, width, y=top, template=1))
        data += segment(number + 1, 50, struct.pack(">I", top + len(band) - 1))
        number += 2
    found["page-striped"] = (data + segment(number, 49, b""), None, page)

    # Regions on a white-by-default page, combined each way; the last one replaces.
    canvas = [[True] * 120 for _ in range(60)]  # default pixel 1: black
    data = segment(0, 48, page_info(120, 60, default_pixel=1, override=True))
    regions = [(noise, 3, 2, 2), (noise, 40, 10, 0), (noise, 50, 15, 1), (noise, 20, 25, 3), (noise[:12], 70, 40, 4)]
    for number, (rows, x, y, operator) in enumerate(regions, 1):
        data += segment(number, 38, generic_segment(rows, len(rows[0]), x, y, operator, template=number % 4))
        combine(canvas, rows, x, y, operator)
    found["combined"] = (data + segment(len(regions) + 1, 49, b""), None, canvas)

    found.update(symbol_cases())

    # An immediate generic region of unknown length (7.2.7): the end marker, then the row count.
    region = generic_segment(page, width)
    found["page-unknown-length"] = (segment(0, 48, page_info(width, height)) + segment(1, 38, None)
                                    + region + struct.pack(">I", height) + segment(2, 49, b""), None, page)
    return found


GLYPHS = {
    "a": ["01110", "00001", "01111", "10001", "01111"],
    "b": ["10000", "10000", "11110", "10001", "10001", "10001", "11110"],
    "c": ["0111", "1000", "1000", "1000", "0111"],
    "d": ["00001", "00001", "01111", "10001", "10001", "10001", "01111"],
    "e": ["01110", "10001", "11111", "10000", "01110"],
    "h": ["10000", "10000", "11110", "10001", "10001", "10001", "10001"],
    "l": ["1", "1", "1", "1", "1", "1", "1"],
    "o": ["01110", "10001", "10001", "10001", "01110"],
    "p": ["11110", "10001", "10001", "11110", "10000", "10000"],
    "r": ["1011", "1100", "1000", "1000", "1000"],
    "x": ["10001", "01010", "00100", "01010", "10001"],
}


def glyph(name):
    return [[c == "1" for c in row] for row in GLYPHS[name]]


def line(text, ids, x0, baseline, sizes):
    """Instances setting `text` on a baseline: each glyph's top-left, x-height letters 2 rows lower than tall ones."""
    instances, x = [], x0
    for char in text:
        if char == " ":
            x += 4
            continue
        width, height = sizes[ids[char]]
        drop = 2 if char == "p" else 0
        instances.append((ids[char], x, baseline - height + drop))
        x += width + 1
    return instances


def symbol_cases():
    """Symbol dictionaries and text regions, arithmetic and Huffman-coded; refinement regions; halftones."""
    found = {}
    names = sorted(set(GLYPHS) - {"x"})
    glyphs = [glyph(n) for n in names]
    width, height = 120, 40

    # Symbols in /JBIG2Globals, a text region on the page referring to them.
    data, order = symbol_dictionary(glyphs)
    ids = {names[i]: order.index(i) for i in range(len(names))}
    symbols = [glyphs[i] for i in order]
    sizes = [(len(s[0]), len(s)) for s in symbols]
    instances = line("hello abcde", ids, 3, 12, sizes) + line("prop", ids, 10, 30, sizes)
    globals_stream = segment(0, 0, data, page=0)
    stream = (segment(1, 48, page_info(width, height)) + segment(2, 6, text_region(instances, sizes, len(symbols), width, height), referred=[0])
              + segment(3, 49, b""))
    found["text-globals"] = (stream, globals_stream, place(instances, symbols, width, height))

    # A second dictionary of symbols refined from the first's and put together from them (6.5.8.2).
    bold_o = [row[:] for row in symbols[ids["o"]]]
    for row in bold_o:
        row[2] = True
    pair = place([(ids["d"], 0, 0), (ids["o"], 6, 2)], symbols, 11, 7)
    refined, new_ids = refined_dictionary(symbols, [("refine", bold_o, ids["o"]), ("aggregate", pair, [(ids["d"], 0, 0), (ids["o"], 6, 2)])])
    together = symbols + [None, None]
    by_height = sorted(range(2), key=lambda i: (len([bold_o, pair][i]), len([bold_o, pair][i][0])))
    for rank, i in enumerate(by_height):
        together[len(symbols) + rank] = [bold_o, pair][i]
    sizes2 = [(len(s[0]), len(s)) for s in together]
    bold, word = len(symbols) + by_height.index(0), len(symbols) + by_height.index(1)
    instances2 = [(ids["h"], 2, 5), (bold, 8, 7), (word, 20, 5), (ids["e"], 33, 7)]
    stream = (segment(1, 48, page_info(60, 16)) + segment(2, 0, data) + segment(3, 0, refined, referred=[2])
              + segment(4, 6, text_region(instances2, sizes2, len(together), 60, 16), referred=[2, 3]) + segment(5, 49, b""))
    found["text-refined-symbols"] = (stream, None, place(instances2, together, 60, 16))

    # Huffman-coded: symbols with uncompressed height-class bitmaps, a text region by the standard tables.
    hdata, horder = huffman_dictionary(glyphs)
    hids = {names[i]: horder.index(i) for i in range(len(names))}
    hsymbols = [glyphs[i] for i in horder]
    hsizes = [(len(s[0]), len(s)) for s in hsymbols]
    hinstances = line("hello abcde", hids, 3, 12, hsizes) + line("prop", hids, 10, 30, hsizes)
    stream = (segment(1, 48, page_info(width, height))
              + segment(2, 6, huffman_text_region(hinstances, hsizes, len(hsymbols), width, height), referred=[0]) + segment(3, 49, b""))
    found["text-huffman"] = (stream, segment(0, 0, hdata, page=0), place(hinstances, hsymbols, width, height))

    # Refinement: an intermediate region refined (template 0, TPGRON), and part of the page refined in place (template 1).
    noise = rows_of(ccitt.noise())
    changed = [row[:] for row in noise]
    for y in range(5, 30, 3):
        for x in range(10, 50, 7):
            changed[y][x] = not changed[y][x]
    w, h = len(noise[0]), len(noise)
    refinement = region_info(w, h, 4, 3, 0) + bytes([0b10]) + b"\xff\xff\xff\xff"
    encoder = MQEncoder()
    code_refinement(encoder, {}, changed, noise, template=0, tpgron=True)
    stream = (segment(1, 48, page_info(72, 48)) + segment(2, 36, generic_segment(noise, w))
              + segment(3, 42, refinement + encoder.flush(), referred=[2]) + segment(4, 49, b""))
    canvas = [[False] * 72 for _ in range(48)]
    combine(canvas, changed, 4, 3, 0)
    found["refinement"] = (stream, None, canvas)

    refinement = region_info(w, h, 0, 0, 4) + bytes([1])
    encoder = MQEncoder()
    code_refinement(encoder, {}, changed, noise, template=1)
    stream = (segment(1, 48, page_info(w, h, override=True)) + segment(2, 38, generic_segment(noise, w))
              + segment(3, 42, refinement + encoder.flush()) + segment(4, 49, b""))
    found["refinement-page"] = (stream, None, changed)

    # Halftones: four 4 × 4 patterns of rising grey, a grid of grey values; one grid starting outside the region, its
    # cells there skipped.
    patterns = [[[(x + y) % 4 < level for x in range(4)] for y in range(4)] for level in range(4)]
    grid = [[(m + n) % 4 if (m * n) % 5 else 3 - (n % 4) for n in range(12)] for m in range(8)]
    for name, gx, gy, w, h, skip in (("halftone", 0, 0, 48, 32, False), ("halftone-skip", -8 * 256, 3 * 256, 40, 30, True)):
        stream = (segment(1, 48, page_info(w, h)) + segment(2, 16, pattern_dictionary(patterns))
                  + segment(3, 22, halftone_region(grid, gx, gy, 4, w, h, 4, skip), referred=[2]) + segment(4, 49, b""))
        canvas = [[False] * w for _ in range(h)]
        for m in range(8):
            for n in range(12):
                combine(canvas, patterns[grid[m][n]], (gx >> 8) + 4 * n, (gy >> 8) + 4 * m, 0)
        found[name] = (stream, None, canvas)
    return found


# The areas the redaction pairs differ in, left, top, right, bottom in pixels (right and bottom exclusive): the page
# picture's, one off any byte and one at its right and bottom edges; the text page's, its first word and a corner.
PAIR_AREAS = {"generic": [(13, 6, 31, 20), (290, 80, 301, 97)], "text": [(2, 4, 31, 13), (110, 30, 120, 40)]}


def pairs():
    """Pairs of images, each coded its own way, whose pixels differ only in PAIR_AREAS: the page picture as a generic
    region; a text page whose first word has other letters in b, from a symbol dictionary (in /JBIG2Globals) with a
    letter more. Redacted over the areas, each pair must give the same image."""
    page = rows_of(ccitt.page())
    width = len(page[0])
    changed = [row[:] for row in page]
    for left, top, right, bottom in PAIR_AREAS["generic"]:
        for y in range(top, bottom):
            for x in range(left, right):
                changed[y][x] = (x * 7 + y * 3) % 5 == 0
    found = {}
    for name, rows, template in (("generic-a", page, 0), ("generic-b", changed, 2)):
        found[name] = (segment(0, 48, page_info(width, len(rows))) + segment(1, 38, generic_segment(rows, width, template=template))
                       + segment(2, 49, b""), None)

    for name, extra, word in (("text-a", [], "hello"), ("text-b", ["x"], "dallx")):
        names = sorted((set(GLYPHS) - {"x"}) | set(extra))
        glyphs = [glyph(n) for n in names]
        data, order = symbol_dictionary(glyphs)
        ids = {names[i]: order.index(i) for i in range(len(names))}
        symbols = [glyphs[i] for i in order]
        sizes = [(len(s[0]), len(s)) for s in symbols]
        instances = line(word + " abcde", ids, 3, 12, sizes) + line("prop", ids, 10, 30, sizes)
        if name == "text-b":
            instances.append((ids["x"], 112, 33))
        found[name] = (segment(1, 48, page_info(120, 40)) + segment(2, 6, text_region(instances, sizes, len(symbols), 120, 40), referred=[0])
                       + segment(3, 49, b""), segment(0, 0, data, page=0))
    return found


def pdf(stream, globals_stream, width, height):
    """A one-page PDF drawing the image a point a pixel."""
    image_keys = (f"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray "
                  f"/BitsPerComponent 1 /Filter /JBIG2Decode")
    content = f"q {width} 0 0 {height} 0 0 cm /Im0 Do Q".encode()
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Resources << /XObject << /Im0 5 0 R >> >> "
        f"/Contents 4 0 R >>".encode(),
        f"<< /Length {len(content)} >>\nstream\n".encode() + content + b"\nendstream",
        (f"<< {image_keys}{' /DecodeParms << /JBIG2Globals 6 0 R >>' if globals_stream else ''} /Length {len(stream)} >>"
         "\nstream\n").encode() + stream + b"\nendstream",
    ]
    if globals_stream:
        objects.append(f"<< /Length {len(globals_stream)} >>\nstream\n".encode() + globals_stream + b"\nendstream")
    out = bytearray(b"%PDF-1.5\n")
    offsets = []
    for number, body in enumerate(objects, 1):
        offsets.append(len(out))
        out += f"{number} 0 obj\n".encode() + body + b"\nendobj\n"
    xref = len(out)
    out += f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode()
    for offset in offsets:
        out += f"{offset:010d} 00000 n \n".encode()
    out += f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
    return bytes(out)


def statement_pages():
    """Two pages of an account statement at 150 dpi, one bit a pixel, text in Liberation Sans; with the pixel boxes
    (left, top, right, bottom) of the holder's name and account number on the first."""
    from PIL import Image, ImageDraw, ImageFont

    def font(size, bold=False):
        return ImageFont.truetype(str(ccitt.FONTS / f"LiberationSans-{'Bold' if bold else 'Regular'}.ttf"), size)

    text, small = font(28), font(24)
    pages, boxes = [], {}
    rows = [("1 Nov", "Opening balance", "2,040.00"), ("4 Nov", "Card payment, bookshop", "-36.50"),
            ("9 Nov", "Transfer from savings", "500.00"), ("12 Nov", "Rent, November", "-850.00"),
            ("18 Nov", "Card payment, grocer", "-61.18"), ("21 Nov", "Interest", "3.80"),
            ("25 Nov", "Card payment, station", "-12.40"), ("28 Nov", "Electricity", "-78.60"),
            ("2 Dec", "Closing transfer", "-1,815.12"), ("2 Dec", "Account closed", "0.00")]
    for number in range(2):
        image = Image.new("1", (1240, 1754), 1)
        draw = ImageDraw.Draw(image)
        draw.text((150, 150), "Lumen Bank", font=font(48, bold=True), fill=0)
        draw.text((820, 166), f"Statement, page {number + 1} of 2", font=small, fill=0)
        y = 300
        if number == 0:
            for label, value in (("Account holder", "Ada Lovelace"), ("Account", "NL91 ABNA 0417 1643 00"), ("Period", "1 November to 2 December 2026")):
                draw.text((150, y), label, font=text, fill=0)
                draw.text((450, y), value, font=text, fill=0)
                boxes[label] = draw.textbbox((450, y), value, font=text)
                y += 54
            y += 60
        draw.line((150, y, 1090, y), fill=0, width=2)
        y += 20
        for date, what, amount in rows[number * 5:number * 5 + 5]:
            draw.text((150, y), date, font=text, fill=0)
            draw.text((330, y), what, font=text, fill=0)
            right = draw.textbbox((0, 0), amount, font=text)[2]
            draw.text((1090 - right, y), amount, font=text, fill=0)
            y += 52
        pages.append(image)
    return pages, boxes["Account holder"], boxes["Account"]


def components(rows):
    """The page's connected components (8-connected black pixels), each as (x, y, its bitmap): every black pixel in
    exactly one, so placing them all with OR gives the page back."""
    height, width = len(rows), len(rows[0])
    seen = [[False] * width for _ in range(height)]
    found = []
    for y0 in range(height):
        for x0 in range(width):
            if not rows[y0][x0] or seen[y0][x0]:
                continue
            stack, pixels = [(x0, y0)], []
            seen[y0][x0] = True
            while stack:
                x, y = stack.pop()
                pixels.append((x, y))
                for dy in (-1, 0, 1):
                    for dx in (-1, 0, 1):
                        nx, ny = x + dx, y + dy
                        if 0 <= nx < width and 0 <= ny < height and rows[ny][nx] and not seen[ny][nx]:
                            seen[ny][nx] = True
                            stack.append((nx, ny))
            left, top = min(p[0] for p in pixels), min(p[1] for p in pixels)
            right, bottom = max(p[0] for p in pixels), max(p[1] for p in pixels)
            bitmap = [[False] * (right - left + 1) for _ in range(bottom - top + 1)]
            for x, y in pixels:
                bitmap[y - top][x - left] = True
            found.append((left, top, bitmap))
    return found


def statement():
    """The statement as a scanner with JBIG2 symbol coding writes it (lossless): every distinct component a symbol of
    one dictionary in /JBIG2Globals, each page a text region placing them. A two-page PDF."""
    pages, name, account = statement_pages()
    placed = [components(rows_of(page)) for page in pages]
    symbols, index = [], {}
    for page in placed:
        for _, _, bitmap in page:
            key = tuple(tuple(row) for row in bitmap)
            if key not in index:
                index[key] = len(symbols)
                symbols.append(bitmap)
    data, order = symbol_dictionary(symbols)
    ids = [order.index(i) for i in range(len(symbols))]
    sizes = [(len(symbols[i][0]), len(symbols[i])) for i in order]
    globals_stream = segment(0, 0, data, page=0)
    streams = []
    for page, image in zip(placed, pages):
        instances = [(ids[index[tuple(tuple(row) for row in bitmap)]], x, y) for x, y, bitmap in page]
        streams.append(segment(1, 48, page_info(image.width, image.height))
                       + segment(2, 6, text_region(instances, sizes, len(symbols), image.width, image.height), referred=[0])
                       + segment(3, 49, b""))
    return statement_pdf(streams, globals_stream, pages[0].width, pages[0].height), len(symbols), name, account


def statement_pdf(streams, globals_stream, width, height):
    """A PDF of one page per stream, each a JBIG2 image the size of the page at 150 dpi, sharing /JBIG2Globals."""
    w, h = width * 72 / 150, height * 72 / 150
    content = f"q {w:g} 0 0 {h:g} 0 0 cm /Im0 Do Q".encode()
    count = len(streams)
    objects = [b"<< /Type /Catalog /Pages 2 0 R >>",
               f"<< /Type /Pages /Kids [{' '.join(f'{3 + 3 * i} 0 R' for i in range(count))}] /Count {count} >>".encode()]
    for i, stream in enumerate(streams):
        page, contents, image = 3 + 3 * i, 4 + 3 * i, 5 + 3 * i
        objects += [
            f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w:g} {h:g}] /Resources << /XObject << /Im0 {image} 0 R >> >> "
            f"/Contents {contents} 0 R >>".encode(),
            f"<< /Length {len(content)} >>\nstream\n".encode() + content + b"\nendstream",
            (f"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 1 "
             f"/Filter /JBIG2Decode /DecodeParms << /JBIG2Globals {3 + 3 * count} 0 R >> /Length {len(stream)} >>\nstream\n").encode()
            + stream + b"\nendstream",
        ]
    objects.append(f"<< /Length {len(globals_stream)} >>\nstream\n".encode() + globals_stream + b"\nendstream")
    out = bytearray(b"%PDF-1.5\n%\xe2\xe3\xcf\xd3\n")
    offsets = []
    for number, body in enumerate(objects, 1):
        offsets.append(len(out))
        out += f"{number} 0 obj\n".encode() + body + b"\nendobj\n"
    xref = len(out)
    out += f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode()
    for offset in offsets:
        out += f"{offset:010d} 00000 n \n".encode()
    out += f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
    return bytes(out)


def main():
    pdfs = Path(sys.argv[sys.argv.index("--pdfs") + 1]) if "--pdfs" in sys.argv else None
    OUT.mkdir(parents=True, exist_ok=True)
    manifest = []
    for name, (stream, globals_stream, rows) in cases().items():
        width, height = len(rows[0]), len(rows)
        (OUT / f"{name}.jb2").write_bytes(stream)
        if globals_stream:
            (OUT / f"{name}.globals.jb2").write_bytes(globals_stream)
        (OUT / f"{name}.raw").write_bytes(samples(rows, width))
        manifest.append({"Name": name, "Width": width, "Height": height, "Globals": globals_stream is not None})
        if pdfs:
            pdfs.mkdir(parents=True, exist_ok=True)
            (pdfs / f"{name}.pdf").write_bytes(pdf(stream, globals_stream, width, height))
    (OUT / "manifest.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")
    print(f"{len(manifest)} cases in {OUT}")

    PAIRS.mkdir(parents=True, exist_ok=True)
    for name, (stream, globals_stream) in pairs().items():
        (PAIRS / f"{name}.jb2").write_bytes(stream)
        if globals_stream:
            (PAIRS / f"{name}.globals.jb2").write_bytes(globals_stream)

    document, count, name, account = statement()
    SAMPLE.write_bytes(document)
    print(f"{SAMPLE}: {len(document)} bytes, {count} symbols; the holder's name is pixels {name}, the account {account} "
          "(left, top, right, bottom)")


if __name__ == "__main__":
    main()
