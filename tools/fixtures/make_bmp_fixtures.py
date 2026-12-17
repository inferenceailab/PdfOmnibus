"""Writes the BMP files PdfOmnibus's decoder is tested on, and what Pillow decodes from each.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_bmp_fixtures.py

Every image is drawn here, so the files carry no third-party license. Pillow writes the common forms (1-bit,
8-bit palette and gray, 24-bit); the others are put together byte by byte below from the format as Microsoft
documents it (BITMAPCOREHEADER, BITMAPINFOHEADER, BITMAPV4HEADER, BITMAPV5HEADER): 4-bit palettes, RLE8 and RLE4
with deltas and absolute runs, 16-bit 5-5-5 and 5-6-5, 32-bit with an alpha mask, top-down rows, OS/2 headers,
and files a decoder must refuse.

Pillow is the reference: tests/PdfOmnibus.Tests/Fixtures/bmp/expected-rgba8.txt has, for each file, its width,
height and the SHA-256 of its pixels as 8-bit RGBA (rows top to bottom), or "error" where Pillow refuses it.
"""
import hashlib
import struct
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "bmp"
WIDTH, HEIGHT = 13, 7  # an odd width, so rows are padded


def file_header(size, offset):
    return b"BM" + struct.pack("<IHHI", size, 0, 0, offset)


def info_header(width, height, bits, compression=0, image_size=0, ppm=(2835, 2835), colors=0, size=40):
    header = struct.pack("<IiiHHIIiiII", size, width, height, 1, bits, compression, image_size, ppm[0], ppm[1], colors, 0)
    return header + b"\0" * (size - 40)


def v5_header(width, height, bits, compression, masks, ppm=(2835, 2835)):
    """BITMAPV5HEADER: the info header, then red, green, blue and alpha masks, color space and the rest."""
    header = struct.pack("<IiiHHIIiiII", 124, width, height, 1, bits, compression, 0, ppm[0], ppm[1], 0, 0)
    header += struct.pack("<IIII", *masks) + b"sRGB" + b"\0" * 36 + b"\0" * 12 + struct.pack("<IIII", 4, 0, 0, 0)
    assert len(header) == 124
    return header


def bmp(header, palette, pixels):
    offset = 14 + len(header) + len(palette)
    return file_header(offset + len(pixels), offset) + header + palette + pixels


def pad(row):
    return row + b"\0" * (-len(row) % 4)


def palette(colors, entry=4):
    return b"".join(bytes((b, g, r) + ((0,) if entry == 4 else ())) for r, g, b in colors)


def rows(width, height, pixel_bytes, top_down=False):
    """Rows of packed pixels, bottom-up as BMP stores them unless top-down."""
    order = range(height) if top_down else range(height - 1, -1, -1)
    return b"".join(pad(pixel_bytes(y)) for y in order)


def nibbles(values):
    values = list(values)
    values += [0] * (len(values) % 2)
    return bytes((values[i] << 4) | values[i + 1] for i in range(0, len(values), 2))


COLORS16 = [(i * 17, 255 - i * 17, (i * 53) % 256) for i in range(16)]


def made_by_pillow():
    one = Image.new("1", (WIDTH, HEIGHT))
    one.putdata([(x + y) % 3 == 0 for y in range(HEIGHT) for x in range(WIDTH)])
    one.save(OUT / "pillow-1bit.bmp")

    gray = Image.new("L", (WIDTH, HEIGHT))
    gray.putdata([(x * 19 + y * 7) % 256 for y in range(HEIGHT) for x in range(WIDTH)])
    gray.save(OUT / "pillow-8bit-gray.bmp")

    indexed = Image.new("P", (WIDTH, HEIGHT))
    indexed.putpalette([value for color in COLORS16 for value in color])
    indexed.putdata([(x + 2 * y) % 16 for y in range(HEIGHT) for x in range(WIDTH)])
    indexed.save(OUT / "pillow-8bit-palette.bmp")

    rgb = Image.new("RGB", (WIDTH, HEIGHT))
    rgb.putdata([(x * 19, y * 36, (x * y * 5) % 256) for y in range(HEIGHT) for x in range(WIDTH)])
    rgb.save(OUT / "pillow-24bit.bmp", dpi=(300, 300))


def made_here():
    files = {}

    # 4-bit palette, and the same with an OS/2 core header (12 bytes, 3-byte palette entries).
    index = lambda x, y: (x * 3 + y) % 16  # noqa: E731
    files["4bit.bmp"] = bmp(info_header(WIDTH, HEIGHT, 4, colors=16), palette(COLORS16), rows(WIDTH, HEIGHT, lambda y: nibbles(index(x, y) for x in range(WIDTH))))
    core = struct.pack("<IHHHH", 12, WIDTH, HEIGHT, 1, 8)
    files["core-8bit.bmp"] = bmp(core, palette(COLORS16 * 16, entry=3), rows(WIDTH, HEIGHT, lambda y: bytes(index(x, y) for x in range(WIDTH))))
    files["core-24bit.bmp"] = bmp(struct.pack("<IHHHH", 12, WIDTH, HEIGHT, 1, 24), b"", rows(WIDTH, HEIGHT, lambda y: b"".join(bytes((x * 9, y * 30, 200)) for x in range(WIDTH))))

    # A 1-bit image whose palette isn't black and white.
    files["1bit-colors.bmp"] = bmp(info_header(WIDTH, HEIGHT, 1, colors=2), palette([(200, 30, 30), (20, 40, 220)]),
                                   rows(WIDTH, HEIGHT, lambda y: bytes(sum((((x + y) % 2) << (7 - b)) for b, x in enumerate(range(i, min(i + 8, WIDTH)))) for i in range(0, WIDTH, 8))))

    # 16-bit: 5-5-5 without masks, 5-6-5 with them.
    def word555(x, y):
        return struct.pack("<H", ((x * 2) << 10) | ((y * 4) << 5) | ((x + y) % 32))

    def word565(x, y):
        return struct.pack("<H", ((x * 2) << 11) | ((y * 9) << 5) | ((x + y) % 32))

    files["16bit-555.bmp"] = bmp(info_header(WIDTH, HEIGHT, 16), b"", rows(WIDTH, HEIGHT, lambda y: b"".join(word555(x, y) for x in range(WIDTH))))
    files["16bit-565-bitfields.bmp"] = bmp(info_header(WIDTH, HEIGHT, 16, compression=3), struct.pack("<III", 0xF800, 0x07E0, 0x001F),
                                           rows(WIDTH, HEIGHT, lambda y: b"".join(word565(x, y) for x in range(WIDTH))))

    # 32-bit: no alpha (BI_RGB), and BGRA with an alpha mask in a V5 header.
    files["32bit-rgb.bmp"] = bmp(info_header(WIDTH, HEIGHT, 32), b"", rows(WIDTH, HEIGHT, lambda y: b"".join(bytes((x * 19, y * 36, 90, 77)) for x in range(WIDTH))))
    files["32bit-v5-alpha.bmp"] = bmp(v5_header(WIDTH, HEIGHT, 32, 3, (0x00FF0000, 0x0000FF00, 0x000000FF, 0xFF000000)), b"",
                                      rows(WIDTH, HEIGHT, lambda y: b"".join(bytes((x * 19, y * 36, 90, (x * 20) % 256)) for x in range(WIDTH))))

    # Top-down rows (a negative height), 24-bit, at 96 dpi.
    files["24bit-top-down.bmp"] = bmp(info_header(WIDTH, -HEIGHT, 24, ppm=(3780, 3780)), b"", rows(WIDTH, HEIGHT, lambda y: b"".join(bytes((x * 19, 250 - y * 36, 0)) for x in range(WIDTH)), top_down=True))

    # RLE8, rows bottom-up: runs, an absolute run (padded to a word), a delta that skips pixels into the next row,
    # end of line, end of bitmap. Pillow wants every row filled before the end.
    rle8 = bytearray()
    rle8 += bytes((5, 1, 8, 2)) + b"\0\0"  # row 0: 5 x 1, 8 x 2
    rle8 += bytes((0, 3, 3, 4, 5)) + b"\0" + bytes((10, 6)) + b"\0\0"  # row 1: absolute 3 4 5, then 10 x 6
    rle8 += bytes((2, 8)) + bytes((0, 2, 4, 1)) + bytes((7, 7)) + b"\0\0"  # row 2: 2 x 8, skip to row 3 x 6, 7 x 7
    rle8 += bytes((13, 9)) + b"\0\0" + bytes((13, 3)) + b"\0\0" + bytes((13, 10)) + b"\0\1"  # rows 4 to 6
    files["rle8.bmp"] = bmp(info_header(WIDTH, HEIGHT, 8, compression=1, image_size=len(rle8), colors=16), palette(COLORS16), bytes(rle8))

    # RLE4: runs alternate the two indexes of their byte; absolute runs are nibbles, padded to a word.
    rle4 = bytearray()
    rle4 += bytes((6, 0x12, 7, 0x33)) + b"\0\0"
    rle4 += bytes((0, 5, 0x45, 0x67, 0x80, 0)) + bytes((8, 0xAB)) + b"\0\0"
    rle4 += (bytes((13, 0xCD)) + b"\0\0") * 4 + bytes((13, 0xEF)) + b"\0\1"
    files["rle4.bmp"] = bmp(info_header(WIDTH, HEIGHT, 4, compression=2, image_size=len(rle4), colors=16), palette(COLORS16), bytes(rle4))

    # Files to refuse: a JPEG inside, a bad signature, pixels cut short, a zero width.
    files["error-jpeg-inside.bmp"] = bmp(info_header(WIDTH, HEIGHT, 24, compression=4), b"", b"\xff\xd8\xff\xd9")
    files["error-signature.bmp"] = b"XX" + files["core-24bit.bmp"][2:]
    files["error-truncated.bmp"] = files["4bit.bmp"][:-20]
    files["error-zero-width.bmp"] = bmp(info_header(0, HEIGHT, 24), b"", b"")

    for name, data in files.items():
        (OUT / name).write_bytes(data)


def expected():
    lines = []
    for path in sorted(OUT.glob("*.bmp")):
        try:
            with Image.open(path) as image:
                image.load()
                rgba = image.convert("RGBA")
                lines.append(f"{path.name} {rgba.width} {rgba.height} {hashlib.sha256(rgba.tobytes()).hexdigest()}")
        except Exception as error:  # noqa: BLE001 - any failure means "must be refused"
            lines.append(f"{path.name} error {type(error).__name__}")
    (OUT / "expected-rgba8.txt").write_text("\n".join(lines) + "\n", encoding="ascii", newline="\n")
    print("\n".join(lines))


OUT.mkdir(parents=True, exist_ok=True)
made_by_pillow()
made_here()
expected()
