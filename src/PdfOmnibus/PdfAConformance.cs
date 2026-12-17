using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// The PDF/A level a document is saved to (ISO 19005-2 and -3): a file meant to look the same in decades. PDF/A-3 is
/// PDF/A-2 that may carry files of any kind, each associated with the document: an invoice's XML, a drawing's source.
/// </summary>
public enum PdfAConformance
{
    /// <summary>No PDF/A requirements.</summary>
    None,

    /// <summary>
    /// PDF/A-2b, the visual level: every font embedded, colors defined by an output intent, metadata in XMP, no
    /// encryption. The page looks the same anywhere; its text may not copy as text.
    /// </summary>
    PdfA2b,

    /// <summary>PDF/A-2u: 2b, and every character's Unicode known, so the text copies and searches as text.</summary>
    PdfA2u,

    /// <summary>
    /// PDF/A-2a, the accessible level: 2u, and the document tagged (<see cref="PdfDocument.Structure"/>), with a
    /// language. PdfOmnibus checks the tree is there; veraPDF checks the rest.
    /// </summary>
    PdfA2a,

    /// <summary>
    /// PDF/A-3b (ISO 19005-3): 2b, with attachments of any kind (<see cref="PdfDocument.Attachments"/>), each with a
    /// media type and associated with the document (the catalog's /AF).
    /// </summary>
    PdfA3b,

    /// <summary>PDF/A-3u: 3b with every character's Unicode known, as 2u.</summary>
    PdfA3u,

    /// <summary>PDF/A-3a: 3u, tagged and with a language, as 2a.</summary>
    PdfA3a,
}

/// <summary>What a PDF/A level means: its part of ISO 19005 and its conformance level.</summary>
internal static class PdfALevels
{
    /// <summary>The part of ISO 19005: 2 or 3; 0 for none.</summary>
    public static int Part(this PdfAConformance level) => level switch
    {
        PdfAConformance.PdfA2b or PdfAConformance.PdfA2u or PdfAConformance.PdfA2a => 2,
        PdfAConformance.PdfA3b or PdfAConformance.PdfA3u or PdfAConformance.PdfA3a => 3,
        _ => 0,
    };

    /// <summary>The conformance level's letter, as XMP's pdfaid:conformance gives it: A, U or B.</summary>
    public static string Letter(this PdfAConformance level) => level switch
    {
        PdfAConformance.PdfA2a or PdfAConformance.PdfA3a => "A",
        PdfAConformance.PdfA2u or PdfAConformance.PdfA3u => "U",
        _ => "B",
    };

    /// <summary>Whether the level is the accessible one, which needs tagged content and a language.</summary>
    public static bool Tagged(this PdfAConformance level) => level is PdfAConformance.PdfA2a or PdfAConformance.PdfA3a;
}

/// <summary>The PDF/UA level a document is saved to (ISO 14289): a file people with disabilities can use, with assistive technology.</summary>
public enum PdfUAConformance
{
    /// <summary>No PDF/UA requirements.</summary>
    None,

    /// <summary>
    /// PDF/UA-1 (ISO 14289-1): tagged content (every piece an element's or an artifact), a title shown in the title
    /// bar, a language, every font embedded, figures described, links tagged and described.
    /// </summary>
    PdfUA1,
}

/// <summary>What saving a document as PDF/A or PDF/UA adds to it (ISO 19005-2, 6.2.3, 6.2.11, 6.6; ISO 14289-1, 7.21).</summary>
internal static class PdfAWriter
{
    /// <summary>The output intent PdfOmnibus gives a PDF/A document: sRGB, the color space of its colors.</summary>
    public const string OutputCondition = "sRGB IEC61966-2.1";

    private static readonly Dictionary<string, StandardFont> StandardNames =
        Enum.GetValues<StandardFont>().ToDictionary(StandardFonts.PostScriptName, font => font, StringComparer.Ordinal);

    /// <summary>
    /// Makes the document PDF/A before it is written: each standard font it uses becomes an embedded font from the
    /// resolver, and the catalog gets the sRGB output intent. What the document already has is kept.
    /// </summary>
    public static void Apply(PdfDocument document, bool outputIntent)
    {
        // Imported resources bypass the document's shared font registry. Visit fonts in the actual output
        // graph, including those inside forms. Type 3 carries glyph procedures and Type 0 has descendant fonts.
        PdfObjectTable objects = document.Objects;
        var fonts = objects.Reachable(document.Catalog).OfType<PdfDictionary>()
            .Where(d => objects.Resolve<PdfName>(d["Type"])?.Value == "Font").ToList();

        // Only fonts text is shown with need embedding (ISO 19005-2, 6.2.11.4.1), and pages of one file often share
        // resources that list every font of the file. Reading all the content takes time, so only for a font in the way.
        HashSet<PdfDictionary>? unused = null;
        bool Unused(PdfDictionary font) => (unused ??= UnusedFonts(document.Catalog, objects)).Contains(font);
        foreach (PdfDictionary dictionary in fonts)
        {
            string? subtype = objects.Resolve<PdfName>(dictionary["Subtype"])?.Value;
            if (subtype is "Type3" or "Type0")
            {
                continue;
            }

            var descriptor = objects.Resolve<PdfDictionary>(dictionary["FontDescriptor"]);
            if (descriptor is not null && (objects.Resolve<PdfStream>(descriptor["FontFile"]) is not null
                || objects.Resolve<PdfStream>(descriptor["FontFile2"]) is not null || objects.Resolve<PdfStream>(descriptor["FontFile3"]) is not null))
            {
                continue;
            }

            string name = objects.Resolve<PdfName>(dictionary["BaseFont"])?.Value ?? "(unnamed)";
            if (subtype != "Type1" || !StandardNames.TryGetValue(name, out StandardFont font)
                || (!StandardFontEncoding.HasBuiltInEncoding(font) && (objects.Resolve<PdfName>(dictionary["Encoding"])?.Value != "WinAnsiEncoding"
                    || dictionary["Widths"] is not null || dictionary["ToUnicode"] is not null)))
            {
                if (Unused(dictionary))
                {
                    continue;
                }

                throw new InvalidOperationException($"PDF/A and PDF/UA need every font embedded. The font {name} cannot be replaced safely. Embed it in the source document.");
            }

            var (family, style) = StandardFontReplacement.Request(font);
            if (document.FontResolver?.Resolve(family, style) is not { } source)
            {
                if (Unused(dictionary))
                {
                    continue;
                }

                throw new InvalidOperationException(
                    $"PDF/A and PDF/UA need every font embedded, and the document's FontResolver has no \"{family}\" ({style}) to stand in for " +
                    $"{StandardFonts.PostScriptName(font)}. Register a font with the same widths, such as Liberation Sans for Helvetica, " +
                    "Liberation Serif for Times or Liberation Mono for Courier.");
            }

            StandardFontReplacement.Embed(dictionary, font, source with { Description = $"{source.Description} ({family} {style})" }, objects);
        }

        if (outputIntent && document.Catalog["OutputIntents"] is null)
        {
            using Stream resource = typeof(PdfAWriter).Assembly.GetManifestResourceStream("PdfOmnibus.Color.sRGB-v2-magic.icc")!;
            using var profile = new MemoryStream();
            resource.CopyTo(profile);
            var stream = new PdfStream(profile.ToArray(), new PdfDictionary { ["N"] = new PdfInteger(3) });
            stream.CompressFlate();
            document.Catalog["OutputIntents"] = new PdfArray(
            [
                objects.Add(new PdfDictionary
                {
                    ["Type"] = new PdfName("OutputIntent"),
                    ["S"] = new PdfName("GTS_PDFA1"),
                    ["OutputConditionIdentifier"] = PdfString.FromText(OutputCondition),
                    ["RegistryName"] = PdfString.FromText("http://www.color.org"),
                    ["Info"] = PdfString.FromText(OutputCondition),
                    ["DestOutputProfile"] = objects.Add(stream),
                }),
            ]);
        }
    }

    // The fonts that resources list and none of their content selects. A font something else refers to, or whose content
    // can't be read to the end, counts as used: the file must not claim more than it keeps.
    private static HashSet<PdfDictionary> UnusedFonts(PdfDictionary catalog, PdfObjectTable objects)
    {
        var listed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var used = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (PdfObject item in objects.Reachable(catalog))
        {
            // What draws with resources of its own: a page, a form, appearance or pattern stream, a Type 3 font's glyphs.
            PdfDictionary? holder = item as PdfDictionary ?? (item as PdfStream)?.Dictionary;
            if (holder is not null && objects.Resolve<PdfDictionary>(objects.Resolve<PdfDictionary>(holder["Resources"])?["Font"]) is { } entries)
            {
                IEnumerable<PdfStream>? contents = item is PdfStream stream ? [stream]
                    : objects.Resolve<PdfDictionary>(holder["CharProcs"]) is { } glyphs ? glyphs.Select(e => objects.Resolve<PdfStream>(e.Value)).OfType<PdfStream>()
                    : holder["Contents"] is null ? null
                    : (objects.Resolve<PdfArray>(holder["Contents"]) ?? new PdfArray(holder["Contents"]!)).Select(objects.Resolve<PdfStream>).OfType<PdfStream>();
                HashSet<PdfName>? selected = contents is null ? null : Selected(contents, objects.Resolve<PdfDictionary>(holder["Resources"])!, objects);
                foreach (var (name, value) in entries)
                {
                    if (objects.Resolve<PdfDictionary>(value) is { } font)
                    {
                        HashSet<PdfDictionary> fonts = selected?.Contains(name) == false ? listed : used;
                        fonts.Add(font);
                        fonts.UnionWith((objects.Resolve<PdfArray>(font["DescendantFonts"]) ?? []).Select(objects.Resolve<PdfDictionary>).OfType<PdfDictionary>());
                    }
                }
            }
            else if (holder is not null && objects.Resolve<PdfArray>(holder["Font"]) is { Count: > 0 } state && objects.Resolve<PdfDictionary>(state[0]) is { } set)
            {
                used.Add(set); // a graphics state's font (8.4.5)
            }
        }

        listed.ExceptWith(used);
        return listed;
    }

    // The names of the fonts content selects (Tf), or null when it can't be read to the end.
    private static HashSet<PdfName>? Selected(IEnumerable<PdfStream> contents, PdfDictionary resources, PdfObjectTable objects)
    {
        try
        {
            using var joined = new MemoryStream();
            foreach (PdfStream stream in contents)
            {
                joined.Write(Filters.StreamFilters.Decode(stream, objects));
                joined.WriteByte((byte)'\n');
            }

            return Redaction.ResourceUse.Of(objects, [joined.ToArray()], resources).GetValueOrDefault("Font") ?? [];
        }
        catch (Exception e) when (e is FormatException or NotSupportedException)
        {
            return null;
        }
    }
}
