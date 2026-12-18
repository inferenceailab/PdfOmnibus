using PdfOmnibus.Fonts;
using PdfOmnibus.Html;

namespace Snippets;

/// <summary>The examples of docs/site/guide/html.md.</summary>
public static class HtmlGuide
{
    public static void Run()
    {
        #region render
        // A template on disk: its stylesheets, images and fonts resolve against its folder.
        byte[] pdf = HtmlRenderer.RenderFile("invoice.html");
        File.WriteAllBytes("invoice-html.pdf", pdf);

        // HTML made in code: relative URLs resolve against the base URI.
        string html = "<h1>Hello</h1><p>From <b>HTML</b> to PDF.</p>";
        File.WriteAllBytes("hello-html.pdf", HtmlRenderer.Render(html));
        #endregion

        #region options
        var options = new HtmlRenderOptions
        {
            BaseUri = new Uri(Path.GetFullPath("templates") + Path.DirectorySeparatorChar), // images, stylesheets, fonts
            Fonts = [new FontRegistry().AddFile("Liberation Sans", FontStyle.Regular, "LiberationSans-Regular.ttf")],
            PageSize = (612, 792), // US Letter, unless the document's @page says otherwise
            StyleSheets = ["body { font-family: 'Liberation Sans' }"], // after the document's own
            Warning = warning => Console.WriteLine($"warning: {warning}"),
        };
        File.WriteAllBytes("hello-letter.pdf", HtmlRenderer.Render(html, options));
        #endregion

        #region resources
        // Resources from your own store, by URL; null leaves one out. `_ => null` reads no file at all.
        var assets = new Dictionary<string, byte[]> { ["https://assets.example/brand.css"] = "h1 { color: navy }"u8.ToArray() };
        var fromStore = new HtmlRenderOptions
        {
            BaseUri = new Uri("https://assets.example/"),
            LoadResource = uri => assets.GetValueOrDefault(uri.AbsoluteUri),
        };
        File.WriteAllBytes("hello-store.pdf", HtmlRenderer.Render("<link rel=stylesheet href=brand.css>" + html, fromStore));
        #endregion

        #region refused
        try
        {
            HtmlRenderer.Render("<div style='display: flex'>…</div>");
        }
        catch (HtmlException error)
        {
            Console.WriteLine(error.Message); // display: flex isn't supported (at /html/body/div): ...
        }
        #endregion
    }
}
