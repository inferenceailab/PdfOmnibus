using PdfOmnibus.Objects;

namespace PdfOmnibus.Annotations;

/// <summary>
/// A link: a rectangle on a page that opens a web address, goes to a place in the document or opens another PDF file
/// when clicked (ISO 32000-1, 12.5.6.5). Create one with <see cref="PdfPage.AddLink(double, double, double, double, Uri)"/>,
/// <see cref="PdfPage.AddLink(double, double, double, double, PdfOmnibus.Destination)"/> or
/// <see cref="PdfPage.AddLink(double, double, double, double, PdfOmnibus.FileDestination, bool?)"/>.
/// </summary>
/// <remarks>
/// A wrapper around the annotation dictionary, which lives in the page's <c>/Annots</c> array:
/// <code>
/// &lt;&lt; /Type /Annot /Subtype /Link /Rect [72 700 172 714] /Border [0 0 0]
///    /A &lt;&lt; /S /URI /URI (https://example.com/) &gt;&gt; &gt;&gt;       a web address (12.6.4.7)
///    /Dest [3 0 R /XYZ null 500 null]                        or a place in the document (12.3.2)
///    /A &lt;&lt; /S /GoToR /F (b.pdf) /D [0 /Fit] &gt;&gt;            or a place in another file (12.6.4.3)
/// </code>
/// The rectangle is invisible: the page's content draws whatever shows the link (underlined text, a button).
/// </remarks>
public sealed class LinkAnnotation
{
    internal LinkAnnotation(PdfDictionary dictionary, PdfReference reference, PdfReference page)
    {
        Dictionary = dictionary;
        Reference = reference;
        Page = page;
    }

    /// <summary>The annotation dictionary: the link's actual data.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>
    /// What the link does, in words (/Contents), for those who can't see what the page shows: "Opens the
    /// specification", say. PDF/UA requires one (ISO 14289-1, 7.18.5).
    /// </summary>
    public string? Description
    {
        get => (Dictionary["Contents"] as PdfString)?.ToText();
        set
        {
            if (value is null)
            {
                Dictionary.Remove("Contents");
            }
            else
            {
                Dictionary["Contents"] = PdfString.FromText(value);
            }
        }
    }

    internal PdfReference Reference { get; }

    internal PdfReference Page { get; }

    /// <summary>The web address the link opens, or null when it goes to a destination or another file.</summary>
    public Uri? Uri => Dictionary["A"] is PdfDictionary { } action && action["URI"] is PdfString address
        ? new Uri(address.ToText(), UriKind.Absolute)
        : null;

    /// <summary>The destination the link goes to, as its PDF object, or null when it opens a web address or another file.</summary>
    public PdfObject? Destination => Dictionary["Dest"];

    /// <summary>The place in another PDF file the link opens (a remote go-to action), or null when it doesn't open one.</summary>
    public FileDestination? FileDestination => FileDestination.FromAction(Dictionary["A"]);

    /// <summary>
    /// Whether a link to another file opens it in a new window (/NewWindow): true, false, or null when the link leaves
    /// it to the viewer or opens no other file.
    /// </summary>
    public bool? NewWindow => Dictionary["A"] is PdfDictionary { } action && action["S"] is PdfName { Value: "GoToR" } && action["NewWindow"] is PdfBoolean flag
        ? flag.Value
        : null;

    internal static PdfDictionary Create(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !(width > 0) || !(height > 0) || !double.IsFinite(width) || !double.IsFinite(height))
        {
            throw new ArgumentOutOfRangeException(nameof(width), "A link needs a finite position and a positive width and height.");
        }

        return new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Link"),
            ["Rect"] = PdfArray.FromNumbers(x, y, x + width, y + height),
            ["Border"] = PdfArray.FromNumbers(0, 0, 0), // no border: viewers draw a 1-point one by default
            ["F"] = new PdfInteger(4), // printed with the page, as PDF/A requires of every annotation (ISO 19005-2, 6.3.2)
        };
    }

    /// <summary>
    /// A URI action's address: 7-bit ASCII (12.6.4.7), so an international domain becomes its
    /// punycode form and other characters are percent-encoded.
    /// </summary>
    internal static PdfString Address(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            throw new ArgumentException("A link needs an absolute address, like https://example.com/.", nameof(uri));
        }

        string ascii = uri.HostNameType == UriHostNameType.Dns && uri.Host != uri.IdnHost
            ? new UriBuilder(uri) { Host = uri.IdnHost }.Uri.AbsoluteUri
            : uri.AbsoluteUri;
        return ascii.All(char.IsAscii)
            ? new PdfString([.. ascii.Select(c => (byte)c)])
            : throw new ArgumentException($"The address {uri} can't be written in ASCII.", nameof(uri));
    }
}
