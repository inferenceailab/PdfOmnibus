using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// Copies pages from one document into another (ISO 32000-1, 7.7.3): a deep copy in which every indirect object
/// the pages use (content, fonts, images, annotations) gets a number in the target. The import lives as
/// long as the target, so an unchanged font shared by several imports is copied only once.
/// </summary>
/// <remarks>
/// <para>The copy follows references, so it must not follow the ones that lead back into the source's page
/// tree: a page's /Parent, or a link's destination page, would otherwise bring every page with it. A reference
/// to a page is kept only when that page is imported too; references to the tree's nodes are left out.</para>
/// <para>Objects are copied through a queue rather than by recursion, as object graphs can be long chains.</para>
/// </remarks>
internal sealed class PageImport(PdfDocument source, PdfObjectTable target)
{
    // What a page can inherit from its ancestors in the page tree (7.7.3.4).
    private static readonly string[] Inheritable = ["Resources", "MediaBox", "CropBox", "Rotate"];

    private readonly Dictionary<int, PdfReference> _pages = [];
    private readonly Dictionary<int, PdfReference> _copied = [];
    private readonly Queue<(PdfObject Source, PdfObject Copy)> _pending = new();
    private readonly Dictionary<int, PdfPageForm> _forms = [];
    private readonly Dictionary<int, (byte[] Fingerprint, byte[]? Data)> _versions = [];
    private readonly Dictionary<int, HashSet<int>> _parents = [];

    // An edit can replace a stream or a font subset without changing its object number. Check just the
    // requested pages' graphs, using the same fingerprints as incremental saving. If an object changed,
    // its enclosing resources must be copied again too. Earlier imports retain their original objects.
    // An edit replaces a stream's data array, so an image or font many pages share is compared only when its array is
    // another one: importing a file page by page would otherwise read it all again for every page.
    private void Refresh(IEnumerable<PdfPage> pages)
    {
        var visited = new HashSet<int>();
        var pending = new Stack<(int Owner, PdfObject Value)>();
        var changed = new Stack<int>();
        void Check(int number, PdfObject value)
        {
            byte[] fingerprint = PdfObjectTable.Fingerprint(value, withData: false);
            byte[]? data = (value as PdfStream)?.Data;
            if (_versions.TryGetValue(number, out var previous) && !(previous.Fingerprint.AsSpan().SequenceEqual(fingerprint)
                && (ReferenceEquals(previous.Data, data) || previous.Data.AsSpan().SequenceEqual(data))))
            {
                changed.Push(number);
            }

            _versions[number] = (fingerprint, data);
            pending.Push((number, value));
        }

        foreach (PdfPage page in pages)
        {
            int number = page.Reference.ObjectNumber;
            if (!visited.Add(number))
            {
                continue;
            }

            var entries = new PdfDictionary();
            foreach (var (key, value) in page.Dictionary.Where(e => e.Key.Value is not ("Parent" or "B")))
            {
                entries[key] = value;
            }

            foreach (string key in Inheritable)
            {
                entries[key] = Entry(page, key);
            }

            Check(number, entries);
        }

        while (pending.TryPop(out var item))
        {
            var (owner, value) = item;
            switch (value)
            {
                case PdfReference reference:
                    int number = reference.ObjectNumber;
                    PdfObject resolved = source.Objects.Resolve(reference);
                    if (resolved is PdfDictionary node && node["Type"] is PdfName { Value: "Page" or "Pages" })
                    {
                        break;
                    }

                    if (!_parents.TryGetValue(number, out HashSet<int>? parents))
                    {
                        _parents[number] = parents = [];
                    }

                    parents.Add(owner);
                    if (visited.Add(number))
                    {
                        Check(number, resolved);
                    }

                    break;
                case PdfStream stream:
                    pending.Push((owner, stream.Dictionary));
                    break;
                case PdfDictionary dictionary:
                    foreach (var (_, child) in dictionary)
                    {
                        pending.Push((owner, child));
                    }

                    break;
                case PdfArray array:
                    foreach (PdfObject child in array)
                    {
                        pending.Push((owner, child));
                    }

                    break;
            }
        }

        var invalidated = new HashSet<int>();
        while (changed.TryPop(out int number))
        {
            if (!invalidated.Add(number))
            {
                continue;
            }

            _copied.Remove(number);
            _forms.Remove(number);
            if (_parents.TryGetValue(number, out HashSet<int>? parents))
            {
                foreach (int parent in parents)
                {
                    changed.Push(parent);
                }
            }
        }
    }

    /// <summary>
    /// A page as a form XObject (8.10): its content streams joined, its resources copied, its crop box as /BBox, and a
    /// /Matrix that turns it as /Rotate says and puts the box's lower-left corner at the origin, so the form is
    /// <see cref="PdfPageForm.Width"/> by <see cref="PdfPageForm.Height"/> as a viewer shows the page.
    /// </summary>
    public PdfPageForm Form(PdfPage page, PdfDocument document)
    {
        Refresh([page]);
        if (_forms.TryGetValue(page.Reference.ObjectNumber, out PdfPageForm? known))
        {
            return known;
        }

        var content = new MemoryStream();
        PdfObject? contents = Deref(page.Dictionary["Contents"]);
        IEnumerable<PdfObject?> streams = contents is PdfArray array ? array.Select(Deref) : [contents];
        foreach (PdfStream stream in streams.OfType<PdfStream>())
        {
            content.Write(Filters.StreamFilters.Decode(stream, source.Objects));
            content.WriteByte((byte)'\n'); // streams may break between tokens, not inside one
        }

        double[] box = Box(page);
        double width = box[2] - box[0], height = box[3] - box[1];
        int rotate = Deref(Entry(page, "Rotate")) is PdfInteger { Value: var r } ? (int)(((r % 360) + 360) % 360) : 0;
        PdfArray matrix = rotate switch
        {
            90 => PdfArray.FromNumbers(0, -1, 1, 0, -box[1], width + box[0]),
            180 => PdfArray.FromNumbers(-1, 0, 0, -1, width + box[0], height + box[1]),
            270 => PdfArray.FromNumbers(0, 1, -1, 0, height + box[1], -box[0]),
            _ => PdfArray.FromNumbers(1, 0, 0, 1, -box[0], -box[1]),
        };
        var form = new PdfStream(content.ToArray(), new PdfDictionary
        {
            ["Type"] = new PdfName("XObject"),
            ["Subtype"] = new PdfName("Form"),
            ["FormType"] = new PdfInteger(1),
            ["BBox"] = PdfArray.FromNumbers(box),
            ["Matrix"] = matrix,
            ["Resources"] = Value(Entry(page, "Resources")) ?? new PdfDictionary(),
        });
        if (page.Dictionary["Group"] is { } group)
        {
            form.Dictionary["Group"] = Value(group); // the page's transparency group, which its content blends in
        }

        Drain();
        form.CompressFlate();
        bool turned = rotate is 90 or 270;
        var made = new PdfPageForm(document, target.Add(form), turned ? height : width, turned ? width : height);
        _forms[page.Reference.ObjectNumber] = made;
        return made;
    }

    private PdfObject? Deref(PdfObject? value) => value is PdfReference reference ? source.Objects.Resolve(reference) : value;

    // A page's entry, its own or inherited from the page tree (7.7.3.4).
    private static PdfObject? Entry(PdfPage page, string key) =>
        page.Dictionary[key] is { } own and not PdfNull ? own : page.InheritedEntry(new PdfName(key));

    // The page's crop box, inside its media box (7.7.3.3, 14.11.2), as [left bottom right top].
    private double[] Box(PdfPage page)
    {
        double[] Rect(string key) => Deref(Entry(page, key)) is PdfArray { Count: 4 } a && a.Select(Deref).All(n => n is PdfNumber)
            ? Normalized([.. a.Select(Deref).Select(n => ((PdfNumber)n!).ToDouble())])
            : [];
        static double[] Normalized(double[] r) => [Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])];
        double[] media = Rect("MediaBox") is { Length: 4 } m ? m : [0, 0, 612, 792];
        double[] crop = Rect("CropBox") is { Length: 4 } cr ? cr : media;
        double[] clipped = [Math.Max(crop[0], media[0]), Math.Max(crop[1], media[1]), Math.Min(crop[2], media[2]), Math.Min(crop[3], media[3])];
        return clipped[2] > clipped[0] && clipped[3] > clipped[1] ? clipped : media;
    }

    /// <summary>Copies the pages, in order. A page imported twice is copied twice; links lead to its first copy.</summary>
    public List<(PdfDictionary Dictionary, PdfReference Reference)> Copy(List<PdfPage> pages)
    {
        Refresh(pages);
        // The pages first, so links between them can lead to their copies.
        var copies = new List<(PdfPage Page, PdfDictionary Dictionary, PdfReference Reference)>();
        foreach (PdfPage page in pages)
        {
            var dictionary = new PdfDictionary();
            PdfReference reference = target.Add(dictionary);
            _pages.TryAdd(page.Reference.ObjectNumber, reference);
            copies.Add((page, dictionary, reference));
        }

        foreach (var (page, dictionary, _) in copies)
        {
            foreach (var (key, value) in page.Dictionary)
            {
                // /Parent is the target's tree; /B (article beads) and /StructParents belong to structures not copied.
                if (key.Value is not ("Parent" or "Annots" or "B" or "StructParents"))
                {
                    dictionary[key] = Value(value);
                }
            }

            foreach (string key in Inheritable)
            {
                if (dictionary[key] is null && page.InheritedEntry(key) is { } inherited)
                {
                    dictionary[key] = Value(inherited);
                }
            }

            PdfArray annotations = Annotations(page);
            if (annotations.Count > 0)
            {
                dictionary["Annots"] = annotations;
            }
        }

        Drain();
        return [.. copies.Select(copy => (copy.Dictionary, copy.Reference))];
    }

    // Fills the copies made so far, and those they lead to.
    private void Drain()
    {
        while (_pending.TryDequeue(out var item))
        {
            switch (item)
            {
                case (PdfStream from, PdfStream to):
                    Fill(from.Dictionary, to.Dictionary, skip: "Length"); // written again from the data
                    break;
                case (PdfDictionary from, PdfDictionary to):
                    Fill(from, to, skip: null);
                    break;
                case (PdfArray from, PdfArray to):
                    foreach (PdfObject value in from)
                    {
                        to.Add(Value(value) ?? PdfNull.Instance);
                    }

                    break;
            }
        }
    }

    // A copy of a value: arrays and dictionaries copied, indirect objects copied once and referred to by their
    // new number. Names, strings, numbers and booleans are never changed in place, so both documents share them.
    // Null means "leave it out".
    private PdfObject? Value(PdfObject? value) => value switch
    {
        PdfReference reference => Reference(reference),
        PdfDictionary dictionary => Fill(dictionary, new PdfDictionary(), skip: null),
        PdfArray array => new PdfArray(array.Select(item => Value(item) ?? PdfNull.Instance)),
        _ => value,
    };

    private PdfDictionary Fill(PdfDictionary from, PdfDictionary to, string? skip)
    {
        foreach (var (key, value) in from)
        {
            if (key.Value != skip)
            {
                to[key] = Value(value);
            }
        }

        return to;
    }

    private PdfReference? Reference(PdfReference reference)
    {
        if (_pages.TryGetValue(reference.ObjectNumber, out PdfReference? copy) || _copied.TryGetValue(reference.ObjectNumber, out copy))
        {
            return copy;
        }

        PdfObject value = source.Objects.Resolve(reference);
        if (value is PdfNull || value is PdfDictionary { } node && node["Type"] is PdfName { Value: "Page" or "Pages" })
        {
            return null; // nothing there, a page not imported, or the source's page tree
        }

        // An empty shell now, filled from the queue: objects that refer to each other get each other's number.
        PdfObject shell = value switch
        {
            PdfStream stream => new PdfStream(stream.Data, new PdfDictionary()),
            PdfDictionary => new PdfDictionary(),
            PdfArray => new PdfArray(),
            _ => value,
        };
        copy = target.Add(shell);
        _copied[reference.ObjectNumber] = copy;
        if (!ReferenceEquals(shell, value))
        {
            _pending.Enqueue((value, shell));
        }

        return copy;
    }

    // The page's annotations. A link to a page goes along only if that page was imported: it then leads to the
    // copy, through an explicit destination even when it used a name, as the source's names stay behind.
    private PdfArray Annotations(PdfPage page)
    {
        var copies = new PdfArray();
        foreach (PdfObject item in source.Objects.Resolve<PdfArray>(page.Dictionary["Annots"]) ?? [])
        {
            if (source.Objects.Resolve<PdfDictionary>(item) is not { } annotation)
            {
                continue;
            }

            PdfObject? leadsTo = annotation["Subtype"] is PdfName { Value: "Link" } ? DestinationLookup.Of(annotation, source.Objects) : null;
            if (leadsTo is null)
            {
                if (Value(item) is { } other)
                {
                    copies.Add(other); // not a link to a page: web links, notes, widgets ...
                }

                continue;
            }

            if (DestinationLookup.Explicit(leadsTo, source) is not { Count: > 0 } destination
                || destination[0] is not PdfReference { ObjectNumber: var linked } || !_pages.ContainsKey(linked))
            {
                continue; // a page left behind, or nowhere at all
            }

            PdfDictionary link = Fill(annotation, new PdfDictionary(), skip: "A");
            link["Dest"] = Value(destination);
            copies.Add(target.Add(link));
        }

        return copies;
    }
}
