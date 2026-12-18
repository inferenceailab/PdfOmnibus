using System.Collections.Concurrent;
using System.Xml;
using System.Xml.Xsl;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Fo;

/// <summary>How <see cref="FoRenderer"/> renders: the formatter's defaults, fonts, stylesheet parameters and output.</summary>
public sealed record FoRenderOptions
{
    /// <summary>What XSL-FO leaves to the formatter: default font, sizes, colors as gray, kerning, the image folder.</summary>
    public FoOptions Formatting { get; init; } = new();

    /// <summary>Where fonts are found, in order. Null, the default, for the fonts installed on the machine.</summary>
    public IReadOnlyList<IFontResolver>? Fonts { get; init; }

    /// <summary>The stylesheet's parameters, if any.</summary>
    public XsltArgumentList? Parameters { get; init; }

    /// <summary>The version the PDF's header declares (<see cref="PdfDocument.Version"/>). Default 1.7.</summary>
    public string PdfVersion { get; init; } = "1.7";

    /// <summary>Whether page content is compressed (<see cref="PdfDocument.CompressContent"/>). Default true.</summary>
    public bool CompressContent { get; init; } = true;

    /// <summary>Called with each warning: what was left out or stood in for something. Null to ignore them.</summary>
    public Action<string>? Warning { get; init; }

    /// <summary>
    /// Settings for replacing Antenna House Formatter in a service. They match its .NET API's
    /// <c>PdfVersion = 1</c> (PDF 1.4), <c>PdfEmbedAllFontsEx = 2</c>, <c>PdfRGBConversion = 3</c> (colors as gray) and
    /// <c>PdfCompressContentStream = true</c>: the same PDF settings, fonts found on the machine and embedded.
    /// </summary>
    public static FoRenderOptions AntennaHouseService { get; } = new()
    {
        Formatting = new FoOptions { Grayscale = true },
        PdfVersion = "1.4",
    };
}

/// <summary>
/// XML and an XSLT stylesheet in, PDF out, in one call, to replace Antenna House Formatter or
/// Apache FOP. Stylesheets are compiled once and kept until their file or a local dependency changes;
/// installed fonts are indexed once.
/// </summary>
/// <example><code>
/// byte[] pdf = FoRenderer.Render(File.ReadAllBytes("order.xml"), "xsl/invoice.xsl", FoRenderOptions.AntennaHouseService);
/// </code></example>
/// <remarks>
/// Relative image paths in the formatted document resolve against <see cref="FoOptions.BaseDirectory"/>: by default
/// the current directory, as Antenna House resolves them when it is given streams. Calls may run in parallel.
/// </remarks>
public static class FoRenderer
{
    private static readonly ConcurrentDictionary<string, (FileStamp[] Files, XslCompiledTransform Transform)> Stylesheets =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal); // paths as the file system compares them
    private static readonly Lazy<SystemFontResolver> InstalledFonts = new(() => new SystemFontResolver());

    /// <summary>Renders XML through a stylesheet to the bytes of a PDF file.</summary>
    /// <param name="xml">The document.</param>
    /// <param name="stylesheetPath">The XSLT stylesheet: its imports and includes resolve against its folder.</param>
    /// <param name="options">How to render; null for the defaults.</param>
    /// <exception cref="FileNotFoundException">The stylesheet isn't there.</exception>
    /// <exception cref="XsltException">The stylesheet doesn't compile or fails.</exception>
    /// <exception cref="FoException">The result isn't XSL-FO PdfOmnibus can format, or an image can't be read.</exception>
    public static byte[] Render(byte[] xml, string stylesheetPath, FoRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        using var input = new MemoryStream(xml, writable: false);
        using var output = new MemoryStream();
        Render(input, stylesheetPath, output, options);
        return output.ToArray();
    }

    /// <summary>Renders XML through a stylesheet, writing the PDF file to <paramref name="output"/>.</summary>
    /// <inheritdoc cref="Render(byte[], string, FoRenderOptions?)"/>
    public static void Render(Stream xml, string stylesheetPath, Stream output, FoRenderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        ArgumentNullException.ThrowIfNull(stylesheetPath);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new FoRenderOptions();
        FoDocument fo = FoDocument.Transform(xml, Stylesheet(stylesheetPath), options.Parameters, options.Formatting);
        var pdf = new PdfDocument { Version = options.PdfVersion, CompressContent = options.CompressContent };
        var formatter = new FoFormatter(fo, options.Fonts ?? [InstalledFonts.Value]);
        formatter.Format(pdf);
        pdf.Save(output);
        if (options.Warning is { } warn)
        {
            foreach (string warning in formatter.Warnings)
            {
                warn(warning);
            }
        }
    }

    private sealed record FileStamp(string Path, DateTime Written, long Length)
    {
        public bool Current()
        {
            var file = new FileInfo(Path);
            return file.Exists && file.LastWriteTimeUtc == Written && file.Length == Length;
        }
    }

    // Let the XSLT compiler resolve relative and nested xsl:include / xsl:import references. Only local
    // dependencies have a file stamp we can check on the next render.
    private sealed class StylesheetResolver : XmlUrlResolver
    {
        public List<FileStamp> Files { get; } = [];
        public bool Cacheable { get; private set; } = true;

        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (absoluteUri.IsFile)
            {
                var file = new FileInfo(absoluteUri.LocalPath);
                Files.Add(new FileStamp(file.FullName, file.LastWriteTimeUtc, file.Length));
            }
            else
            {
                Cacheable = false;
            }

            return base.GetEntity(absoluteUri, role, ofObjectToReturn)!;
        }
    }

    // The compiled stylesheet, compiled again when any file it uses has changed.
    private static XslCompiledTransform Stylesheet(string path)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"The stylesheet isn't there: {full}", full);
        }

        if (Stylesheets.TryGetValue(full, out var cached) && cached.Files.All(file => file.Current()))
        {
            return cached.Transform;
        }

        var main = new FileInfo(full);
        var root = new FileStamp(full, main.LastWriteTimeUtc, main.Length);
        var resolver = new StylesheetResolver();
        var transform = new XslCompiledTransform();
        transform.Load(full, XsltSettings.Default, resolver);
        if (resolver.Cacheable)
        {
            Stylesheets[full] = ([root, .. resolver.Files], transform);
        }

        return transform;
    }
}
