using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;
using PdfOmnibus.Images;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Parsing;
using PdfOmnibus.Security;
using PdfOmnibus.Signatures;

namespace PdfOmnibus;

/// <summary>
/// A PDF document you build page by page, then save.
/// <code>
/// var document = new PdfDocument();
/// var page = document.AddPage(PageSize.A4);
/// page.Content.BeginText().SetFont(StandardFont.Helvetica, 24).MoveTextPosition(72, 770).ShowText("Hello").EndText();
/// document.Save("hello.pdf");
/// </code>
/// </summary>
/// <remarks>
/// The PDF objects exist from the moment you create them, and the high-level classes wrap them
/// (docs/adr/0001-high-level-classes-wrap-pdf-objects.md). The object graph:
/// <code>
/// trailer ─► Catalog ─► Pages (page tree) ─► Page ─► Contents (stream)
///    │                      ▲                  │
///    ▼                      └──── /Parent ─────┤
///  Info                                        └─► Resources ─► Font
/// </code>
/// </remarks>
public sealed class PdfDocument
{
    private readonly List<PdfPage> _pages = [];
    // Objects shared across pages (fonts, graphics states, later images), keyed by what makes them distinct.
    private readonly Dictionary<object, PdfReference> _shared = [];
    private readonly List<PdfFont> _embeddedFonts = [];
    private PdfDictionary _pageTree;
    private PdfArray _kids = [];
    private readonly PdfReference _catalogRef;
    private PdfReference _pageTreeRef;
    private readonly PdfReference _infoRef;
    private readonly PdfString _fileId;
    private readonly Guid _documentId;
    private PdfStream? _metadata;
    private PdfReference? _metadataRef;

    // An opened file: its trailer (for the keys PdfOmnibus doesn't know), whether it had /Info, and the objects a
    // save leaves out (the encryption dictionary: the saved file is decrypted).
    private readonly PdfDictionary? _openedTrailer;
    private readonly ObjectResolver? _file; // the opened file: its bytes and cross-reference, for incremental updates
    private readonly bool _hadInfo;
    private readonly HashSet<int> _leaveOut = [];
    private bool _rebuildPageTree; // repaired while reading, or pages removed or moved: written flat when saved
    private readonly HashSet<int> _garbage = []; // objects removed pages and attachments used: left out when saving, if nothing else uses them

    // One import per source document, which remembers what it copied: shared fonts and images go over once.
    private readonly Dictionary<PdfDocument, PageImport> _imports = [];
    private PdfAttachments? _attachments;
    private (string FileName, XmpSchema Schema)? _invoice; // the invoice AttachInvoice attached, and its XMP

    /// <summary>Objects no longer used where they were: left out when saving, if nothing else uses them.</summary>
    internal void Discard(params IEnumerable<PdfObject?> values)
    {
        foreach (PdfObject? value in values)
        {
            if (value is PdfReference reference)
            {
                _garbage.Add(reference.ObjectNumber);
            }
        }
    }

    /// <summary>A new, empty document.</summary>
    public PdfDocument()
    {
        Objects = new PdfObjectTable();
        Warnings = [];
        Permissions = PdfPermissions.All;

        // Document catalog (7.7.2): the root of the object graph.
        Catalog = new PdfDictionary { ["Type"] = new PdfName("Catalog") };
        _catalogRef = Objects.Add(Catalog);

        // Page tree (7.7.3). One flat node holding every page works fine for normal documents.
        // Very large documents use a balanced tree so viewers can find page N quickly.
        _pageTree = new PdfDictionary
        {
            ["Type"] = new PdfName("Pages"),
            ["Kids"] = _kids,
            ["Count"] = new PdfInteger(0),
        };
        _pageTreeRef = Objects.Add(_pageTree);
        Catalog["Pages"] = _pageTreeRef;

        var info = new PdfDictionary();
        _infoRef = Objects.Add(info);
        Info = new DocumentInfo(info, Objects) { Producer = "PdfOmnibus", CreationDate = DateTimeOffset.Now };
        Outline = new Outline(this);
        ViewerPreferences = new ViewerPreferences(Catalog, Objects);

        // File identifier (14.4): required for encryption and PDF 2.0, recommended always.
        // When a file is first written, both halves of /ID are the same.
        _documentId = Guid.NewGuid();
        _fileId = new PdfString(_documentId.ToByteArray(), PdfStringFormat.Hexadecimal);
    }

    // An opened file: the trailer leads to the catalog, the catalog to the page tree (7.7.2, 7.7.3).
    private PdfDocument(ObjectResolver file)
    {
        Objects = new PdfObjectTable(file);
        Warnings = file.Warnings;
        IsEncrypted = file.Security is not null;
        Permissions = file.Security?.Permissions ?? PdfPermissions.All;
        PdfDictionary trailer = file.Trailer;
        Catalog = Objects.Resolve<PdfDictionary>(trailer["Root"])
            ?? throw new PdfParseException("The trailer has no /Root catalog dictionary", 0);
        _catalogRef = IndirectOrAdded(trailer["Root"]!, Catalog);
        _pageTree = Objects.Resolve<PdfDictionary>(Catalog["Pages"])
            ?? throw new PdfParseException("The catalog has no /Pages tree", 0);
        _pageTreeRef = IndirectOrAdded(Catalog["Pages"]!, _pageTree);
        _kids = Objects.Resolve<PdfArray>(_pageTree["Kids"]) ?? [];
        if (_pageTree["Type"] is PdfName { Value: "Page" } && _pageTree["Kids"] is null)
        {
            // /Pages leads straight to a page, without a tree: viewers show that one page.
            _rebuildPageTree = true;
            CollectPages(new PdfArray(_pageTreeRef), [], depth: 0);
        }
        else
        {
            _rebuildPageTree = _pageTree["Kids"] is not null && Objects.Resolve<PdfArray>(_pageTree["Kids"]) is null;
            _pageTree["Kids"] = _pageTree["Kids"] is PdfReference && !_rebuildPageTree ? _pageTree["Kids"] : _kids;
            CollectPages(_kids, [_pageTreeRef.ObjectNumber], depth: 0);
        }

        if (_rebuildPageTree)
        {
            file.AddWarning($"The page tree is broken (a loop, a page listed twice or inline, or a node that can't be read); {_pages.Count} pages were found in it, and it is rebuilt as one node when saved.");
        }

        PdfDictionary? existingInfo = Objects.Resolve<PdfDictionary>(trailer["Info"]);
        _hadInfo = existingInfo is not null;
        PdfDictionary info = existingInfo ?? new PdfDictionary();
        _infoRef = trailer["Info"] is PdfReference infoRef && Objects.Resolve(infoRef) == info ? infoRef : Objects.Add(info);
        Info = new DocumentInfo(info, Objects);
        Outline = new Outline(this);
        ViewerPreferences = new ViewerPreferences(Catalog, Objects);

        // The first half of /ID stays the same for the life of the document (14.4).
        var id = Objects.Resolve<PdfArray>(trailer["ID"]) is { Count: 2 } ids ? Objects.Resolve<PdfString>(ids[0]) : null;
        _fileId = id ?? new PdfString(Guid.NewGuid().ToByteArray(), PdfStringFormat.Hexadecimal);
        _documentId = _fileId.Bytes.Length == 16 ? new Guid(_fileId.Bytes.ToArray()) : Guid.NewGuid();

        _openedTrailer = trailer;
        _file = file;
        if (file.EncryptionDictionary > 0)
        {
            _leaveOut.Add(file.EncryptionDictionary);
        }
    }

    /// <summary>
    /// Opens a PDF file. Only its cross-reference is read now; each object is parsed the first time it's
    /// used, so the pages of a large file are there at once. Files with incremental updates, cross-reference
    /// streams and object streams all open.
    /// </summary>
    /// <remarks>
    /// <para>A damaged file is repaired as viewers repair it, and <see cref="Warnings"/> says what was wrong;
    /// <see cref="PdfOpenOptions.Strict"/> makes damage an error instead.</para>
    /// <para>Change it and <see cref="Save(Stream)"/> it: the file is written out in full, keeping what PdfOmnibus doesn't know.</para>
    /// </remarks>
    /// <exception cref="PdfParseException">The file is not a PDF, or it is too broken to repair (or broken at all, when strict).</exception>
    /// <exception cref="PdfPasswordException">The file is encrypted, and <see cref="PdfOpenOptions.Password"/> is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">Encrypted with certificates or an unknown algorithm.</exception>
    public static PdfDocument Open(string path, PdfOpenOptions? options = null) => Open(File.ReadAllBytes(path), options);

    /// <summary>Opens a PDF from a stream, which is read to its end. See <see cref="Open(string, PdfOpenOptions?)"/>.</summary>
    /// <exception cref="PdfParseException">The data is not a PDF, or it is too broken to repair (or broken at all, when strict).</exception>
    public static PdfDocument Open(Stream stream, PdfOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return Open(copy.ToArray(), options);
    }

    /// <summary>
    /// Opens a PDF held in memory. See <see cref="Open(string, PdfOpenOptions?)"/>. Don't change the array while
    /// the document is in use: objects are read from it when first needed.
    /// </summary>
    /// <exception cref="PdfParseException">The data is not a PDF, or it is too broken to repair (or broken at all, when strict).</exception>
    public static PdfDocument Open(byte[] data, PdfOpenOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new PdfDocument(new ObjectResolver(data, options?.Strict ?? false, options?.Password));
    }

    /// <summary>
    /// What was wrong with an opened file and how it was read anyway: empty for a sound file and for a new
    /// document. Objects are read when first used, so warnings about them appear then.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>Whether the opened file was encrypted (7.6). Its strings and streams are decrypted as they load.</summary>
    public bool IsEncrypted { get; }

    /// <summary>
    /// What the opened file lets readers do: its /P permissions when opened with the user password, everything
    /// when opened with the owner password, or when it isn't encrypted. Honoring them is up to the application.
    /// </summary>
    public PdfPermissions Permissions { get; }

    // Kids, the catalog and the page tree must be indirect objects; a broken file may have them inline.
    private PdfReference IndirectOrAdded(PdfObject value, PdfObject resolved) => value as PdfReference ?? Objects.Add(resolved);

    // The page tree in order (7.7.3.2): /Pages nodes list their /Kids, /Page leaves are the pages. A node
    // reached twice (a loop, or a page listed twice) is skipped, so a broken tree can't hang the reader.
    private void CollectPages(PdfArray kids, HashSet<int> visited, int depth)
    {
        const int MaxDepth = 256; // real trees are a few levels deep
        _rebuildPageTree |= depth >= MaxDepth;
        for (int i = 0; i < kids.Count && depth < MaxDepth; i++)
        {
            if (kids[i] is PdfReference { ObjectNumber: var number } && !visited.Add(number) || Objects.Resolve<PdfDictionary>(kids[i]) is not { } node)
            {
                _rebuildPageTree = true;
                continue;
            }

            if (kids[i] is not PdfReference reference)
            {
                _rebuildPageTree = true;
                reference = Objects.Add(node);
                kids[i] = reference;
            }

            bool isNode = node["Type"] is PdfName { Value: "Pages" } || (node["Type"] is not PdfName { Value: "Page" } && node["Kids"] is not null);
            if (isNode)
            {
                if (Objects.Resolve<PdfArray>(node["Kids"]) is { } children)
                {
                    CollectPages(children, visited, depth + 1);
                }
                else
                {
                    _rebuildPageTree = true;
                }
            }
            else
            {
                _pages.Add(new PdfPage(this, node, reference, contentStream: null));
            }
        }
    }

    // A broken page tree (a loop, a page listed twice or inline, a page as the root, /Kids that isn't an array)
    // is saved as one flat node holding the pages that were found, in order. Each page first gets the
    // attributes it inherited, so it shows as before; every reader then finds the same pages.
    private void RebuildPageTree()
    {
        foreach (PdfPage page in _pages)
        {
            foreach (string key in (ReadOnlySpan<string>)["Resources", "MediaBox", "CropBox", "Rotate"])
            {
                if (page.Dictionary[key] is null && page.InheritedEntry(key) is { } value)
                {
                    page.Dictionary[key] = value;
                }
            }
        }

        if (_pageTree["Type"] is PdfName { Value: "Page" })
        {
            _pageTree = new PdfDictionary();
            _pageTreeRef = Objects.Add(_pageTree);
            Catalog["Pages"] = _pageTreeRef;
        }

        _kids = new PdfArray(_pages.Select(page => (PdfObject)page.Reference));
        _pageTree["Type"] = new PdfName("Pages");
        _pageTree["Kids"] = _kids;
        _pageTree["Count"] = new PdfInteger(_pages.Count);
        _pageTree["Parent"] = null;
        foreach (PdfPage page in _pages)
        {
            page.Dictionary["Parent"] = _pageTreeRef;
        }

        _rebuildPageTree = false;
    }

    /// <summary>Every indirect object in the document. Each gets its object number when it's added.</summary>
    public PdfObjectTable Objects { get; }

    /// <summary>The document catalog (7.7.2), for entries that have no property yet.</summary>
    public PdfDictionary Catalog { get; }

    /// <summary>The document's pages, in order.</summary>
    public IReadOnlyList<PdfPage> Pages => _pages;

    /// <summary>The document information: title, author, dates.</summary>
    public DocumentInfo Info { get; }

    /// <summary>The bookmarks a viewer shows in its sidebar (12.3.3). The catalog gets /Outlines with the first one.</summary>
    public Outline Outline { get; }

    /// <summary>The files attached to the document (7.11.4): add, list, read and remove them. See <see cref="PdfAttachments"/>.</summary>
    public PdfAttachments Attachments => _attachments ??= new PdfAttachments(this);

    /// <summary>
    /// Makes the document a hybrid e-invoice, ZUGFeRD 2 / Factur-X 1 (the same format): its CII XML attached as they
    /// say, for software to read while people read the pages. The XML names its profile (BT-24), which decides the rest:
    /// <code>
    /// var document = new PdfDocument { PdfA = PdfAConformance.PdfA3b, FontResolver = fonts };
    /// // ... the invoice's pages ...
    /// document.AttachInvoice(File.ReadAllBytes("invoice.xml"));
    /// </code>
    /// </summary>
    /// <remarks>
    /// <para>The XML is attached as <c>factur-x.xml</c> (<c>xrechnung.xml</c> for the XRECHNUNG profile), text/xml,
    /// associated with the document as Data for MINIMUM and BASIC WL and as Alternative otherwise (Factur-X 1.07, 6.2);
    /// the XMP gets the Factur-X properties and the extension schema that describes them (6.3). PdfOmnibus doesn't write or
    /// check the XML's content: validate it with a ZUGFeRD validator, such as Mustang's.</para>
    /// <para>The document must be saved as PDF/A-3 (<see cref="PdfA"/>): saving it otherwise throws.</para>
    /// </remarks>
    /// <param name="xml">The invoice in UN/CEFACT Cross Industry Invoice XML (an rsm:CrossIndustryInvoice).</param>
    /// <param name="relationship">
    /// The relationship to give it instead of the profile's: France allows Source or Data for BASIC, EN 16931 and
    /// EXTENDED, where Germany allows only Alternative.
    /// </param>
    /// <exception cref="ArgumentException">Not CII XML, a profile PdfOmnibus doesn't know, or an invoice attached already.</exception>
    public PdfInvoice AttachInvoice(byte[] xml, PdfAttachmentRelationship? relationship = null)
    {
        ArgumentNullException.ThrowIfNull(xml);
        string? guideline = InvoiceXml.Guideline(xml);
        InvoiceProfile profile = InvoiceXml.Profile(guideline) ?? throw new ArgumentException(
            $"The invoice's guideline ID (BT-24) is \"{guideline}\", which isn't a ZUGFeRD 2 / Factur-X profile PdfOmnibus knows: MINIMUM, BASIC WL, BASIC, EN 16931, EXTENDED or XRECHNUNG.",
            nameof(xml));
        if (Invoice is { } existing)
        {
            throw new ArgumentException($"The document has an invoice already ({existing.Attachment.Name}): a ZUGFeRD or Factur-X PDF carries one.", nameof(xml));
        }

        bool xrechnung = profile == InvoiceProfile.XRechnung;
        string fileName = xrechnung ? "xrechnung.xml" : "factur-x.xml";
        PdfAttachment attachment = Attachments.Add(fileName, xml, "text/xml", xrechnung ? "XRechnung invoice" : "Factur-X invoice",
            relationship: relationship ?? InvoiceXml.Relationship(profile));
        _invoice = (fileName, InvoiceXml.Schema(fileName, xrechnung ? InvoiceXml.XRechnungVersion(guideline!) : "1.0", profile));
        return new PdfInvoice(attachment, profile, guideline);
    }

    /// <summary>
    /// The hybrid e-invoice's XML attached to the document, ZUGFeRD or Factur-X: the attachment named factur-x.xml,
    /// xrechnung.xml, or an older ZUGFeRD name; null when there is none.
    /// </summary>
    public PdfInvoice? Invoice
    {
        get
        {
            if (InvoiceXml.FileNames.Select(name => Attachments[name]).FirstOrDefault(a => a is not null) is not { } attachment)
            {
                return null;
            }

            string? guideline = null;
            try
            {
                guideline = InvoiceXml.Guideline(attachment.GetData());
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or InvalidDataException)
            {
                // not CII, or not readable: the attachment is there, its profile unknown
            }

            return new PdfInvoice(attachment, InvoiceXml.Profile(guideline), guideline);
        }
    }

    /// <summary>How the window looks when the document opens: toolbars, title bar, page direction (12.2).</summary>
    public ViewerPreferences ViewerPreferences { get; }

    /// <summary>
    /// The document's logical structure (14.7): the tree of headings, paragraphs, tables and figures that tagged
    /// content belongs to. Made on first use; the catalog then marks the document as tagged (/MarkInfo).
    /// </summary>
    /// <exception cref="InvalidOperationException">An opened file: PdfOmnibus tags the documents it creates.</exception>
    public Structure.PdfStructure Structure => _structure ??= CreateStructure();

    private Structure.PdfStructure? _structure;

    private Structure.PdfStructure CreateStructure()
    {
        if (Objects.IsParsed)
        {
            throw new InvalidOperationException("PdfOmnibus tags the documents it creates: an opened file's structure can't be added to yet.");
        }

        var structure = new Structure.PdfStructure(Objects);
        Catalog["StructTreeRoot"] = structure.Reference;
        Catalog["MarkInfo"] = new PdfDictionary { ["Marked"] = PdfBoolean.True };
        return structure;
    }

    /// <summary>The interactive form (12.7): its fields, to read and fill in. Without a form, it has no fields.</summary>
    public Forms.PdfForm Form => _form ??= new Forms.PdfForm(this);

    /// <summary>
    /// Flattens form fields (<see cref="Forms.PdfForm.Flatten(string[])"/>) and annotations on every page
    /// (<see cref="PdfPage.FlattenAnnotations(string[])"/>). Signatures, links and fields or annotations
    /// that still need a viewer to draw their printable appearance stay interactive.
    /// </summary>
    /// <returns>How many widgets and annotations were drawn into their pages.</returns>
    public int Flatten() => Form.Flatten() + Pages.Sum(page => page.FlattenAnnotations());

    /// <summary>
    /// Applies every page's redaction marks (<see cref="PdfPage.ApplyRedactions()"/>): what lies in their areas is
    /// removed from the pages' content, annotations and form fields there go, and the areas show their fill and
    /// overlay text instead. Then <paramref name="cleanup"/>'s places outside the pages are cleaned, even when no page
    /// had marks, and what stays is searched for the removed text: the report says where it still is, and what else
    /// may give it away. To clean without applying marks, use <see cref="Sanitize"/>.
    /// </summary>
    /// <remarks>
    /// Save the document whole afterwards: <see cref="Save(Stream)"/> then leaves out every object nothing uses, where
    /// what was removed may linger, and <see cref="SaveIncremental(Stream)"/>, which would keep the file as it was,
    /// refuses. If a page or form cannot be decoded, redaction stops. Earlier pages may already have changed.
    /// Discard the document and reopen the original before retrying.
    /// </remarks>
    /// <returns>What was removed on all the pages together, and the warnings.</returns>
    public Annotations.RedactionReport ApplyRedactions(Annotations.RedactionCleanup? cleanup = null)
    {
        var report = new Annotations.RedactionReport();
        cleanup ??= new Annotations.RedactionCleanup();
        var images = new Redaction.ImagePolicy(Math.Max(0, cleanup.LossyJpeg2000Margin), cleanup.RemoveLossyJpeg2000Images);
        foreach (PdfPage page in Pages)
        {
            report.Add(page.ApplyRedactions(images));
        }

        Clean(cleanup, report);
        if (report.Applied > 0)
        {
            Redaction.DocumentRedaction.Search(this, report);
        }

        return report;
    }

    /// <summary>
    /// Removes what <paramref name="cleanup"/> asks for, without applying redactions: the document information and
    /// XMP metadata, the attachments, the JavaScript. They can hold what the pages don't show, such as an author's
    /// name, an earlier draft or a script that sends data. Redaction marks stay marks.
    /// </summary>
    /// <remarks>
    /// Save the document whole afterwards: <see cref="Save(Stream)"/> then leaves out every object nothing uses, where
    /// what was removed may linger, and <see cref="SaveIncremental(Stream)"/>, which would keep the file as it was,
    /// refuses. A cleanup that removes none of these leaves both as they were.
    /// </remarks>
    public void Sanitize(Annotations.RedactionCleanup cleanup)
    {
        ArgumentNullException.ThrowIfNull(cleanup);
        Clean(cleanup, new Annotations.RedactionReport());
    }

    private void Clean(Annotations.RedactionCleanup cleanup, Annotations.RedactionReport report)
    {
        Redaction.DocumentRedaction.Clean(this, cleanup, report);
        if (cleanup.RemoveMetadata || cleanup.RemoveAttachments || cleanup.RemoveJavaScript)
        {
            Redacted = true; // what went may linger in objects nothing refers to, or in the file's earlier revisions
        }
    }

    private Forms.PdfForm? _form;

    /// <summary>How pages are laid out when the document opens (/PageLayout); null leaves it to the viewer.</summary>
    public PageLayout? PageLayout
    {
        get => Objects.Resolve<PdfName>(Catalog["PageLayout"]) is { Value: var name } && Enum.TryParse(name, out PageLayout layout) ? layout : null;
        set => Catalog["PageLayout"] = value is { } layout ? new PdfName(layout.ToString()) : null;
    }

    /// <summary>What shows next to the pages when the document opens (/PageMode), such as the bookmarks; null leaves it to the viewer.</summary>
    public PageMode? PageMode
    {
        get => Objects.Resolve<PdfName>(Catalog["PageMode"]) is { Value: var name } && Enum.TryParse(name, out PageMode mode) ? mode : null;
        set => Catalog["PageMode"] = value is { } mode ? new PdfName(mode.ToString()) : null;
    }

    /// <summary>
    /// Where the document opens (/OpenAction, 12.6.4.2): a page and how to show it. A named destination
    /// becomes a GoTo action, because /OpenAction takes an explicit destination or an action.
    /// </summary>
    /// <exception cref="ArgumentException">A page of another document.</exception>
    public Destination? OpenAction
    {
        get => Objects.Resolve<PdfObject>(Catalog["OpenAction"]) switch
        {
            PdfArray explicitDestination => Destination.FromValue(explicitDestination, this),
            PdfDictionary { } action when Objects.Resolve<PdfObject>(action["D"]) is { } target and not PdfNull => Destination.FromValue(target, this),
            _ => null,
        };
        set
        {
            if (value?.Document is { } document && document != this)
            {
                throw new ArgumentException("The destination is a page of another document.", nameof(value));
            }

            Catalog["OpenAction"] = value?.Value switch
            {
                null => null,
                PdfArray explicitDestination => explicitDestination,
                var name => new PdfDictionary { ["S"] = new PdfName("GoTo"), ["D"] = name },
            };
        }
    }

    /// <summary>
    /// Compress page content with Flate. On by default. Turn it off to read the
    /// drawing instructions in a text editor.
    /// </summary>
    public bool CompressContent { get; set; } = true;

    /// <summary>
    /// Compress the file structure as well (7.5.7, 7.5.8): objects other than streams go into object streams,
    /// and the cross-reference table becomes a cross-reference stream. Files get smaller, most of all ones with
    /// many small objects such as bookmarks, links and annotations; they need a reader for PDF 1.5 (2003) or
    /// later. Off by default, so every object can be read in a text editor.
    /// </summary>
    public bool CompressStructure { get; set; }

    /// <summary>
    /// The PDF version the file's header declares: 1.4 to 1.7, or 2.0. Default 1.7. A version below 1.5 rules out
    /// <see cref="CompressStructure"/>, whose object streams came with 1.5; set an older one for readers that ask for it.
    /// </summary>
    /// <exception cref="ArgumentException">Not one of the versions above.</exception>
    public string Version
    {
        get => _version;
        set => _version = value is "1.4" or "1.5" or "1.6" or "1.7" or "2.0"
            ? value
            : throw new ArgumentException($"PDF {value} isn't a version PdfOmnibus writes: 1.4 to 1.7, or 2.0.", nameof(value));
    }

    private string _version = "1.7";

    // The version to write, once it allows what the document asks for.
    private string CheckedVersion() =>
        CompressStructure && _version == "1.4"
            ? throw new InvalidOperationException("Object streams (CompressStructure) need PDF 1.5 or later; the document is set to 1.4.")
            : _version;

    /// <summary>
    /// Also write the document information as XMP metadata (14.3.2), the form PDF/A requires. On by
    /// default; the values always match <see cref="Info"/>, because they are written from it at every save.
    /// </summary>
    public bool IncludeXmpMetadata { get; set; } = true;

    /// <summary>
    /// The PDF/A level to save the document to (ISO 19005-2), or <see cref="PdfAConformance.None"/> (the default).
    /// Saving then embeds every standard font the document uses, through <see cref="FontResolver"/>, adds an sRGB
    /// output intent, and names the level in the XMP metadata.
    /// </summary>
    /// <example><code>
    /// var document = new PdfDocument
    /// {
    ///     PdfA = PdfAConformance.PdfA2b,
    ///     FontResolver = new FontRegistry()
    ///         .AddFile("Helvetica", FontStyle.Regular, "LiberationSans-Regular.ttf")
    ///         .AddFile("Helvetica", FontStyle.Bold, "LiberationSans-Bold.ttf"),
    /// };
    /// </code></example>
    /// <remarks>
    /// <para>PdfOmnibus makes the documents it creates PDF/A; an opened file can't be made PDF/A this way. Text in
    /// Symbol or ZapfDingbats, encryption, and colors in DeviceCMYK keep a document from being PDF/A.</para>
    /// <para>The standard fonts stay embedded once a save has embedded them, whatever this is set to after.</para>
    /// </remarks>
    public PdfAConformance PdfA { get; set; }

    /// <summary>
    /// The PDF/UA level to save the document to (ISO 14289-1), or <see cref="PdfUAConformance.None"/> (the default).
    /// Saving then checks what PDF/UA needs that PdfOmnibus can tell (a structure tree, <see cref="DocumentInfo.Title"/>,
    /// <see cref="Language"/>, every annotation tagged and links described), embeds the standard fonts as for
    /// <see cref="PdfA"/>, shows the title in the title bar, and names the level in the XMP metadata.
    /// </summary>
    /// <remarks>
    /// What PdfOmnibus can't tell is left to the content: every piece of it inside <see cref="Content.ContentBuilder.BeginTag"/>
    /// or <see cref="Content.ContentBuilder.BeginArtifact"/>, headings in order, figures described
    /// (<see cref="Structure.PdfStructureElement.AlternateText"/>), table header cells given a scope. veraPDF checks all of it.
    /// </remarks>
    public PdfUAConformance PdfUA { get; set; }

    /// <summary>The document's language (/Lang), as "en-US": what screen readers read it in. PDF/UA requires it.</summary>
    public string? Language
    {
        get => (Objects.Resolve<PdfString>(Catalog["Lang"]))?.ToText();
        set => Catalog["Lang"] = value is null ? null : PdfString.FromText(value);
    }

    /// <summary>
    /// Where the fonts that stand in for the standard fonts come from, when they must be embedded (<see cref="PdfA"/>):
    /// asked for "Helvetica", "Times" and "Courier" in the style used. Fonts with the same widths keep text where
    /// it was laid out: Liberation Sans, Serif and Mono, under the SIL Open Font License, are made to match.
    /// </summary>
    public IFontResolver? FontResolver { get; set; }

    /// <summary>Adds an A4 page at the end.</summary>
    public PdfPage AddPage() => AddPage(PageSize.A4);

    /// <summary>Adds a page of this size at the end.</summary>
    public PdfPage AddPage(PageSize size)
    {
        PdfDictionary dictionary = PdfPage.CreateDictionary(size, _pageTreeRef);
        var contentStream = new PdfStream([]);
        dictionary["Contents"] = Objects.Add(contentStream);

        return AppendPage(dictionary, Objects.Add(dictionary), contentStream);
    }

    // Keeps the page tree in sync: /Kids lists every page, /Count says how many. /Count is the number of
    // pages below the node, which an opened file's root may hold deeper down.
    private PdfPage AppendPage(PdfDictionary dictionary, PdfReference reference, PdfStream? contentStream)
    {
        dictionary["Parent"] = _pageTreeRef;
        _kids.Add(reference);
        _pageTree["Count"] = new PdfInteger(_pages.Count + 1);

        var page = new PdfPage(this, dictionary, reference, contentStream);
        _pages.Add(page);
        return page;
    }

    /// <summary>
    /// Copies pages of another document to the end of this one, each with everything it uses: content, fonts,
    /// images, annotations (7.7.3). Unchanged resources can be shared across calls. Each import takes the
    /// current version of the source and keeps earlier copies intact.
    /// </summary>
    /// <remarks>
    /// Links between pages imported together keep working, also through named destinations, which become
    /// explicit. Links to pages left behind are dropped. What a page inherited from its page tree, such as its
    /// size, is copied onto it. Bookmarks, page labels and forms of the source are not copied.
    /// </remarks>
    /// <returns>The new pages, in order.</returns>
    /// <exception cref="ArgumentException">A page of this document, or pages of more than one document.</exception>
    public IReadOnlyList<PdfPage> ImportPages(IEnumerable<PdfPage> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        List<PdfPage> list = [.. pages];
        if (list.Count == 0)
        {
            return [];
        }

        PdfDocument source = list[0].Document;
        if (source == this || list.Any(page => page.Document != source))
        {
            throw new ArgumentException("Import pages of one other document at a time; to repeat a page of this one, import it from its file.", nameof(pages));
        }

        source.CompletePages();
        if (!_imports.TryGetValue(source, out PageImport? import))
        {
            import = new PageImport(source, Objects);
            _imports.Add(source, import);
        }

        return [.. import.Copy(list).Select(copy => AppendPage(copy.Dictionary, copy.Reference, contentStream: null))];
    }

    /// <summary>
    /// Makes a page of another document a form XObject of this one, to draw on pages of this one at any size with
    /// <see cref="ContentBuilder.DrawPage"/>. Importing an unchanged page again reuses its form. The source
    /// can be opened or built, and is not changed.
    /// </summary>
    /// <exception cref="ArgumentException">A page of this document.</exception>
    public PdfPageForm ImportPageAsForm(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        PdfDocument source = page.Document;
        if (source == this)
        {
            throw new ArgumentException("Import a page of another document; to draw a page of this one, import it from its file.", nameof(page));
        }

        source.CompletePages();
        if (!_imports.TryGetValue(source, out PageImport? import))
        {
            import = new PageImport(source, Objects);
            _imports.Add(source, import);
        }

        return import.Form(page, this);
    }

    /// <summary>Copies one page of another document to the end of this one. See <see cref="ImportPages"/>.</summary>
    public PdfPage ImportPage(PdfPage page) => ImportPages([page])[0];

    /// <summary>
    /// Copies pages to a new document, in the order given (a page may come twice). The new document has its own
    /// metadata, and this one doesn't change. See <see cref="ImportPages"/> for what the copies bring along.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An index outside the pages.</exception>
    public PdfDocument ExtractPages(params IEnumerable<int> pageIndices)
    {
        List<int> indices = Checked(pageIndices);
        var document = new PdfDocument();
        document.ImportPages(indices.Select(index => _pages[index]));
        return document;
    }

    /// <summary>Splits into new documents of <paramref name="pagesPerDocument"/> pages each, the last one with what's left.</summary>
    public IReadOnlyList<PdfDocument> Split(int pagesPerDocument)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pagesPerDocument, 1);
        int parts = (_pages.Count + pagesPerDocument - 1) / pagesPerDocument;
        return [.. Enumerable.Range(0, parts).Select(part =>
            ExtractPages(Enumerable.Range(part * pagesPerDocument, Math.Min(pagesPerDocument, _pages.Count - (part * pagesPerDocument)))))];
    }

    /// <summary>Removes a page. See <see cref="RemovePages"/>.</summary>
    public void RemovePage(int pageIndex) => RemovePages(pageIndex);

    /// <summary>
    /// Removes pages. What led to them goes too: links on other pages, named destinations, the open action, and
    /// a bookmark's destination (the bookmark stays, as a heading). Page label ranges move up with the pages after
    /// them. Form fields lose the removed widgets and go with their last widget. Saving leaves out what only
    /// the removed pages used, such as their content and images.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An index outside the pages.</exception>
    /// <exception cref="ArgumentException">The same index twice.</exception>
    public void RemovePages(params IEnumerable<int> pageIndices)
    {
        List<int> indices = Checked(pageIndices);
        if (indices.Distinct().Count() != indices.Count)
        {
            throw new ArgumentException("Each page can be removed once.", nameof(pageIndices));
        }

        List<PdfPage> removed = [.. indices.Select(index => _pages[index])];
        foreach (int index in indices.OrderDescending())
        {
            _pages.RemoveAt(index);
            PageLabels.RemovePage(Catalog, Objects, index, _pages.Count);
        }

        ForgetPages([.. removed.Select(page => page.Reference.ObjectNumber)]);
        foreach (PdfPage page in removed)
        {
            _garbage.UnionWith(UsedBy(page));
        }

        Form.RemovePages(removed);
        _rebuildPageTree = true;
    }

    /// <summary>Moves a page to <paramref name="toIndex"/>, the pages between shifting by one. Page labels stay with positions.</summary>
    /// <exception cref="ArgumentOutOfRangeException">An index outside the pages.</exception>
    public void MovePage(int fromIndex, int toIndex)
    {
        Checked([fromIndex, toIndex]);
        PdfPage page = _pages[fromIndex];
        _pages.RemoveAt(fromIndex);
        _pages.Insert(toIndex, page);
        _rebuildPageTree = true;
    }

    private List<int> Checked(IEnumerable<int> pageIndices)
    {
        ArgumentNullException.ThrowIfNull(pageIndices);
        List<int> indices = [.. pageIndices];
        foreach (int index in indices)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index, nameof(pageIndices));
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _pages.Count, nameof(pageIndices));
        }

        return indices;
    }

    // Links, named destinations, bookmarks and the open action that lead to removed pages would lead nowhere,
    // and would keep those pages in the file.
    private void ForgetPages(HashSet<int> pages)
    {
        bool LeadsAway(PdfObject? destination) => DestinationLookup.Page(destination, this) is int page && pages.Contains(page);

        // Links first, while the names they may use still exist.
        foreach (PdfPage page in _pages)
        {
            if (Objects.Resolve<PdfArray>(page.Dictionary["Annots"]) is not { } annotations)
            {
                continue;
            }

            for (int i = annotations.Count - 1; i >= 0; i--)
            {
                if (Objects.Resolve<PdfDictionary>(annotations[i]) is { } link && link["Subtype"] is PdfName { Value: "Link" }
                    && LeadsAway(DestinationLookup.Of(link, Objects)))
                {
                    annotations.RemoveAt(i);
                }
            }
        }

        foreach (OutlineItem item in Everything(Outline.Items))
        {
            if (LeadsAway(DestinationLookup.Of(item.Dictionary, Objects)))
            {
                item.Dictionary["Dest"] = null;
                item.Dictionary["A"] = null;
            }
        }

        if (Objects.Resolve<PdfObject>(Catalog["OpenAction"]) is { } open && LeadsAway(open is PdfDictionary action ? action["D"] : open))
        {
            Catalog["OpenAction"] = null;
        }

        DestinationLookup.RemoveNamesFor(this, pages);

        static IEnumerable<OutlineItem> Everything(IEnumerable<OutlineItem> items) =>
            items.SelectMany(item => Everything(item.Children).Prepend(item));
    }

    // The objects a page uses: itself and everything it refers to, but not its page tree or other pages.
    private HashSet<int> UsedBy(PdfPage page)
    {
        var used = new HashSet<int> { page.Reference.ObjectNumber };
        var pending = new Stack<PdfObject>(page.Dictionary.Where(e => e.Key.Value != "Parent").Select(e => e.Value));
        while (pending.TryPop(out PdfObject? value))
        {
            switch (value)
            {
                case PdfReference reference when !used.Contains(reference.ObjectNumber):
                    PdfObject resolved = Objects.Resolve(reference);
                    if (resolved is not PdfDictionary { } other || other["Type"] is not PdfName { Value: "Page" or "Pages" })
                    {
                        used.Add(reference.ObjectNumber);
                        pending.Push(resolved);
                    }

                    break;
                case PdfDictionary dictionary:
                    foreach (var (_, item) in dictionary)
                    {
                        pending.Push(item);
                    }

                    break;
                case PdfArray array:
                    foreach (PdfObject item in array)
                    {
                        pending.Push(item);
                    }

                    break;
                case PdfStream stream:
                    pending.Push(stream.Dictionary);
                    break;
            }
        }

        return used;
    }

    /// <summary>
    /// Saves to a file. The PDF is written to a temporary file in the same folder and then moved
    /// into place, so a failed save never leaves an empty or half-written file and never damages
    /// an existing one.
    /// </summary>
    public void Save(string path) => SaveAtomically(path, Save);

    // Writes to a temporary file in the same folder, then moves it into place. An opened document's bytes are
    // in memory, so even the file it came from can be the target.
    private static void SaveAtomically(string path, Action<Stream> write)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string fullPath = Path.GetFullPath(path);
        string tempPath = Path.Combine(
            Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write))
            {
                write(file);
            }

            // Same folder, so this is a rename: the old file is replaced in one step.
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    // Best effort: a cleanup failure must not hide the original exception.
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Names a destination, so links can go to it by name (<see cref="Destination.Named"/>) while the
    /// place itself can change. Setting a name again moves it. The names live in the catalog's
    /// /Names /Dests name tree (12.3.2.3, 7.9.6), kept sorted as the spec requires.
    /// </summary>
    /// <exception cref="ArgumentException">A named destination (names can't point to names), or a page of another document.</exception>
    public void SetNamedDestination(string name, Destination destination)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Document is null)
        {
            throw new ArgumentException("A name must point to a page, not to another name.", nameof(destination));
        }

        if (destination.Document != this)
        {
            throw new ArgumentException("The destination is a page of another document.", nameof(destination));
        }

        // A single leaf node: /Names [(key1) value1 (key2) value2 ...], keys in byte order.
        PdfArray names = Catalog.GetOrAddDictionary("Names").GetOrAddDictionary("Dests").GetOrAddArray("Names");
        PdfString key = PdfString.FromText(name);
        int index = 0;
        while (index < names.Count && names[index] is PdfString existing && existing.Bytes.SequenceCompareTo(key.Bytes) < 0)
        {
            index += 2;
        }

        if (index < names.Count && names[index] is PdfString same && same.Bytes.SequenceEqual(key.Bytes))
        {
            names[index + 1] = destination.Value;
        }
        else
        {
            names.Insert(index, key);
            names.Insert(index + 1, destination.Value);
        }
    }

    /// <summary>
    /// Starts a range of page labels at <paramref name="pageIndex"/> (0 for the first page): from there
    /// on, the viewer numbers pages in <paramref name="style"/>, after <paramref name="prefix"/>, starting
    /// at <paramref name="start"/> (12.4.2). The range runs until the next one.
    /// <code>
    /// document.SetPageLabel(0, PageNumberStyle.LowerRoman);                 // i, ii, iii
    /// document.SetPageLabel(3, PageNumberStyle.Decimal);                    // 1, 2, 3
    /// document.SetPageLabel(10, PageNumberStyle.Decimal, prefix: "A-");     // A-1, A-2
    /// </code>
    /// </summary>
    public void SetPageLabel(int pageIndex, PageNumberStyle style, string? prefix = null, int start = 1) =>
        PageLabels.Set(Catalog, Objects, pageIndex, style, prefix, start);

    /// <summary>The label a viewer shows for the page at <paramref name="pageIndex"/>: "iii", "A-2", or "4" without labels.</summary>
    public string GetPageLabel(int pageIndex) => PageLabels.Get(Catalog, Objects, pageIndex);

    /// <summary>
    /// Leave out the objects nothing in the document refers to when saving: what an editor left behind, or
    /// what an edit here made unused. Off by default, so an opened file keeps every object it had; always on once
    /// redactions were applied or a cleanup removed content, as what went may linger in objects nothing refers to.
    /// </summary>
    public bool RemoveUnusedObjects { get; set; }

    /// <summary>Whether redactions were applied or a cleanup removed content: saving then leaves out every object nothing uses, and can't append.</summary>
    internal bool Redacted { get; set; }

    /// <summary>
    /// Writes the document. You can keep editing and save again. An opened document is written out in full,
    /// keeping every object and key PdfOmnibus doesn't know: its own object numbers, the first half of its /ID, its
    /// XMP metadata unless <see cref="Info"/> changed. An encrypted one is saved decrypted.
    /// </summary>
    /// <exception cref="InvalidOperationException">A new document without pages, or text drawn on a page of an opened document.</exception>
    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        bool opened = Objects.IsParsed;
        if (_pages.Count == 0 && !opened)
        {
            throw new InvalidOperationException("A document needs at least one page. Call AddPage() first.");
        }

        PdfDictionary trailer = Prepare(out HashSet<int> leaveOut);
        if (RemoveUnusedObjects || Redacted)
        {
            leaveOut.UnionWith(Unreachable(trailer));
        }
        else if (_garbage.Count > 0)
        {
            leaveOut.UnionWith(Unreachable(trailer).Intersect(_garbage)); // what only removed pages used
        }

        if (Encryption is null)
        {
            PdfFileWriter.Write(stream, Objects, trailer, CompressStructure, leaveOut, version: CheckedVersion());
            return;
        }

        // A new key and salts with every save: the encryption dictionary is filled again, in the same object.
        var security = StandardSecurityWriter.Create(Encryption, _fileId.Bytes);
        PdfReference encryptRef = _encryptRef ??= Objects.Add(new PdfDictionary());
        var dictionary = (PdfDictionary)Objects.Resolve(encryptRef);
        foreach (PdfName key in dictionary.Select(entry => entry.Key).ToList())
        {
            dictionary.Remove(key);
        }

        foreach (var (key, value) in security.Dictionary)
        {
            dictionary[key] = value;
        }

        leaveOut.Remove(encryptRef.ObjectNumber);
        trailer["Encrypt"] = encryptRef;
        PdfFileWriter.Write(stream, Objects, trailer, CompressStructure, leaveOut, security.Encrypt, encryptRef.ObjectNumber, CheckedVersion());
    }

    /// <summary>
    /// Encrypts the file <see cref="Save(Stream)"/> writes, with passwords and permissions (7.6), or null (the
    /// default) to write it unencrypted. An opened encrypted file is saved decrypted unless this is set.
    /// </summary>
    /// <example><code>
    /// document.Encryption = new PdfEncryption("", "owner secret", PdfPermissions.Print);
    /// </code></example>
    /// <remarks>The document itself stays decrypted in memory; only the written file is encrypted.</remarks>
    public PdfEncryption? Encryption { get; set; }

    // The encryption dictionary's object, made on the first encrypted save and reused by the next ones.
    private PdfReference? _encryptRef;

    /// <summary>
    /// Writes the file this document was opened from with the changes appended, its own bytes untouched (7.5.6):
    /// the objects that changed or are new, a cross-reference section for them (a stream when the file uses
    /// streams), and a trailer pointing back to the file's own with /Prev. This keeps digital signatures valid,
    /// and readers show the newest version. Without changes, the file is written as it was.
    /// </summary>
    /// <remarks>
    /// Objects the changes no longer use stay in the earlier part of the file, as is usual for updates; <see cref="Save(Stream)"/>
    /// writes a compact file instead. <see cref="CompressStructure"/> and <see cref="RemoveUnusedObjects"/> don't apply.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A document PdfOmnibus created: there is no file to append to.</exception>
    /// <exception cref="NotSupportedException">
    /// An encrypted file, or one to encrypt (<see cref="Encryption"/>), or one whose cross-reference was repaired while
    /// reading (an update can't build on it). Save those in full.
    /// </exception>
    public void SaveIncremental(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (_file is null)
        {
            throw new InvalidOperationException("Only a document opened from a file can be saved incrementally; save a new one with Save.");
        }

        if (Redacted)
        {
            // An update appends: the file before it, with all that was redacted, would stay in the file.
            throw new InvalidOperationException("Redactions or a cleanup removed content: save the whole file with Save, which leaves out what was removed. An incremental update would keep it.");
        }

        if (IsEncrypted || Encryption is not null || _file.Repaired)
        {
            throw new NotSupportedException(IsEncrypted || Encryption is not null
                ? "An encrypted file can't be updated incrementally yet, and an update can't add encryption: save it in full."
                : "The file's cross-reference was repaired while reading, so an update can't build on it. Save it in full.");
        }

        PdfDictionary trailer = Prepare(out HashSet<int> leaveOut);
        List<(PdfReference Reference, PdfObject Value)> changed = [.. Objects.Changed.Where(e => !leaveOut.Contains(e.Reference.ObjectNumber))];
        if (changed.Count == 0)
        {
            stream.Write(_file.Data.Span);
            return;
        }

        // /Size never shrinks: the file may list free numbers beyond its last object.
        int size = Math.Max(Objects.Count, (int)Math.Min(int.MaxValue - 1, (_file.Trailer["Size"] as PdfInteger)?.Value ?? 0));
        PdfFileWriter.WriteIncremental(stream, _file.Data, changed, trailer, size, _file.CrossReference.NewestSection, _file.CrossReference.NewestIsStream);
    }

    /// <summary>Saves incrementally to a file. See <see cref="SaveIncremental(Stream)"/>; written like <see cref="Save(string)"/>, so a failure leaves no half-written file.</summary>
    public void SaveIncremental(string path) => SaveAtomically(path, SaveIncremental);

    /// <summary>
    /// Signs the document and writes it (ISO 32000-1, 12.8): a signature field gets a CMS signature over every byte
    /// of the file but the signature itself. A document opened from a file is signed in an incremental update, so
    /// earlier signatures stay valid; a new one is written in full and signed.
    /// </summary>
    /// <example><code>
    /// var signer = new CertificateSigner(X509CertificateLoader.LoadPkcs12FromFile("signer.pfx", password));
    /// PdfDocument.Open("contract.pdf").Sign("contract-signed.pdf", signer, new PdfSignatureOptions { Reason = "Approved" });
    /// </code></example>
    /// <remarks>
    /// The signed file is final: to change it or sign it again, open it. This document can't be saved or signed again,
    /// as that would write over the signature.
    /// </remarks>
    /// <exception cref="ArgumentException">The field named in the options is signed already, or isn't a signature field.</exception>
    /// <exception cref="InvalidOperationException">The signature is larger than <see cref="PdfSignatureOptions.SignatureSize"/>, or the document was signed already.</exception>
    public void Sign(Stream stream, ISigner signer, PdfSignatureOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(signer);
        ThrowIfSigned();
        DocumentSigner.Sign(this, stream, signer, options ?? new PdfSignatureOptions());
        _signed = true;
    }

    /// <summary>Signs the document into a file. See <see cref="Sign(Stream, ISigner, PdfSignatureOptions?)"/>; a failure leaves no half-written file.</summary>
    public void Sign(string path, ISigner signer, PdfSignatureOptions? options = null) => SaveAtomically(path, stream => Sign(stream, signer, options));

    /// <summary>
    /// Checks the signatures of the file this document was opened from (ISO 32000-1, 12.8; ETSI EN 319 142-1):
    /// one report per signed signature field, with what each covers, whether it is intact, its timestamp, and its
    /// certificate chain to <see cref="PdfSignatureVerificationOptions.TrustedRoots"/>. Empty for a document PdfOmnibus
    /// created, or one without signatures.
    /// </summary>
    /// <example><code>
    /// foreach (PdfSignatureReport report in PdfDocument.Open("contract.pdf").VerifySignatures(new() { TrustedRoots = roots }))
    /// {
    ///     Console.WriteLine($"{report.FieldName}: {(report.IntactAndUnchangedSinceSigning ? "intact" : string.Join("; ", report.Problems))}");
    /// }
    /// </code></example>
    /// <remarks>
    /// The reports state facts rather than one verdict: a signature can verify while updates after it changed what
    /// the file shows (<see cref="PdfSignatureReport.Coverage"/>). Revocation isn't checked. How the checks defend
    /// against known attacks: docs/research/pdf-signature-validation.md.
    /// </remarks>
    public IReadOnlyList<PdfSignatureReport> VerifySignatures(PdfSignatureVerificationOptions? options = null) =>
        _file is null ? [] : SignatureVerifier.Verify(this, _file.Data, options ?? new PdfSignatureVerificationOptions());

    // Set once the document is signed: saving it again would write over the signature.
    private bool _signed;

    private void ThrowIfSigned()
    {
        if (_signed)
        {
            throw new InvalidOperationException("The document was signed: open the signed file to change it or to sign it again.");
        }
    }

    /// <summary>The password the document was opened with, if any.</summary>
    internal string? Password => _file?.Password;

    /// <summary>The length of the file the document was opened from: where an incremental update starts.</summary>
    internal long OpenedLength => _file?.Data.Length ?? 0;

    // What both kinds of saving need first: the page tree, content and fonts complete, XMP in step with Info,
    // and the trailer. An opened file keeps its trailer's other keys. Its /ID keeps the first half, which
    // identifies the document; the second changes with every version (14.4).
    private PdfDictionary Prepare(out HashSet<int> leaveOut)
    {
        ThrowIfSigned();
        bool opened = Objects.IsParsed;
        if (_rebuildPageTree)
        {
            RebuildPageTree();
        }

        CompletePages();
        _structure?.Finish(_pages);
        if (_invoice is { } invoice && Attachments[invoice.FileName] is not null && PdfA.Part() != 3)
        {
            throw new InvalidOperationException("A ZUGFeRD or Factur-X invoice is a PDF/A-3 document (Factur-X 1.07, 6): set PdfA to PdfA3b, PdfA3u or PdfA3a.");
        }

        if (PdfA != PdfAConformance.None || PdfUA != PdfUAConformance.None)
        {
            if (opened)
            {
                throw new InvalidOperationException("PdfOmnibus makes the documents it creates PDF/A or PDF/UA: an opened file can't be made so by setting PdfA or PdfUA.");
            }

            if (PdfA != PdfAConformance.None && (Encryption is not null || !IncludeXmpMetadata))
            {
                throw new InvalidOperationException("PDF/A allows no encryption (ISO 19005-2, 6.1.3), and needs XMP metadata (6.6.2.1).");
            }

            if (PdfUA != PdfUAConformance.None)
            {
                CheckPdfUA();
            }

            if (PdfA.Tagged() && (_structure is null || string.IsNullOrEmpty(Language)))
            {
                throw new InvalidOperationException($"PDF/A-{PdfA.Part()}a needs tagged content (Structure, BeginTag and BeginArtifact) and a language (Language).");
            }

            if (PdfA != PdfAConformance.None)
            {
                _attachments?.CheckPdfA(PdfA);
            }

            if (PdfA.Part() == 3)
            {
                FileDestination.WriteNamesAsStrings(this);
            }

            PdfAWriter.Apply(this, outputIntent: PdfA != PdfAConformance.None);
        }

        WriteXmpMetadata();

        var trailer = new PdfDictionary();
        foreach (var (key, value) in _openedTrailer ?? [])
        {
            if (key.Value is not ("Size" or "Root" or "Info" or "ID" or "Encrypt"))
            {
                trailer[key] = value;
            }
        }

        trailer["Root"] = _catalogRef;
        leaveOut = new HashSet<int>(_leaveOut);
        leaveOut.UnionWith(_embeddedFonts.Where(font => !font.IsUsed).SelectMany(font => font.ObjectNumbers));
        if (!opened || _hadInfo || Info.Dictionary.Count > 0)
        {
            trailer["Info"] = _infoRef;
        }
        else
        {
            leaveOut.Add(_infoRef.ObjectNumber); // an opened file without /Info doesn't get an empty one
        }

        trailer["ID"] = new PdfArray(_fileId, opened ? new PdfString(Guid.NewGuid().ToByteArray(), PdfStringFormat.Hexadecimal) : _fileId);
        return trailer;
    }

    // What PDF/UA requires that the document's own objects show (ISO 14289-1, 7.1, 7.2, 7.18): a structure tree, a
    // title shown in the title bar, a language, XMP, and every annotation tagged, links with a description; pages
    // with annotations give their tab order by structure.
    private void CheckPdfUA()
    {
        if (_structure is null)
        {
            throw new InvalidOperationException("PDF/UA needs tagged content: add elements to Structure and draw inside BeginTag() and BeginArtifact().");
        }

        if (string.IsNullOrEmpty(Info.Title) || string.IsNullOrEmpty(Language) || !IncludeXmpMetadata)
        {
            throw new InvalidOperationException("PDF/UA needs a title (Info.Title), a language (Language) and XMP metadata (ISO 14289-1, 7.1 and 7.2).");
        }

        ViewerPreferences.DisplayDocTitle = true;
        for (int i = 0; i < _pages.Count; i++)
        {
            PdfPage page = _pages[i];
            List<PdfDictionary> annotations = [.. (Objects.Resolve<PdfArray>(page.Dictionary["Annots"]) ?? []).Select(Objects.Resolve<PdfDictionary>).OfType<PdfDictionary>()];
            if (annotations.Count == 0)
            {
                continue;
            }

            page.Dictionary["Tabs"] = new PdfName("S");
            foreach (PdfDictionary annotation in annotations)
            {
                string subtype = Objects.Resolve<PdfName>(annotation["Subtype"])?.Value ?? "";
                if (!annotation.ContainsKey("StructParent"))
                {
                    throw new InvalidOperationException(
                        $"PDF/UA needs every annotation tagged: a /{subtype} annotation on page {i + 1} isn't. Add links to their element with PdfStructureElement.AddAnnotation.");
                }

                if (subtype == "Link" && annotation["Contents"] is null)
                {
                    throw new InvalidOperationException($"PDF/UA needs every link described: one on page {i + 1} has no LinkAnnotation.Description.");
                }
            }
        }
    }

    // Puts what was drawn into the content streams, then, every glyph used being known, each embedded font's
    // subset, widths and ToUnicode map: what saving needs, and importing pages into another document too.
    internal void CompletePages()
    {
        foreach (PdfPage page in _pages)
        {
            page.FlushContent(CompressContent);
        }

        foreach (PdfFont font in _embeddedFonts.Where(font => font.IsUsed))
        {
            font.Finish(CompressContent);
        }
    }

    // Every object no chain of references from the trailer reaches.
    private HashSet<int> Unreachable(PdfDictionary trailer)
    {
        var reached = new HashSet<int>();
        var pending = new Stack<PdfObject>(trailer.Select(e => e.Value));
        while (pending.TryPop(out PdfObject? value))
        {
            switch (value)
            {
                case PdfReference reference when reached.Add(reference.ObjectNumber):
                    pending.Push(Objects.Resolve(reference));
                    break;
                case PdfDictionary dictionary:
                    foreach (var (_, item) in dictionary)
                    {
                        pending.Push(item);
                    }

                    break;
                case PdfArray array:
                    foreach (PdfObject item in array)
                    {
                        pending.Push(item);
                    }

                    break;
                case PdfStream stream:
                    pending.Push(stream.Dictionary);
                    break;
            }
        }

        return [.. Objects.Entries.Select(e => e.Reference.ObjectNumber).Where(number => !reached.Contains(number))];
    }

    // The catalog's /Metadata stream (14.3.2, Table 315), rewritten from Info at every save. Never
    // compressed: tools that don't understand PDF can still find the XML in the file. An opened file's
    // XMP may hold much more than Info, so it is rewritten only when Info changed, in the same object.
    private void WriteXmpMetadata()
    {
        if (Objects.IsParsed && IncludeXmpMetadata && !Info.IsChanged)
        {
            return;
        }

        if (!IncludeXmpMetadata)
        {
            Catalog["Metadata"] = null;
            return;
        }

        if (_metadata is null && Catalog["Metadata"] is PdfReference existing && Objects.Resolve<PdfStream>(existing) is { } stream)
        {
            (_metadata, _metadataRef) = (stream, existing);
        }

        if (_metadata is null)
        {
            _metadata = new PdfStream([]);
            _metadata.Dictionary["Type"] = new PdfName("Metadata");
            _metadata.Dictionary["Subtype"] = new PdfName("XML");
            _metadataRef = Objects.Add(_metadata);
        }

        XmpSchema[] extensions = _invoice is { } invoice && Attachments[invoice.FileName] is not null ? [invoice.Schema] : [];
        _metadata.SetData(XmpMetadata.Build(Info, _documentId, PdfA, PdfUA, extensions));
        Catalog["Metadata"] = _metadataRef;
    }

    /// <summary>
    /// Embeds an OpenType font, with TrueType or CFF outlines, so pages can draw text with it
    /// (<see cref="ContentBuilder.SetFont(PdfFont, double)"/>). Only the glyphs actually drawn go into the file.
    /// Embedding the same font data twice returns the same font.
    /// </summary>
    /// <exception cref="FormatException">The data is not an OpenType font.</exception>
    /// <exception cref="NotSupportedException">A variable font with CFF2 outlines.</exception>
    /// <exception cref="InvalidOperationException">The font's license forbids embedding.</exception>
    public PdfFont EmbedFont(FontSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Embedded(source) ?? EmbedFont(source, TrueTypeFont.Parse(source));
    }

    /// <summary>Embeds a font already read from its source, or returns the one embedded from that source before.</summary>
    internal PdfFont EmbedFont(FontSource source, TrueTypeFont font)
    {
        if (Embedded(source) is { } existing)
        {
            return existing;
        }

        var embedded = new PdfFont(this, source, font, Objects);
        _embeddedFonts.Add(embedded);
        return embedded;
    }

    private PdfFont? Embedded(FontSource source) => _embeddedFonts.Find(font =>
        ReferenceEquals(font.Source.Data, source.Data) && font.Source.FaceIndex == source.FaceIndex);

    /// <summary>Embeds an OpenType font given as bytes. See <see cref="EmbedFont(FontSource)"/>.</summary>
    public PdfFont EmbedFont(byte[] data, int faceIndex = 0) => EmbedFont(new FontSource(data, faceIndex));

    /// <summary>Embeds the font a resolver has for this family and style. See <see cref="EmbedFont(FontSource)"/>.</summary>
    /// <exception cref="InvalidOperationException">The resolver has no such font.</exception>
    public PdfFont EmbedFont(IFontResolver resolver, string family, FontStyle style = FontStyle.Regular)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        FontSource source = resolver.Resolve(family, style)
            ?? throw new InvalidOperationException($"The font resolver has no font for {family} {style}.");
        return EmbedFont(source);
    }

    /// <summary>One font object per distinct font, shared by every page that uses it.</summary>
    internal PdfReference GetFontReference(StandardFont font) =>
        GetShared(font, () => StandardFonts.CreateDictionary(font));

    /// <summary>
    /// One graphics state parameter dictionary (8.4.5) per distinct opacity pair, shared by every page:
    /// <c>&lt;&lt; /Type /ExtGState /CA 0.5 /ca 0.5 &gt;&gt;</c>. CA is the stroke opacity, ca the fill opacity (11.6.4.4).
    /// </summary>
    internal PdfReference GetGraphicsStateReference(double? strokeAlpha, double? fillAlpha) =>
        GetShared(new OpacityKey(strokeAlpha, fillAlpha), () =>
        {
            var state = new PdfDictionary { ["Type"] = new PdfName("ExtGState") };
            if (strokeAlpha is { } stroke)
            {
                state["CA"] = new PdfReal(stroke);
            }

            if (fillAlpha is { } fill)
            {
                state["ca"] = new PdfReal(fill);
            }

            return state;
        });

    /// <summary>
    /// One image XObject per distinct image content, shared by every page that draws it. Images
    /// created separately from the same file or pixels are stored once (keyed by
    /// <see cref="PdfImage.ContentKey"/>), together with their soft mask.
    /// </summary>
    internal PdfReference GetImageReference(PdfImage image) =>
        GetShared(new ImageKey(image.ContentKey), () => image.CreateXObject(Objects));

    /// <summary>Returns the indirect object stored under key, creating it on first use.</summary>
    private PdfReference GetShared(object key, Func<PdfObject> create)
    {
        if (!_shared.TryGetValue(key, out PdfReference? reference))
        {
            reference = Objects.Add(create());
            _shared.Add(key, reference);
        }

        return reference;
    }

    private readonly record struct OpacityKey(double? Stroke, double? Fill);

    private readonly record struct ImageKey(string ContentHash);
}
