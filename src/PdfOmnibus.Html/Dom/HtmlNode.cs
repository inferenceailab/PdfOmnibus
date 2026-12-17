using System.Text;

namespace PdfOmnibus.Html;

/// <summary>The namespace an element is in (WHATWG HTML, 13.2.6.5): HTML's, or SVG's and MathML's, which HTML embeds.</summary>
public enum HtmlNamespace
{
    /// <summary>http://www.w3.org/1999/xhtml</summary>
    Html,

    /// <summary>http://www.w3.org/2000/svg</summary>
    Svg,

    /// <summary>http://www.w3.org/1998/Math/MathML</summary>
    MathML,
}

/// <summary>A node of a parsed document: an element, text, a comment, or the document type.</summary>
public abstract class HtmlNode
{
    private readonly List<HtmlNode> _children = [];

    /// <summary>The node this one is a child of; null for the document, and for a node not in a tree.</summary>
    public HtmlNode? Parent { get; private set; }

    /// <summary>The children, in document order.</summary>
    public IReadOnlyList<HtmlNode> Children => _children;

    /// <summary>The text of this node and every node below it, in document order, as the DOM's textContent gives it.</summary>
    public virtual string TextContent
    {
        get
        {
            var text = new StringBuilder();
            Collect(this, text);
            return text.ToString();

            static void Collect(HtmlNode node, StringBuilder text)
            {
                foreach (HtmlNode child in node._children)
                {
                    if (child is HtmlText t)
                    {
                        text.Append(t.Data);
                    }
                    else if (child is HtmlElement)
                    {
                        Collect(child, text);
                    }
                }
            }
        }
    }

    /// <summary>The elements below this node, in document order.</summary>
    public IEnumerable<HtmlElement> Descendants()
    {
        foreach (HtmlNode child in _children)
        {
            if (child is HtmlElement element)
            {
                yield return element;
                foreach (HtmlElement below in element.Descendants())
                {
                    yield return below;
                }
            }
        }
    }

    internal void Append(HtmlNode child)
    {
        child.Parent?.Remove(child);
        child.Parent = this;
        _children.Add(child);
    }

    internal void InsertBefore(HtmlNode child, HtmlNode? reference)
    {
        child.Parent?.Remove(child);
        int index = reference is null ? -1 : _children.IndexOf(reference);
        child.Parent = this;
        if (index < 0)
        {
            _children.Add(child);
        }
        else
        {
            _children.Insert(index, child);
        }
    }

    internal void Remove(HtmlNode child)
    {
        if (_children.Remove(child))
        {
            child.Parent = null;
        }
    }

    // The child just before `reference`, or the last child when reference is null: where a character goes.
    internal HtmlNode? Before(HtmlNode? reference)
    {
        if (reference is null)
        {
            return _children.Count > 0 ? _children[^1] : null;
        }

        int index = _children.IndexOf(reference);
        return index > 0 ? _children[index - 1] : null;
    }
}

/// <summary>An attribute: its name, lowercase for HTML; the namespace prefix of an SVG or MathML one (xlink, xml, xmlns).</summary>
public sealed record HtmlAttribute(string Name, string Value, string? Prefix = null)
{
    /// <summary>The name as written with its prefix: "xlink:href", "class".</summary>
    public string QualifiedName => Prefix is null ? Name : $"{Prefix}:{Name}";
}

/// <summary>An element: its name, namespace and attributes, and its children.</summary>
public sealed class HtmlElement : HtmlNode
{
    private readonly List<HtmlAttribute> _attributes;

    internal HtmlElement(string name, HtmlNamespace ns, IEnumerable<HtmlAttribute> attributes)
    {
        Name = name;
        Namespace = ns;
        _attributes = [.. attributes];
        if (ns == HtmlNamespace.Html && name == "template")
        {
            Content = new HtmlDocumentFragment();
        }
    }

    /// <summary>The local name: lowercase for HTML elements, as SVG writes it for SVG ones ("foreignObject").</summary>
    public string Name { get; }

    /// <summary>The namespace.</summary>
    public HtmlNamespace Namespace { get; }

    /// <summary>The attributes, in the order they were written; a repeated one keeps its first value.</summary>
    public IReadOnlyList<HtmlAttribute> Attributes => _attributes;

    /// <summary>A template's content (4.12.3): its children don't belong to the document.</summary>
    public HtmlDocumentFragment? Content { get; }

    /// <summary>The id attribute, or null.</summary>
    public string? Id => GetAttribute("id");

    /// <summary>The classes of the class attribute.</summary>
    public IReadOnlyList<string> Classes => (GetAttribute("class") ?? "").Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The value of an attribute without a prefix, or null.</summary>
    public string? GetAttribute(string name) => _attributes.Find(a => a.Prefix is null && a.Name == name)?.Value;

    /// <summary>Whether an element is the HTML one of that name.</summary>
    public bool Is(string name) => Namespace == HtmlNamespace.Html && Name == name;

    internal void AddMissing(IEnumerable<HtmlAttribute> attributes)
    {
        foreach (HtmlAttribute attribute in attributes)
        {
            if (!_attributes.Exists(a => a.QualifiedName == attribute.QualifiedName))
            {
                _attributes.Add(attribute);
            }
        }
    }

    /// <inheritdoc/>
    public override string ToString() => $"<{Name}>";
}

/// <summary>A run of text.</summary>
public sealed class HtmlText : HtmlNode
{
    private readonly StringBuilder _data;

    internal HtmlText(string data) => _data = new StringBuilder(data);

    /// <summary>The text.</summary>
    public string Data => _data.ToString();

    /// <inheritdoc/>
    public override string TextContent => Data;

    internal void Add(string data) => _data.Append(data);
}

/// <summary>A comment.</summary>
public sealed class HtmlComment(string data) : HtmlNode
{
    /// <summary>The comment's text.</summary>
    public string Data { get; } = data;

    /// <inheritdoc/>
    public override string TextContent => "";
}

/// <summary>The document type: &lt;!DOCTYPE html&gt; has the name "html" and no identifiers.</summary>
public sealed class HtmlDocumentType(string name, string? publicId, string? systemId) : HtmlNode
{
    /// <summary>The name, lowercase.</summary>
    public string Name { get; } = name;

    /// <summary>The public identifier, or null.</summary>
    public string? PublicId { get; } = publicId;

    /// <summary>The system identifier, or null.</summary>
    public string? SystemId { get; } = systemId;

    /// <inheritdoc/>
    public override string TextContent => "";
}

/// <summary>Nodes that belong to no document: a template's content.</summary>
public sealed class HtmlDocumentFragment : HtmlNode
{
}
