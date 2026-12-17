using PdfOmnibus.Objects;

namespace PdfOmnibus.Structure;

/// <summary>
/// The document's logical structure (ISO 32000-1, 14.7, 14.8): a tree of elements, such as headings, paragraphs,
/// lists, tables and figures, in reading order, each owning the content that shows it. Screen readers read a tagged
/// document this way, and text reflows by it. Get it from <see cref="PdfDocument.Structure"/>.
/// </summary>
/// <example><code>
/// PdfStructureElement article = document.Structure.Root.Add("Art");
/// PdfStructureElement heading = article.Add("H1");
/// page.Content.BeginTag(heading).BeginText()...ShowText("Introduction").EndText().EndTag();
/// </code></example>
/// <remarks>
/// <para><b>Elements and content:</b> content is tied to an element by marked content: <c>/P &lt;&lt;/MCID 3&gt;&gt; BDC ... EMC</c>
/// on the page, and MCID 3 in the element's /K (14.7.4). <see cref="Content.ContentBuilder.BeginTag"/> writes both.
/// Content that isn't part of the document's meaning (page numbers, rules, backgrounds) is an artifact:
/// <see cref="Content.ContentBuilder.BeginArtifact"/>.</para>
/// <para><b>Saving:</b> the catalog gets /StructTreeRoot and /MarkInfo /Marked true; each tagged page /StructParents,
/// its key in the parent tree, which maps a page's MCIDs back to their elements (14.7.4.4).</para>
/// <para><b>Types:</b> the standard structure types (14.8.4): Document, Part, Art, Sect, Div; H1 to H6, P; L, LI,
/// Lbl, LBody; Table, TR, TH, TD, THead, TBody, TFoot; Figure, Formula, Caption; Link, Span, Quote, Note, Code.</para>
/// </remarks>
public sealed class PdfStructure
{
    private readonly PdfObjectTable _objects;
    private readonly List<PdfStructureElement> _roots = [];

    // Annotations tagged as elements' content: each gets a /StructParent key after the pages'.
    private readonly List<(PdfDictionary Annotation, PdfReference Element)> _annotations = [];

    internal void AddAnnotation(PdfDictionary annotation, PdfReference element) => _annotations.Add((annotation, element));

    internal PdfStructure(PdfObjectTable objects)
    {
        _objects = objects;
        Dictionary = new PdfDictionary { ["Type"] = new PdfName("StructTreeRoot"), ["K"] = new PdfArray() };
        Reference = objects.Add(Dictionary);
        Root = AddRoot("Document");
    }

    /// <summary>The structure tree root (/StructTreeRoot).</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The document element, which the rest of the tree goes in.</summary>
    public PdfStructureElement Root { get; }

    internal PdfReference Reference { get; }

    private PdfStructureElement AddRoot(string type)
    {
        var element = new PdfStructureElement(_objects, type, Reference, this);
        ((PdfArray)Dictionary["K"]!).Add(element.Reference);
        _roots.Add(element);
        return element;
    }

    /// <summary>
    /// The parent tree (14.7.4.4): for each tagged page, at its /StructParents key, the elements its MCIDs belong to.
    /// Written at every save, from what the pages recorded.
    /// </summary>
    internal void Finish(IReadOnlyList<PdfPage> pages)
    {
        var nums = new PdfArray();
        int key = 0;
        foreach (PdfPage page in pages)
        {
            if (page.MarkedContent.Count == 0)
            {
                continue;
            }

            page.Dictionary["StructParents"] = new PdfInteger(key);
            nums.Add(new PdfInteger(key));
            if (page.ParentTreeEntry is { } entry)
            {
                var array = (PdfArray)_objects.Resolve(entry);
                while (array.Count > 0)
                {
                    array.RemoveAt(array.Count - 1);
                }

                foreach (PdfObject element in page.MarkedContent)
                {
                    array.Add(element);
                }
            }
            else
            {
                page.ParentTreeEntry = _objects.Add(new PdfArray(page.MarkedContent));
            }

            nums.Add(page.ParentTreeEntry);
            key++;
        }

        // An annotation's key maps to its element itself, not to an array (14.7.4.4).
        foreach (var (annotation, element) in _annotations)
        {
            annotation["StructParent"] = new PdfInteger(key);
            nums.Add(new PdfInteger(key));
            nums.Add(element);
            key++;
        }

        Dictionary["ParentTree"] = new PdfDictionary { ["Nums"] = nums };
        Dictionary["ParentTreeNextKey"] = new PdfInteger(key);
    }
}

/// <summary>
/// An element of the document's structure (14.7.2): a heading, a paragraph, a table cell, a figure. Its children
/// are elements and content, in reading order.
/// </summary>
public sealed class PdfStructureElement
{
    private readonly PdfObjectTable _objects;

    private readonly PdfStructure? _structure;

    internal PdfStructureElement(PdfObjectTable objects, string type, PdfReference parent, PdfStructure? structure = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        _objects = objects;
        _structure = structure;
        Dictionary = new PdfDictionary
        {
            ["Type"] = new PdfName("StructElem"),
            ["S"] = new PdfName(type),
            ["P"] = parent,
            ["K"] = new PdfArray(),
        };
        Reference = objects.Add(Dictionary);
    }

    /// <summary>The element's dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The structure type (/S), as "P" or "H1".</summary>
    public string Type => ((PdfName)Dictionary["S"]!).Value;

    internal PdfReference Reference { get; }

    internal bool BelongsTo(PdfObjectTable objects) => ReferenceEquals(objects, _objects);

    /// <summary>Adds a child element, after the element's other children and content.</summary>
    public PdfStructureElement Add(string type)
    {
        var child = new PdfStructureElement(_objects, type, Reference, _structure);
        Kids.Add(child.Reference);
        return child;
    }

    /// <summary>
    /// Makes a link part of the element, which is usually a "Link" element whose text the link covers: an object
    /// reference in its kids, and the link's /StructParent in the parent tree (14.7.4.3), as PDF/UA requires of every
    /// annotation.
    /// </summary>
    /// <example><code>
    /// PdfStructureElement link = paragraph.Add("Link");
    /// page.Content.BeginTag(link).DrawText(text, 72, 600).EndTag();
    /// link.AddAnnotation(page.AddLink(72, 588, 120, 14, "https://example.org/"));
    /// </code></example>
    /// <exception cref="ArgumentException">The link belongs to another document.</exception>
    public void AddAnnotation(Annotations.LinkAnnotation link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (_structure is null || !ReferenceEquals(_objects.Resolve(link.Reference), link.Dictionary))
        {
            throw new ArgumentException("The link belongs to another document.", nameof(link));
        }

        Kids.Add(new PdfDictionary { ["Type"] = new PdfName("OBJR"), ["Obj"] = link.Reference, ["Pg"] = link.Page });
        _structure.AddAnnotation(link.Dictionary, Reference);
    }

    /// <summary>
    /// Sets an attribute of the element (14.8.5): its value under the owner's name, as /O /Table with /Scope /Column for a
    /// table header cell. Null removes it.
    /// </summary>
    /// <example><code>
    /// header.SetAttribute("Table", "Scope", new PdfName("Column"));
    /// </code></example>
    public void SetAttribute(string owner, string name, PdfObject? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(owner);
        ArgumentException.ThrowIfNullOrEmpty(name);
        var attributes = Dictionary["A"] as PdfArray;
        if (attributes is null)
        {
            attributes = [];
            if (Dictionary["A"] is PdfDictionary single)
            {
                attributes.Add(single);
            }

            Dictionary["A"] = attributes;
        }

        PdfDictionary? owned = attributes.OfType<PdfDictionary>().FirstOrDefault(a => a["O"] is PdfName o && o.Value == owner);
        if (owned is null)
        {
            owned = new PdfDictionary { ["O"] = new PdfName(owner) };
            attributes.Add(owned);
        }

        if (value is null)
        {
            owned.Remove(name);
        }
        else
        {
            owned[name] = value;
        }
    }

    /// <summary>A description of the element for those who can't see it (/Alt): what a figure shows, say.</summary>
    public string? AlternateText
    {
        get => (Dictionary["Alt"] as PdfString)?.ToText();
        set => Set("Alt", value);
    }

    /// <summary>The text the element's content stands for (/ActualText), when its glyphs don't say it.</summary>
    public string? ActualText
    {
        get => (Dictionary["ActualText"] as PdfString)?.ToText();
        set => Set("ActualText", value);
    }

    /// <summary>The element's language (/Lang), as "en-US", when it differs from the document's.</summary>
    public string? Language
    {
        get => (Dictionary["Lang"] as PdfString)?.ToText();
        set => Set("Lang", value);
    }

    /// <summary>The element's title (/T), as a table of contents might show it.</summary>
    public string? Title
    {
        get => (Dictionary["T"] as PdfString)?.ToText();
        set => Set("T", value);
    }

    private PdfArray Kids => (PdfArray)Dictionary["K"]!;

    /// <summary>
    /// Records content on a page as the element's: MCID alone when the element's /Pg is that page, else a marked
    /// content reference naming the page (14.7.4.2).
    /// </summary>
    internal void AddContent(PdfReference page, int mcid)
    {
        if (Dictionary["Pg"] is null)
        {
            Dictionary["Pg"] = page;
        }

        Kids.Add(Equals(Dictionary["Pg"], page)
            ? new PdfInteger(mcid)
            : new PdfDictionary { ["Type"] = new PdfName("MCR"), ["Pg"] = page, ["MCID"] = new PdfInteger(mcid) });
    }

    private void Set(PdfName key, string? value)
    {
        if (value is null)
        {
            Dictionary.Remove(key);
        }
        else
        {
            Dictionary[key] = PdfString.FromText(value);
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Type;
}
