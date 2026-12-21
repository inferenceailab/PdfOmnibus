"""Writes the TIFF files PdfOmnibus's decoder is tested on, and what Pillow decodes from each.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_tiff_fixtures.py

Every image is drawn here, so the files carry no third-party license. Pillow (with libtiff) writes the common forms:
gray, palette, RGB, CMYK and alpha, uncompressed and with LZW, Deflate and PackBits, with and without the differences
of predictor 2. The others are put together byte by byte below from TIFF 6.0 (Adobe, 1992): big-endian files, 4-bit
samples, white as zero, colors multiplied by their alpha, CMYK with alpha, rows over several strips, and files a
decoder must refuse.

Pillow is the reference: tests/PdfOmnibus.Tests/Fixtures/tiff/expected.txt has, for each file, its width, height, color
space, the SHA-256 of its 8-bit samples (rows top to bottom; CMYK as it is in the file) and of its alpha, or "-" without
one. Files named error-* are damaged, and those named refused-* hold what the decoder doesn't read.
"""
import hashlib
import struct
import zlib
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "tiff"
WIDTH, HEIGHT = 13, 7  # an odd width, so rows of less than a byte a pixel are padded
PIXELS = [(x, y) for y in range(HEIGHT) for x in range(WIDTH)]
COLORS16 = [(i * 17, 255 - i * 17, (i * 53) % 256) for i in range(16)]

SHORT, LONG, RATIONAL = 3, 4, 5
PREDICTOR = 317


def ink(x, y):
    """Four inks that differ in every pixel, with runs of the same value for PackBits."""
    return (x * 19, y * 36, 255 if x < 6 else 0, (x * y * 3) % 256)


def made_by_pillow():
    images = {}
    images["1bit"] = Image.new("1", (WIDTH, HEIGHT))
    images["1bit"].putdata([(x + y) % 3 == 0 for x, y in PIXELS])
    images["gray"] = Image.new("L", (WIDTH, HEIGHT))
    images["gray"].putdata([(x * 19 + y * 7) % 256 for x, y in PIXELS])
    images["gray-alpha"] = Image.new("LA", (WIDTH, HEIGHT))
    images["gray-alpha"].putdata([((x * 19 + y * 7) % 256, y * 40) for x, y in PIXELS])
    images["palette"] = Image.new("P", (WIDTH, HEIGHT))
    images["palette"].putpalette([value for color in COLORS16 for value in color])
    images["palette"].putdata([(x + 2 * y) % 16 for x, y in PIXELS])
    images["rgb"] = Image.new("RGB", (WIDTH, HEIGHT))
    images["rgb"].putdata([ink(x, y)[:3] for x, y in PIXELS])
    images["rgb-alpha"] = Image.new("RGBA", (WIDTH, HEIGHT))
    images["rgb-alpha"].putdata([(*ink(x, y)[:3], x * 20) for x, y in PIXELS])
    images["cmyk"] = Image.new("CMYK", (WIDTH, HEIGHT))
    images["cmyk"].putdata([ink(x, y) for x, y in PIXELS])
    for name, image in images.items():
        image.save(OUT / f"{name}.tif", dpi=(300, 150))
        for compression in ("lzw", "adobe_deflate", "packbits"):
            image.save(OUT / f"{name}-{compression}.tif", compression=f"tiff_{compression}")
    # As Windows' own encoder writes CMYK: LZW of the differences between neighbors.
    for name in ("gray", "rgb", "rgb-alpha", "cmyk"):
        images[name].save(OUT / f"{name}-lzw-differences.tif", compression="tiff_lzw", tiffinfo={PREDICTOR: 2})
    images["cmyk"].save(OUT / "cmyk-deflate-differences.tif", compression="tiff_adobe_deflate", tiffinfo={PREDICTOR: 2})


def tiff(strips, photometric, samples, bits, order="<", compression=1, rows_per_strip=HEIGHT, fields=None, width=WIDTH, height=HEIGHT, without=()):
    """A TIFF of these strips: the header, the strips, then the directory and the values too long for it."""
    entries = {
        256: (SHORT, [width]), 257: (SHORT, [height]), 258: (SHORT, [bits] * samples), 259: (SHORT, [compression]), 262: (SHORT, [photometric]),
        273: (LONG, []), 277: (SHORT, [samples]), 278: (LONG, [rows_per_strip]), 279: (LONG, [len(strip) for strip in strips]),
    }
    entries.update(fields or {})
    body = b""
    for strip in strips:
        entries[273][1].append(8 + len(body))
        body += strip + b"\0" * (len(strip) % 2)
    for tag in without:
        del entries[tag]
    directory = 8 + len(body)
    far = directory + 2 + 12 * len(entries) + 4
    table, values = b"", b""
    for tag in sorted(entries):
        kind, numbers = entries[tag]
        data = b"".join(struct.pack(order + {SHORT: "H", LONG: "I", RATIONAL: "II"}[kind], *(n if kind == RATIONAL else (n,))) for n in numbers)
        table += struct.pack(order + "HHI", tag, kind, len(numbers))
        if len(data) <= 4:
            table += data.ljust(4, b"\0")
        else:
            table += struct.pack(order + "I", far + len(values))
            values += data + b"\0" * (len(data) % 2)
    start = (b"II" if order == "<" else b"MM") + struct.pack(order + "HI", 42, directory)
    return start + body + struct.pack(order + "H", len(entries)) + table + b"\0\0\0\0" + values


def nibbles(values):
    values = list(values)
    values += [0] * (len(values) % 2)
    return bytes((values[i] << 4) | values[i + 1] for i in range(0, len(values), 2))


def made_here():
    index = lambda x, y: (x * 3 + y) % 16  # noqa: E731
    four = b"".join(nibbles(index(x, y) for x in range(WIDTH)) for y in range(HEIGHT))
    palette = {320: (SHORT, [color[c] * 256 + 99 for c in range(3) for color in COLORS16])}  # 16 bits each, of which the upper 8 count
    gray = bytes((x * 19 + y * 7) % 256 for x, y in PIXELS)
    cmyk = [bytes(value for x in range(WIDTH) for value in ink(x, y)) for y in range(HEIGHT)]
    whole = b"".join(cmyk)
    per_inch = {282: (RATIONAL, [(600, 2)]), 283: (RATIONAL, [(200, 1)]), 296: (SHORT, [2])}
    per_cm = {282: (RATIONAL, [(100, 1)]), 283: (RATIONAL, [(50, 1)]), 296: (SHORT, [3])}
    shape = {282: (RATIONAL, [(2, 1)]), 283: (RATIONAL, [(1, 1)]), 296: (SHORT, [1])}

    # PackBits with the byte 128 in it, which does nothing: PDF's own run-length code would end there.
    runs = b"".join(b"\x80" + bytes([257 - 5, y * 30]) + b"\x80" + bytes([7]) + bytes(range(8)) for y in range(HEIGHT))

    files = {
        "4bit-gray.tif": tiff([four], 1, 1, 4),
        "4bit-white-is-zero.tif": tiff([four], 0, 1, 4),
        "4bit-palette.tif": tiff([four], 3, 1, 4, fields=palette),
        "8bit-white-is-zero.tif": tiff([gray], 0, 1, 8, fields=shape),
        "big-endian-cmyk.tif": tiff([whole], 5, 4, 8, ">", fields=per_inch),
        "big-endian-palette.tif": tiff([four], 3, 1, 4, ">", fields=palette),
        "cmyk-strips.tif": tiff([b"".join(cmyk[y:y + 3]) for y in range(0, HEIGHT, 3)], 5, 4, 8, rows_per_strip=3, fields=per_cm),
        "cmyk-one-strip-without-rows.tif": tiff([whole], 5, 4, 8, without=(278,)),
        "cmyk-old-deflate.tif": tiff([zlib.compress(whole)], 5, 4, 8, compression=32946),
        "gray-packbits-nothing.tif": tiff([runs], 1, 1, 8, compression=32773),
        # Damaged: cut short at several places, strips that aren't there, no pixels, too few samples.
        "error-no-strips.tif": tiff([whole], 5, 4, 8, without=(273,)),
        "error-strip-missing.tif": tiff([cmyk[0]], 5, 4, 8, rows_per_strip=1),
        "error-strip-outside.tif": tiff([whole], 5, 4, 8, fields={279: (LONG, [len(whole) * 100])}),
        "error-strip-short.tif": tiff([whole[:-5]], 5, 4, 8),
        "error-zero-height.tif": tiff([whole], 5, 4, 8, height=0),
        "error-few-samples.tif": tiff([gray * 2], 2, 2, 8),
        "error-few-palette-colors.tif": tiff([four], 3, 1, 4, fields={320: (SHORT, [0] * 47)}),
        "error-no-colors.tif": tiff([gray], 1, 1, 8, without=(262,)),
        "error-directory-outside.tif": b"II" + struct.pack("<HI", 42, 4000) + bytes(40),
        "error-signature.tif": b"II" + struct.pack("<HI", 43, 8) + bytes(40),
        # What isn't read.
        "refused-fax.tif": tiff([b"\0" * 20], 0, 1, 1, compression=4),
        "refused-jpeg.tif": tiff([b"\xff\xd8\xff\xd9"], 2, 3, 8, compression=7),
        "refused-compression.tif": tiff([whole], 5, 4, 8, compression=50000),
        "refused-16bit.tif": tiff([gray * 2], 1, 1, 16),
        "refused-planes.tif": tiff([gray] * 3, 2, 3, 8, fields={284: (SHORT, [2])}),
        "refused-tiles.tif": tiff([bytes(256)], 1, 1, 8, fields={322: (SHORT, [16]), 323: (SHORT, [16]), 324: (LONG, [8]), 325: (LONG, [256])}),
        "refused-lab.tif": tiff([gray * 3], 8, 3, 8),
        "refused-other-inks.tif": tiff([whole], 5, 4, 8, fields={332: (SHORT, [2])}),
        "refused-reversed-bits.tif": tiff([gray], 1, 1, 8, fields={266: (SHORT, [2])}),
        "refused-signed.tif": tiff([gray], 1, 1, 8, fields={339: (SHORT, [2])}),
        "refused-differences.tif": tiff([four], 1, 1, 4, fields={PREDICTOR: (SHORT, [2])}),
    }
    for name, data in files.items():
        (OUT / name).write_bytes(data)

    # With alpha that Pillow doesn't give: CMYK's, and colors multiplied by it, which it rounds in its own way. The test has their values.
    (OUT / "alpha-cmyk.tif").write_bytes(tiff([b"".join(bytes((*ink(x, y), x * 20)) for x, y in PIXELS)], 5, 5, 8, fields={338: (SHORT, [2])}))
    (OUT / "alpha-multiplied.tif").write_bytes(tiff([bytes((100, 50, 0, 100, 10, 20, 30, 255, 0, 0, 0, 0, 1, 2, 3, 3))], 2, 4, 8, fields={338: (SHORT, [1])}, width=4, height=1))
    (OUT / "alpha-not-said.tif").write_bytes(tiff([b"".join(bytes((*ink(x, y), x * 20)) for x, y in PIXELS)], 5, 5, 8, fields={338: (SHORT, [0])}))


def sha(data):
    return hashlib.sha256(data).hexdigest()


def expected():
    lines = []
    for path in sorted(OUT.glob("*.tif")):
        kind = path.name.split("-")[0]
        if kind in ("error", "refused", "alpha"):
            continue
        with Image.open(path) as image:
            image.load()
            alpha = image.getchannel("A").tobytes() if "A" in image.getbands() else None
            color = image.convert({"1": "L", "L": "L", "LA": "L", "P": "RGB", "RGB": "RGB", "RGBA": "RGB", "CMYK": "CMYK"}[image.mode])
            space = {"L": "DeviceGray", "RGB": "DeviceRgb", "CMYK": "DeviceCmyk"}[color.mode]
            lines.append(f"{path.name} {image.width} {image.height} {space} {sha(color.tobytes())} {sha(alpha) if alpha else '-'}")
    (OUT / "expected.txt").write_text("\n".join(lines) + "\n", encoding="ascii", newline="\n")
    print(len(lines), "files with pixels,", len(list(OUT.glob("*.tif"))), "in all")


OUT.mkdir(parents=True, exist_ok=True)
made_by_pillow()
made_here()
expected()
