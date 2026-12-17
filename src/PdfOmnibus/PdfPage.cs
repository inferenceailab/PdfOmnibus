using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>A page. Create one with <see cref="PdfDocument.AddPage(PageSize)"/>.</summary>
/// <remarks>
/// <para>
/// PdfPage is a <b>wrapper</b> around the page dictionary (ISO 32000-1, 7.7.3.3). It keeps no page
/// data of its own: every property reads or writes <see cref="Dictionary"/>, so the dictionary is
/// the only copy. Keys PdfOmnibus doesn't know about stay in the dictionary and are saved unchanged.
/// </para>
/// <para>Why: docs/adr/0001-high-level-classes-wrap-pdf-objects.md.</para>
/// </remarks>
public sealed partial class PdfPage : IPageResources
{
    // ISO 32000-1, Annex C.2: page sides must be between 3 and 14 400 points (about 1 mm to 5 m).
    private const double MinSide = 3;
    private const double MaxSide = 14_400;

    // A page without a /MediaBox anywhere up its tree is broken; viewers show it US Letter size, as here.
    private static readonly double[] LetterBox = [0, 0, 612, 792];

    private readonly PdfDocument _document;
    private readonly PdfStream? _contentStream; // null for a page of an opened file, or an imported one
    private DrawnPart? _stamp; // what is drawn on such a page, on top of its own content
    private DrawnPart? _underlay; // what is drawn on such a page under its own content
    private List<PdfObject>? _wrapped; // [q, the page's own streams, Q], once something is drawn on such a page

    internal PdfPage(PdfDocument document, PdfDictionary dictionary, PdfReference reference, PdfStream? contentStream)
    {
        _document = document;
        _contentStream = contentStream;
        Dictionary = dictionary;
        Reference = reference;
        Content = new ContentBuilder(this);
        Underlay = new ContentBuilder(this);
    }

    /// <summary>
    /// The page dictionary: this page's actual data. Use it directly for entries
    /// that have no property yet. Changes show up in the properties immediately.
    /// </summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>Width in points, read from /MediaBox, which a page of an opened file may inherit from the page tree.</summary>
    public double Width => MediaBoxSide(0, 2);

    /// <summary>Height in points, read from /MediaBox, which a page of an opened file may inherit from the page tree.</summary>
    public double Height => MediaBoxSide(1, 3);

    /// <summary>
    /// The left edge in points: 0 for a page PdfOmnibus creates, and for most files, but a /MediaBox can start
    /// anywhere. Drawing on a page of an opened file uses its coordinates, so a stamp centered on a page goes at
    /// (<see cref="Left"/> + <see cref="Width"/> / 2, <see cref="Bottom"/> + <see cref="Height"/> / 2).
    /// </summary>
    public double Left => MediaBoxStart(0, 2);

    /// <summary>The bottom edge in points: 0 for a page PdfOmnibus creates. See <see cref="Left"/>.</summary>
    public double Bottom => MediaBoxStart(1, 3);

    /// <summary>
    /// Clockwise rotation in degrees when the page is shown or printed (/Rotate, 7.7.3.3): 0, 90, 180 or 270.
    /// <see cref="Width"/> and <see cref="Height"/> describe the page before rotation.
    /// </summary>
    /// <remarks>An opened file may store any multiple of 90, such as -90 or 450, and pages may inherit it: this gives the angle that results.</remarks>
    public int Rotation
    {
        get => Normalize(Inherited("Rotate", Dictionary));
        set
        {
            if (value % 90 != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Rotation must be a multiple of 90 degrees.");
            }

            // Only an angle that differs from what the page would inherit (0 for a new page) needs an entry.
            int normalized = ((value % 360) + 360) % 360;
            int inherited = Normalize(Inherited("Rotate", Objects.Resolve<PdfDictionary>(Dictionary["Parent"])));
            Dictionary["Rotate"] = normalized == inherited ? null : new PdfInteger(normalized);
        }
    }

    private PdfObjectTable Objects => _document.Objects;

    // Rotations that aren't a multiple of 90 are ignored, as viewers ignore them.
    private static int Normalize(PdfObject? rotate) =>
        rotate is PdfNumber { } number && number.ToDouble() is var angle && angle % 90 == 0 ? (((int)angle % 360) + 360) % 360 : 0;

    /// <summary>Drawing instructions for this page. (0, 0) is the bottom-left corner.</summary>
    /// <remarks>On a page of an opened file, or an imported one, they draw on top of what the page shows already.</remarks>
    public ContentBuilder Content { get; }

    /// <summary>
    /// Drawing instructions under everything else on the page: what <see cref="Content"/> draws and, on a page of an
    /// opened file or an imported one, what the page showed already cover them. For a background, or a page number
    /// or watermark that must hide nothing (iText's "under content").
    /// </summary>
    /// <remarks>
    /// The underlay is drawn first, inside a q/Q pair of its own (ISO 32000-1, 8.4.2): nothing it sets, such as a
    /// transformation, a clip or a color, changes how the rest of the page is drawn. It names fonts, images and
    /// graphics states in the page's resources as <see cref="Content"/> does, so the two share them. Where the
    /// page's own content paints an opaque background, as many scans and some printers' pages do, the underlay
    /// doesn't show.
    /// </remarks>
    public ContentBuilder Underlay { get; }

    /// <summary>
    /// Runs the page's content and reports what it draws to <paramref name="listener"/>: text glyph by glyph,
    /// paths, images, with what form XObjects draw included (ISO 32000-1, 8 and 9). Coordinates are in user space.
    /// </summary>
    /// <remarks>For a page of an opened file, this is its content as it is in the file: what is drawn on it here shows after saving.</remarks>
    public void ReadContent(Reading.IContentListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        byte[] content = _contentStream is not null ? DrawnContent() : OwnContent();
        var resources = Objects.Resolve<PdfDictionary>(Inherited("Resources", Dictionary));
        new Reading.ContentInterpreter(Objects, listener).Run(content, resources, Reading.Matrix.Identity);
    }

    /// <summary>
    /// The page's characters with where they are (9.4.4): text, baseline origin, box, size and angle, in the order
    /// the content draws them, which is often not the order a person reads them in.
    /// </summary>
    public IReadOnlyList<Reading.Letter> GetLetters()
    {
        var letters = new LetterCollector();
        ReadContent(letters);
        return letters.Letters;
    }

    /// <summary>
    /// The page's text in reading order: lines top to bottom, columns one after the other, words joined by
    /// spaces and lines by line breaks. The order comes from where the letters are, not the order the content
    /// draws them in: see <see cref="Reading.TextExtraction"/>.
    /// </summary>
    public string ExtractText() => Reading.TextExtraction.Text(GetLetters());

    /// <summary>
    /// The page's annotations (/Annots), whoever made them: notes, highlights, shapes, stamps, links, form widgets, in
    /// the page's order. A reply knows the annotation it answers, and that one its replies; a note knows its popup.
    /// Entries that aren't annotations, such as a null or a reference to nothing, are skipped.
    /// </summary>
    public IReadOnlyList<PdfAnnotation> Annotations => PdfAnnotation.Read(Objects, Dictionary["Annots"]);

    /// <summary>The page's words in reading order, each with its letters and the rectangle around them.</summary>
    public IReadOnlyList<Reading.Word> GetWords() => [.. Reading.TextExtraction.Lines(GetLetters()).SelectMany(line => line)];

    private sealed class LetterCollector : Reading.IContentListener
    {
        public List<Reading.Letter> Letters { get; } = [];

        public void ShowText(Reading.TextEvent text) => Letters.AddRange(Reading.Letter.From(text));

        public void PaintPath(Reading.PathEvent path)
        {
        }

        public void DrawImage(Reading.ImageEvent image)
        {
        }
    }

    // /Contents: one stream, or an array of them read as one (7.7.3.3), a line break between them. What was drawn
    // here on a page of an opened file and saved (the stamp and the underlay) is left out when asked: it is still in
    // Content and Underlay too.
    private byte[] OwnContent(bool forRedaction = false)
    {
        PdfObject? contents = Dictionary["Contents"];
        IEnumerable<PdfObject?>? parts = Objects.Resolve<PdfArray>(contents);
        using var content = new MemoryStream();
        foreach (PdfObject? part in parts ?? [contents])
        {
            if (Objects.Resolve<PdfStream>(part) is not { } stream)
            {
                // Null, or an object the file doesn't have, which means null (7.3.10): nothing to draw, or to redact.
                if (forRedaction && (Objects.Resolve<PdfObject>(part) is not (null or PdfNull) || Objects.IsUnreadable(part)))
                {
                    throw new FormatException("Cannot redact a page with an entry in /Contents that is not a readable stream.");
                }

                continue;
            }

            if (forRedaction && (ReferenceEquals(stream, _stamp?.Stream) || ReferenceEquals(stream, _underlay?.Stream)))
            {
                continue;
            }

            try
            {
                content.Write(Filters.StreamFilters.Decode(stream, Objects, forRedaction));
                content.WriteByte((byte)'\n');
            }
            catch (Exception e) when (!forRedaction && e is FormatException or NotSupportedException)
            {
                // Extraction is best effort. Redaction must never silently skip a stream.
            }
        }

        return content.ToArray();
    }

    /// <summary>The page's object, which destinations point to.</summary>
    internal PdfReference Reference { get; }

    internal PdfDocument Document => _document;

    /// <summary>
    /// Makes the rectangle (<paramref name="x"/>, <paramref name="y"/>, <paramref name="width"/>,
    /// <paramref name="height"/>) a link to a web address (12.5.6.5, 12.6.4.7). The link is invisible:
    /// draw what shows it, such as underlined text, with <see cref="Content"/>.
    /// </summary>
    public LinkAnnotation AddLink(double x, double y, double width, double height, Uri uri)
    {
        PdfDictionary link = LinkAnnotation.Create(x, y, width, height);
        link["A"] = new PdfDictionary { ["S"] = new PdfName("URI"), ["URI"] = LinkAnnotation.Address(uri) };
        return AddAnnotation(link);
    }

    /// <inheritdoc cref="AddLink(double, double, double, double, Uri)"/>
    public LinkAnnotation AddLink(double x, double y, double width, double height, string url) =>
        AddLink(x, y, width, height, new Uri(url, UriKind.Absolute));

    /// <summary>Makes the rectangle a link to a place in this document (12.3.2).</summary>
    /// <exception cref="ArgumentException">The destination is a page of another document.</exception>
    public LinkAnnotation AddLink(double x, double y, double width, double height, Destination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Document is not null && destination.Document != _document)
        {
            throw new ArgumentException("The destination is a page of another document.", nameof(destination));
        }

        PdfDictionary link = LinkAnnotation.Create(x, y, width, height);
        link["Dest"] = destination.Value;
        return AddAnnotation(link);
    }

    /// <summary>
    /// Makes the rectangle a link that opens another PDF file, at a page or a name it defines (12.6.4.3). A relative
    /// path is relative to the folder of the file this link is in.
    /// </summary>
    /// <param name="x">The left edge of the rectangle.</param>
    /// <param name="y">The bottom edge of the rectangle.</param>
    /// <param name="width">The rectangle's width.</param>
    /// <param name="height">The rectangle's height.</param>
    /// <param name="destination">The file and the place in it.</param>
    /// <param name="newWindow">
    /// True to open the file in a new window, false to replace this document in its window, null to leave it to the
    /// viewer's settings.
    /// </param>
    public LinkAnnotation AddLink(double x, double y, double width, double height, FileDestination destination, bool? newWindow = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        PdfDictionary link = LinkAnnotation.Create(x, y, width, height);
        link["A"] = destination.Action(newWindow);
        return AddAnnotation(link);
    }

    // Annotations are indirect objects listed in the page's /Annots array (12.5.2).
    // An opened file's /Annots may be an indirect array: the annotation goes into that one.
    private LinkAnnotation AddAnnotation(PdfDictionary annotation)
    {
        PdfReference reference = _document.Objects.Add(annotation);
        AddAnnotation(reference);
        return new LinkAnnotation(annotation, reference, Reference);
    }

    /// <summary>Lists an annotation, already an indirect object, in the page's /Annots.</summary>
    internal void AddAnnotation(PdfReference annotation)
    {
        PdfArray annotations = Objects.Resolve<PdfArray>(Dictionary["Annots"]) ?? Dictionary.GetOrAddArray("Annots");
        if (Dictionary["Annots"] is not (PdfArray or PdfReference))
        {
            Dictionary["Annots"] = annotations; // anything else there was broken
        }

        annotations.Add(annotation);
    }

    /// <summary>Creates the dictionary for a new page. /Contents is added by the caller.</summary>
    internal static PdfDictionary CreateDictionary(PageSize size, PdfReference parent)
    {
        if (size.Width is < MinSide or > MaxSide || size.Height is < MinSide or > MaxSide)
        {
            throw new ArgumentOutOfRangeException(
                nameof(size), size, $"Page width and height must be between {MinSide} and {MaxSide} points.");
        }

        return new PdfDictionary
        {
            ["Type"] = new PdfName("Page"),
            ["Parent"] = parent,
            ["MediaBox"] = PdfArray.FromNumbers(0, 0, size.Width, size.Height),
            ["Resources"] = new PdfDictionary(),
        };
    }

    /// <summary>
    /// Copies the drawing instructions into the /Contents stream. Content is the one part of a
    /// page that is collected outside the dictionary, because operators are appended one by one.
    /// </summary>
    internal void FlushContent(bool compress)
    {
        if (_contentStream is null)
        {
            Surround(Underlay.ToArray(), Content.ToArray(), compress);
            return;
        }

        _contentStream.SetData(DrawnContent());
        if (compress)
        {
            _contentStream.CompressFlate();
        }
    }

    // A page PdfOmnibus makes has one stream: the underlay in a q/Q pair, then the content.
    private byte[] DrawnContent()
    {
        byte[] content = Content.ToArray();
        return Underlay.ToArray() is { Length: > 0 } underlay ? [.. Wrapped(underlay), .. content] : content;
    }

    private static byte[] Wrapped(byte[] content) => [.. "q\n"u8, .. content, .. "\nQ\n"u8];

    // A page of an opened file, or an imported one, keeps its content; what is drawn on it goes on top (8.4.2,
    // 7.8.2), what its underlay draws underneath. /Contents becomes [the underlay, q, the page's own streams, Q, the
    // stamp]. The underlay restores what it changes, so the page's own content starts from the initial state it
    // expects; whatever state that content leaves (a transformation, a clip, a color) is undone by Q, so the stamp
    // is drawn as placed. A part nothing was ever drawn in is left out.
    private void Surround(byte[] underlay, byte[] stamp, bool compress)
    {
        if (_wrapped is null)
        {
            if (underlay.Length == 0 && stamp.Length == 0)
            {
                return;
            }

            PdfObject? own = Dictionary["Contents"];
            List<PdfObject> streams = Objects.Resolve<PdfObject>(own) switch
            {
                PdfArray array => [.. array],
                PdfStream => [own!],
                _ => [],
            };
            _wrapped = [Objects.Add(new PdfStream("q\n"u8.ToArray())), .. streams, Objects.Add(new PdfStream("\nQ\n"u8.ToArray()))];
        }

        Fill(ref _underlay, underlay.Length > 0 ? Wrapped(underlay) : [], compress);
        Fill(ref _stamp, stamp, compress);
        Dictionary["Contents"] = new PdfArray(
        [
            .. _underlay is { } under ? [under.Reference] : Array.Empty<PdfObject>(),
            .. _wrapped,
            .. _stamp is { } over ? [over.Reference] : Array.Empty<PdfObject>(),
        ]);
    }

    // A part's stream gets its data; the stream is made the first time there is any. Once made it stays, emptied
    // if need be, so what it held before is never saved again.
    private void Fill(ref DrawnPart? part, byte[] data, bool compress)
    {
        if (part is null)
        {
            if (data.Length == 0)
            {
                return;
            }

            var stream = new PdfStream([]);
            part = new DrawnPart(stream, Objects.Add(stream));
        }

        part.Stream.SetData(data);
        if (compress && data.Length > 0)
        {
            part.Stream.CompressFlate();
        }
    }

    /// <summary>A stream of what was drawn on a page of an opened file, and its reference in /Contents.</summary>
    private sealed record DrawnPart(PdfStream Stream, PdfReference Reference);

    // Rectangles are [x1 y1 x2 y2] with opposite corners in any order (7.9.5), hence Math.Abs. The array
    // and each number in it may be indirect objects in an opened file.
    private double MediaBoxSide(int first, int second) => MediaBoxEdges(first, second) is (double a, double b) ? Math.Abs(b - a) : LetterBox[second] - LetterBox[first];

    private double MediaBoxStart(int first, int second) => MediaBoxEdges(first, second) is (double a, double b) ? Math.Min(a, b) : LetterBox[first];

    private (double, double)? MediaBoxEdges(int first, int second) =>
        Objects.Resolve<PdfArray>(Inherited("MediaBox", Dictionary)) is { Count: 4 } box
            && Objects.Resolve<PdfNumber>(box[first]) is { } a && Objects.Resolve<PdfNumber>(box[second]) is { } b
            ? (a.ToDouble(), b.ToDouble())
            : null;

    /// <summary>The entry as the nearest ancestor holds it (a reference stays a reference), for flattening a page tree.</summary>
    internal PdfObject? InheritedEntry(PdfName key)
    {
        const int MaxDepth = 256;
        PdfDictionary? node = Objects.Resolve<PdfDictionary>(Dictionary["Parent"]);
        for (int depth = 0; node is not null && depth < MaxDepth; depth++)
        {
            if (node[key] is { } value and not PdfNull)
            {
                return value;
            }

            node = Objects.Resolve<PdfDictionary>(node["Parent"]);
        }

        return null;
    }

    // An attribute pages inherit (7.7.3.4: /Resources, /MediaBox, /CropBox, /Rotate): the page's own entry,
    // else the nearest ancestor's, following /Parent up the page tree. Resolved if indirect.
    private PdfObject? Inherited(PdfName key, PdfDictionary? start)
    {
        const int MaxDepth = 256; // a /Parent loop in a broken file ends here
        PdfDictionary? node = start;
        for (int depth = 0; node is not null && depth < MaxDepth; depth++)
        {
            if (Objects.Resolve<PdfObject>(node[key]) is { } value and not PdfNull)
            {
                return value;
            }

            node = Objects.Resolve<PdfDictionary>(node["Parent"]);
        }

        return null;
    }

    PdfName IPageResources.Font(StandardFont font) =>
        GetResourceName("Font", "F", _document.GetFontReference(font));

    PdfName IPageResources.Font(PdfFont font) => font.Document == _document
        ? GetResourceName("Font", "F", font.Reference)
        : throw new ArgumentException("This font was embedded in another document. Embed it in this one with EmbedFont.", nameof(font));

    PdfName IPageResources.GraphicsState(double? strokeAlpha, double? fillAlpha) =>
        GetResourceName("ExtGState", "GS", _document.GetGraphicsStateReference(strokeAlpha, fillAlpha));

    PdfName IPageResources.Image(PdfImage image) =>
        GetResourceName("XObject", "Im", _document.GetImageReference(image));

    PdfName IPageResources.Form(PdfPageForm form) => form.Document == _document
        ? GetResourceName("XObject", "Fm", form.Reference)
        : throw new ArgumentException("The page form was imported into another document; import it into this one.", nameof(form));

    int IPageResources.Tag(Structure.PdfStructureElement element)
    {
        if (!element.BelongsTo(Objects))
        {
            throw new ArgumentException("The structure element belongs to another document.", nameof(element));
        }

        if (_contentStream is null)
        {
            throw new InvalidOperationException("Content added to a page of an opened file can't be tagged: its own content may use the same MCIDs.");
        }

        int mcid = MarkedContent.Count;
        MarkedContent.Add(element.Reference);
        element.AddContent(Reference, mcid);
        return mcid;
    }

    /// <summary>The structure element each of the page's marked-content IDs belongs to, by MCID: its parent tree entry.</summary>
    internal List<PdfObject> MarkedContent { get; } = [];

    /// <summary>The page's array in the parent tree, kept from one save to the next.</summary>
    internal PdfReference? ParentTreeEntry { get; set; }

    /// <summary>
    /// Returns this page's name for a shared object in one resource category (/Font, /ExtGState,
    /// and /XObject for images later), adding it as prefix1, prefix2, ... the first time (7.8.3).
    /// The object itself belongs to the document; the page only maps a short name to it.
    /// </summary>
    private PdfName GetResourceName(PdfName category, string prefix, PdfReference reference)
    {
        PdfDictionary entries = Own(Own(Dictionary, "Resources"), category);

        foreach (var (name, value) in entries)
        {
            if (value is PdfReference existing && existing == reference)
            {
                return name;
            }
        }

        // Pick the first free name. Parsed pages may already use /F1, /F3 and so on.
        for (int i = entries.Count + 1; ; i++)
        {
            var name = new PdfName($"{prefix}{i}");
            if (!entries.ContainsKey(name))
            {
                entries[name] = reference;
                return name;
            }
        }
    }

    // A dictionary entry this page can add to without changing other pages (7.8.3). A page of an opened file may
    // share its /Resources with other pages through a reference, or inherit them from the page tree, and so may
    // a category such as /Font: the page then gets its own copy, holding the same entries, before anything is added.
    private PdfDictionary Own(PdfDictionary parent, PdfName key)
    {
        PdfObject? value = parent[key];
        if (value is PdfDictionary own)
        {
            return own;
        }

        PdfDictionary? shared = Objects.Resolve<PdfDictionary>(value)
            ?? (ReferenceEquals(parent, Dictionary) ? Objects.Resolve<PdfDictionary>(Inherited(key, Objects.Resolve<PdfDictionary>(Dictionary["Parent"]))) : null);
        var copy = (PdfDictionary)Direct(shared ?? []);
        parent[key] = copy;
        return copy;
    }

    // A copy of what a value holds directly: dictionaries and arrays inside are copied too, so the copy shares
    // none of them; references stay references.
    private static PdfObject Direct(PdfObject value) => value switch
    {
        PdfDictionary dictionary => dictionary.Aggregate(new PdfDictionary(), (copy, entry) =>
        {
            copy[entry.Key] = Direct(entry.Value);
            return copy;
        }),
        PdfArray array => new PdfArray(array.Select(Direct)),
        _ => value,
    };
}
