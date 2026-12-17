using PdfOmnibus.Objects;
using PdfOmnibus.Text;

namespace PdfOmnibus;

/// <summary>How the viewer lays out pages when it opens the document (/PageLayout, ISO 32000-1, 7.7.2, Table 28).</summary>
public enum PageLayout
{
    /// <summary>One page at a time.</summary>
    SinglePage,

    /// <summary>Pages in one continuous column.</summary>
    OneColumn,

    /// <summary>Two columns, odd pages on the left.</summary>
    TwoColumnLeft,

    /// <summary>Two columns, odd pages on the right.</summary>
    TwoColumnRight,

    /// <summary>Two pages at a time, odd pages on the left (PDF 1.5).</summary>
    TwoPageLeft,

    /// <summary>Two pages at a time, odd pages on the right (PDF 1.5).</summary>
    TwoPageRight,
}

/// <summary>What the viewer shows next to the pages when it opens the document (/PageMode, 7.7.2, Table 28).</summary>
public enum PageMode
{
    /// <summary>Neither bookmarks nor thumbnails.</summary>
    UseNone,

    /// <summary>The bookmarks.</summary>
    UseOutlines,

    /// <summary>Page thumbnails.</summary>
    UseThumbs,

    /// <summary>Full screen, no menus or windows.</summary>
    FullScreen,

    /// <summary>The optional content (layers) panel (PDF 1.5).</summary>
    UseOC,

    /// <summary>The attachments panel (PDF 1.6).</summary>
    UseAttachments,
}

/// <summary>
/// How the viewer's window looks when it opens the document: the catalog's /ViewerPreferences dictionary
/// (12.2, Table 150). Every property reads or writes that dictionary; null removes the entry, and the
/// dictionary is created with the first value set.
/// </summary>
public sealed class ViewerPreferences
{
    private readonly PdfDictionary _catalog;
    private readonly PdfObjectTable _objects;

    internal ViewerPreferences(PdfDictionary catalog, PdfObjectTable objects)
    {
        _catalog = catalog;
        _objects = objects;
    }

    /// <summary>The /ViewerPreferences dictionary, or null while no preference is set.</summary>
    public PdfDictionary? Dictionary => _objects.Resolve<PdfDictionary>(_catalog["ViewerPreferences"]);

    /// <summary>Hide the viewer's toolbars.</summary>
    public bool? HideToolbar
    {
        get => GetFlag("HideToolbar");
        set => SetFlag("HideToolbar", value);
    }

    /// <summary>Hide the viewer's menu bar.</summary>
    public bool? HideMenubar
    {
        get => GetFlag("HideMenubar");
        set => SetFlag("HideMenubar", value);
    }

    /// <summary>Hide scroll bars and navigation controls, leaving only the pages.</summary>
    public bool? HideWindowUI
    {
        get => GetFlag("HideWindowUI");
        set => SetFlag("HideWindowUI", value);
    }

    /// <summary>Resize the window to fit the first page.</summary>
    public bool? FitWindow
    {
        get => GetFlag("FitWindow");
        set => SetFlag("FitWindow", value);
    }

    /// <summary>Put the window in the middle of the screen.</summary>
    public bool? CenterWindow
    {
        get => GetFlag("CenterWindow");
        set => SetFlag("CenterWindow", value);
    }

    /// <summary>Show the document's title (from its metadata) in the title bar instead of the file name (PDF 1.4).</summary>
    public bool? DisplayDocTitle
    {
        get => GetFlag("DisplayDocTitle");
        set => SetFlag("DisplayDocTitle", value);
    }

    /// <summary>
    /// The reading order of the pages (/Direction, PDF 1.3): right to left puts page 2 to the left of
    /// page 1 when pages are shown side by side. <see cref="TextDirection.Auto"/> is not allowed.
    /// </summary>
    public TextDirection? Direction
    {
        get => _objects.Resolve<PdfName>(Dictionary?["Direction"]) is { Value: var name } ? name == "R2L" ? TextDirection.RightToLeft : TextDirection.LeftToRight : null;
        set => Set("Direction", value switch
        {
            null => null,
            TextDirection.LeftToRight => new PdfName("L2R"),
            TextDirection.RightToLeft => new PdfName("R2L"),
            _ => throw new ArgumentOutOfRangeException(nameof(value), value, "Pages run left to right or right to left."),
        });
    }

    private bool? GetFlag(PdfName key) => _objects.Resolve<PdfBoolean>(Dictionary?[key])?.Value;

    private void SetFlag(PdfName key, bool? value) => Set(key, value is { } flag ? PdfBoolean.From(flag) : null);

    private void Set(PdfName key, PdfObject? value)
    {
        if (value is null)
        {
            Dictionary?.Remove(key);
            return;
        }

        (Dictionary ?? _catalog.GetOrAddDictionary("ViewerPreferences"))[key] = value;
    }
}
