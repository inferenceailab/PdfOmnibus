"""Generates the JPEG and PNG files used by the tests and the Images sample.

Run from the repository root:
    pip install -r tools/fixtures/requirements.txt
    python tools/fixtures/make_images.py

Everything is drawn here, so the files carry no third-party license. (The PNG test suite in
tests/PdfOmnibus.Tests/Fixtures/pngsuite is PngSuite, with its own permissive license; see
tools/fixtures/make_png_reference.py for its expected results.)

Pillow writes CMYK JPEGs the way Photoshop does: inverted values, flagged by an Adobe APP14 marker.
That is the case PdfOmnibus must handle with /Decode [1 0 1 0 1 0 1 0].
"""
from pathlib import Path

import png
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "jpeg"
ASSETS = ROOT / "samples" / "Images" / "assets"


def halves(mode, left, right, size=(32, 16)):
    """Left half one color, right half another: easy to check after rendering."""
    image = Image.new(mode, size, left)
    ImageDraw.Draw(image).rectangle([size[0] // 2, 0, size[0], size[1]], fill=right)
    return image


def gradient_gray(size=(32, 16)):
    image = Image.new("L", size)
    image.putdata([round(255 * x / (size[0] - 1)) for _ in range(size[1]) for x in range(size[0])])
    return image


def scene(size=(240, 160)):
    """A small landscape: sky gradient, sun, hills. Recognizable in any color space."""
    width, height = size
    image = Image.new("RGB", size)
    draw = ImageDraw.Draw(image)
    for y in range(height):
        t = y / (height - 1)
        draw.line([(0, y), (width, y)], fill=(round(30 + 220 * t), round(60 + 100 * t), round(140 - 60 * t)))
    draw.ellipse([150, 30, 200, 80], fill=(255, 220, 60))
    draw.polygon([(0, 160), (0, 115), (70, 95), (140, 120), (240, 100), (240, 160)], fill=(40, 110, 50))
    draw.polygon([(0, 160), (60, 135), (150, 145), (240, 130), (240, 160)], fill=(25, 80, 35))
    return image


def report(path, description):
    print(f"{path.relative_to(ROOT)}  {description}  {path.stat().st_size} bytes")


def save_jpeg(image, path, **options):
    path.parent.mkdir(parents=True, exist_ok=True)
    image.save(path, "JPEG", quality=92, subsampling=0, **options)
    report(path, f"JPEG {image.mode} {image.size[0]}x{image.size[1]}")


def save_png_rows(path, image, rows, **writer_options):
    """Writes a PNG with pypng, which can do 16 bits and interlacing."""
    with open(path, "wb") as file:
        png.Writer(image.size[0], image.size[1], **writer_options).write(file, rows)
    report(path, f"PNG {writer_options}")


# JPEG test fixtures: tiny, one feature each.
save_jpeg(gradient_gray(), FIXTURES / "gray.jpg")
save_jpeg(halves("RGB", (255, 0, 0), (0, 0, 255)), FIXTURES / "rgb.jpg")
save_jpeg(halves("RGB", (255, 0, 0), (0, 0, 255)), FIXTURES / "rgb-progressive.jpg", progressive=True)
save_jpeg(halves("CMYK", (255, 0, 0, 0), (0, 255, 0, 0)), FIXTURES / "cmyk-adobe.jpg")  # cyan | magenta

# Sample assets: the same scene in every format. In a correct PDF they all look alike (gray ones in gray).
picture = scene()
gray = picture.convert("L")
width = picture.size[0]

save_jpeg(picture, ASSETS / "scene.jpg")
save_jpeg(picture, ASSETS / "scene-progressive.jpg", progressive=True)
save_jpeg(gray, ASSETS / "scene-gray.jpg")
save_jpeg(picture.convert("CMYK"), ASSETS / "scene-cmyk.jpg")

picture.save(ASSETS / "scene.png")
report(ASSETS / "scene.png", "PNG RGB 8-bit")
picture.quantize(colors=16).save(ASSETS / "scene-palette.png", bits=4)
report(ASSETS / "scene-palette.png", "PNG palette 4-bit, 16 colors")
gray_values = list(gray.get_flattened_data())
save_png_rows(ASSETS / "scene-gray16.png", picture,
              [[v * 257 for v in gray_values[y * width:(y + 1) * width]] for y in range(picture.size[1])],
              greyscale=True, bitdepth=16)
rgb_values = [c for pixel in picture.get_flattened_data() for c in pixel]
save_png_rows(ASSETS / "scene-interlaced.png", picture,
              [rgb_values[y * width * 3:(y + 1) * width * 3] for y in range(picture.size[1])],
              greyscale=False, interlace=True)

# Transparency. An alpha channel: the scene fades out toward its edges.
height = picture.size[1]
fade = Image.new("L", picture.size)
fade.putdata([
    round(255 * max(0.0, min(1.0, 1.6 - 1.6 * (((x - width / 2) / (width / 2)) ** 2 + ((y - height / 2) / (height / 2)) ** 2))))
    for y in range(height) for x in range(width)
])
faded = picture.copy()
faded.putalpha(fade)
faded.save(ASSETS / "scene-alpha.png")
report(ASSETS / "scene-alpha.png", "PNG RGBA 8-bit, alpha fades out at the edges")

# Palette transparency (tRNS): a round badge on a fully transparent background.
badge = Image.new("P", (120, 120), 0)
badge.putpalette([0, 0, 0, 31, 78, 121, 237, 125, 49, 255, 242, 204])  # 0 unused/transparent, blue, orange, cream
draw = ImageDraw.Draw(badge)
draw.ellipse([4, 4, 115, 115], fill=1)
draw.ellipse([22, 22, 97, 97], fill=3)
draw.polygon([(60, 30), (69, 52), (92, 52), (74, 66), (81, 89), (60, 75), (39, 89), (46, 66), (28, 52), (51, 52)], fill=2)
badge.save(ASSETS / "badge.png", transparency=0)
report(ASSETS / "badge.png", "PNG palette with tRNS, transparent background")
