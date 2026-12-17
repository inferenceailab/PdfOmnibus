// A .NET Framework 4.8 program that makes PDFs with PdfOmnibus directly: an invoice from HTML, and a page
// drawn with code, encrypted. The same calls as on .NET 10, in the same files; they go to the current directory.
//   DirectApp.exe
using System;
using PdfOmnibus;
using PdfOmnibus.Html;
using PdfOmnibus.Layout;
using PdfOmnibus.Security;

namespace DirectApp;

internal static class Program
{
    private static void Main()
    {
        #region use
        // HTML and CSS, laid out with the fonts installed on the machine; images and stylesheets next to the program.
        byte[] invoice = HtmlRenderer.Render(
            "<h1>Invoice 2026-0117</h1><p>Café Lumière, Rue de l'Église 4, Genève</p><p><b>Total: EUR 72.50</b></p>",
            new HtmlRenderOptions { BaseUri = new Uri(AppDomain.CurrentDomain.BaseDirectory) });
        System.IO.File.WriteAllBytes("direct-invoice.pdf", invoice);

        // A page drawn with code, with a footer that counts the pages, opened only with a password.
        var document = new PdfDocument();
        document.Compose(PageSize.A4, page =>
        {
            page.Footer().Text(p => $"Page {p.PageNumber} of {p.PageCount}").AlignCenter();
            page.Content().Text("Made on .NET Framework, with PdfOmnibus's netstandard2.0 build.").Bold();
        });
        document.Encryption = new PdfEncryption("reader", "owner", PdfPermissions.Print);
        document.Save("direct-page.pdf");
        #endregion

        string text = PdfDocument.Open("direct-page.pdf", new PdfOpenOptions { Password = "reader" }).Pages[0].ExtractText();
        Console.WriteLine($"{Environment.Version}: direct-invoice.pdf, {PdfDocument.Open(invoice).Pages.Count} page(s); direct-page.pdf: {text.Replace('\n', ' ').Trim()}");
    }
}
