using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;

// Page 1: images built from raw pixels with PdfImage.FromPixels, placed with DrawImage.
// Page 2: JPEG files with PdfImage.FromJpeg. They go into the PDF unchanged (DCTDecode).
// Page 3: PNG files with PdfImage.FromPng.
// Content is left uncompressed so you can read the q / cm / Do / Q operators in a text editor.

var document = new PdfDocument { CompressContent = false };
document.Info.Title = "PdfOmnibus images";
document.Info.Author = "PdfOmnibus sample";

// A 256 x 256 RGB gradient: red grows to the right, green grows downward.
var gradientPixels = new byte[256 * 256 * 3];
for (int y = 0; y < 256; y++)
{
    for (int x = 0; x < 256; x++)
    {
        int i = ((y * 256) + x) * 3;
        gradientPixels[i] = (byte)x;
        gradientPixels[i + 1] = (byte)y;
        gradientPixels[i + 2] = 160;
    }
}

PdfImage gradient = PdfImage.FromPixels(256, 256, DeviceColorSpace.DeviceRgb, gradientPixels);

// An 8 x 8 gray checkerboard. Drawn large, each pixel becomes a visible square.
var checkerPixels = new byte[8 * 8];
for (int i = 0; i < checkerPixels.Length; i++)
{
    checkerPixels[i] = (byte)(((i / 8) + (i % 8)) % 2 == 0 ? 40 : 220);
}

PdfImage checkerboard = PdfImage.FromPixels(8, 8, DeviceColorSpace.DeviceGray, checkerPixels);

// A 64 x 64 CMYK image: cyan grows to the right, magenta grows downward.
var cmykPixels = new byte[64 * 64 * 4];
for (int y = 0; y < 64; y++)
{
    for (int x = 0; x < 64; x++)
    {
        int i = ((y * 64) + x) * 4;
        cmykPixels[i] = (byte)(x * 4);
        cmykPixels[i + 1] = (byte)(y * 4);
    }
}

PdfImage cmyk = PdfImage.FromPixels(64, 64, DeviceColorSpace.DeviceCmyk, cmykPixels);

// ---------------------------------------------------------------- page 1: raw pixels

PdfPage page = document.AddPage(PageSize.A4);
ContentBuilder content = page.Content;

Label(50, 800, "PdfOmnibus images, built from raw pixels", StandardFont.HelveticaBold, 16);

// 1. The gradient at 220 x 220 points.
content.DrawImage(gradient, 50, 540, 220, 220);
Label(50, 525, "256 x 256 RGB gradient, DrawImage at 220 x 220 points");

// 2. The checkerboard stretched to 160 x 160: 8 pixels become 20-point squares.
content.DrawImage(checkerboard, 330, 600, 160, 160);
Label(330, 585, "8 x 8 gray checkerboard at 160 x 160 points");

// 3. The same image object drawn three times. The file stores it once: every Do says /Im1.
content
    .DrawImage(gradient, 50, 380, 60, 60)
    .DrawImage(gradient, 125, 380, 90, 90)
    .DrawImage(gradient, 230, 380, 120, 120);
Label(50, 365, "The same PdfImage three times: stored once, drawn as /Im1 each time");

// 4. A negative width mirrors the image left to right.
content.DrawImage(gradient, 520, 380, -120, 120);
Label(400, 365, "Width -120: mirrored");

// 5. Transforms apply to images too: rotate 30 degrees around (130, 160).
content
    .SaveState()
    .Translate(130, 160)
    .Rotate(30)
    .DrawImage(checkerboard, -60, -60, 120, 120)
    .RestoreState();
Label(50, 60, "Checkerboard, Translate + Rotate(30)");

// 6. A CMYK image.
content.DrawImage(cmyk, 330, 100, 160, 160);
Label(330, 85, "64 x 64 DeviceCMYK image");

// ---------------------------------------------------------------- page 2: JPEG files

// The same scene saved four ways by tools/fixtures/make_jpegs.py. In a correct PDF the RGB,
// progressive and CMYK versions look identical. The CMYK file stores inverted values, as Photoshop
// does, and says so with an Adobe APP14 marker; FromJpeg then adds /Decode [1 0 1 0 1 0 1 0].
page = document.AddPage(PageSize.A4);
content = page.Content;
Label(50, 800, "PdfOmnibus images: JPEG files, embedded unchanged", StandardFont.HelveticaBold, 16);

(string File, string Caption, double X, double Y)[] jpegs =
[
    ("scene.jpg", "scene.jpg: baseline RGB", 50, 560),
    ("scene-progressive.jpg", "scene-progressive.jpg: progressive RGB", 305, 560),
    ("scene-gray.jpg", "scene-gray.jpg: gray", 50, 330),
    ("scene-cmyk.jpg", "scene-cmyk.jpg: Adobe CMYK, fixed by /Decode", 305, 330),
];

foreach (var (file, caption, x, y) in jpegs)
{
    PdfImage jpeg = PdfImage.FromJpeg(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", file)));
    content.DrawImage(jpeg, x, y, 240, 160);
    Label(x, y - 14, caption);
}

// The same file loaded three more times, as code that loads images per page would do. Each call
// makes a new PdfImage, but identical images are stored once: all of these draw the same /Im1.
for (int i = 0; i < 3; i++)
{
    PdfImage again = PdfImage.FromJpeg(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", "scene.jpg")));
    content.DrawImage(again, 50 + (i * 170), 150, 150, 100);
}

Label(50, 136, "scene.jpg loaded three more times: new PdfImage objects, still stored once in the file");

// ---------------------------------------------------------------- page 3: PNG files

// The same scene as PNG. Without transparency or interlacing, a PNG's compressed data goes into
// the PDF unchanged (FlateDecode with the PNG predictor), even at 16 bits or as a 4-bit palette.
// Interlaced and transparent ones are decoded first.
page = document.AddPage(PageSize.A4);
content = page.Content;
Label(50, 800, "PdfOmnibus images: PNG files", StandardFont.HelveticaBold, 16);

(string File, string Caption, double X, double Y)[] pngs =
[
    ("scene.png", "scene.png: RGB 8-bit, unchanged", 50, 560),
    ("scene-palette.png", "scene-palette.png: 16 colors, 4-bit, unchanged", 305, 560),
    ("scene-gray16.png", "scene-gray16.png: gray 16-bit, unchanged", 50, 330),
    ("scene-interlaced.png", "scene-interlaced.png: interlaced, decoded", 305, 330),
];

foreach (var (file, caption, x, y) in pngs)
{
    PdfImage image = PdfImage.FromPng(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", file)));
    content.DrawImage(image, x, y, 240, 160);
    Label(x, y - 14, caption);
}

// Transparency: each PNG drawn over a checkerboard, which shows through where the PNG is transparent.
// The alpha becomes a soft mask: a second, gray image the first one points to with /SMask.
PdfImage faded = PdfImage.FromPng(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", "scene-alpha.png")));
PdfImage badge = PdfImage.FromPng(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", "badge.png")));

Checkerboard(50, 100, 240, 160);
content.DrawImage(faded, 50, 100, 240, 160);
Label(50, 86, "scene-alpha.png: RGBA, alpha as a soft mask");

Checkerboard(305, 100, 240, 160);
content.DrawImage(badge, 365, 120, 120, 120);
Label(305, 86, "badge.png: palette with tRNS, soft mask");

string path = Path.GetFullPath("images.pdf");
document.Save(path);
Console.WriteLine($"Wrote {path}");

void Label(double x, double y, string text, StandardFont font = StandardFont.Helvetica, double size = 9) =>
    content.BeginText().SetFont(font, size).SetTextMatrix(1, 0, 0, 1, x, y).ShowText(text).EndText();

// Light and dark 20-point squares, the usual way to show transparency.
void Checkerboard(double x, double y, double width, double height)
{
    content.SaveState().SetFillColor(Color.Gray(0.95)).Rectangle(x, y, width, height).Fill().SetFillColor(Color.Gray(0.78));
    for (int row = 0; row < height / 20; row++)
    {
        for (int column = row % 2; column < width / 20; column += 2)
        {
            content.Rectangle(x + (column * 20), y + (row * 20), 20, 20);
        }
    }

    content.Fill().RestoreState();
}
