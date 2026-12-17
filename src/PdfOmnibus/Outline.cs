using PdfOmnibus.Content;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// The document outline: the bookmarks a viewer shows in its sidebar (ISO 32000-1, 12.3.3).
/// <code>
/// OutlineItem chapter = document.Outline.Add("1  The file structure", Destination.Fit(page));
/// chapter.Add("1.1  Header and body", Destination.At(page, top: 700));
/// chapter.IsOpen = false; // shown collapsed
/// </code>
/// </summary>
/// <remarks>
/// <para>The outline is a tree of dictionaries linked in both directions: each item has its /Parent,
/// its siblings /Prev and /Next, and its children /First and /Last. /Count says how many items are
/// visible below an item: positive when it is open, negative when closed.</para>
/// <code>
/// Catalog /Outlines ─► Outlines  /First ─► Item 1 ◄─/Prev─ Item 2 ...  /Last
///                                          /Next ─►
///                                          /First ─► Item 1.1 ...
/// </code>
/// <para>Outline and <see cref="OutlineItem"/> are wrappers: every property reads or writes those
/// dictionaries, and the links and counts are kept right as items are added, opened and closed.</para>
/// </remarks>
public sealed class Outline
{
    private readonly PdfDocument _document;

    internal Outline(PdfDocument document) => _document = document;

    /// <summary>The top-level bookmarks, in order.</summary>
    public IReadOnlyList<OutlineItem> Items => Root is { } root ? [.. OutlineItem.ChildrenOf(_document, root)] : [];

    // The outline dictionary, created with the first bookmark (12.3.3, Table 152).
    private PdfDictionary? Root => _document.Catalog["Outlines"] is PdfReference reference
        ? _document.Objects.Resolve<PdfDictionary>(reference)
        : null;

    /// <summary>Adds a top-level bookmark at the end.</summary>
    public OutlineItem Add(string title, Destination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        PdfDictionary root = Root ?? CreateRoot();
        return OutlineItem.Append(_document, (PdfReference)_document.Catalog["Outlines"]!, root, title, OutlineItem.Target(_document, destination));
    }

    /// <summary>
    /// Adds a top-level bookmark at the end that opens another PDF file (12.6.4.3), as
    /// <see cref="PdfPage.AddLink(double, double, double, double, FileDestination, bool?)"/> does.
    /// </summary>
    public OutlineItem Add(string title, FileDestination destination, bool? newWindow = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        PdfDictionary root = Root ?? CreateRoot();
        return OutlineItem.Append(_document, (PdfReference)_document.Catalog["Outlines"]!, root, title, ("A", destination.Action(newWindow)));
    }

    private PdfDictionary CreateRoot()
    {
        var root = new PdfDictionary { ["Type"] = new PdfName("Outlines"), ["Count"] = new PdfInteger(0) };
        _document.Catalog["Outlines"] = _document.Objects.Add(root);
        return root;
    }
}

/// <summary>One bookmark of the <see cref="Outline"/>: a title that goes to a destination, and child bookmarks.</summary>
public sealed class OutlineItem
{
    private readonly PdfDocument _document;

    private OutlineItem(PdfDocument document, PdfReference reference, PdfDictionary dictionary)
    {
        _document = document;
        Reference = reference;
        Dictionary = dictionary;
    }

    /// <summary>The outline item dictionary (12.3.3, Table 153): the bookmark's actual data.</summary>
    public PdfDictionary Dictionary { get; }

    internal PdfReference Reference { get; }

    /// <summary>The text the viewer shows (/Title), any language: written as a PDF text string.</summary>
    public string Title
    {
        get => Objects.Resolve<PdfString>(Dictionary["Title"])?.ToText() ?? "";
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            Dictionary["Title"] = PdfString.FromText(value);
        }
    }

    /// <summary>The bookmarks under this one, in order.</summary>
    public IReadOnlyList<OutlineItem> Children => [.. ChildrenOf(_document, Dictionary)];

    /// <summary>
    /// Whether the children show (/Count positive) or are folded away (/Count negative). New items
    /// with children are open. Only an item with children has this state.
    /// </summary>
    /// <exception cref="InvalidOperationException">Set on an item without children: PDF has nowhere to keep it.</exception>
    public bool IsOpen
    {
        get => Objects.Resolve<PdfInteger>(Dictionary["Count"]) is not { } count || count.Value >= 0;
        set
        {
            if (Dictionary["First"] is null)
            {
                throw new InvalidOperationException("Only a bookmark with children can be open or closed. Add its children first.");
            }

            int visible = (int)Math.Abs(((PdfInteger)Dictionary["Count"]!).Value);
            Dictionary["Count"] = new PdfInteger(value ? visible : -visible);
            UpdateCounts(_document, Dictionary["Parent"] as PdfReference);
        }
    }

    /// <summary>Bold title (/F bit 2, PDF 1.4).</summary>
    public bool IsBold
    {
        get => (Flags & 2) != 0;
        set => Flags = value ? Flags | 2 : Flags & ~2;
    }

    /// <summary>Italic title (/F bit 1, PDF 1.4).</summary>
    public bool IsItalic
    {
        get => (Flags & 1) != 0;
        set => Flags = value ? Flags | 1 : Flags & ~1;
    }

    /// <summary>The title's color (/C, an RGB color, PDF 1.4); null for black.</summary>
    /// <exception cref="ArgumentException">A gray or CMYK color: /C is RGB only.</exception>
    public Color? Color
    {
        get => Objects.Resolve<PdfArray>(Dictionary["C"]) is { Count: 3 } c && c.Select(Objects.Resolve<PdfNumber>).ToArray() is [{ } r, { } g, { } b]
            ? Content.Color.Rgb(r.ToDouble(), g.ToDouble(), b.ToDouble())
            : null;
        set
        {
            if (value is not { } color)
            {
                Dictionary["C"] = null;
                return;
            }

            if (color.Space != DeviceColorSpace.DeviceRgb)
            {
                throw new ArgumentException("A bookmark's color is RGB: use Color.Rgb.", nameof(value));
            }

            Dictionary["C"] = PdfArray.FromNumbers(color.Components.ToArray());
        }
    }

    private int Flags
    {
        get => Objects.Resolve<PdfInteger>(Dictionary["F"]) is { } flags ? (int)flags.Value : 0;
        set => Dictionary["F"] = value == 0 ? null : new PdfInteger(value);
    }

    /// <summary>Adds a bookmark under this one, at the end.</summary>
    public OutlineItem Add(string title, Destination destination) =>
        Append(_document, Reference, Dictionary, title, Target(_document, destination));

    /// <summary>Adds a bookmark under this one, at the end, that opens another PDF file (12.6.4.3).</summary>
    /// <inheritdoc cref="Outline.Add(string, FileDestination, bool?)"/>
    public OutlineItem Add(string title, FileDestination destination, bool? newWindow = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return Append(_document, Reference, Dictionary, title, ("A", destination.Action(newWindow)));
    }

    /// <summary>The place in another PDF file the bookmark opens (a remote go-to action), or null when it opens none.</summary>
    public FileDestination? FileDestination => FileDestination.FromAction(Dictionary["A"], Objects);

    private PdfObjectTable Objects => _document.Objects;

    // /First, then /Next to the end. In an opened file the chain may loop or lead to something that isn't
    // an item; it ends there.
    internal static IEnumerable<OutlineItem> ChildrenOf(PdfDocument document, PdfDictionary parent)
    {
        var seen = new HashSet<int>();
        PdfObject? next = parent["First"];
        while (next is PdfReference reference && seen.Add(reference.ObjectNumber) && document.Objects.Resolve<PdfDictionary>(reference) is { } item)
        {
            yield return new OutlineItem(document, reference, item);
            next = item["Next"];
        }
    }

    // A bookmark into this document: /Dest, a page of this document or a name.
    internal static (PdfName Key, PdfObject Value) Target(PdfDocument document, Destination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return destination.Document is not null && destination.Document != document
            ? throw new ArgumentException("The destination is a page of another document.", nameof(destination))
            : ("Dest", destination.Value);
    }

    // Links a new item in as the parent's last child (/Parent, /Prev, /Next, /First, /Last) and updates the counts.
    // It leads where /Dest or /A says (12.3.3, Table 153).
    internal static OutlineItem Append(PdfDocument document, PdfReference parentReference, PdfDictionary parent, string title, (PdfName Key, PdfObject Value) target)
    {
        ArgumentNullException.ThrowIfNull(title);
        var dictionary = new PdfDictionary
        {
            ["Title"] = PdfString.FromText(title),
            ["Parent"] = parentReference,
            [target.Key] = target.Value,
        };
        PdfReference reference = document.Objects.Add(dictionary);

        if (parent["Last"] is PdfReference last)
        {
            ((PdfDictionary)document.Objects.Resolve(last))["Next"] = reference;
            dictionary["Prev"] = last;
        }
        else
        {
            parent["First"] = reference;
            parent["Count"] = new PdfInteger(0); // a parent item starts open
        }

        parent["Last"] = reference;
        UpdateCounts(document, parentReference);
        return new OutlineItem(document, reference, dictionary);
    }

    // /Count from an item up to the outline root: the visible items below each one, signed by its state.
    private static void UpdateCounts(PdfDocument document, PdfReference? start)
    {
        for (PdfReference? reference = start; reference is not null;)
        {
            var item = (PdfDictionary)document.Objects.Resolve(reference);
            int visible = 0;
            foreach (OutlineItem child in ChildrenOf(document, item))
            {
                visible += 1 + (child.Dictionary["Count"] is PdfInteger { Value: > 0 } count ? (int)count.Value : 0);
            }

            bool isRoot = item["Type"] is PdfName { Value: "Outlines" };
            bool open = isRoot || item["Count"] is not PdfInteger current || current.Value >= 0;
            item["Count"] = new PdfInteger(open ? visible : -visible);
            reference = item["Parent"] as PdfReference;
        }
    }
}
