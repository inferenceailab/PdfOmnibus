using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;

namespace PdfOmnibus.Signatures;

/// <summary>
/// What the updates after a signature changed (docs/research/pdf-signature-validation.md, checks 14, 15 and 17):
/// each object an update lists, compared with the signed revision, and what that object is in the revision it belongs
/// to. Each update is compared with the signed revision itself, as one update can undo what another did.
/// </summary>
/// <remarks>
/// The kinds are coarse on purpose. A page whose only change is its annotation list, the catalog with a new /DSS,
/// the form dictionary with a new field: each is judged by what changed in it, so a signature added in an update
/// counts as a signature, and the same update changing a page's content counts as "other".
/// </remarks>
internal static class ChangeAnalysis
{
    private static readonly HashSet<string> FieldKeys = ["V", "AS", "AP", "RV"];

    public static List<PdfRevisionChanges> Analyze(ReadOnlyMemory<byte> data, Revisions revisions, int signed, string? password)
    {
        Revision signedRevision = revisions.All[signed];
        var before = new ObjectResolver(data[..signedRevision.End], strict: false, password);
        Roles rolesBefore = Roles.Read(before);
        var result = new List<PdfRevisionChanges>();
        for (int j = signed + 1; j < revisions.All.Count; j++)
        {
            Revision revision = revisions.All[j];
            var after = new ObjectResolver(data[..revision.End], strict: false, password);
            Roles roles = Roles.Read(after);
            var changes = new List<PdfObjectChange>();
            foreach (var (number, entry) in revision.Entries.OrderBy(e => e.Key))
            {
                XrefEntry? old = Signed(revisions, signed, number);
                bool existed = old is { Kind: not XrefKind.Free };
                if (number == 0)
                {
                    continue;
                }

                if (entry.Kind == XrefKind.Free)
                {
                    if (existed)
                    {
                        var (kind, description) = rolesBefore.Of(number, Resolve(before, number, old!.Value));
                        changes.Add(new PdfObjectChange(number, PdfChange.Freed, kind, description));
                    }

                    continue;
                }

                PdfObject? now = Resolve(after, number, entry);
                if (now is PdfStream { Dictionary: var structure } && structure["Type"] is PdfName { Value: "XRef" or "ObjStm" })
                {
                    continue; // how the update is stored, not what it changes
                }

                var (nowKind, nowDescription) = roles.Of(number, now);
                if (!existed)
                {
                    changes.Add(new PdfObjectChange(number, PdfChange.Added, nowKind, nowDescription));
                    continue;
                }

                PdfObject? then = Resolve(before, number, old!.Value);
                bool repointed = entry.Kind == XrefKind.Offset && entry.Value < signedRevision.End
                    && !(old.Value.Kind == XrefKind.Offset && old.Value.Value == entry.Value);
                if (repointed)
                {
                    changes.Add(new PdfObjectChange(number, PdfChange.Repointed, nowKind, nowDescription));
                }
                else if (Text(now) != Text(then))
                {
                    var (kind, description) = Refine(after, roles, number, nowKind, nowDescription, then, now);
                    changes.Add(new PdfObjectChange(number, PdfChange.Changed, kind, description));
                }
            }

            result.Add(new PdfRevisionChanges(j + 1, changes));
        }

        return result;
    }

    // A changed page, catalog, form dictionary or field is judged by what changed in it.
    private static (PdfChangeKind, string) Refine(ObjectResolver view, Roles roles, int number, PdfChangeKind kind, string description, PdfObject? then, PdfObject? now)
    {
        if (then is not PdfDictionary old || now is not PdfDictionary current || now is PdfStream)
        {
            return (kind, description);
        }

        HashSet<string> keys = DifferingKeys(old, current);
        switch (description)
        {
            case "page" when keys.SetEquals(["Annots"]):
                return (AnnotationsKind(view, roles, old["Annots"], current["Annots"]), "page, its annotation list");
            case "page":
                return (PdfChangeKind.Other, $"page ({string.Join(", ", keys.Select(k => "/" + k))})");
            case "catalog" when keys.IsSubsetOf(["DSS", "Extensions"]):
                return (PdfChangeKind.SecurityStore, "catalog, its document security store");
            case "catalog" when keys.IsSubsetOf(["AcroForm", "DSS", "Extensions", "Metadata"]):
                return (PdfChangeKind.FormFilling, $"catalog ({string.Join(", ", keys.Select(k => "/" + k))})");
            case "catalog":
                return (PdfChangeKind.Other, $"catalog ({string.Join(", ", keys.Select(k => "/" + k))})");
            case "form dictionary" when keys.Contains("XFA"):
                return (PdfChangeKind.Other, "form dictionary, its XFA form");
            case "form dictionary" when keys.IsSubsetOf(["Fields", "SigFlags"]) && AddedAreSignatureFields(view, old["Fields"], current["Fields"]):
                return (PdfChangeKind.Signature, "form dictionary, a signature field added");
            case "form dictionary":
                return (PdfChangeKind.FormFilling, description);
            case "signature field" or "visible signature field" when keys.IsSubsetOf(["V", "AP", "AS"]):
                return (PdfChangeKind.Signature, $"{description}, signed");
            case "signature field":
            case "visible signature field":
            case "form field":
                return keys.IsSubsetOf(FieldKeys) ? (kind, description) : (PdfChangeKind.Other, $"{description} ({string.Join(", ", keys.Select(k => "/" + k))})");
            case "annotation list":
                return (AnnotationsKind(view, roles, then, now), description);
            default:
                return (kind, description);
        }
    }

    // A page's annotations changed: signature widgets added count as a signature, other widgets as form filling,
    // anything else (an annotation added or removed) as an annotation.
    private static PdfChangeKind AnnotationsKind(ObjectResolver view, Roles roles, PdfObject? then, PdfObject? now)
    {
        HashSet<int> old = References(view, then), current = References(view, now);
        if (old.Except(current).Any())
        {
            return PdfChangeKind.Annotation;
        }

        var added = current.Except(old).Select(n => roles.Of(n, view.Resolve(new PdfReference(n, 0))).Kind).ToList();
        return added.All(k => k == PdfChangeKind.Signature) ? PdfChangeKind.Signature
            : added.All(k => k is PdfChangeKind.Signature or PdfChangeKind.FormFilling) ? PdfChangeKind.FormFilling
            : PdfChangeKind.Annotation;
    }

    private static bool AddedAreSignatureFields(ObjectResolver view, PdfObject? then, PdfObject? now)
    {
        HashSet<int> added = References(view, now);
        added.ExceptWith(References(view, then));
        return added.All(n => view.Resolve(new PdfReference(n, 0)) is PdfDictionary field && Roles.FieldType(view, field) == "Sig");
    }

    private static HashSet<int> References(ObjectResolver view, PdfObject? array) =>
        [.. (view.Resolve(array) as PdfArray ?? []).OfType<PdfReference>().Select(r => r.ObjectNumber)];

    private static HashSet<string> DifferingKeys(PdfDictionary a, PdfDictionary b) =>
        [.. a.Select(e => e.Key.Value).Union(b.Select(e => e.Key.Value)).Where(key => Text(a[key]) != Text(b[key]))];

    // The newest entry the revisions up to the signed one give the object, or null.
    private static XrefEntry? Signed(Revisions revisions, int signed, int number)
    {
        for (int i = signed; i >= 0; i--)
        {
            if (revisions.All[i].Entries.TryGetValue(number, out XrefEntry entry))
            {
                return entry;
            }
        }

        return null;
    }

    private static PdfObject? Resolve(ObjectResolver view, int number, XrefEntry entry)
    {
        try
        {
            return view.Resolve(new PdfReference(number, entry.Kind == XrefKind.InObjectStream ? 0 : entry.Generation));
        }
        catch (Exception e) when (e is PdfParseException or FormatException or NotSupportedException or InvalidDataException)
        {
            return null;
        }
    }

    private static string Text(PdfObject? value) => value?.ToString() ?? "null";

    /// <summary>What each object is in one revision: found from the catalog, the pages and the form.</summary>
    private sealed class Roles
    {
        private readonly Dictionary<int, (PdfChangeKind Kind, string Description)> _known = [];
        private readonly ObjectResolver _view;

        private Roles(ObjectResolver view) => _view = view;

        public static Roles Read(ObjectResolver view)
        {
            var roles = new Roles(view);
            try
            {
                roles.ReadAll();
            }
            catch (Exception e) when (e is PdfParseException or FormatException or NotSupportedException or InvalidDataException or InvalidCastException)
            {
                // what was found until then is all there is
            }

            return roles;
        }

        public (PdfChangeKind Kind, string Description) Of(int number, PdfObject? value)
        {
            if (_known.TryGetValue(number, out var role))
            {
                return role;
            }

            return value switch
            {
                PdfDictionary { } d when d["Type"] is PdfName { Value: "Sig" } => (PdfChangeKind.Signature, "signature dictionary"),
                PdfDictionary { } d when d["Type"] is PdfName { Value: "DocTimeStamp" } => (PdfChangeKind.SecurityStore, "document timestamp"),
                PdfDictionary { } d when d["Type"] is PdfName { Value: "Annot" } || (d.ContainsKey("Rect") && d.ContainsKey("Subtype")) =>
                    Annotation(d),
                PdfDictionary { } d when d["Type"] is PdfName { Value: "Font" or "FontDescriptor" } => (PdfChangeKind.Other, "font"),
                PdfDictionary { } d when d["Type"] is PdfName { Value: "Page" or "Pages" } => (PdfChangeKind.Other, "page tree"),
                _ => (PdfChangeKind.Other, "object not used by pages or form"),
            };
        }

        private void Set(PdfObject? reference, PdfChangeKind kind, string description)
        {
            if (reference is PdfReference r)
            {
                _known.TryAdd(r.ObjectNumber, (kind, description));
            }
        }

        private void ReadAll()
        {
            PdfObject? root = _view.Trailer["Root"];
            Set(root, PdfChangeKind.Other, "catalog");
            Set(_view.Trailer["Info"], PdfChangeKind.Metadata, "document information");
            var catalog = _view.Resolve(root) as PdfDictionary;
            if (catalog is null)
            {
                return;
            }

            Set(catalog["Metadata"], PdfChangeKind.Metadata, "XMP metadata");
            Reachable(catalog["DSS"], PdfChangeKind.SecurityStore, "document security store", depth: 4);

            // The form first: fields and their widgets, so pages find them known.
            if (_view.Resolve(catalog["AcroForm"]) is PdfDictionary form)
            {
                Set(catalog["AcroForm"], PdfChangeKind.FormFilling, "form dictionary");
                foreach (PdfObject field in _view.Resolve(form["Fields"]) as PdfArray ?? [])
                {
                    Field(field, depth: 0);
                }
            }

            Pages(catalog["Pages"], depth: 0);
        }

        private void Field(PdfObject? reference, int depth)
        {
            if (depth > 32 || _view.Resolve(reference) is not PdfDictionary field || reference is PdfReference r && _known.ContainsKey(r.ObjectNumber))
            {
                return;
            }

            bool signature = FieldType(_view, field) == "Sig";
            PdfChangeKind kind = signature ? PdfChangeKind.Signature : PdfChangeKind.FormFilling;
            Set(reference, kind, signature ? SignatureField(field) : "form field");
            if (signature && _view.Resolve(field["V"]) is PdfDictionary value)
            {
                bool stamp = value["Type"] is PdfName { Value: "DocTimeStamp" };
                Set(field["V"], stamp ? PdfChangeKind.SecurityStore : PdfChangeKind.Signature, stamp ? "document timestamp" : "signature dictionary");
            }

            Appearances(field, kind, signature ? "signature appearance" : "field appearance");
            foreach (PdfObject kid in _view.Resolve(field["Kids"]) as PdfArray ?? [])
            {
                Field(kid, depth + 1);
            }
        }

        private void Pages(PdfObject? reference, int depth)
        {
            if (depth > 64 || _view.Resolve(reference) is not PdfDictionary node)
            {
                return;
            }

            if (node["Type"] is PdfName { Value: "Pages" } || node.ContainsKey("Kids"))
            {
                Set(reference, PdfChangeKind.Other, "page tree");
                foreach (PdfObject kid in _view.Resolve(node["Kids"]) as PdfArray ?? [])
                {
                    Pages(kid, depth + 1);
                }

                return;
            }

            Set(reference, PdfChangeKind.Other, "page");
            foreach (PdfObject content in _view.Resolve(node["Contents"]) is PdfArray array ? array : [node["Contents"] ?? PdfNull.Instance])
            {
                Set(content, PdfChangeKind.Other, "page content");
            }

            Set(node["Contents"], PdfChangeKind.Other, "page content");
            if (_view.Resolve(node["Resources"]) is PdfDictionary resources)
            {
                Set(node["Resources"], PdfChangeKind.Other, "page resources");
                foreach (var (category, description) in new[] { ("Font", "font"), ("XObject", "image or form XObject"), ("ExtGState", "graphics state") })
                {
                    foreach (var (_, item) in _view.Resolve(resources[category]) as PdfDictionary ?? [])
                    {
                        Set(item, PdfChangeKind.Other, description);
                        if (category == "Font" && _view.Resolve(item) is PdfDictionary font)
                        {
                            Reachable(font, PdfChangeKind.Other, "font", depth: 3);
                        }
                    }
                }
            }

            Set(node["Annots"], PdfChangeKind.Other, "annotation list");
            foreach (PdfObject annotation in _view.Resolve(node["Annots"]) as PdfArray ?? [])
            {
                if (_view.Resolve(annotation) is PdfDictionary dictionary && !(annotation is PdfReference r && _known.ContainsKey(r.ObjectNumber)))
                {
                    var (kind, description) = Annotation(dictionary);
                    Set(annotation, kind, description);
                    Appearances(dictionary, kind, description + " appearance");
                }
            }
        }

        private (PdfChangeKind Kind, string Description) Annotation(PdfDictionary annotation)
        {
            string? subtype = (_view.Resolve(annotation["Subtype"]) as PdfName)?.Value;
            return subtype switch
            {
                "Widget" when FieldType(_view, annotation) == "Sig" => (PdfChangeKind.Signature, SignatureField(annotation)),
                "Widget" => (PdfChangeKind.FormFilling, "form field"),
                null => (PdfChangeKind.Annotation, "annotation without a /Subtype"),
                _ => (PdfChangeKind.Annotation, $"annotation /{subtype}"),
            };
        }

        // A signature field that shows on the page: its widget has an area and isn't hidden (12.5.3, bit 2).
        private string SignatureField(PdfDictionary field)
        {
            bool visible = _view.Resolve(field["Rect"]) is PdfArray { Count: 4 } rect
                && rect.Select(_view.Resolve).OfType<PdfNumber>().Select(n => n.ToDouble()).ToList() is [var a, var b, var c, var d]
                && Math.Abs(c - a) > 0 && Math.Abs(d - b) > 0
                && ((_view.Resolve(field["F"]) as PdfInteger)?.Value & 2) is null or 0;
            return visible ? "visible signature field" : "signature field";
        }

        // The appearance streams of an annotation or widget: /AP /N, /R, /D, each a stream or a dictionary of states.
        private void Appearances(PdfDictionary annotation, PdfChangeKind kind, string description)
        {
            if (_view.Resolve(annotation["AP"]) is not PdfDictionary appearances)
            {
                return;
            }

            Set(annotation["AP"], kind, description);
            foreach (var (_, value) in appearances)
            {
                Set(value, kind, description);
                if (_view.Resolve(value) is PdfDictionary states)
                {
                    foreach (var (_, state) in states)
                    {
                        Set(state, kind, description);
                    }
                }
            }
        }

        // Everything a value refers to, down to a depth, as one kind.
        private void Reachable(PdfObject? value, PdfChangeKind kind, string description, int depth)
        {
            if (depth < 0 || value is null)
            {
                return;
            }

            if (value is PdfReference reference)
            {
                if (!_known.TryAdd(reference.ObjectNumber, (kind, description)) && depth < 4)
                {
                    return;
                }

                value = _view.Resolve(reference);
            }

            IEnumerable<PdfObject> children = value switch
            {
                PdfDictionary dictionary => dictionary.Select(e => e.Value),
                PdfArray array => array,
                _ => [],
            };
            foreach (PdfObject child in children)
            {
                Reachable(child, kind, description, depth - 1);
            }
        }

        /// <summary>A field's type, its own or an ancestor's (/FT is inheritable).</summary>
        public static string? FieldType(ObjectResolver view, PdfDictionary field)
        {
            PdfDictionary? node = field;
            for (int depth = 0; node is not null && depth < 32; depth++)
            {
                if (view.Resolve(node["FT"]) is PdfName type)
                {
                    return type.Value;
                }

                node = view.Resolve(node["Parent"]) as PdfDictionary;
            }

            return null;
        }
    }
}
