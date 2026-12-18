using System.Xml.Xsl;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;

namespace Snippets;

/// <summary>The examples of docs/site/guide/xsl-fo.md.</summary>
public static class XslFoGuide
{
    public static void Run()
    {
        #region render
        // An order and a stylesheet that turns it into an invoice: one call, PDF bytes back.
        byte[] pdf = FoRenderer.Render(File.ReadAllBytes("order.xml"), "invoice.xsl");
        File.WriteAllBytes("invoice-fo.pdf", pdf);
        #endregion

        #region options
        var parameters = new XsltArgumentList();
        parameters.AddParam("copy", "", "Duplicate");
        var options = new FoRenderOptions
        {
            Formatting = new FoOptions { BaseDirectory = ".", Grayscale = true, FontSize = 9 }, // images, gray, the default size
            Fonts = [new FontRegistry().AddFile("Liberation Sans", FontStyle.Regular, "LiberationSans-Regular.ttf"), new SystemFontResolver()],
            Parameters = parameters,
            PdfVersion = "1.4",
            Warning = warning => Console.WriteLine($"warning: {warning}"),
        };
        File.WriteAllBytes("invoice-gray.pdf", FoRenderer.Render(File.ReadAllBytes("order.xml"), "invoice.xsl", options));
        #endregion

        #region service
        // Settings a service rendering with Antenna House Formatter's .NET API had: PDF 1.4, fonts embedded, colors as gray.
        byte[] same = FoRenderer.Render(File.ReadAllBytes("order.xml"), "invoice.xsl", FoRenderOptions.AntennaHouseService);
        #endregion
        File.WriteAllBytes("invoice-service.pdf", same);

        #region steps
        // The steps one by one: transform, look at the formatting objects, format into a document of your own.
        FoDocument fo = FoDocument.Transform(File.OpenRead("order.xml"), "invoice.xsl");
        Console.WriteLine($"{fo.Root.Elements.Count()} children of fo:root; {fo.Warnings.Count} warnings");
        var document = new PdfOmnibus.PdfDocument();
        var formatter = new FoFormatter(fo, new SystemFontResolver());
        formatter.Format(document);
        document.Save("invoice-steps.pdf");
        #endregion

        File.WriteAllText("chart.svg", "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 200 100'><path d='M10 80 L60 40 L110 60 L190 20' fill='none' stroke='teal'/><text x='10' y='95'>2026</text></svg>");
        #region svg
        // A page as large as the drawing, its text in the fonts installed.
        var charts = new PdfOmnibus.PdfDocument();
        SvgDrawing chart = SvgDrawing.Load("chart.svg");
        PdfOmnibus.PdfPage page = charts.AddPage(new PdfOmnibus.PageSize(chart.Width, chart.Height));
        chart.Draw(page.Content, new FoFontSelector(charts, new SystemFontResolver()), 0, 0);
        charts.Save("chart.pdf");
        #endregion
    }
}
