using PdfOmnibus.Html.Parsing;

namespace PdfOmnibus.Html;

/// <summary>How a document's type asked to be laid out (WHATWG HTML, 13.2.6.4.1): standards, or as old browsers did.</summary>
public enum HtmlQuirksMode
{
    /// <summary>No quirks: &lt;!DOCTYPE html&gt;.</summary>
    NoQuirks,

    /// <summary>The few quirks of XHTML 1.0 transitional and frameset documents.</summary>
    LimitedQuirks,

    /// <summary>Quirks: no document type, or an old one.</summary>
    Quirks,
}

/// <summary>
/// A parsed HTML document: the tree a browser builds from the same text (WHATWG HTML, 13.2), whatever was left out
/// or misnested, with SVG and MathML inside it in their own namespaces.
/// </summary>
public sealed class HtmlDocument : HtmlNode
{
    internal HtmlDocument()
    {
    }

    /// <summary>The quirks mode its document type chose.</summary>
    public HtmlQuirksMode QuirksMode { get; internal set; }

    /// <summary>The parse errors met, by the standard's names ("duplicate-attribute", ...); the tree is built anyway.</summary>
    public IReadOnlyList<string> Errors { get; internal set; } = [];

    /// <summary>The document type, or null.</summary>
    public HtmlDocumentType? Doctype => Children.OfType<HtmlDocumentType>().FirstOrDefault();

    /// <summary>The html element.</summary>
    public HtmlElement? DocumentElement => Children.OfType<HtmlElement>().FirstOrDefault();

    /// <summary>The head element.</summary>
    public HtmlElement? Head => DocumentElement?.Children.OfType<HtmlElement>().FirstOrDefault(e => e.Is("head"));

    /// <summary>The body element (or the frameset of a frameset document).</summary>
    public HtmlElement? Body => DocumentElement?.Children.OfType<HtmlElement>().FirstOrDefault(e => e.Is("body") || e.Is("frameset"));

    /// <summary>The title element's text, its white space collapsed, or null without one.</summary>
    public string? Title => Descendants().FirstOrDefault(e => e.Is("title")) is { } title
        ? string.Join(' ', title.TextContent.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries))
        : null;

    /// <summary>Parses HTML text as a browser does: never fails, whatever the markup.</summary>
    public static HtmlDocument Parse(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return HtmlTreeBuilder.Parse(html);
    }

    /// <summary>The first element with that id, in document order.</summary>
    public HtmlElement? GetElementById(string id) => Descendants().FirstOrDefault(e => e.Id == id);
}
