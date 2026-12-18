using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Images;

namespace Snippets;

/// <summary>The examples of docs/site/guide/images.md.</summary>
internal static class Images
{
    public static void Run()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);

        #region files
        // JPEG goes into the PDF unchanged; PNG is decoded, its transparency kept as a soft mask.
        PdfImage photo = PdfImage.FromJpeg(File.ReadAllBytes("scene-gray.jpg"));
        PdfImage badge = PdfImage.FromPng(File.ReadAllBytes("badge.png"));

        // x and y of the bottom-left corner, then the size on the page: any size, whatever the pixels.
        page.Content.DrawImage(photo, 72, page.Height - 272, 300, 200);
        page.Content.DrawImage(badge, 400, page.Height - 172, 100, 100);
        #endregion

        #region pixels
        // Raw pixels: 2 × 2 RGB, three bytes each, top row first. Drawn twice, stored once.
        byte[] pixels = [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255];
        PdfImage checker = PdfImage.FromPixels(2, 2, DeviceColorSpace.DeviceRgb, pixels);
        page.Content.DrawImage(checker, 72, 300, 100, 100);
        page.Content.DrawImage(checker, 200, 300, 50, 50);
        #endregion

        #region gray
        // For a page printed in black and white: a third of the raw bytes, and the transparency stays.
        page.Content.DrawImage(checker.ToGrayscale(), 300, 300, 100, 100);
        page.Content.DrawImage(badge.ToGrayscale(), 420, 300, 100, 100);
        #endregion

        document.Save("images.pdf");
    }
}
