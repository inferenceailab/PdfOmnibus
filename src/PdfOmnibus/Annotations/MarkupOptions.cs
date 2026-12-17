using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Annotations;

/// <summary>What text markup does to the text under it (ISO 32000-1, 12.5.6.10).</summary>
public enum PdfTextMarkupType
{
    /// <summary>A highlight, as a marker pen: the color multiplied with the page, so the text shows through.</summary>
    Highlight,

    /// <summary>A line under each line of text.</summary>
    Underline,

    /// <summary>A line through each line of text.</summary>
    StrikeOut,

    /// <summary>A wavy line under each line of text.</summary>
    Squiggly,
}

/// <summary>The icon a note shows on the page (12.5.6.4).</summary>
public enum PdfNoteIcon
{
    /// <summary>A sheet of paper with lines.</summary>
    Note,

    /// <summary>A speech bubble.</summary>
    Comment,
}

/// <summary>Who made a markup annotation, when, and how it looks: shared by notes, free text, text markup and shapes.</summary>
public sealed record MarkupOptions
{
    /// <summary>Who made it (/T); viewers show it in their comments list.</summary>
    public string? Author { get; init; }

    /// <summary>What it is about (/Subj).</summary>
    public string? Subject { get; init; }

    /// <summary>
    /// Its color: a note's icon, a highlight's ink, a line's or a shape's stroke, free text's text. Null for the type's
    /// usual one: yellow for notes and highlights, red for strikeouts, blue for underlines, black for the rest.
    /// </summary>
    public Color? Color { get; init; }

    /// <summary>How opaque it is drawn (/CA), 1 by default.</summary>
    public double Opacity { get; init; } = 1;

    /// <summary>When it was made and last changed (/CreationDate, /M); null for now.</summary>
    public DateTimeOffset? Date { get; init; }

    /// <summary>A name for it, unique on the page (/NM), or null for none.</summary>
    public string? Name { get; init; }

    /// <summary>
    /// Free text's font, Helvetica by default. Text outside Latin-1 needs an embedded font; PDF/A needs one too, which
    /// a <see cref="PdfDocument.FontResolver"/> gives Helvetica.
    /// </summary>
    public Font? Font { get; init; }
}
