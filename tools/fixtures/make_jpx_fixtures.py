"""Generates JPEG 2000 test data and the samples it decodes to.

Run from the repository root, in the container tools/fixtures/jpx.Dockerfile builds (OpenJPEG's opj_compress and
opj_decompress, Pillow, numpy):
    docker build -t pdfomnibus-jpx-ref:test -f tools/fixtures/jpx.Dockerfile tools/fixtures
    docker run --rm -v "$PWD:/work" pdfomnibus-jpx-ref:test python tools/fixtures/make_jpx_fixtures.py

Writes to tests/PdfOmnibus.Tests/Fixtures/jpx: each picture as <picture>.bin, each way of coding it as <case>.j2k or
<case>.jp2, and for a lossy case the samples OpenJPEG decodes it to as <case>.expected.bin; manifest.json lists each
picture's planes and each case's picture. A .bin file holds each component's samples in turn, row by row, one byte
each up to 8 bits deep (two's complement when signed), two big-endian above.

Lossless cases (the reversible 5-3 wavelet) must decode to their picture exactly, and opj_decompress checks that here.
They go through what a decoder must read: decomposition levels from none to five, code-block sizes, layers,
precincts, each progression order and progression order changes (POC), tiles and offsets on the reference grid,
every code-block style (bypass, reset, termination on each pass, vertically causal contexts, predictable termination,
segmentation symbols, and all at once), SOP and EPH markers, tile-parts, packet headers packed in PPT and PPM marker
segments (moved there by this script, as opj_compress writes them inline), a region of interest shift, the reversible
component transform, bit depths of 1, 12 and 16, signed and sub-sampled components, JP2 files and codestreams alone.
For the redaction tests: two pictures that differ only inside PAIR_AREA, four components (colour and opacity), and
palette indices, which the tests wrap in the JP2 boxes each case needs.

Lossy cases (the irreversible 9-7 wavelet, quantized) must decode to what opj_decompress gives, which viewers built on
OpenJPEG show: one layer and several, the irreversible component transform, tiles, code-block styles, a region of
interest, 12 and 16 bits, signed components, derived quantization (written into a codestream here, as opj_compress
writes expounded), and a codestream cut short.

The pictures are drawn here, so they carry no third-party license, and the output is the same on every run.

And writes samples/Redaction/assets/membership-card.pdf, the scan the Redaction sample redacts part of: a library
membership card in the letter's (made-up) recipient's name, scanned in colour at 300 dpi, its text in Liberation Sans
(SIL OFL 1.1, samples/Document/assets/liberation), coded by opj_compress as JPEG 2000 at 20:1 with the 9-7 wavelet, as
scanners code colour, in a JP2 file on a one-page PDF. It prints the pixels of the name and member number, which the
sample's marks cover.
"""
import json
import struct
import subprocess
import tempfile
from dataclasses import dataclass
from pathlib import Path

import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jpx"
SAMPLE = ROOT / "samples" / "Redaction" / "assets" / "membership-card.pdf"
FONTS = ROOT / "samples" / "Document" / "assets" / "liberation"


@dataclass
class Picture:
    planes: list  # 2D int arrays, one for each component, each its own size
    precision: int
    signed: bool = False
    sampling: tuple = None  # each component's (dx, dy), for -F


def drawing(width, height, components, precision, seed, signed=False):
    """Gradients, a ring, a bar and noise in each component, in the component's range."""
    rng = np.random.default_rng(seed)
    y, x = np.mgrid[0:height, 0:width].astype(np.float64)
    top = (1 << precision) - 1
    planes = []
    for c in range(components):
        base = (x * (c + 1) / width + y / height * (2 - c * 0.5)) % 1.0
        ring = ((x - width * 0.4) ** 2 + (y - height * 0.6) ** 2) ** 0.5
        base = np.where(np.abs(ring - min(width, height) * 0.3) < 2.5, 1.0 - base, base)
        base = np.where((x > width * 0.7) & (x < width * 0.8), (c * 0.37) % 1.0, base)
        noise = rng.normal(0, 0.04, (height, width))
        plane = np.clip(np.rint((base + noise) * top), 0, top).astype(np.int64)
        planes.append(plane - (1 << (precision - 1)) if signed else plane)
    return Picture(planes, precision, signed)


def subsampled():
    """A component at full size, one at half height and one at half width, as -F reads them with u@1x1:1x2:2x1.
    (Half size both ways, opj_decompress would take as YCbCr and turn into RGB; odd sizes its raw reader reads short.)"""
    full = drawing(50, 36, 1, 8, 6).planes[0]
    tall = drawing(50, 18, 1, 8, 7).planes[0]
    wide = drawing(25, 36, 1, 8, 9).planes[0]
    return Picture([full, tall, wide], 8, False, ((1, 1), (1, 2), (2, 1)))


def pair(changed):
    """A grey picture, the second of the pair different inside PAIR_AREA only."""
    picture = drawing(48, 32, 1, 8, 10)
    if changed:
        left, top, right, bottom = PAIR_AREA
        picture.planes[0][top:bottom, left:right] = 255 - picture.planes[0][top:bottom, left:right]
    return picture


def indices():
    """Palette indices 0 to 3, in bands and a ring."""
    y, x = np.mgrid[0:24, 0:40]
    ring = ((x - 20) ** 2 + (y - 12) ** 2) ** 0.5
    return Picture([np.where(np.abs(ring - 8) < 2, 3, (x // 10) % 3).astype(np.int64)], 8)


# The area in which pair-a and pair-b differ: pixels [left, right) x [top, bottom).
PAIR_AREA = (10, 8, 30, 20)

PICTURES = {
    "gray": drawing(61, 43, 1, 8, 1),
    "rgb": drawing(50, 37, 3, 8, 2),
    "deep": drawing(33, 29, 1, 12, 3),
    "wide": drawing(40, 30, 1, 16, 4),
    "bilevel": drawing(45, 20, 1, 1, 5),
    "signed": drawing(37, 26, 1, 8, 8, signed=True),
    "yuv": subsampled(),
    "pair-a": pair(False),
    "pair-b": pair(True),
    "rgba": drawing(40, 30, 4, 8, 12),
    "index": indices(),
}

# name: (picture, options, extension); lossy cases take -I
CASES = {
    "gray-default": ("gray", [], "j2k"),
    "gray-jp2": ("gray", [], "jp2"),
    "gray-levels0": ("gray", ["-n", "1"], "j2k"),
    "gray-levels1": ("gray", ["-n", "2"], "j2k"),
    "gray-blocks4": ("gray", ["-n", "3", "-b", "4,4"], "j2k"),
    "gray-blocks-wide": ("gray", ["-n", "3", "-b", "64,4"], "j2k"),
    "gray-layers": ("gray", ["-n", "4", "-r", "8,4,1"], "j2k"),
    "gray-precincts": ("gray", ["-n", "4", "-r", "6,1", "-c", "[16,16],[16,16],[8,8],[4,4]"], "j2k"),
    "gray-tiles": ("gray", ["-n", "3", "-t", "24,16"], "j2k"),
    "gray-tiles-offset": ("gray", ["-n", "3", "-t", "24,16", "-T", "5,3", "-d", "7,5"], "j2k"),
    "gray-offset": ("gray", ["-n", "4", "-d", "3,6"], "j2k"),
    "gray-sop-eph": ("gray", ["-n", "4", "-r", "4,1", "-SOP", "-EPH"], "j2k"),
    "gray-tile-parts": ("gray", ["-n", "4", "-r", "4,1", "-TP", "R", "-t", "32,32"], "j2k"),
    "gray-plt-tlm": ("gray", ["-n", "3", "-PLT", "-TLM", "-t", "32,32"], "j2k"),
    "gray-roi": ("gray", ["-n", "3", "-ROI", "c=0,U=5"], "j2k"),
    "rgb-lrcp": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-c", "[16,16],[8,8]", "-p", "LRCP"], "j2k"),
    "rgb-rlcp": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-c", "[16,16],[8,8]", "-p", "RLCP"], "j2k"),
    "rgb-rpcl": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-c", "[16,16],[8,8]", "-p", "RPCL"], "j2k"),
    "rgb-pcrl": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-c", "[16,16],[8,8]", "-p", "PCRL"], "j2k"),
    "rgb-cprl": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-c", "[16,16],[8,8]", "-p", "CPRL"], "j2k"),
    "rgb-tiles-rpcl": ("rgb", ["-mct", "0", "-n", "3", "-t", "20,16", "-T", "3,2", "-d", "5,4", "-c", "[8,8],[4,4]", "-p", "RPCL"], "j2k"),
    "rgb-tiles-sop-eph": ("rgb", ["-mct", "0", "-n", "3", "-t", "20,16", "-T", "3,2", "-d", "5,4", "-r", "4,1", "-p", "RPCL",
                                  "-SOP", "-EPH", "-TP", "R"], "j2k"),
    # Progressions whose ranges don't overlap: OpenJPEG 2.5 doesn't decode its own streams where they do.
    "rgb-poc": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-POC", "T1=0,0,3,2,3,RLCP/T1=2,0,3,4,3,CPRL"], "j2k"),
    "rgb-poc-components": ("rgb", ["-mct", "0", "-n", "4", "-r", "6,3,1", "-POC", "T1=0,0,3,4,1,LRCP/T1=0,1,3,4,3,RPCL"], "j2k"),
    "rgb-tile-parts": ("rgb", ["-mct", "0", "-n", "3", "-TP", "C"], "j2k"),
    "rgb-jp2": ("rgb", ["-mct", "0", "-n", "4"], "jp2"),
    "rgb-rct": ("rgb", ["-mct", "1", "-n", "4", "-r", "6,1"], "j2k"),
    "deep": ("deep", ["-n", "3"], "j2k"),
    "wide": ("wide", ["-n", "4", "-r", "5,1"], "j2k"),
    "bilevel": ("bilevel", ["-n", "2"], "j2k"),
    "signed": ("signed", ["-n", "3"], "j2k"),
    "yuv": ("yuv", ["-mct", "0", "-n", "3"], "j2k"),
    "pair-a": ("pair-a", ["-n", "3"], "j2k"),
    "pair-b": ("pair-b", ["-n", "3"], "j2k"),
    "rgba": ("rgba", ["-mct", "0", "-n", "3"], "j2k"),
    "index": ("index", ["-n", "2"], "j2k"),
    # Lossy.
    "gray-lossy": ("gray", ["-I", "-n", "4", "-r", "8"], "j2k"),
    "gray-lossy-layers": ("gray", ["-I", "-n", "5", "-r", "40,20,6"], "j2k"),
    "gray-lossy-tiles": ("gray", ["-I", "-n", "3", "-r", "8", "-t", "24,16", "-T", "5,3", "-d", "7,5"], "j2k"),
    "gray-lossy-modes": ("gray", ["-I", "-n", "4", "-r", "20,8", "-M", "63"], "j2k"),
    "gray-lossy-roi": ("gray", ["-I", "-n", "3", "-r", "8", "-ROI", "c=0,U=6"], "j2k"),
    "gray-lossy-levels0": ("gray", ["-I", "-n", "1", "-r", "6"], "j2k"),
    "rgb-ict": ("rgb", ["-I", "-mct", "1", "-n", "4", "-r", "20,10"], "j2k"),
    "rgb-ict-jp2": ("rgb", ["-I", "-mct", "1", "-n", "5", "-r", "12"], "jp2"),
    "rgb-lossy-no-mct": ("rgb", ["-I", "-mct", "0", "-n", "3", "-r", "10", "-p", "CPRL", "-c", "[16,16],[8,8]"], "j2k"),
    "deep-lossy": ("deep", ["-I", "-n", "3", "-r", "6"], "j2k"),
    "wide-lossy": ("wide", ["-I", "-n", "4", "-r", "8"], "j2k"),
    "signed-lossy": ("signed", ["-I", "-n", "3", "-r", "6"], "j2k"),
    "yuv-lossy": ("yuv", ["-I", "-mct", "0", "-n", "3", "-r", "8"], "j2k"),
}
for mode in (1, 2, 4, 8, 16, 32, 63):
    CASES[f"gray-mode{mode}"] = ("gray", ["-n", "4", "-r", "6,3,1", "-M", str(mode)], "j2k")
# Packed packet headers, moved by packed() from a codestream with SOP and EPH markers.
PACKED = {"gray-ppt": ("gray-sop-eph", "ppt"), "gray-ppm": ("gray-sop-eph", "ppm"),
          "rgb-ppt": ("rgb-tiles-sop-eph", "ppt"), "rgb-ppm": ("rgb-tiles-sop-eph", "ppm")}
# Codestreams changed here: derived quantization, and one cut short (both lossy).
CHANGED = {"gray-lossy-derived": ("gray-lossy-layers", "derived"), "gray-lossy-cut": ("gray-lossy-layers", "cut")}


def bin_bytes(picture, planes, little=False):
    """Planes as .bin files hold them, or little-endian as opj_decompress writes raw files."""
    kind = ("i" if picture.signed else "u") + ("2" if picture.precision > 8 else "1")
    order = "<" if little else ">"
    return b"".join(np.asarray(p).astype(order + kind).tobytes() for p in planes)


def source(name, folder):
    """The picture as opj_compress reads it: PGM or PPM for unsigned 8 bits of one size, else raw (planar,
    big-endian) with -F."""
    picture = PICTURES[name]
    planes = picture.planes
    height, width = planes[0].shape
    if picture.precision == 8 and not picture.signed and picture.sampling is None and len(planes) in (1, 3):
        path = folder / f"{name}.{'ppm' if len(planes) == 3 else 'pgm'}"
        Image.fromarray(np.stack(planes, -1).astype(np.uint8).squeeze()).save(path)
        return path, []
    path = folder / f"{name}.raw"
    path.write_bytes(bin_bytes(picture, planes))
    sampling = ":".join(f"{dx}x{dy}" for dx, dy in picture.sampling) if picture.sampling else None
    spec = f"{width},{height},{len(planes)},{picture.precision},{'s' if picture.signed else 'u'}"
    return path, ["-F", spec + (f"@{sampling}" if sampling else "")]


def decoded(path, folder, name, picture):
    """The planes opj_decompress gives, as PGX files: one for each component, each its own size (its raw files
    upsample the others to the first's)."""
    out = folder / f"{name}.out.pgx"
    partial = ["-allow-partial"] if name.endswith("-cut") else []  # OpenJPEG refuses data cut short unless told
    subprocess.run(["opj_decompress", "-i", str(path), "-o", str(out), *partial], check=True, capture_output=True)
    planes = []
    for c, plane in enumerate(picture.planes):
        data = (folder / f"{name}.out_{c}.pgx").read_bytes()  # opj_decompress numbers them
        newline = data.index(b"\n")
        fields = data[:newline].split()  # PG, ML or LM, + or -, depth, width, height
        order = ">" if fields[1] == b"ML" else "<"
        signed = b"-" in data[:newline]
        depth = int(fields[-3].lstrip(b"+-"))
        width, height = int(fields[-2]), int(fields[-1])
        size = 1 if depth <= 8 else 2 if depth <= 16 else 4
        kind = order + ("i" if signed else "u") + str(size)
        values = np.frombuffer(data[newline + 1:newline + 1 + width * height * size], kind).reshape(height, width)
        if values.shape != plane.shape:
            raise SystemExit(f"{name}: opj_decompress gives component {c} {width} by {height}")
        planes.append(values.astype(np.int64))
    return planes


def packed(codestream, kind):
    """The codestream with its packet headers moved into PPT (each tile-part's) or PPM (the main header's) marker
    segments: each packet is SOP, its header ending in EPH, then its body, and no FF91 or FF92 occurs elsewhere."""
    first = codestream.index(b"\xff\x90")
    main, at, parts = codestream[:first], first, []
    while codestream[at:at + 2] == b"\xff\x90":
        psot = struct.unpack(">I", codestream[at + 6:at + 10])[0]
        part = codestream[at:at + psot]
        sod = part.index(b"\xff\x93")
        header, body = part[:sod], part[sod + 2:]
        heads, bodies = [], []
        sops = [i for i in range(len(body) - 1) if body[i:i + 2] == b"\xff\x91"]
        for n, start in enumerate(sops):
            end = sops[n + 1] if n + 1 < len(sops) else len(body)
            eph = body.index(b"\xff\x92", start + 6) + 2
            heads.append(body[start + 6:eph])
            bodies.append(body[start:start + 6] + body[eph:end])
        parts.append((header, b"".join(heads), b"".join(bodies)))
        at += psot
    assert codestream[at:] == b"\xff\xd9"
    out, segments = bytearray(), []
    if kind == "ppm":
        stream = b"".join(struct.pack(">I", len(h)) + h for _, h, _ in parts)
        for z, i in enumerate(range(0, len(stream), 65000)):
            chunk = stream[i:i + 65000]
            segments.append(b"\xff\x60" + struct.pack(">HB", len(chunk) + 3, z) + chunk)
        out += main + b"".join(segments)
    else:
        out += main
    zppt = {}
    for header, heads, bodies in parts:
        tile = struct.unpack(">H", header[4:6])[0]
        extra = b""
        if kind == "ppt":
            for i in range(0, len(heads), 65000):
                chunk = heads[i:i + 65000]
                z = zppt.get(tile, 0)
                zppt[tile] = z + 1
                extra += b"\xff\x61" + struct.pack(">HB", len(chunk) + 3, z) + chunk
        rest = header[12:] + extra + b"\xff\x93" + bodies
        out += header[:6] + struct.pack(">I", 12 + len(rest)) + header[10:12] + rest
    return bytes(out + b"\xff\xd9")


def changed(codestream, kind):
    """Derived quantization: the main header's QCD keeps its guard bits and first step, the others derived from it
    (T.800, E-5). Cut: the first 70 % of the codestream."""
    if kind == "cut":
        return codestream[:len(codestream) * 7 // 10]
    at = codestream.index(b"\xff\x5c")
    length = struct.unpack(">H", codestream[at + 2:at + 4])[0]
    sqcd = codestream[at + 4]
    qcd = b"\xff\x5c" + struct.pack(">HB", 5, (sqcd & 0xE0) | 1) + codestream[at + 5:at + 7]
    return codestream[:at] + qcd + codestream[at + 2 + length:]


def card():
    """An ID-1 card (85.6 by 54 mm) at 300 dpi; with the boxes of the name and the member number, in pixels."""
    from PIL import ImageDraw, ImageFont
    width, height = 1011, 638
    y, x = np.mgrid[0:height, 0:width].astype(np.float64)
    rng = np.random.default_rng(1815)
    background = np.stack([226 - 18 * x / width, 236 - 10 * y / height, 248 - 6 * x / width], -1)
    background += rng.normal(0, 1.5, background.shape)  # the scanner's noise
    image = Image.fromarray(np.clip(np.rint(background), 0, 255).astype(np.uint8), "RGB")
    draw = ImageDraw.Draw(image)

    def font(size, bold=False):
        return ImageFont.truetype(str(FONTS / f"LiberationSans-{'Bold' if bold else 'Regular'}.ttf"), size)

    draw.rectangle((0, 0, width - 1, 120), fill=(32, 64, 120))
    draw.text((48, 30), "ANALYTICAL LIBRARY", font=font(56, bold=True), fill=(255, 255, 255))
    draw.text((48, 150), "Membership card", font=font(36), fill=(32, 64, 120))
    draw.rounded_rectangle((48, 220, 318, 560), radius=12, fill=(170, 184, 204))  # the photo
    draw.ellipse((128, 270, 238, 390), fill=(96, 110, 136))
    draw.pieslice((83, 400, 283, 640), 180, 360, fill=(96, 110, 136))
    boxes = {}
    for row, (label, value) in enumerate([("Name", "Ada Lovelace"), ("Member no.", "1815 1210 4417"), ("Valid until", "December 2027")]):
        top = 230 + row * 110
        draw.text((370, top), label, font=font(28), fill=(90, 100, 120))
        draw.text((370, top + 36), value, font=font(44, bold=row == 0), fill=(20, 24, 40))
        boxes[label] = draw.textbbox((370, top + 36), value, font=font(44, bold=row == 0))
    return image, boxes["Name"], boxes["Member no."]


def card_pdf(data, width, height):
    """A one-page A4 PDF drawing the JP2 file at 300 dpi, an inch from the top left, as a scanner writes one: no
    /ColorSpace or /BitsPerComponent, which the JP2 file says."""
    w, h = width * 72 / 300, height * 72 / 300
    content = f"q {w:g} 0 0 {h:g} 72 {842 - 72 - h:g} cm /Im0 Do Q".encode()
    image = (f"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /Filter /JPXDecode "
             f"/Length {len(data)} >>\nstream\n").encode() + data + b"\nendstream"
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /XObject << /Im0 5 0 R >> >> /Contents 4 0 R >>",
        f"<< /Length {len(content)} >>\nstream\n".encode() + content + b"\nendstream",
        image,
    ]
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
    OUT.mkdir(parents=True, exist_ok=True)
    for old in OUT.iterdir():
        old.unlink()
    manifest = {"Pictures": [], "Cases": []}
    for name, picture in PICTURES.items():
        (OUT / f"{name}.bin").write_bytes(bin_bytes(picture, picture.planes))
        sampling = picture.sampling or [(1, 1)] * len(picture.planes)
        manifest["Pictures"].append({
            "Name": name, "Precision": picture.precision, "Signed": picture.signed,
            "Planes": [{"Width": p.shape[1], "Height": p.shape[0], "Dx": dx, "Dy": dy}
                       for p, (dx, dy) in zip(picture.planes, sampling)]})
    with tempfile.TemporaryDirectory() as temp:
        folder = Path(temp)
        made = {}
        for case, (name, options, extension) in CASES.items():
            path, characteristics = source(name, folder)
            out = folder / f"{case}.{extension}"
            subprocess.run(["opj_compress", "-i", str(path), "-o", str(out), *characteristics, *options],
                           check=True, capture_output=True)
            made[case] = out
        for case, (base, kind) in PACKED.items():
            out = folder / f"{case}.j2k"
            out.write_bytes(packed(made[base].read_bytes(), kind))
            made[case] = out
            CASES[case] = (CASES[base][0], CASES[base][1], "j2k")
        for case, (base, kind) in CHANGED.items():
            out = folder / f"{case}.j2k"
            out.write_bytes(changed(made[base].read_bytes(), kind))
            made[case] = out
            CASES[case] = (CASES[base][0], CASES[base][1], "j2k")
        for case, out in made.items():
            name, options, _ = CASES[case]
            picture = PICTURES[name]
            got = decoded(out, folder, case, picture)
            lossy = "-I" in options
            entry = {"Name": case, "File": out.name, "Picture": name}
            if lossy:
                entry["Expected"] = f"{case}.expected.bin"
                (OUT / entry["Expected"]).write_bytes(bin_bytes(picture, got))
            elif not all(np.array_equal(g, p) for g, p in zip(got, picture.planes)):
                raise SystemExit(f"{case}: opj_decompress doesn't give the picture back")
            (OUT / out.name).write_bytes(out.read_bytes())
            manifest["Cases"].append(entry)
            print(f"{case}: {out.stat().st_size} bytes{' (lossy)' if lossy else ''}")
    manifest["Cases"].sort(key=lambda c: c["Name"])
    (OUT / "manifest.json").write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")

    image, name, number = card()
    with tempfile.TemporaryDirectory() as temp:
        ppm, coded = Path(temp) / "card.ppm", Path(temp) / "card.jp2"
        image.save(ppm)
        subprocess.run(["opj_compress", "-i", str(ppm), "-o", str(coded), "-I", "-r", "20"], check=True, capture_output=True)
        data = coded.read_bytes()
    SAMPLE.write_bytes(card_pdf(data, image.width, image.height))
    print(f"{SAMPLE}: {len(data)} bytes of JPEG 2000; the name is pixels {name}, the member number {number} (left, top, right, bottom)")


if __name__ == "__main__":
    main()
