using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// Where links, bookmarks and actions lead, in an opened or built document (ISO 32000-1, 12.3.2): explicit
/// destinations, and named ones looked up in the catalog's /Names /Dests name tree or the PDF 1.1 /Dests
/// dictionary.
/// </summary>
internal static class DestinationLookup
{
    private const int MaxDepth = 32; // a /Kids loop in a broken name tree ends here

    /// <summary>The destination a link, bookmark or GoTo action leads to: /Dest, else a GoTo action's /D.</summary>
    public static PdfObject? Of(PdfDictionary item, PdfObjectTable objects) =>
        item["Dest"] ?? (objects.Resolve<PdfDictionary>(item["A"]) is { } action && action["S"] is PdfName { Value: "GoTo" } ? action["D"] : null);

    /// <summary>An explicit destination [page /Fit ...]: given as one, or by a name, possibly as /D of a dictionary.</summary>
    public static PdfArray? Explicit(PdfObject? value, PdfDocument document)
    {
        PdfObjectTable objects = document.Objects;
        PdfObject? destination = Resolve(value, objects);
        destination = destination switch
        {
            PdfName name => Resolve(objects.Resolve<PdfDictionary>(document.Catalog["Dests"])?[name.Value], objects),
            PdfString key => Find(NameTree(document), key.Bytes.ToArray(), objects, 0),
            _ => destination,
        };
        return (destination is PdfDictionary { } withD ? Resolve(withD["D"], objects) : destination) as PdfArray;
    }

    /// <summary>The object number of the page a destination leads to, if any.</summary>
    public static int? Page(PdfObject? value, PdfDocument document) =>
        Explicit(value, document) is { Count: > 0 } destination && destination[0] is PdfReference page ? page.ObjectNumber : null;

    /// <summary>
    /// Removes the named destinations that lead to one of the pages, from the name tree and the /Dests
    /// dictionary. Returns how many went.
    /// </summary>
    public static int RemoveNamesFor(PdfDocument document, ISet<int> pages)
    {
        PdfObjectTable objects = document.Objects;
        int removed = 0;
        Visit(NameTree(document), 0);
        if (objects.Resolve<PdfDictionary>(document.Catalog["Dests"]) is { } dests)
        {
            foreach (var (name, value) in dests.ToList())
            {
                if (Leads(value))
                {
                    dests.Remove(name);
                    removed++;
                }
            }
        }

        return removed;

        bool Leads(PdfObject? value) => Resolve(value, objects) is var destination
            && (destination is PdfDictionary { } withD ? Resolve(withD["D"], objects) : destination) is PdfArray { Count: > 0 } array
            && array[0] is PdfReference page && pages.Contains(page.ObjectNumber);

        void Visit(PdfDictionary? node, int depth)
        {
            if (node is null || depth > MaxDepth)
            {
                return;
            }

            if (objects.Resolve<PdfArray>(node["Names"]) is { } names)
            {
                for (int i = names.Count - 2; i >= 0; i -= 2)
                {
                    if (Leads(names[i + 1]))
                    {
                        names.RemoveAt(i + 1);
                        names.RemoveAt(i);
                        removed++;
                    }
                }
            }

            foreach (PdfObject kid in objects.Resolve<PdfArray>(node["Kids"]) ?? [])
            {
                Visit(objects.Resolve<PdfDictionary>(kid), depth + 1);
            }
        }
    }

    private static PdfDictionary? NameTree(PdfDocument document) =>
        document.Objects.Resolve<PdfDictionary>(document.Objects.Resolve<PdfDictionary>(document.Catalog["Names"])?["Dests"]);

    // A name tree lookup (7.9.6), every node visited: /Names pairs, and /Kids below.
    private static PdfObject? Find(PdfDictionary? node, byte[] key, PdfObjectTable objects, int depth)
    {
        if (node is null || depth > MaxDepth)
        {
            return null;
        }

        if (objects.Resolve<PdfArray>(node["Names"]) is { } names)
        {
            for (int i = 0; i + 1 < names.Count; i += 2)
            {
                if (objects.Resolve<PdfString>(names[i]) is { } name && name.Bytes.SequenceEqual(key))
                {
                    return Resolve(names[i + 1], objects);
                }
            }
        }

        foreach (PdfObject kid in objects.Resolve<PdfArray>(node["Kids"]) ?? [])
        {
            if (Find(objects.Resolve<PdfDictionary>(kid), key, objects, depth + 1) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static PdfObject? Resolve(PdfObject? value, PdfObjectTable objects) =>
        objects.Resolve<PdfObject>(value) is { } resolved and not PdfNull ? resolved : null;
}
