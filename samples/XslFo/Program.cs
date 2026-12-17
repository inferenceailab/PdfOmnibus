// An invoice and a report from XML through XSLT stylesheets, as a service that used Antenna House Formatter or Apache
// FOP renders them: `dotnet run --project samples/XslFo` writes invoice-fo.pdf and report-fo.pdf. The report shows what
// reports use beyond an invoice: bookmarks, a linked table of contents, running headers from markers, footnotes,
// lists, and a table whose groups span rows, with a footer. The order, the report and the company are made up.
using PdfOmnibus.Fo;

string assets = Path.Combine(AppContext.BaseDirectory, "assets");
var options = new FoRenderOptions
{
    Formatting = new FoOptions { BaseDirectory = assets }, // where url(badge.png) is found
    Warning = warning => Console.WriteLine($"warning: {warning}"),
};

byte[] pdf = FoRenderer.Render(File.ReadAllBytes(Path.Combine(assets, "order.xml")), Path.Combine(assets, "invoice.xsl"), options);
File.WriteAllBytes("invoice-fo.pdf", pdf);
Console.WriteLine($"Wrote invoice-fo.pdf ({pdf.Length:N0} bytes)");

byte[] report = FoRenderer.Render(File.ReadAllBytes(Path.Combine(assets, "report.xml")), Path.Combine(assets, "report.xsl"), options);
File.WriteAllBytes("report-fo.pdf", report);
File.WriteAllLines("report-fo.expected-text.txt", ["Quarterly report", "Sales by line", "Total", "[1] Compared with the third quarter of 2025"]);
Console.WriteLine($"Wrote report-fo.pdf ({report.Length:N0} bytes)");
