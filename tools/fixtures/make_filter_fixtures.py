"""Writes tests/PdfOmnibus.Tests/Fixtures/filters/filters.json: data encoded with every filter PdfOmnibus decodes.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt pypdf==7.2.0
    python tools/fixtures/make_filter_fixtures.py

Each case is encoded here (zlib, base64's ASCII85, and small encoders for ASCIIHex, RunLength, LZW and the
PNG and TIFF predictors), then decoded with pypdf, an independent implementation, which must give the
original bytes back before the case is written. The C# tests then check PdfOmnibus's decoders against them.

Two cases pypdf can't check are confirmed another way:
- LZW with EarlyChange 0: pypdf only knows EarlyChange 1, so lzw_decode below, written from the spec (7.4.4.2)
  apart from PdfOmnibus's decoder, confirms it.
- PNG predictors on 1-bit data: pypdf takes 0 bytes per pixel there, where PNG rounds up to 1. PDF's PNG
  predictors are PNG's row filters, so the rows are wrapped in a real PNG file and Pillow must decode them.
- The TIFF predictor on 1-, 4- and 16-bit samples: pypdf adds bytes, which is right for 8-bit samples only,
  and libtiff refuses the predictor below 8 bits. tiff_undo below, written from the spec (7.4.4.4), confirms them.
"""
import base64
import json
import random
import io
import struct
import zlib
from pathlib import Path

from PIL import Image

from pypdf.filters import ASCII85Decode, ASCIIHexDecode, FlateDecode, LZWDecode, RunLengthDecode
from pypdf.generic import ArrayObject, DictionaryObject, NameObject, NumberObject

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "filters" / "filters.json"
rng = random.Random(48)
TEXT = (b"A PDF file is a header, a body of numbered objects, a cross-reference table and a trailer. " * 120)
RANDOM = bytes(rng.randrange(256) for _ in range(300))
ALL_BYTES = bytes(range(256))


def ascii_hex(data):
    hexed = data.hex().upper()
    return (" ".join(hexed[i:i + 2] for i in range(0, len(hexed), 2)) + ">").encode()


def ascii85(data):
    return base64.a85encode(data, wrapcol=40) + b"~>"


def run_length(data):
    out, i = bytearray(), 0
    while i < len(data):
        run = 1
        while i + run < len(data) and run < 128 and data[i + run] == data[i]:
            run += 1
        if run >= 2:
            out += bytes([257 - run, data[i]])
            i += run
            continue
        start = i
        while i < len(data) and i - start < 128 and not (i + 1 < len(data) and data[i + 1] == data[i]):
            i += 1
        out += bytes([i - start - 1]) + data[start:i]
    return bytes(out + b"\x80")


def lzw(data, early_change=1):
    """LZW with codes of 9 to 12 bits. The width follows the decoder's table size, which is one entry behind."""
    bits, count = [], [0]

    def write(code, width):
        bits.append((code, width))

    table, next_code = {bytes([i]): i for i in range(256)}, 258
    decoder_size, width, first = 258, 9, True

    def emit(code):
        nonlocal decoder_size, width, first
        write(code, width)
        if not first and decoder_size < 4096:
            decoder_size += 1
        first = False
        while decoder_size + early_change >= 1 << width and width < 12:
            width += 1

    write(256, 9)
    prefix = b""
    for byte in data:
        candidate = prefix + bytes([byte])
        if candidate in table:
            prefix = candidate
            continue
        emit(table[prefix])
        table[candidate] = next_code
        next_code += 1
        prefix = bytes([byte])
        if next_code == 4094:  # clear before the table fills, as encoders do
            emit(table[prefix])
            write(256, width)
            table, next_code = {bytes([i]): i for i in range(256)}, 258
            decoder_size, width, first, prefix = 258, 9, True, b""
    if prefix:
        emit(table[prefix])
    write(257, width)

    value, length, out = 0, 0, bytearray()
    for code, w in bits:
        value, length = (value << w) | code, length + w
        while length >= 8:
            out.append((value >> (length - 8)) & 0xFF)
            length -= 8
    if length:
        out.append((value << (8 - length)) & 0xFF)
    return bytes(out)


def lzw_decode(data, early_change):
    """The spec's LZW decoding, for the case pypdf can't check."""
    value, length, position, width, out = 0, 0, 0, 9, bytearray()
    table, previous = [bytes([i]) for i in range(256)] + [b"", b""], None
    while True:
        while length < width and position < len(data):
            value, length, position = (value << 8) | data[position], length + 8, position + 1
        if length < width:
            break
        code = (value >> (length - width)) & ((1 << width) - 1)
        length -= width
        if code == 256:
            table, previous, width = table[:258], None, 9
            continue
        if code == 257:
            break
        entry = table[code] if code < len(table) else previous + previous[:1]
        out += entry
        if previous is not None and len(table) < 4096:
            table.append(previous + entry[:1])
            if len(table) + early_change >= 1 << width and width < 12:
                width += 1
        previous = entry
    return bytes(out)


def png_predict(data, row_length, bytes_per_pixel, predictor):
    """PNG row filters; predictor 15 cycles through all five types to test each."""
    out, prior = bytearray(), bytes(row_length)
    for index, start in enumerate(range(0, len(data), row_length)):
        row = data[start:start + row_length]
        kind = index % 5 if predictor == 15 else predictor - 10
        filtered = bytearray()
        for i, value in enumerate(row):
            left = row[i - bytes_per_pixel] if i >= bytes_per_pixel else 0
            above = prior[i]
            upper_left = prior[i - bytes_per_pixel] if i >= bytes_per_pixel else 0
            guess = [0, left, above, (left + above) // 2, paeth(left, above, upper_left)][kind]
            filtered.append((value - guess) & 0xFF)
        out += bytes([kind]) + filtered
        prior = row
    return bytes(out)


def paeth(left, above, upper_left):
    p = left + above - upper_left
    pa, pb, pc = abs(p - left), abs(p - above), abs(p - upper_left)
    return left if pa <= pb and pa <= pc else above if pb <= pc else upper_left


def tiff_predict(data, colors, bits, columns):
    row_length = (colors * bits * columns + 7) // 8
    out = bytearray()
    for start in range(0, len(data), row_length):
        row = data[start:start + row_length]
        samples = [read(row, s, bits) for s in range(colors * columns)]
        new = bytearray(row)
        for s in range(colors * columns):
            write_sample(new, s, bits, (samples[s] - (samples[s - colors] if s >= colors else 0)) & ((1 << bits) - 1))
        out += new
    return bytes(out)


def tiff_undo(data, colors, bits, columns):
    """The spec's TIFF predictor 2: each sample plus the same sample of the pixel before it, in its own width."""
    row_length = (colors * bits * columns + 7) // 8
    out = bytearray(data)
    for start in range(0, len(out), row_length):
        row = memoryview(out)[start:start + row_length]
        values = [read(row, s, bits) for s in range(colors * columns)]
        for s in range(colors, colors * columns):
            values[s] = (values[s] + values[s - colors]) & ((1 << bits) - 1)
            write_sample(row, s, bits, values[s])
    return bytes(out)


def read(row, sample, bits):
    if bits == 16:
        return (row[sample * 2] << 8) | row[sample * 2 + 1]
    bit = sample * bits
    return (row[bit // 8] >> (8 - bits - bit % 8)) & ((1 << bits) - 1)


def write_sample(row, sample, bits, value):
    if bits == 16:
        row[sample * 2], row[sample * 2 + 1] = value >> 8, value & 0xFF
        return
    bit, shift = sample * bits, 8 - bits - (sample * bits) % 8
    mask = ((1 << bits) - 1) << shift
    row[bit // 8] = (row[bit // 8] & ~mask) | ((value << shift) & mask)


def image(width, height, channels, bits=8):
    """A smooth gradient with a little noise: what predictors are made for."""
    if bits >= 8:
        size = bits // 8
        values = []
        for y in range(height):
            for x in range(width):
                for c in range(channels):
                    v = ((x * 7 + y * 5 + c * 40) * (257 if bits == 16 else 1) + rng.randrange(4)) % (1 << bits)
                    values.append(v.to_bytes(size, "big"))
        return b"".join(values)
    row_length = (width * channels * bits + 7) // 8
    data = bytearray(rng.randrange(256) if (i // row_length) % 3 == 0 else (i * 37) % 256 for i in range(row_length * height))
    unused = row_length * 8 - width * channels * bits  # padding bits at the end of each row: always 0, as image decoders give them
    for end in range(row_length - 1, len(data), row_length):
        data[end] &= (0xFF << unused) & 0xFF
    return bytes(data)


def pypdf_parms(parms):
    return DictionaryObject({NameObject(f"/{k}"): NumberObject(v) for k, v in parms.items()}) if parms else None


cases = []


def png_file(filtered_rows, width, height, bits):
    """A grayscale PNG whose image data are the filtered rows, compressed."""
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))
    header = struct.pack(">IIBBBBB", width, height, bits, 0, 0, 0, 0)
    signature = bytes([0x89]) + b"PNG" + bytes([13, 10, 26, 10])
    return signature + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(filtered_rows)) + chunk(b"IEND", b"")


def add_png_checked(name, parms, filtered, decoded, width, height, bits):
    with Image.open(io.BytesIO(png_file(filtered, width, height, bits))) as picture:
        assert picture.tobytes() == decoded, f"Pillow disagrees on {name}"
    cases.append({"name": name, "filters": ["FlateDecode"], "parms": [parms], "confirmedBy": "Pillow",
                  "encoded": base64.b64encode(zlib.compress(filtered)).decode(), "decoded": base64.b64encode(decoded).decode()})


def add(name, filters, parms, encoded, decoded):
    # pypdf must agree, filter by filter, before the case is kept.
    if any(parm and parm.get("EarlyChange") == 0 for parm in parms):
        assert lzw_decode(encoded, 0) == decoded, f"the reference decoder disagrees on {name}"
        cases.append({"name": name, "filters": filters, "parms": parms, "confirmedBy": "lzw_decode",
                      "encoded": base64.b64encode(encoded).decode(), "decoded": base64.b64encode(decoded).decode()})
        return
    data = encoded
    for filter_name, parm in zip(filters, parms):
        decoder = {"ASCIIHexDecode": ASCIIHexDecode, "ASCII85Decode": ASCII85Decode, "FlateDecode": FlateDecode,
                   "LZWDecode": LZWDecode, "RunLengthDecode": RunLengthDecode}[filter_name]
        if filter_name == "LZWDecode" and parm and "Predictor" in parm:
            # pypdf's LZW decoder ignores predictors; its Flate decoder applies them, so hand the LZW output over.
            data = FlateDecode.decode(zlib.compress(LZWDecode.decode(data)), pypdf_parms(parm))
        elif filter_name in ("FlateDecode", "LZWDecode"):
            data = decoder.decode(data, pypdf_parms(parm))
        else:
            data = decoder.decode(data)
    assert data == decoded, f"pypdf disagrees on {name}"
    cases.append({"name": name, "filters": filters, "parms": parms, "confirmedBy": "pypdf",
                  "encoded": base64.b64encode(encoded).decode(), "decoded": base64.b64encode(decoded).decode()})


for label, data in [("text", b"Hello, PDF!"), ("all bytes", ALL_BYTES), ("random", RANDOM)]:
    add(f"ASCIIHex {label}", ["ASCIIHexDecode"], [None], ascii_hex(data), data)
for label, data in [("empty", b""), ("hello", b"hello"), ("zeros as z", b"\0\0\0\0hi\0\0\0\0"), ("all bytes", ALL_BYTES), ("random", RANDOM)]:
    add(f"ASCII85 {label}", ["ASCII85Decode"], [None], ascii85(data), data)
runs = b"aaaaaaaaaabcdefggggggggggg" + RANDOM[:50] + b"z" * 300 + b"xy"
add("RunLength runs and literals", ["RunLengthDecode"], [None], run_length(runs), runs)
add("RunLength random", ["RunLengthDecode"], [None], run_length(RANDOM), RANDOM)
add("LZW text, EarlyChange 1, past 4096 codes", ["LZWDecode"], [None], lzw(TEXT + RANDOM * 20), TEXT + RANDOM * 20)
add("LZW text, EarlyChange 0", ["LZWDecode"], [{"EarlyChange": 0}], lzw(TEXT + RANDOM * 20, early_change=0), TEXT + RANDOM * 20)
add("Flate text", ["FlateDecode"], [None], zlib.compress(TEXT), TEXT)

rgb = image(17, 12, 3)
for predictor in range(10, 16):
    add(f"Flate PNG predictor {predictor}, RGB", ["FlateDecode"], [{"Predictor": predictor, "Colors": 3, "BitsPerComponent": 8, "Columns": 17}],
        zlib.compress(png_predict(rgb, 17 * 3, 3, predictor)), rgb)
gray16 = image(9, 7, 1, 16)
add("Flate PNG predictor 15, 16-bit gray", ["FlateDecode"], [{"Predictor": 15, "Colors": 1, "BitsPerComponent": 16, "Columns": 9}],
    zlib.compress(png_predict(gray16, 18, 2, 15)), gray16)
bilevel = image(13, 9, 1, 1)
add_png_checked("Flate PNG predictor 15, 1-bit", {"Predictor": 15, "Colors": 1, "BitsPerComponent": 1, "Columns": 13},
                png_predict(bilevel, 2, 1, 15), bilevel, 13, 9, 1)
for colors, bits, columns in [(3, 8, 17), (1, 16, 9), (1, 4, 11), (2, 1, 13)]:
    data = image(columns, 6, colors, bits)
    if bits != 8:
        name = f"Flate TIFF predictor, {colors} color(s) of {bits} bit(s)"
        predicted = tiff_predict(data, colors, bits, columns)
        assert tiff_undo(predicted, colors, bits, columns) == data, f"the reference disagrees on {name}"
        cases.append({"name": name, "filters": ["FlateDecode"], "confirmedBy": "tiff_undo",
                      "parms": [{"Predictor": 2, "Colors": colors, "BitsPerComponent": bits, "Columns": columns}],
                      "encoded": base64.b64encode(zlib.compress(predicted)).decode(), "decoded": base64.b64encode(data).decode()})
        continue
    add(f"Flate TIFF predictor, {colors} color(s) of {bits} bit(s)", ["FlateDecode"],
        [{"Predictor": 2, "Colors": colors, "BitsPerComponent": bits, "Columns": columns}],
        zlib.compress(tiff_predict(data, colors, bits, columns)), data)
add("LZW PNG predictor 12, RGB", ["LZWDecode"], [{"Predictor": 12, "Colors": 3, "BitsPerComponent": 8, "Columns": 17}],
    lzw(png_predict(rgb, 51, 3, 12)), rgb)
add("ASCII85 then Flate", ["ASCII85Decode", "FlateDecode"], [None, None], ascii85(zlib.compress(TEXT)), TEXT)
add("ASCIIHex then RunLength", ["ASCIIHexDecode", "RunLengthDecode"], [None, None], ascii_hex(run_length(runs)), runs)

OUT.parent.mkdir(parents=True, exist_ok=True)
OUT.write_text(json.dumps(cases, indent=1) + "\n", encoding="utf-8", newline="\n")
by = {tool: sum(c["confirmedBy"] == tool for c in cases) for tool in ("pypdf", "lzw_decode", "Pillow", "tiff_undo")}
print(f"{OUT.name}: {len(cases)} cases, confirmed by {by}")
