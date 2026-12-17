using System.Text;
using System.Xml;
using System.Xml.Xsl;
using PdfOmnibus;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Html;

namespace PdfWorker;

/// <summary>Writes the documents of a request: one PdfOmnibus call each, with the fonts installed on the machine.</summary>
internal static class Documents
{
    private static readonly Lazy<SystemFontResolver> InstalledFonts = new(() => new SystemFontResolver());

    // Stylesheets compiled once per request, for a batch of documents through the same one.
    private static readonly Dictionary<string, XslCompiledTransform> Stylesheets = new(StringComparer.OrdinalIgnoreCase);

    public static DocumentResult Make(DocumentRequest request)
    {
        var pdf = new PdfDocument();
        var warnings = new List<string>();
        int pages = request.Kind switch
        {
            "html" => Html(request, pdf, warnings),
            "fo" => Fo(request, pdf, warnings),
            _ => Merge(request, pdf),
        };

        string output = Path.GetFullPath(request.Output!);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        pdf.Save(output); // through a file next to it, so a reader never sees half a PDF
        return new DocumentResult(output, pages, warnings);
    }

    // HTML and CSS, laid out as WeasyPrint lays it out; relative URLs resolve against the file's folder or BaseDirectory.
    private static int Html(DocumentRequest request, PdfDocument pdf, List<string> warnings)
    {
        string html = request.Input is { } path ? File.ReadAllText(Existing(path)) : request.Text!;
        var options = new HtmlRenderOptions { BaseUri = new Uri(BaseDirectory(request) + Path.DirectorySeparatorChar), Warning = warnings.Add };
        return HtmlRenderer.Render(HtmlDocument.Parse(html), pdf, options).Count;
    }

    // XSL-FO, or XML through an XSLT stylesheet; images resolve against the file's folder or BaseDirectory.
    private static int Fo(DocumentRequest request, PdfDocument pdf, List<string> warnings)
    {
        var options = new FoOptions { BaseDirectory = BaseDirectory(request) };
        using Stream input = request.Input is { } path ? File.OpenRead(Existing(path)) : new MemoryStream(Encoding.UTF8.GetBytes(request.Text!));
        FoDocument fo = request.Stylesheet is { } stylesheet
            ? FoDocument.Transform(input, Stylesheet(stylesheet), options: options)
            : FoDocument.Load(input, options);
        var formatter = new FoFormatter(fo, InstalledFonts.Value);
        int pages = formatter.Format(pdf).Count;
        warnings.AddRange(formatter.Warnings);
        return pages;
    }

    private static int Merge(DocumentRequest request, PdfDocument pdf)
    {
        foreach (string input in request.Inputs!)
        {
            pdf.ImportPages(PdfDocument.Open(Existing(input)).Pages);
        }

        return pdf.Pages.Count;
    }

    private static XslCompiledTransform Stylesheet(string path)
    {
        string full = Existing(path);
        if (!Stylesheets.TryGetValue(full, out XslCompiledTransform? transform))
        {
            transform = new XslCompiledTransform();
            transform.Load(full, XsltSettings.Default, new XmlUrlResolver()); // xsl:import and xsl:include next to it
            Stylesheets[full] = transform;
        }

        return transform;
    }

    private static string BaseDirectory(DocumentRequest request) => Path.GetFullPath(
        request.BaseDirectory ?? (request.Input is { } input ? Path.GetDirectoryName(Path.GetFullPath(input))! : "."));

    private static string Existing(string path)
    {
        string full = Path.GetFullPath(path);
        return File.Exists(full) ? full : throw new FileNotFoundException($"{full} isn't there.", full);
    }
}
