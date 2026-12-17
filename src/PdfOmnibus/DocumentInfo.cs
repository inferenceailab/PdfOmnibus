using PdfOmnibus.IO;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>Document metadata shown in the viewer's "Properties" dialog (ISO 32000-1, 14.3.3).</summary>
/// <remarks>
/// A wrapper around the document information dictionary, like <see cref="PdfPage"/>:
/// every property reads or writes <see cref="Dictionary"/>. Setting a property to null removes the entry.
/// Why: docs/adr/0001-high-level-classes-wrap-pdf-objects.md.
/// When the document is saved, the same values are also written as XMP metadata (14.3.2), unless
/// <see cref="PdfDocument.IncludeXmpMetadata"/> is off.
/// </remarks>
public sealed class DocumentInfo
{
    private readonly PdfObjectTable _objects;

    internal DocumentInfo(PdfDictionary dictionary, PdfObjectTable objects)
    {
        Dictionary = dictionary;
        _objects = objects;
    }

    /// <summary>The information dictionary itself, for entries that have no property.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The document's title (/Title), which viewers can show in the title bar.</summary>
    public string? Title
    {
        get => GetText("Title");
        set => SetText("Title", value);
    }

    /// <summary>Who wrote the document (/Author).</summary>
    public string? Author
    {
        get => GetText("Author");
        set => SetText("Author", value);
    }

    /// <summary>What the document is about (/Subject).</summary>
    public string? Subject
    {
        get => GetText("Subject");
        set => SetText("Subject", value);
    }

    /// <summary>Words to find the document by (/Keywords).</summary>
    public string? Keywords
    {
        get => GetText("Keywords");
        set => SetText("Keywords", value);
    }

    /// <summary>The application that created the original content, for example your app's name.</summary>
    public string? Creator
    {
        get => GetText("Creator");
        set => SetText("Creator", value);
    }

    /// <summary>The application that wrote the PDF. PdfOmnibus sets this to "PdfOmnibus".</summary>
    public string? Producer
    {
        get => GetText("Producer");
        set => SetText("Producer", value);
    }

    /// <summary>When the document was created (/CreationDate).</summary>
    public DateTimeOffset? CreationDate
    {
        get => GetDate("CreationDate");
        set => SetDate("CreationDate", value);
    }

    /// <summary>When the document was last changed (/ModDate). PdfOmnibus doesn't set it.</summary>
    public DateTimeOffset? ModificationDate
    {
        get => GetDate("ModDate");
        set => SetDate("ModDate", value);
    }

    // An opened file may store any value as an indirect object.
    private DateTimeOffset? GetDate(PdfName key) => _objects.Resolve<PdfString>(Dictionary[key]) is { } text ? PdfFormat.ParseDate(text.ToText()) : null;

    /// <summary>Whether a property was set since the document was created or opened: an opened file's XMP is rewritten only then.</summary>
    internal bool IsChanged { get; private set; }

    private void SetDate(PdfName key, DateTimeOffset? value)
    {
        Dictionary[key] = value is { } date ? PdfString.FromText(PdfFormat.Date(date)) : null;
        IsChanged = true;
    }

    private string? GetText(PdfName key) => _objects.Resolve<PdfString>(Dictionary[key])?.ToText();

    private void SetText(PdfName key, string? value)
    {
        Dictionary[key] = string.IsNullOrEmpty(value) ? null : PdfString.FromText(value);
        IsChanged = true;
    }
}
