using System.Security.Cryptography;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>How an attached file relates to the document (ISO 32000-2, 14.13.2; PDF/A-3): the /AFRelationship of its file specification.</summary>
public enum PdfAttachmentRelationship
{
    /// <summary>Not said (/Unspecified), the default.</summary>
    Unspecified,

    /// <summary>The data the document's content shows, such as an invoice's XML (/Data).</summary>
    Data,

    /// <summary>The source the document was made from, such as a spreadsheet (/Source).</summary>
    Source,

    /// <summary>Another form of the same content, such as the invoice's XML of a ZUGFeRD invoice (/Alternative).</summary>
    Alternative,

    /// <summary>Something that goes with the content and adds to it (/Supplement).</summary>
    Supplement,
}

/// <summary>
/// The files attached to a document (ISO 32000-1, 7.11.4): the catalog's /EmbeddedFiles name tree, each name leading
/// to a file specification with the file inside. A viewer lists them in its attachments panel.
/// <code>
/// document.Attachments.Add("data.csv", File.ReadAllBytes("data.csv"), "text/csv", "The table's data");
/// byte[] data = PdfDocument.Open("in.pdf").Attachments["data.csv"]!.GetData();
/// </code>
/// </summary>
/// <remarks>
/// Attachments are listed in the name tree's order, by name. An opened file's attachments are read from its name tree,
/// however deep; adding or removing one writes the tree again as a single node, with the file specifications as they
/// were. File attachment annotations on pages are not part of this list.
/// </remarks>
public sealed class PdfAttachments : IReadOnlyList<PdfAttachment>
{
    private const int MaxDepth = 32;
    private readonly PdfDocument _document;
    private List<PdfAttachment>? _items;

    internal PdfAttachments(PdfDocument document) => _document = document;

    /// <summary>How many files are attached.</summary>
    public int Count => Items.Count;

    /// <summary>The attachment at a place in the list.</summary>
    public PdfAttachment this[int index] => Items[index];

    /// <summary>The attachment with this name, or null.</summary>
    public PdfAttachment? this[string name] => Items.Find(a => a.Name == name);

    private List<PdfAttachment> Items => _items ??= Read();

    private PdfObjectTable Objects => _document.Objects;

    /// <summary>
    /// Attaches a file. The name is what viewers show and what the file is saved as: a file name such as
    /// <c>invoice.xml</c>.
    /// </summary>
    /// <param name="name">The file's name, unique among the document's attachments.</param>
    /// <param name="data">The file's bytes; they are compressed in the document.</param>
    /// <param name="mimeType">Its media type, such as <c>text/xml</c> (/Subtype); PDF/A-3 needs one.</param>
    /// <param name="description">A description viewers show (/Desc).</param>
    /// <param name="modified">When the file was last changed (/ModDate); now when not given.</param>
    /// <param name="relationship">How it relates to the document (/AFRelationship).</param>
    /// <exception cref="ArgumentException">An empty name, or one already attached.</exception>
    public PdfAttachment Add(string name, byte[] data, string? mimeType = null, string? description = null,
        DateTimeOffset? modified = null, PdfAttachmentRelationship relationship = PdfAttachmentRelationship.Unspecified)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(data);
        if (this[name] is not null)
        {
            throw new ArgumentException($"A file named \"{name}\" is attached already; remove it first.", nameof(name));
        }

        DateTimeOffset date = modified ?? DateTimeOffset.Now;
        var parameters = new PdfDictionary
        {
            ["Size"] = new PdfInteger(data.Length),
            ["CreationDate"] = PdfString.FromText(PdfFormat.Date(date)),
            ["ModDate"] = PdfString.FromText(PdfFormat.Date(date)),
            ["CheckSum"] = new PdfString(MD5.HashData(data), PdfStringFormat.Hexadecimal), // 7.11.4.2, Table 46: an MD5 digest of the bytes
        };
        var file = new PdfStream(data, new PdfDictionary { ["Type"] = new PdfName("EmbeddedFile"), ["Params"] = parameters });
        if (mimeType is not null)
        {
            file.Dictionary["Subtype"] = new PdfName(mimeType); // written as text#2Fxml: a name can hold the slash escaped
        }

        file.CompressFlate();
        PdfReference stream = Objects.Add(file);
        var specification = new PdfDictionary
        {
            ["Type"] = new PdfName("Filespec"),
            ["F"] = PdfString.FromText(name),
            ["UF"] = PdfString.FromText(name),
            ["EF"] = new PdfDictionary { ["F"] = stream, ["UF"] = stream },
        };
        if (description is not null)
        {
            specification["Desc"] = PdfString.FromText(description);
        }

        var attachment = new PdfAttachment(name, specification, Objects.Add(specification), Objects) { Relationship = relationship };
        Items.Add(attachment);
        Write();
        return attachment;
    }

    /// <summary>Removes an attachment from the list; saving leaves its file out. False when there is none by that name.</summary>
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (this[name] is not { } attachment)
        {
            return false;
        }

        Items.Remove(attachment);
        // An opened PDF/A-3 file keeps its /AF even though it isn't being saved as a new PDF/A file.
        if (Objects.Resolve<PdfArray>(_document.Catalog["AF"]) is { } associated)
        {
            for (int i = associated.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(Objects.Resolve<PdfDictionary>(associated[i]), attachment.Specification))
                {
                    associated.RemoveAt(i);
                }
            }

            if (associated.Count == 0)
            {
                _document.Discard(_document.Catalog["AF"]);
                _document.Catalog.Remove("AF");
            }
        }

        PdfDictionary? ef = Objects.Resolve<PdfDictionary>(attachment.Specification["EF"]);
        _document.Discard(attachment.Value, attachment.Specification["EF"], ef?["F"], ef?["UF"]);
        Write();
        return true;
    }

    /// <inheritdoc/>
    public IEnumerator<PdfAttachment> GetEnumerator() => Items.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// What PDF/A asks of attachments, checked before a PDF/A document is written. PDF/A-2 (ISO 19005-2, 6.8) allows
    /// only PDF/A files, so each must be a PDF that says it is PDF/A-1 or PDF/A-2. PDF/A-3 (ISO 19005-3, 6.8) allows
    /// any file, each with a media type, and each associated with the document: they are listed in the catalog's /AF.
    /// </summary>
    /// <exception cref="InvalidOperationException">An attachment the level doesn't allow.</exception>
    internal void CheckPdfA(PdfAConformance level)
    {
        if (level.Part() == 2)
        {
            foreach (PdfAttachment attachment in Items.Where(a => !ClaimsPdfA12(a)))
            {
                throw new InvalidOperationException(
                    $"PDF/A-2 allows only PDF/A-1 or PDF/A-2 files as attachments (ISO 19005-2, 6.8), and \"{attachment.Name}\" isn't one. Save as PDF/A-3 to attach files of any kind.");
            }

            return;
        }

        foreach (PdfAttachment attachment in Items.Where(a => string.IsNullOrEmpty(a.MimeType)))
        {
            throw new InvalidOperationException(
                $"PDF/A-3 needs each attachment's media type (ISO 19005-3, 6.8), and \"{attachment.Name}\" has none: give one when adding it, such as text/xml.");
        }

        // 6.8: each file associated with the document; none left, no list.
        _document.Catalog["AF"] = Items.Count > 0 ? new PdfArray(Items.Select(a => a.Value)) : null;
    }

    // Whether an attached file is a PDF whose XMP says it is PDF/A-1 or PDF/A-2.
    private static bool ClaimsPdfA12(PdfAttachment attachment)
    {
        byte[] data;
        try
        {
            data = attachment.GetData();
        }
        catch (InvalidOperationException)
        {
            return false; // a file outside the document
        }

        if (!data.AsSpan().StartsWith("%PDF-"u8))
        {
            return false;
        }

        try
        {
            PdfDocument pdf = PdfDocument.Open(data);
            string? xmp = pdf.Objects.Resolve<PdfStream>(pdf.Catalog["Metadata"]) is { } stream ? System.Text.Encoding.UTF8.GetString(stream.GetDecodedData()) : null;
            return xmp is not null && System.Text.RegularExpressions.Regex.IsMatch(xmp, @"pdfaid:part(?:>|=[""'])\s*[12](?![0-9])");
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or InvalidDataException)
        {
            return false;
        }
    }

    // The name tree's entries, in its order; leaves whose value isn't a file specification with a file are passed over.
    private List<PdfAttachment> Read()
    {
        var items = new List<PdfAttachment>();
        var visited = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        void Visit(PdfDictionary? node, int depth)
        {
            if (node is null || depth > MaxDepth || !visited.Add(node))
            {
                return;
            }

            if (Objects.Resolve<PdfArray>(node["Names"]) is { } names)
            {
                for (int i = 0; i + 1 < names.Count; i += 2)
                {
                    if (Objects.Resolve<PdfString>(names[i]) is { } key && Objects.Resolve<PdfDictionary>(names[i + 1]) is { } specification)
                    {
                        items.Add(new PdfAttachment(key.ToText(), specification, names[i + 1], Objects));
                    }
                }
            }

            foreach (PdfObject kid in Objects.Resolve<PdfArray>(node["Kids"]) ?? [])
            {
                Visit(Objects.Resolve<PdfDictionary>(kid), depth + 1);
            }
        }

        Visit(Objects.Resolve<PdfDictionary>(Objects.Resolve<PdfDictionary>(_document.Catalog["Names"])?["EmbeddedFiles"]), 0);
        return items;
    }

    // The name tree again, as one leaf (7.9.6): its keys sorted by their bytes, as name trees must be.
    private void Write()
    {
        PdfDictionary? names = Objects.Resolve<PdfDictionary>(_document.Catalog["Names"]);
        if (Items.Count == 0)
        {
            _document.Discard(names?["EmbeddedFiles"]);
            names?.Remove("EmbeddedFiles");
            if (names is { Count: 0 })
            {
                _document.Discard(_document.Catalog["Names"]);
                _document.Catalog["Names"] = null;
            }

            return;
        }

        if (names is null)
        {
            _document.Catalog["Names"] = names = new PdfDictionary();
        }

        Items.Sort((a, b) => ByteOrder.Instance.Compare(Key(a), Key(b)));
        var leaf = new PdfArray();
        foreach (PdfAttachment attachment in Items)
        {
            leaf.Add(PdfString.FromText(attachment.Name));
            leaf.Add(attachment.Value);
        }

        // The tree's root, emptied and filled again where there is one; a new one otherwise.
        if (Objects.Resolve<PdfDictionary>(names["EmbeddedFiles"]) is { } root && names["EmbeddedFiles"] is PdfReference)
        {
            foreach (PdfName key in root.Select(entry => entry.Key).ToList())
            {
                root.Remove(key);
            }

            root["Names"] = leaf;
        }
        else
        {
            names["EmbeddedFiles"] = Objects.Add(new PdfDictionary { ["Names"] = leaf });
        }
    }

    private static byte[] Key(PdfAttachment attachment) => PdfString.FromText(attachment.Name).Bytes.ToArray();

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();

        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}

/// <summary>A file attached to a document: its name, what it is, and its bytes. See <see cref="PdfAttachments"/>.</summary>
public sealed class PdfAttachment
{
    private readonly PdfDictionary _specification;
    private readonly PdfObjectTable _objects;

    internal PdfAttachment(string name, PdfDictionary specification, PdfObject value, PdfObjectTable objects)
    {
        Name = name;
        _specification = specification;
        Value = value;
        _objects = objects;
    }

    /// <summary>Its name in the document's list of attachments.</summary>
    public string Name { get; }

    /// <summary>The file's name: the file specification's /UF, else its /F, else <see cref="Name"/>.</summary>
    public string FileName =>
        (_objects.Resolve<PdfString>(_specification["UF"]) ?? _objects.Resolve<PdfString>(_specification["F"]))?.ToText() ?? Name;

    /// <summary>Its description (/Desc), or null.</summary>
    public string? Description
    {
        get => _objects.Resolve<PdfString>(_specification["Desc"])?.ToText();
        set => _specification["Desc"] = value is null ? null : PdfString.FromText(value);
    }

    /// <summary>How it relates to the document (/AFRelationship); <see cref="PdfAttachmentRelationship.Unspecified"/> when not said.</summary>
    public PdfAttachmentRelationship Relationship
    {
        get => _objects.Resolve<PdfName>(_specification["AFRelationship"]) is { Value: var name } && Enum.TryParse(name, out PdfAttachmentRelationship relationship)
            ? relationship : PdfAttachmentRelationship.Unspecified;
        set => _specification["AFRelationship"] = Enum.IsDefined(value)
            ? new PdfName(value.ToString()) : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown relationship.");
    }

    /// <summary>Its media type (the embedded file's /Subtype), such as <c>text/xml</c>, or null.</summary>
    public string? MimeType => _objects.Resolve<PdfName>(File?.Dictionary["Subtype"])?.Value;

    /// <summary>Its size in bytes as the file specification says it (/Params /Size), or null.</summary>
    public long? Size => _objects.Resolve<PdfInteger>(Parameters?["Size"])?.Value;

    /// <summary>When the file was made (/Params /CreationDate), or null.</summary>
    public DateTimeOffset? Created => Date("CreationDate");

    /// <summary>When the file was last changed (/Params /ModDate), or null.</summary>
    public DateTimeOffset? Modified => Date("ModDate");

    /// <summary>The file specification: a reference in the name tree, or the dictionary itself.</summary>
    internal PdfObject Value { get; }

    internal PdfDictionary Specification => _specification;

    // The embedded file stream: /EF's /UF, else its /F.
    private PdfStream? File => _objects.Resolve<PdfDictionary>(_specification["EF"]) is { } ef
        ? _objects.Resolve<PdfStream>(ef["UF"]) ?? _objects.Resolve<PdfStream>(ef["F"])
        : null;

    private PdfDictionary? Parameters => _objects.Resolve<PdfDictionary>(File?.Dictionary["Params"]);

    /// <summary>The file's bytes, decompressed.</summary>
    /// <exception cref="InvalidOperationException">The file specification refers to a file outside the document.</exception>
    public byte[] GetData() => (File ?? throw new InvalidOperationException($"\"{Name}\" refers to a file outside the document; it holds no bytes."))
        .GetDecodedData();

    private DateTimeOffset? Date(string key) => _objects.Resolve<PdfString>(Parameters?[key]) is { } text ? PdfFormat.ParseDate(text.ToText()) : null;
}
