using PdfOmnibus.Content;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Annotations;

/// <summary>An annotation's flags (ISO 32000-1, 12.5.3, table 165).</summary>
[Flags]
public enum PdfAnnotationFlags
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>A viewer that doesn't know the annotation's type hides it.</summary>
    Invisible = 1,

    /// <summary>Neither shown nor printed.</summary>
    Hidden = 2,

    /// <summary>Printed; without it, an annotation shows on screen only.</summary>
    Print = 4,

    /// <summary>Its appearance doesn't scale with the page's zoom.</summary>
    NoZoom = 8,

    /// <summary>Its appearance doesn't turn with the page.</summary>
    NoRotate = 16,

    /// <summary>Printed, maybe, but not shown on screen.</summary>
    NoView = 32,

    /// <summary>Readers can't interact with it.</summary>
    ReadOnly = 64,

    /// <summary>Readers can't delete it or change its properties, though they may change its contents.</summary>
    Locked = 128,

    /// <summary>Inverts <see cref="NoView"/> for some events, such as the pointer over it.</summary>
    ToggleNoView = 256,

    /// <summary>Readers can't change its contents.</summary>
    LockedContents = 512,
}

/// <summary>
/// An annotation on a page, as <see cref="PdfPage.Annotations"/> reads it, whoever made it: a note, a highlight, a
/// shape, a link, a form field's widget (ISO 32000-1, 12.5). A wrapper around its dictionary.
/// </summary>
public sealed class PdfAnnotation
{
    // The markup annotations (12.5.6.2, table 170): those with an author, replies and a popup.
    private static readonly HashSet<string> MarkupTypes =
    [
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly",
        "StrikeOut", "Stamp", "Caret", "Ink", "FileAttachment", "Sound", "Redact",
    ];

    private readonly List<PdfAnnotation> _replies = [];

    internal PdfAnnotation(PdfDictionary dictionary, PdfReference? reference)
    {
        Dictionary = dictionary;
        Reference = reference;
    }

    /// <summary>The annotation dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    internal PdfReference? Reference { get; }

    /// <summary>The type: Text (a note), Highlight, FreeText, Square, Link, Widget, and so on; empty when the file gives none.</summary>
    public string Subtype => (Dictionary["Subtype"] as PdfName)?.Value ?? "";

    /// <summary>Whether it is a markup annotation (12.5.6.2): one a person adds to comment on the page.</summary>
    public bool IsMarkup => MarkupTypes.Contains(Subtype);

    /// <summary>Where it sits on the page in default user space, normalized: left below right, bottom below top.</summary>
    public (double Left, double Bottom, double Right, double Top) Rectangle
    {
        get
        {
            double[] r = Dictionary["Rect"] is PdfArray array && array.Count == 4 && array.All(n => n is PdfNumber)
                ? [.. array.Cast<PdfNumber>().Select(n => n.ToDouble())] : [0, 0, 0, 0];
            return (Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3]));
        }
    }

    /// <summary>The text it shows or stands for (/Contents): a note's text, a link's description.</summary>
    public string? Contents => Text("Contents");

    /// <summary>Who made it (/T, for markup annotations).</summary>
    public string? Author => IsMarkup ? Text("T") : null;

    /// <summary>What it is about (/Subj).</summary>
    public string? Subject => Text("Subj");

    /// <summary>Its name, unique on the page (/NM).</summary>
    public string? Name => Text("NM");

    /// <summary>When it was last changed (/M), or null when the file gives no date it can be read as.</summary>
    public DateTimeOffset? Modified => Text("M") is { } date ? PdfFormat.ParseDate(date) : null;

    /// <summary>When it was made (/CreationDate, for markup annotations).</summary>
    public DateTimeOffset? Created => Text("CreationDate") is { } date ? PdfFormat.ParseDate(date) : null;

    /// <summary>
    /// Its color (/C): a note's icon, a highlight's ink, a shape's border; gray, RGB or CMYK as the file gives it.
    /// Null when it has none (an empty array is transparent).
    /// </summary>
    public Color? Color
    {
        get
        {
            double[] c = Dictionary["C"] is PdfArray array ? [.. array.OfType<PdfNumber>().Select(n => Math.Clamp(n.ToDouble(), 0, 1))] : [];
            return c.Length switch
            {
                1 => Content.Color.Gray(c[0]),
                3 => Content.Color.Rgb(c[0], c[1], c[2]),
                4 => Content.Color.Cmyk(c[0], c[1], c[2], c[3]),
                _ => null,
            };
        }
    }

    /// <summary>Its flags (/F).</summary>
    public PdfAnnotationFlags Flags => Dictionary["F"] is PdfNumber flags ? (PdfAnnotationFlags)(int)flags.ToDouble() : PdfAnnotationFlags.None;

    /// <summary>How opaque it is drawn (/CA), 1 when the file doesn't say.</summary>
    public double Opacity => Dictionary["CA"] is PdfNumber opacity ? Math.Clamp(opacity.ToDouble(), 0, 1) : 1;

    /// <summary>
    /// For text markup (highlight, underline, strikeout, squiggly), the quadrilaterals it covers, one per line of text
    /// (/QuadPoints): each four points in the order viewers read them, top left, top right, bottom left, bottom right.
    /// </summary>
    public IReadOnlyList<Quad> QuadPoints
    {
        get
        {
            double[] q = Dictionary["QuadPoints"] is PdfArray array && array.All(n => n is PdfNumber)
                ? [.. array.Cast<PdfNumber>().Select(n => n.ToDouble())] : [];
            return [.. Enumerable.Range(0, q.Length / 8).Select(i => q.AsSpan(i * 8, 8).ToArray())
                .Select(p => new Quad((p[4], p[5]), (p[6], p[7]), (p[2], p[3]), (p[0], p[1])))];
        }
    }

    /// <summary>The annotation this one replies to (/IRT), when it is on the same page.</summary>
    public PdfAnnotation? InReplyTo { get; private set; }

    /// <summary>Whether this one replies to <see cref="InReplyTo"/> (/RT /R), rather than groups with it (/RT /Group).</summary>
    public bool IsReply => InReplyTo is not null && (Dictionary["RT"] as PdfName)?.Value is null or "R";

    /// <summary>The annotations that reply to this one, in the page's order.</summary>
    public IReadOnlyList<PdfAnnotation> Replies => _replies;

    /// <summary>The popup that shows a markup annotation's text (/Popup), or for a popup, the annotation it belongs to (/Parent).</summary>
    public PdfAnnotation? Popup { get; private set; }

    /// <summary>Reads a page's /Annots: every entry that is a dictionary, with replies and popups tied together.</summary>
    internal static IReadOnlyList<PdfAnnotation> Read(PdfObjectTable objects, PdfObject? annots)
    {
        var annotations = new List<PdfAnnotation>();
        var byReference = new Dictionary<PdfReference, PdfAnnotation>();
        foreach (PdfObject entry in objects.Resolve<PdfArray>(annots) ?? [])
        {
            if (objects.Resolve<PdfDictionary>(entry) is not { } dictionary)
            {
                continue; // null, or a reference to nothing
            }

            var annotation = new PdfAnnotation(dictionary, entry as PdfReference);
            annotations.Add(annotation);
            if (entry is PdfReference reference)
            {
                byReference.TryAdd(reference, annotation);
            }
        }

        foreach (PdfAnnotation annotation in annotations)
        {
            if (annotation.Dictionary["IRT"] is PdfReference irt && byReference.TryGetValue(irt, out PdfAnnotation? original) && original != annotation)
            {
                annotation.InReplyTo = original;
                original._replies.Add(annotation);
            }

            string key = annotation.Subtype == "Popup" ? "Parent" : "Popup";
            if (annotation.Dictionary[key] is PdfReference other && byReference.TryGetValue(other, out PdfAnnotation? partner))
            {
                annotation.Popup = partner;
            }
        }

        return annotations;
    }

    /// <summary>Ties a reply just made to the annotation it answers.</summary>
    internal static void Reply(PdfAnnotation reply, PdfAnnotation to)
    {
        reply.InReplyTo = to;
        to._replies.Add(reply);
    }

    private string? Text(string key) => (Dictionary[key] as PdfString)?.ToText();

    /// <inheritdoc/>
    public override string ToString() => $"{Subtype} {Rectangle}{(Contents is { Length: > 0 } text ? $" \"{text}\"" : "")}";
}
