using PdfOmnibus.Objects;

namespace PdfOmnibus;

/// <summary>
/// A place in another PDF file that a link or bookmark opens (ISO 32000-1, 12.6.4.3, remote go-to actions): a page of
/// that file and how the viewer shows it, or a name that file defines. The file is given by its path, relative to the
/// folder of the file the link is in, or absolute.
/// <code>
/// FileDestination.Fit("chapters/weather.pdf", pageIndex: 0)    // its first page, whole
/// FileDestination.Named("chapters/weather.pdf", "section-2")   // a name it defines with SetNamedDestination
/// </code>
/// </summary>
/// <remarks>
/// <para>
/// The path is written as a file specification string (7.11.2): its parts separated by "/" on every platform, so a
/// Windows path's "\" becomes "/", and an absolute Windows path "C:\docs\a.pdf" becomes "/C/docs/a.pdf". A path with
/// characters outside ASCII is written in a file specification dictionary, with the Unicode name in /UF (7.11.3), but
/// as a text string in a PDF/A-3 document, which takes a file specification dictionary only for an associated file
/// (ISO 19005-3, 6.8).
/// </para>
/// <para>
/// A page of the other file is its index from 0, written as an integer: a destination in another file can't refer to a
/// page object (12.3.2.2). A name is written as a string, which is how <see cref="PdfDocument.SetNamedDestination"/>
/// stores names (the /Dests name tree, 12.3.2.3); a name object would only find the PDF 1.1 /Dests dictionary.
/// </para>
/// </remarks>
public sealed class FileDestination
{
    private FileDestination(string file, PdfObject value)
    {
        File = file;
        Value = value;
    }

    /// <summary>The other file, as the link names it: a file specification, with "/" between its parts.</summary>
    public string File { get; }

    /// <summary>The page of the other file, from 0, or null for a named destination.</summary>
    public int? PageIndex => Value is PdfArray { Count: > 0 } array && array[0] is PdfInteger page ? (int)page.Value : null;

    /// <summary>The name the other file defines, or null for a page.</summary>
    public string? Name => Value switch
    {
        PdfString name => name.ToText(),
        PdfName name => name.Value,
        _ => null,
    };

    /// <summary>The destination as its PDF object: <c>[page /Fit]</c> with an integer page, or a name string.</summary>
    public PdfObject Value { get; }

    /// <summary><c>[page /Fit]</c>: the page of the other file, as large as fits the window.</summary>
    /// <exception cref="ArgumentException">The path is empty, a web address, or a path PdfOmnibus can't write as a file specification.</exception>
    public static FileDestination Fit(string file, int pageIndex) => Explicit(file, pageIndex, "Fit");

    /// <summary>
    /// <c>[page /XYZ left top zoom]</c>: the point (<paramref name="left"/>, <paramref name="top"/>) of the page of the
    /// other file at the window's top-left corner, at <paramref name="zoom"/> (1 = 100%); a null value keeps what the
    /// viewer shows now.
    /// </summary>
    /// <inheritdoc cref="Fit" path="/exception"/>
    public static FileDestination At(string file, int pageIndex, double? left = null, double? top = null, double? zoom = null) =>
        Explicit(file, pageIndex, "XYZ", left, top, zoom);

    /// <summary><c>[page /FitH top]</c>: the page's width fills the window, with <paramref name="top"/> at the top.</summary>
    /// <inheritdoc cref="Fit" path="/exception"/>
    public static FileDestination FitWidth(string file, int pageIndex, double? top = null) => Explicit(file, pageIndex, "FitH", top);

    /// <summary><c>[page /FitR left bottom right top]</c>: the rectangle of the page of the other file fills the window.</summary>
    /// <inheritdoc cref="Fit" path="/exception"/>
    public static FileDestination FitRectangle(string file, int pageIndex, double left, double bottom, double right, double top) =>
        Explicit(file, pageIndex, "FitR", left, bottom, right, top);

    /// <summary>A destination the other file names, as <see cref="PdfDocument.SetNamedDestination"/> does.</summary>
    /// <inheritdoc cref="Fit" path="/exception"/>
    public static FileDestination Named(string file, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new FileDestination(Specification(file), PdfString.FromText(name));
    }

    /// <summary>The remote go-to action (12.6.4.3, Table 200); /NewWindow only when it was asked for either way.</summary>
    internal PdfDictionary Action(bool? newWindow)
    {
        var action = new PdfDictionary
        {
            ["S"] = new PdfName("GoToR"),
            ["F"] = File.All(c => c is >= ' ' and <= '~')
                ? PdfString.FromText(File)
                : new PdfDictionary { ["Type"] = new PdfName("Filespec"), ["F"] = PdfString.FromText(File), ["UF"] = PdfString.FromText(File) },
            ["D"] = Value,
        };
        if (newWindow is { } value)
        {
            action["NewWindow"] = PdfBoolean.From(value);
        }

        return action;
    }

    /// <summary>
    /// The destination of a remote go-to action, read back; null for any other action or one without a file. Without
    /// <paramref name="objects"/>, references aren't followed: the action is one PdfOmnibus made, all direct objects.
    /// </summary>
    internal static FileDestination? FromAction(PdfObject? value, PdfObjectTable? objects = null)
    {
        T? Resolve<T>(PdfObject? item) where T : PdfObject => objects is null ? item as T : objects.Resolve<T>(item);

        if (Resolve<PdfDictionary>(value) is not { } action || action["S"] is not PdfName { Value: "GoToR" })
        {
            return null;
        }

        // A file specification string, or a dictionary whose Unicode name wins over its byte string (7.11.3).
        string? file = Resolve<PdfObject>(action["F"]) switch
        {
            PdfString text => text.ToText(),
            PdfDictionary specification => (Resolve<PdfString>(specification["UF"]) ?? Resolve<PdfString>(specification["F"]))?.ToText(),
            _ => null,
        };
        return file is null ? null : new FileDestination(file, Resolve<PdfObject>(action["D"]) ?? PdfNull.Instance);
    }

    /// <summary>
    /// For PDF/A-3, where every file specification dictionary must be an associated file (ISO 19005-3, 6.8): the
    /// remote go-to actions of links and bookmarks name their files by a text string instead, the dictionary's /UF.
    /// </summary>
    internal static void WriteNamesAsStrings(PdfDocument document)
    {
        PdfObjectTable objects = document.Objects;
        IEnumerable<PdfObject?> actions = document.Pages
            .SelectMany(page => objects.Resolve<PdfArray>(page.Dictionary["Annots"]) ?? [])
            .Select(objects.Resolve<PdfDictionary>)
            .Where(annotation => annotation?["Subtype"] is PdfName { Value: "Link" })
            .Select(annotation => annotation!["A"])
            .Concat(Bookmarks(document.Outline.Items).Select(item => item.Dictionary["A"]));
        foreach (PdfObject? value in actions)
        {
            if (objects.Resolve<PdfDictionary>(value) is { } action && action["S"] is PdfName { Value: "GoToR" }
                && objects.Resolve<PdfDictionary>(action["F"]) is { } specification && !specification.ContainsKey("EF")
                && (objects.Resolve<PdfString>(specification["UF"]) ?? objects.Resolve<PdfString>(specification["F"])) is { } name)
            {
                action["F"] = PdfString.FromText(name.ToText());
            }
        }

        static IEnumerable<OutlineItem> Bookmarks(IEnumerable<OutlineItem> items) => items.SelectMany(item => Bookmarks(item.Children).Prepend(item));
    }

    private static FileDestination Explicit(string file, int pageIndex, string fit, params double?[] values)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        return new FileDestination(Specification(file), Destination.Array(new PdfInteger(pageIndex), fit, values));
    }

    // A path as a file specification string (7.11.2): "/" between the parts, an absolute Windows path as "/C/...".
    internal static string Specification(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Contains("://", StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{path}\" is a web address; link to it with PdfPage.AddLink(..., Uri).", nameof(path));
        }

        if (path.Any(char.IsControl))
        {
            throw new ArgumentException("A file path can't hold control characters.", nameof(path));
        }

        string specification = path.Replace('\\', '/');
        if (specification.StartsWith("//", StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{path}\" is a network path, which a file specification can't name (7.11.2); use a relative path or a drive.", nameof(path));
        }

        if (specification.Length >= 2 && char.IsAsciiLetter(specification[0]) && specification[1] == ':')
        {
            return specification.Length > 2 && specification[2] == '/'
                ? $"/{specification[0]}{specification[2..]}"
                : throw new ArgumentException($"\"{path}\" is relative to a drive's current folder; give the full path, or one relative to the linking file.", nameof(path));
        }

        return specification;
    }
}
