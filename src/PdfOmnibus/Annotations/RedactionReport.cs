namespace PdfOmnibus.Annotations;

/// <summary>
/// What applying redactions removed (ISO 32000-1, 12.5.6.23): from page content and the forms it draws, glyph by
/// glyph, path by path, pixel by pixel; and what it couldn't take apart, and so removed whole.
/// </summary>
public sealed class RedactionReport
{
    private readonly List<string> _warnings = [];

    /// <summary>The redaction marks applied, which are gone from the pages.</summary>
    public int Applied { get; internal set; }

    /// <summary>Glyphs removed from text, visible or not.</summary>
    public int GlyphsRemoved { get; internal set; }

    /// <summary>Paths that lost what they drew in the areas: lines cut short, shapes cut, paths gone.</summary>
    public int PathsCut { get; internal set; }

    /// <summary>Images whose pixels in the areas were cleared, the rest kept.</summary>
    public int ImagesCleared { get; internal set; }

    /// <summary>Images removed whole: covered by an area, or of a kind whose pixels can't be read here.</summary>
    public int ImagesRemoved { get; internal set; }

    /// <summary>Form XObjects that drew in an area, replaced by redacted copies where it was.</summary>
    public int FormsRewritten { get; internal set; }

    /// <summary>Annotations in an area removed (notes, links, highlights, ...), with their replies; not the marks.</summary>
    public int AnnotationsRemoved { get; internal set; }

    /// <summary>Form fields removed because a widget of theirs showed its value in an area.</summary>
    public int FieldsRemoved { get; internal set; }

    /// <summary>The runs of text removed, as the glyphs read: what the document is then searched for elsewhere.</summary>
    internal List<string> RemovedText { get; } = [];

    /// <summary>The fonts glyphs were removed from.</summary>
    internal HashSet<Objects.PdfDictionary> FontsTouched { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>What was removed more broadly than the areas, or couldn't be removed, and why.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    internal void Warn(string warning)
    {
        if (!_warnings.Contains(warning))
        {
            _warnings.Add(warning);
        }
    }

    internal void Add(RedactionReport other)
    {
        Applied += other.Applied;
        GlyphsRemoved += other.GlyphsRemoved;
        PathsCut += other.PathsCut;
        ImagesCleared += other.ImagesCleared;
        ImagesRemoved += other.ImagesRemoved;
        FormsRewritten += other.FormsRewritten;
        AnnotationsRemoved += other.AnnotationsRemoved;
        FieldsRemoved += other.FieldsRemoved;
        RemovedText.AddRange(other.RemovedText);
        FontsTouched.UnionWith(other.FontsTouched);
        foreach (string warning in other.Warnings)
        {
            Warn(warning);
        }
    }
}
