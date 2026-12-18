using System.Globalization;
using System.Text;
using PdfOmnibus.Fo;
using PdfOmnibus.Fonts;
using PdfOmnibus.Html.Layout;

namespace PdfOmnibus.Html;

/// <summary>How <see cref="HtmlRenderer"/> renders: where the document's resources are, fonts, pages and output.</summary>
public sealed record HtmlRenderOptions
{
    /// <summary>
    /// What the document's relative URLs (stylesheets, images, fonts) resolve against. Null, the default: a rendered
    /// file's own folder, else the current directory. A <c>&lt;base href&gt;</c> in the document takes precedence.
    /// </summary>
    public Uri? BaseUri { get; init; }

    /// <summary>
    /// Where fonts are found after the document's <c>@font-face</c> ones, in order. Null, the default, for the fonts
    /// installed on the machine.
    /// </summary>
    public IReadOnlyList<IFontResolver>? Fonts { get; init; }

    /// <summary>
    /// The page size when the document's <c>@page</c> rules don't give one, in points. Null, the default: A4, as
    /// WeasyPrint has it.
    /// </summary>
    public (double Width, double Height)? PageSize { get; init; }

    /// <summary>Stylesheets applied after the document's own, which they override: CSS text.</summary>
    public IReadOnlyList<string> StyleSheets { get; init; } = [];

    /// <summary>
    /// Reads a stylesheet that a <c>&lt;link&gt;</c> or <c>@import</c> names, or returns null to leave it out. Null, the
    /// default, reads local files and leaves out the rest: PdfOmnibus doesn't fetch from the web on its own.
    /// </summary>
    public Func<Uri, string?>? LoadStyleSheet { get; init; }

    /// <summary>
    /// Reads what the document names by URL, given its absolute URL: images, <c>@font-face</c> fonts, and stylesheets
    /// unless <see cref="LoadStyleSheet"/> reads those. Returns null to leave a resource out: an image left out stops
    /// the render, a font or stylesheet left out is a warning or skipped. Null, the default, reads local files and
    /// leaves out the rest. data: URLs don't go through it. It takes the place of the formatting options' own
    /// <see cref="FoOptions.LoadResource"/>.
    /// </summary>
    /// <example>Rendering HTML you don't trust on a server, where a local file could be the server's own:
    /// <code>new HtmlRenderOptions { LoadResource = _ =&gt; null }  // no file is read</code></example>
    public Func<Uri, byte[]?>? LoadResource { get; init; }

    /// <summary>
    /// What the formatter leaves open: the generic font families (<see cref="FoOptions.GenericFamilies"/>), kerning,
    /// image resolution. The CSS layout options (<see cref="FoOptions.CssMargins"/> and the others) are on whatever
    /// these say.
    /// </summary>
    public FoOptions Formatting { get; init; } = new();

    /// <summary>The version the PDF's header declares (<see cref="PdfDocument.Version"/>). Default 1.7.</summary>
    public string PdfVersion { get; init; } = "1.7";

    /// <summary>Whether page content is compressed (<see cref="PdfDocument.CompressContent"/>). Default true.</summary>
    public bool CompressContent { get; init; } = true;

    /// <summary>Called with each warning: what was left out or stood in for something. Null to ignore them.</summary>
    public Action<string>? Warning { get; init; }
}

/// <summary>
/// HTML and CSS in, PDF out, in one call: a document parsed as browsers parse it, styled by its stylesheets, laid out
/// for print as CSS paged media says, as WeasyPrint lays it out (ADR 0005).
/// </summary>
/// <example><code>
/// byte[] pdf = HtmlRenderer.RenderFile("templates/invoice.html");
/// byte[] report = HtmlRenderer.Render(html, new HtmlRenderOptions { BaseUri = new Uri("file:///srv/templates/") });
/// </code></example>
/// <remarks>
/// <para>What PdfOmnibus lays out: blocks and their box model, inline text, lists, tables, images (files and data: URLs) and
/// inline SVG, links, generated content and counters, pages with margin boxes, running headers and page numbers,
/// fixed boxes, fonts from <c>@font-face</c>. Flexbox, grid, floats and absolute positioning are refused with an
/// <see cref="HtmlException"/> that names them and the element.</para>
/// <para>Calls may run in parallel. Installed fonts are indexed once.</para>
/// </remarks>
public static class HtmlRenderer
{
    private static readonly Lazy<SystemFontResolver> InstalledFonts = new(() => new SystemFontResolver());

    /// <summary>Renders HTML text to the bytes of a PDF file.</summary>
    /// <param name="html">The document.</param>
    /// <param name="options">How to render; null for the defaults.</param>
    /// <exception cref="HtmlException">An unsupported layout (flexbox, grid, floats, absolute positioning,
    /// transforms or multiple columns), or an image PdfOmnibus can't read.</exception>
    /// <exception cref="FoException">An image or graphic can't be read.</exception>
    public static byte[] Render(string html, HtmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        using var output = new MemoryStream();
        Render(HtmlDocument.Parse(html), output, options);
        return output.ToArray();
    }

    /// <summary>Renders HTML from a stream (UTF-8, or as its byte order mark says), writing the PDF file to <paramref name="output"/>.</summary>
    /// <inheritdoc cref="Render(string, HtmlRenderOptions?)"/>
    public static void Render(Stream html, Stream output, HtmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(output);
        using var reader = new StreamReader(html, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1024, leaveOpen: true);
        Render(HtmlDocument.Parse(reader.ReadToEnd()), output, options);
    }

    /// <summary>Renders an HTML file to the bytes of a PDF file; its relative URLs resolve against its folder unless the options say otherwise.</summary>
    /// <param name="path">The HTML file.</param>
    /// <param name="options">How to render; null for the defaults.</param>
    /// <exception cref="FileNotFoundException">The file isn't there.</exception>
    /// <inheritdoc cref="Render(string, HtmlRenderOptions?)" path="/exception"/>
    public static byte[] RenderFile(string path, HtmlRenderOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"The HTML file isn't there: {full}", full);
        }

        options ??= new HtmlRenderOptions();
        options = options.BaseUri is null ? options with { BaseUri = new Uri(full) } : options;
        using var input = File.OpenRead(full);
        using var output = new MemoryStream();
        Render(input, output, options);
        return output.ToArray();
    }

    /// <summary>Renders a parsed document, writing the PDF file to <paramref name="output"/>.</summary>
    /// <inheritdoc cref="Render(string, HtmlRenderOptions?)"/>
    public static void Render(HtmlDocument document, Stream output, HtmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        options ??= new HtmlRenderOptions();
        var pdf = new PdfDocument { Version = options.PdfVersion, CompressContent = options.CompressContent };
        Render(document, pdf, options);
        pdf.Save(output);
    }

    /// <summary>Renders a parsed document as pages of a PDF document being built: added after its pages, with its title and other information.</summary>
    /// <param name="document">The document.</param>
    /// <param name="output">The PDF document the pages are added to.</param>
    /// <param name="options">How to render; null for the defaults.</param>
    /// <returns>The pages added.</returns>
    /// <inheritdoc cref="Render(string, HtmlRenderOptions?)" path="/exception"/>
    public static IReadOnlyList<PdfPage> Render(HtmlDocument document, PdfDocument output, HtmlRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new HtmlRenderOptions();
        Uri location = options.BaseUri ?? new Uri(Path.GetFullPath(".") + Path.DirectorySeparatorChar);
        string[] before = options.PageSize is { } size
            ? [string.Create(CultureInfo.InvariantCulture, $"@page {{ size: {size.Width}pt {size.Height}pt }}")]
            : [];
        Func<Uri, byte[]?>? load = options.LoadResource ?? options.Formatting.LoadResource;
        Func<Uri, string?> styleSheets = options.LoadStyleSheet ?? (load is null ? LocalStyleSheet : uri => load(uri) is { } data ? Text(data) : null);
        FoOptions formatting = options.Formatting with { LoadResource = load };
        FoDocument fo = HtmlLayout.Build(document, location, styleSheets, formatting, out IFontResolver faces, before, options.StyleSheets);
        var formatter = new FoFormatter(fo, [faces, .. options.Fonts ?? [InstalledFonts.Value]]);
        IReadOnlyList<PdfPage> pages = formatter.Format(output);
        if (options.Warning is { } warn)
        {
            foreach (string warning in formatter.Warnings)
            {
                warn(warning);
            }
        }

        return pages;
    }

    // A stylesheet from a local file; anything else is left out.
    private static string? LocalStyleSheet(Uri uri) => uri.IsFile && File.Exists(uri.LocalPath) ? File.ReadAllText(uri.LocalPath) : null;

    // A stylesheet's bytes as text: UTF-8, or the encoding its byte order mark names, as File.ReadAllText reads it.
    private static string Text(byte[] data)
    {
        using var reader = new StreamReader(new MemoryStream(data), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
