using PdfOmnibus.Objects;

namespace PdfOmnibus.Redaction;

/// <summary>
/// The structure tree after redaction (ISO 32000-1, 14.7): an element whose content lost something no longer says
/// what it was, nor do the elements around it, up to the root. Its /ActualText, /E (an expansion) and /T (a title)
/// go, and its /Alt becomes "Redacted". References to annotations the redaction removed go too, so they don't stay
/// in the file through the tree.
/// </summary>
internal static class StructureRedaction
{
    private static readonly PdfString Redacted = PdfString.FromText("Redacted");

    /// <summary>
    /// Clears what describes the content of <paramref name="page"/> that lost something: the marked content with the
    /// IDs <paramref name="mcids"/>, and the annotations <paramref name="removed"/>.
    /// </summary>
    public static void Apply(PdfObjectTable objects, PdfDictionary catalog, PdfDictionary page, ISet<int> mcids, ISet<PdfDictionary> removed)
    {
        if ((mcids.Count == 0 && removed.Count == 0) || objects.Resolve<PdfDictionary>(catalog["StructTreeRoot"]) is not { } root)
        {
            return;
        }

        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        Visit(root["K"], null, []);

        // An element's content items (14.7.4): marked-content IDs on its page, marked-content references, object
        // references, and child elements. True when one of them lost something.
        bool Visit(PdfObject? kids, PdfDictionary? inherited, List<PdfDictionary> ancestors)
        {
            bool touched = false;
            PdfObject? resolved = objects.Resolve<PdfObject>(kids);
            List<PdfObject> items = resolved is PdfArray array ? [.. array] : resolved is null ? [] : [kids!];
            for (int i = items.Count - 1; i >= 0; i--)
            {
                PdfObject item = items[i];
                switch (objects.Resolve<PdfObject>(item))
                {
                    case PdfInteger mcid when ReferenceEquals(inherited, page) && mcids.Contains((int)mcid.Value):
                        touched = true;
                        break;
                    case PdfDictionary { } reference when objects.Resolve<PdfName>(reference["Type"])?.Value == "MCR":
                        touched |= ReferenceEquals(objects.Resolve<PdfDictionary>(reference["Pg"]) ?? inherited, page) && reference["Stm"] is null
                            && objects.Resolve<PdfInteger>(reference["MCID"]) is { } id && mcids.Contains((int)id.Value);
                        break;
                    case PdfDictionary { } reference when objects.Resolve<PdfName>(reference["Type"])?.Value == "OBJR":
                        if (objects.Resolve<PdfDictionary>(reference["Obj"]) is { } target && removed.Contains(target))
                        {
                            // The reference to a removed annotation leaves the element's /K, so it doesn't keep it in the file.
                            if (resolved is PdfArray list)
                            {
                                list.RemoveAt(i);
                            }
                            else if (ancestors.Count > 0)
                            {
                                ancestors[^1].Remove("K");
                            }

                            touched = true;
                        }

                        break;
                    case PdfDictionary element when visited.Add(element):
                        if (Visit(element["K"], objects.Resolve<PdfDictionary>(element["Pg"]) ?? inherited, [.. ancestors, element]))
                        {
                            Clear(element);
                            touched = true;
                        }

                        break;
                }
            }

            if (touched)
            {
                foreach (PdfDictionary ancestor in ancestors)
                {
                    Clear(ancestor);
                }
            }

            return touched;
        }
    }

    private static void Clear(PdfDictionary element)
    {
        element.Remove("ActualText");
        element.Remove("E");
        element.Remove("T");
        if (element.ContainsKey("Alt"))
        {
            element["Alt"] = Redacted;
        }
    }
}
