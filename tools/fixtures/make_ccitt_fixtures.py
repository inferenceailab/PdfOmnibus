"""Generates CCITT fax test data and the samples it decodes to.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_ccitt_fixtures.py

Writes to tests/PdfOmnibus.Tests/Fixtures/ccitt, for each picture <name>.raw, its samples as the CCITTFaxDecode filter
gives them with BlackIs1 false (1 is white, rows padded to whole bytes, most significant bit first), and for each way
of coding it <name>-<variant>.bin, the coded data alone, with manifest.json listing each file's /DecodeParms.

Two coders make the data, so a mistake in one doesn't hide in the other:
- libtiff, through Pillow: Group 4 (T.6), Group 3 one-dimensional with EOLs, and Modified Huffman (one-dimensional,
  no EOLs, each row starting on a byte), as TIFF files hold them.
- the coder below, written from ITU-T T.4 and T.6, for what TIFF can't hold: two-dimensional rows mixed with
  one-dimensional ones (K > 0), rows starting on a byte in Group 4, EOLs with fill bits, end-of-block codes, no EOLs
  with K > 0. Whatever of its output TIFF can hold is decoded again by libtiff here, which must give the picture back.

The pictures are drawn here, so they carry no third-party license: a scanned-looking page (bars of "writing",
slanted lines, rings, specks), noise (every mode of two-dimensional coding), rows holding every run length's code
in both colors, and rows wider than two of the longest make-up code. The output is the same on every run.

And writes samples/Redaction/assets/delivery-note.pdf, the scan the Redaction sample redacts part of: a delivery note
signed by the letter's (made-up) recipient, at 150 dpi in one bit a pixel, its text in Liberation Sans (SIL OFL 1.1,
samples/Document/assets/liberation), coded by libtiff as Group 4 as a scanner would, in a one-page PDF. It prints the
pixels of the recipient's name and signature, which the sample's marks cover.
"""
import io
import json
import math
import random
import struct
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont, ImageOps

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "ccitt"
SAMPLE = ROOT / "samples" / "Redaction" / "assets" / "delivery-note.pdf"
FONTS = ROOT / "samples" / "Document" / "assets" / "liberation"

# ITU-T T.4, Table 2: terminating codes, run lengths 0 to 63.
WHITE_TERMINATING = [
    "00110101", "000111", "0111", "1000", "1011", "1100", "1110", "1111",
    "10011", "10100", "00111", "01000", "001000", "000011", "110100", "110101",
    "101010", "101011", "0100111", "0001100", "0001000", "0010111", "0000011", "0000100",
    "0101000", "0101011", "0010011", "0100100", "0011000", "00000010", "00000011", "00011010",
    "00011011", "00010010", "00010011", "00010100", "00010101", "00010110", "00010111", "00101000",
    "00101001", "00101010", "00101011", "00101100", "00101101", "00000100", "00000101", "00001010",
    "00001011", "01010010", "01010011", "01010100", "01010101", "00100100", "00100101", "01011000",
    "01011001", "01011010", "01011011", "01001010", "01001011", "00110010", "00110011", "00110100",
]
BLACK_TERMINATING = [
    "0000110111", "010", "11", "10", "011", "0011", "0010", "00011",
    "000101", "000100", "0000100", "0000101", "0000111", "00000100", "00000111", "000011000",
    "0000010111", "0000011000", "0000001000", "00001100111", "00001101000", "00001101100", "00000110111", "00000101000",
    "00000010111", "00000011000", "000011001010", "000011001011", "000011001100", "000011001101", "000001101000", "000001101001",
    "000001101010", "000001101011", "000011010010", "000011010011", "000011010100", "000011010101", "000011010110", "000011010111",
    "000001101100", "000001101101", "000011011010", "000011011011", "000001010100", "000001010101", "000001010110", "000001010111",
    "000001100100", "000001100101", "000001010010", "000001010011", "000000100100", "000000110111", "000000111000", "000000100111",
    "000000101000", "000001011000", "000001011001", "000000101011", "000000101100", "000001011010", "000001100110", "000001100111",
]
# T.4, Table 3: make-up codes, 64 to 1728 by 64; then the extended ones both colors share, 1792 to 2560.
WHITE_MAKEUP = [
    "11011", "10010", "010111", "0110111", "00110110", "00110111", "01100100", "01100101", "01101000",
    "01100111", "011001100", "011001101", "011010010", "011010011", "011010100", "011010101", "011010110",
    "011010111", "011011000", "011011001", "011011010", "011011011", "010011000", "010011001", "010011010",
    "011000", "010011011",
]
BLACK_MAKEUP = [
    "0000001111", "000011001000", "000011001001", "000001011011", "000000110011", "000000110100", "000000110101",
    "0000001101100", "0000001101101", "0000001001010", "0000001001011", "0000001001100", "0000001001101",
    "0000001110010", "0000001110011", "0000001110100", "0000001110101", "0000001110110", "0000001110111",
    "0000001010010", "0000001010011", "0000001010100", "0000001010101", "0000001011010", "0000001011011",
    "0000001100100", "0000001100101",
]
EXTENDED_MAKEUP = [
    "00000001000", "00000001100", "00000001101", "000000010010", "000000010011", "000000010100", "000000010101",
    "000000010110", "000000010111", "000000011100", "000000011101", "000000011110", "000000011111",
]
EOL = "000000000001"
# T.4, Table 4: two-dimensional modes; vertical by a1 - b1.
PASS, HORIZONTAL = "0001", "001"
VERTICAL = {0: "1", 1: "011", 2: "000011", 3: "0000011", -1: "010", -2: "000010", -3: "0000010"}


def run(length, white):
    """A run's codes (T.4, 4.1.1): 2560s while more than 2560 + 63 is left, a make-up code, a terminating code."""
    bits = []
    while length > 2560 + 63:
        bits.append(EXTENDED_MAKEUP[-1])
        length -= 2560
    if length >= 64:
        makeup = length // 64
        bits.append((WHITE_MAKEUP if white else BLACK_MAKEUP)[makeup - 1] if makeup <= 27 else EXTENDED_MAKEUP[makeup - 28])
    bits.append((WHITE_TERMINATING if white else BLACK_TERMINATING)[length % 64])
    return "".join(bits)


def changes(row):
    """Where a row's color changes, the first pixel against white before it: even indexes turn black."""
    return [i for i, black in enumerate(row) if black != (row[i - 1] if i else False)]


def one_dimensional(cur, width):
    edges = [0] + cur + [width]
    return "".join(run(edges[i + 1] - edges[i], i % 2 == 0) for i in range(len(edges) - 1))


def two_dimensional(cur, ref, width):
    """T.4, 4.2.1.3: pass, vertical or horizontal mode, a0 starting before the row."""
    bits = []
    a0, white = -1, True

    def after(line, position):
        return next((c for c in line if c > position), width)

    while a0 < width:
        a1 = after(cur, a0)
        index = next((i for i, c in enumerate(ref) if c > a0 and (i % 2 == 0) == white), len(ref))
        b1 = ref[index] if index < len(ref) else width
        b2 = ref[index + 1] if index + 1 < len(ref) else width
        if b2 < a1:
            bits.append(PASS)
            a0 = b2
        elif abs(a1 - b1) <= 3:
            bits.append(VERTICAL[a1 - b1])
            a0, white = a1, not white
        else:
            a2 = after(cur, a1)
            bits.append(HORIZONTAL + run(a1 - max(a0, 0), white) + run(a2 - a1, not white))
            a0 = a2
    return "".join(bits)


def encode(rows, width, k, eol=False, align=False, eob=False, tag_on_byte=False):
    """Coded data: K as /DecodeParms has it, EOLs before rows, rows starting on a byte (fill bits before the EOL so
    it ends on one, as TIFF's T4Options bit 2 has it; or, with tag_on_byte, so the tag bit after it does, as
    Ghostscript writes K > 0), the end-of-block code (EOFB for K < 0, RTC otherwise)."""
    tag = 1 if tag_on_byte and k > 0 else 0
    out, ref = [], []
    length = 0

    def put(bits):
        nonlocal length
        out.append(bits)
        length += len(bits)

    for number, row in enumerate(rows):
        cur = changes(row)
        if eol:
            if align:
                put("0" * ((-(length + 12 + tag)) % 8))
            put(EOL)
        elif align:
            put("0" * ((-length) % 8))
        one_d = k == 0 or (k > 0 and number % k == 0)
        if k > 0:
            put("1" if one_d else "0")
        put(one_dimensional(cur, width) if one_d else two_dimensional(cur, ref, width))
        ref = cur
    if eob:
        # Aligned as rows are: fill before each EOL of RTC when EOLs end on a byte, else the code starting on one.
        for number in range(2 if k < 0 else 6):
            if align and eol and k >= 0:
                put("0" * ((-(length + 12 + tag)) % 8))
            elif align and number == 0:
                put("0" * ((-length) % 8))
            put(EOL + ("1" if k > 0 else ""))
    put("0" * ((-length) % 8))
    bits = "".join(out)
    return bytes(int(bits[i:i + 8], 2) for i in range(0, len(bits), 8))


def tiff(data, width, height, compression, t4options=0):
    """A one-strip TIFF around coded data, white 0 (PhotometricInterpretation 0), for libtiff to decode."""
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


def libtiff_decodes(data, image, compression, t4options=0):
    decoded = Image.open(io.BytesIO(tiff(data, image.width, image.height, compression, t4options)))
    decoded.load()
    return decoded.convert("1").tobytes() == image.tobytes()


def libtiff_codes(image, compression):
    """The strip libtiff codes a picture to; the picture inverted, since it codes 1 bits black and Pillow's are white."""
    buffer = io.BytesIO()
    ImageOps.invert(image.convert("L")).convert("1").save(buffer, "TIFF", compression=compression, strip_size=1 << 30)
    buffer.seek(0)
    saved = Image.open(buffer)
    (offset,), (count,) = saved.tag_v2[273], saved.tag_v2[279]
    return buffer.getvalue()[offset:offset + count]


def page():
    """A scanned-looking page, 301 pixels wide (not whole bytes): bars of writing, slanted lines, rings, specks."""
    image = Image.new("1", (301, 97), 1)
    draw = ImageDraw.Draw(image)
    rng = random.Random(27)
    for line in range(6):
        x, y = 12, 8 + line * 13
        while x < 280:
            word = rng.randint(6, 34)
            draw.rectangle((x, y + rng.randint(0, 2), x + word, y + 6 + rng.randint(0, 2)), fill=0)
            x += word + rng.randint(4, 9)
    draw.line((10, 90, 290, 84), fill=0, width=2)
    draw.line((200, 5, 230, 95), fill=0, width=1)
    draw.ellipse((240, 30, 290, 80), outline=0, width=3)
    draw.ellipse((250, 40, 280, 70), fill=0)
    for _ in range(60):
        x, y = rng.randrange(301), rng.randrange(97)
        image.putpixel((x, y), 0)
    return image


def noise():
    rng = random.Random(4)
    image = Image.new("1", (64, 40), 1)
    for y in range(40):
        for x in range(64):
            if rng.random() < 0.3 + 0.4 * (y % 3 == 0):
                image.putpixel((x, y), 0)
    return image


def runs():
    """Every terminating and make-up code of both colors: a row a white run of each length, then black to the end;
    a row with a black run of each length after one white pixel."""
    width = 2700
    lengths = list(range(64)) + [64 * m + (m * 13) % 64 for m in range(1, 41)] + [2600, width - 1]
    image = Image.new("1", (width, 2 * len(lengths)), 1)
    draw = ImageDraw.Draw(image)
    for row, length in enumerate(lengths):
        if length < width:
            draw.line((length, row, width - 1, row), fill=0)
        y = len(lengths) + row
        if length:
            draw.line((1, y, min(length, width - 1), y), fill=0)
    return image


def wide():
    """Runs longer than two 2560 make-up codes, in both colors."""
    image = Image.new("1", (5400, 4), 1)
    draw = ImageDraw.Draw(image)
    draw.line((0, 1, 5399, 1), fill=0)
    draw.line((7, 2, 5300, 2), fill=0)
    draw.line((5200, 3, 5399, 3), fill=0)
    return image


def delivery_note():
    """A4 at 150 dpi: a delivery note, its recipient's name and signature; with the boxes of those two, in pixels."""
    image = Image.new("1", (1240, 1754), 1)
    draw = ImageDraw.Draw(image)

    def font(size, bold=False):
        return ImageFont.truetype(str(FONTS / f"LiberationSans-{'Bold' if bold else 'Regular'}.ttf"), size)

    text = font(30)
    draw.text((150, 160), "Delivery note", font=font(52, bold=True), fill=0)
    draw.text((780, 172), "Lumen Paper Co.", font=font(34), fill=0)
    name = None
    lines = [("Order", "2026-1187"), ("Delivered on", "2 December 2026"), ("Recipient", "Ada Lovelace"),
             ("Address", "12 Analytical Lane, London")]
    for row, (label, value) in enumerate(lines):
        y = 320 + row * 56
        draw.text((150, y), label, font=text, fill=0)
        draw.text((420, y), value, font=text, fill=0)
        if label == "Recipient":
            name = draw.textbbox((420, y), value, font=text)
    draw.rectangle((150, 600, 1090, 860), outline=0, width=3)
    draw.line((150, 660, 1090, 660), fill=0, width=2)
    for column, heading in ((170, "Item"), (840, "Quantity")):
        draw.text((column, 615), heading, font=font(28), fill=0)
    for row, (item, quantity) in enumerate([("Paper, A4, 80 g/m2, ream of 500", "4"), ("Envelopes, C5, box of 100", "1")]):
        draw.text((170, 690 + row * 60), item, font=text, fill=0)
        draw.text((840, 690 + row * 60), quantity, font=text, fill=0)
    draw.text((150, 980), "Received in good order", font=text, fill=0)

    # The signature: a pen stroke of a few loops above the line.
    points = []
    for step in range(400):
        t = step / 399
        points.append((170 + 360 * t + 22 * math.sin(t * 31), 1100 - 40 * math.sin(t * 9) - 20 * math.cos(t * 23) + 30 * t))
    draw.line(points, fill=0, width=4, joint="curve")
    signature = (min(x for x, _ in points) - 3, min(y for _, y in points) - 3,
                 max(x for x, _ in points) + 4, max(y for _, y in points) + 4)
    draw.line((150, 1170, 620, 1170), fill=0, width=2)
    draw.text((150, 1182), "Signature", font=font(24), fill=0)

    rng = random.Random(150)
    for _ in range(900):  # specks of dust the scanner saw
        x, y = rng.randrange(1240), rng.randrange(1754)
        draw.rectangle((x, y, x + rng.randrange(2), y + rng.randrange(2)), fill=0)
    return image, name, tuple(round(v) for v in signature)


def scan_pdf(data, width, height):
    """A one-page PDF holding a Group 4 image the size of the page, at 150 dpi, as a scanner writes it."""
    w, h = width * 72 / 150, height * 72 / 150
    content = f"q {w:g} 0 0 {h:g} 0 0 cm /Im0 Do Q".encode()
    image = (f"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray "
             f"/BitsPerComponent 1 /Filter /CCITTFaxDecode /DecodeParms << /K -1 /Columns {width} /Rows {height} >> "
             f"/Length {len(data)} >>\nstream\n").encode() + data + b"\nendstream"
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w:g} {h:g}] /Resources << /XObject << /Im0 5 0 R >> >> "
        f"/Contents 4 0 R >>".encode(),
        f"<< /Length {len(content)} >>\nstream\n".encode() + content + b"\nendstream",
        image,
    ]
    out = bytearray(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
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
    OUT.mkdir(parents=True, exist_ok=True)
    manifest = []

    def add(name, image, variant, data, k, eol=False, align=False, eob=False, rows=True):
        file = f"{name}-{variant}.bin"
        (OUT / file).write_bytes(data)
        manifest.append({"File": file, "Picture": name, "Width": image.width, "Height": image.height, "K": k,
                         "EndOfLine": eol, "EncodedByteAlign": align, "EndOfBlock": eob,
                         "Rows": image.height if rows else 0})

    pictures = {"page": page(), "noise": noise(), "runs": runs(), "wide": wide()}
    for name, image in pictures.items():
        (OUT / f"{name}.raw").write_bytes(image.tobytes())
        rows = [[not image.getpixel((x, y)) for x in range(image.width)] for y in range(image.height)]

        # libtiff's own coding.
        add(name, image, "libtiff-g4", libtiff_codes(image, "group4"), -1, eob=True)
        add(name, image, "libtiff-mh", libtiff_codes(image, "tiff_ccitt"), 0, align=True)
        if name != "runs":
            add(name, image, "libtiff-g3", libtiff_codes(image, "group3"), 0, eol=True)

        # Ours, checked by libtiff where TIFF can hold it.
        checked = [("g3-2d-k4", 4, True, False, True, 3, 1), ("g3-2d-k2-fill", 2, True, True, True, 3, 5),
                   ("g3-1d-fill", 0, True, True, True, 3, 4), ("g4", -1, False, False, False, 4, 0)]
        for variant, k, eol, align, eob, compression, options in checked:
            data = encode(rows, image.width, k, eol, align, eob)
            assert libtiff_decodes(data, image, compression, options), f"libtiff decodes {name}-{variant} differently"
            add(name, image, variant, data, k, eol, align, eob)
        if name in ("page", "noise"):
            add(name, image, "g4-aligned", encode(rows, image.width, -1, align=True, eob=True), -1, align=True, eob=True)
            add(name, image, "g4-eol", encode(rows, image.width, -1, eol=True, eob=True), -1, eol=True, eob=True)
            add(name, image, "g3-2d-k3-no-eol", encode(rows, image.width, 3), 3)
            add(name, image, "g3-2d-k8-aligned", encode(rows, image.width, 8, align=True), 8, align=True)
            add(name, image, "g4-no-rows", encode(rows, image.width, -1, eob=True), -1, eob=True, rows=False)
            add(name, image, "g3-2d-k2-tag-on-byte", encode(rows, image.width, 2, True, True, True, tag_on_byte=True), 2, True, True, True)

    (OUT / "manifest.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8", newline="\n")
    print(f"{len(manifest)} coded files in {OUT}")

    note, name, signature = delivery_note()
    data = libtiff_codes(note, "group4")
    SAMPLE.write_bytes(scan_pdf(data, note.width, note.height))
    print(f"{SAMPLE}: {len(data)} bytes of Group 4; the name is pixels {name}, the signature {signature} (left, top, right, bottom)")


if __name__ == "__main__":
    main()
