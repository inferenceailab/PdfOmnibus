// An invoice and a report from HTML templates, as a service that used WeasyPrint or a browser's print to PDF renders
// them: `dotnet run --project samples/Html` writes invoice-html.pdf and report-html.pdf. The templates are plain HTML
// and CSS: tables, page margins with page numbers, running section titles, a cover page and bookmarks from the
// headings. Their fonts come with them through @font-face. The invoice, the report and the company are made up.
using PdfOmnibus.Html;

string assets = Path.Combine(AppContext.BaseDirectory, "assets");
var options = new HtmlRenderOptions
{
    Fonts = [], // only the templates' own fonts: the same PDF on every machine
    Warning = warning => Console.WriteLine($"warning: {warning}"),
};

foreach (string name in new[] { "invoice", "report" })
{
    byte[] pdf = HtmlRenderer.RenderFile(Path.Combine(assets, $"{name}.html"), options);
    File.WriteAllBytes($"{name}-html.pdf", pdf);
    Console.WriteLine($"Wrote {name}-html.pdf ({pdf.Length:N0} bytes)");
}

// What tools/validate checks the PDFs for: their text, the report's bookmarks and its link.
File.WriteAllLines("invoice-html.expected-text.txt", ["Invoice", "No. 2026-0042", "Total due", "EUR 287.46", "Page 1 of 1"]);
File.WriteAllLines("report-html.expected-text.txt", ["Quarterly report", "Revenue by line", "Services", "Next quarter"]);
File.WriteAllLines("report-html.expected-outline.txt",
    ["Quarterly report", "  Summary", "  Figures", "    Revenue by line", "    Costs", "  Risks", "  Next quarter"]);
File.WriteAllLines("report-html.expected-links.txt", ["https://example.org/annual-report"]);
