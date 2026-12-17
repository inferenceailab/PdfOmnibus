"""Generates JPEG test images and the samples libjpeg decodes them to.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_jpeg_fixtures.py

Writes to tests/PdfOmnibus.Tests/Fixtures/jpeg-decode, for each image <name>.jpg and <name>.raw: the samples Pillow's
libjpeg decodes it to, row by row, a pixel's components together (CMYK as Pillow gives it, inverted from what the
file holds, since it reads Adobe's APP14 marker as Photoshop writes it); for color images also <name>.ycc, the YCbCr
samples before libjpeg converts them to RGB, upsampled.

The picture is drawn here, so it carries no third-party license: gradients, hard edges and noise from a fixed seed,
61 by 45 pixels, so neither side is a whole number of blocks or MCUs. It is saved in the ways PdfOmnibus's decoder has to
read: gray and color, each chroma subsampling Pillow writes (4:4:4, 4:2:2, 4:2:0), progressive scans, restart
markers, CMYK with Adobe's marker. The output is the same on every run.

Also writes to tests/PdfOmnibus.Tests/Fixtures/jpeg-redaction two pairs of images, gray and 4:2:0 color, 50 by 37 pixels
(so color has dummy blocks right and below), each pair different only in the areas the redaction tests redact: one
inside the image, off the block grid, one reaching its right and bottom edges. Redacted, each pair must give the same
file.

And writes samples/Redaction/assets/parcel.jpg, the photo the Redaction sample redacts part of: a parcel on a floor,
its address label a white card with lines of "writing" (dark bars) and a barcode, drawn here too.
"""
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jpeg-decode"
PAIRS = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jpeg-redaction"
AREAS = ((13, 6, 31, 20), (41, 29, 50, 37))  # left, top, right, bottom in pixels, right and bottom exclusive
SAMPLE = ROOT / "samples" / "Redaction" / "assets" / "parcel.jpg"
WIDTH, HEIGHT = 61, 45


def picture():
    image = Image.new("RGB", (WIDTH, HEIGHT))
    pixels = image.load()
    seed = 12345
    for y in range(HEIGHT):
        for x in range(WIDTH):
            seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF
            noise = (seed >> 16) % 24 - 12
            pixels[x, y] = (
                max(0, min(255, x * 4 + noise)),
                max(0, min(255, y * 5 + noise)),
                max(0, min(255, 255 - (x + y) * 2 + noise)),
            )
    draw = ImageDraw.Draw(image)
    draw.rectangle((8, 6, 26, 20), fill=(250, 250, 250))
    draw.ellipse((30, 10, 56, 38), fill=(200, 30, 40), outline=(10, 10, 10))
    draw.line((0, 44, 60, 0), fill=(0, 0, 0), width=2)
    return image


def pair(secret):
    image = picture().crop((5, 4, 55, 41))
    if secret:
        draw = ImageDraw.Draw(image)
        for left, top, right, bottom in AREAS:
            for y in range(top, bottom):
                for x in range(left, right):
                    image.putpixel((x, y), ((x * 37 + y * 11) % 256, (x * y) % 256, (x + y * 53) % 256))
            draw.text((left, top), "AB", fill=(0, 0, 0))
            for y in range(top, bottom):  # whatever the text drew past the area, back as it was
                for x in range(left - 8, right + 8):
                    if 0 <= x < image.width and not left <= x < right:
                        image.putpixel((x, y), picture().crop((5, 4, 55, 41)).getpixel((x, y)))
    return image


def parcel():
    image = Image.new("RGB", (320, 200))
    draw = ImageDraw.Draw(image)
    for y in range(200):
        shade = 150 + y // 4
        draw.line((0, y, 319, y), fill=(shade, shade - 20, shade - 45))  # a wooden floor, lighter toward the front
    for x in range(0, 320, 40):
        draw.line((x, 0, x - 30, 199), fill=(120, 95, 70), width=2)
    draw.polygon([(40, 60), (230, 30), (300, 70), (110, 105)], fill=(196, 150, 96))  # the box's top
    draw.polygon([(40, 60), (110, 105), (110, 185), (40, 140)], fill=(160, 115, 70))  # its left side
    draw.polygon([(110, 105), (300, 70), (300, 150), (110, 185)], fill=(176, 130, 80))  # its front
    draw.rectangle((190, 40, 300, 110), fill=(250, 250, 246), outline=(60, 60, 60))  # the address label
    for row, length in enumerate((88, 70, 60, 44)):
        draw.rectangle((198, 50 + row * 11, 198 + length, 55 + row * 11), fill=(30, 30, 40))
    for bar in range(0, 90, 3):
        draw.rectangle((198 + bar, 96, 198 + bar + (bar % 7 > 3), 104), fill=(20, 20, 20))
    return image


def save(image, name, **options):
    path = OUT / f"{name}.jpg"
    image.save(path, "JPEG", **options)
    decoded = Image.open(path)
    (OUT / f"{name}.raw").write_bytes(decoded.tobytes())
    if decoded.mode == "RGB":
        ycc = Image.open(path)
        ycc.draft("YCbCr", ycc.size)  # libjpeg's output color space: no conversion to RGB
        (OUT / f"{name}.ycc").write_bytes(ycc.tobytes())
    print(f"{path.name}  {path.stat().st_size} bytes, {decoded.mode}")


OUT.mkdir(parents=True, exist_ok=True)
rgb = picture()
save(rgb.convert("L"), "gray", quality=90)
save(rgb.convert("L"), "gray-progressive", quality=90, progressive=True)
save(rgb, "rgb-444", quality=90, subsampling=0)
save(rgb, "rgb-422", quality=90, subsampling=1)
save(rgb, "rgb-420", quality=75, subsampling=2)
save(rgb, "rgb-420-progressive", quality=75, subsampling=2, progressive=True)
save(rgb, "rgb-444-progressive", quality=95, subsampling=0, progressive=True)
save(rgb, "rgb-420-restarts", quality=75, subsampling=2, restart_marker_blocks=3)
save(rgb, "rgb-444-optimized", quality=50, subsampling=0, optimize=True)
save(rgb.convert("CMYK"), "cmyk", quality=90)
PAIRS.mkdir(parents=True, exist_ok=True)
for secret in (False, True):
    color = pair(secret)
    letter = "b" if secret else "a"
    color.save(PAIRS / f"color-{letter}.jpg", "JPEG", quality=80, subsampling=2)
    color.convert("L").save(PAIRS / f"gray-{letter}.jpg", "JPEG", quality=80)
print(f"{PAIRS.name}: {sorted(path.name for path in PAIRS.glob('*.jpg'))}")
SAMPLE.parent.mkdir(parents=True, exist_ok=True)
parcel().save(SAMPLE, "JPEG", quality=85, subsampling=2)
print(f"{SAMPLE.name}  {SAMPLE.stat().st_size} bytes")
