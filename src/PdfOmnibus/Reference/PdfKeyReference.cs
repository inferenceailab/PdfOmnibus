using System.Text;
using PdfOmnibus.Annotations;

namespace PdfOmnibus.Reference;

/// <summary>One key of a PDF dictionary, as ISO 32000-1 defines it.</summary>
/// <param name="Name">The key, without the slash.</param>
/// <param name="Type">The value's type in the spec's words: name, dictionary, text string, rectangle ...</param>
/// <param name="Required">Whether every such dictionary must have it.</param>
/// <param name="Since">The PDF version that added it.</param>
/// <param name="Handled">
/// How PdfOmnibus handles it: the public members that read or write it ("Width, Height"), "written by PdfOmnibus" for
/// keys PdfOmnibus keeps right itself, or null when PdfOmnibus has no API for it yet (use the wrapper's Dictionary).
/// </param>
/// <param name="Description">What it is for, in a few words.</param>
internal sealed record PdfKey(string Name, string Type, bool Required, string Since, string? Handled, string Description);

/// <summary>The keys of the dictionary a wrapper class wraps.</summary>
internal sealed record WrapperKeys(string Dictionary, string Table, Type Wrapper, PdfKey[] Keys);

/// <summary>
/// Which keys each wrapper's dictionary has (ISO 32000-1), whether they are required, since which PDF
/// version, and which members handle them. The idea comes from PDFsharp's per-class key tables; the table
/// here is PdfOmnibus's own (ADR 0002). <see cref="ToMarkdown"/> writes docs/reference/pdf-keys.md from it.
/// </summary>
internal static class PdfKeyReference
{
    private const string ByPdfOmnibus = "written by PdfOmnibus";

    public static IReadOnlyList<WrapperKeys> All { get; } =
    [
        new("Document catalog", "7.7.2, Table 28", typeof(PdfDocument),
        [
            new("Type", "name", true, "1.0", ByPdfOmnibus, "Catalog"),
            new("Version", "name", false, "1.4", null, "A PDF version above the file header's"),
            new("Extensions", "dictionary", false, "1.7", null, "Developer extensions to ISO 32000"),
            new("Pages", "dictionary", true, "1.0", "AddPage, Pages", "The root of the page tree"),
            new("PageLabels", "number tree", false, "1.3", "SetPageLabel, GetPageLabel", "Page numbers a viewer shows"),
            new("Names", "dictionary", false, "1.2", "SetNamedDestination", "Name trees: destinations, attachments and more"),
            new("Dests", "dictionary", false, "1.1", null, "Named destinations, the PDF 1.1 way"),
            new("ViewerPreferences", "dictionary", false, "1.2", "ViewerPreferences", "How the viewer's window looks"),
            new("PageLayout", "name", false, "1.0", "PageLayout", "How pages are laid out when the document opens"),
            new("PageMode", "name", false, "1.0", "PageMode", "Bookmarks, thumbnails or full screen when it opens"),
            new("Outlines", "dictionary", false, "1.0", "Outline", "The bookmarks"),
            new("Threads", "array", false, "1.1", null, "Article threads"),
            new("OpenAction", "array or dictionary", false, "1.1", "OpenAction", "Where the document opens"),
            new("AA", "dictionary", false, "1.4", null, "Actions on document events"),
            new("URI", "dictionary", false, "1.1", null, "The base address for relative URIs"),
            new("AcroForm", "dictionary", false, "1.2", null, "Interactive form fields"),
            new("Metadata", "stream", false, "1.4", "IncludeXmpMetadata", "XMP metadata, written from Info at every save"),
            new("StructTreeRoot", "dictionary", false, "1.3", null, "The structure tree of a tagged PDF"),
            new("MarkInfo", "dictionary", false, "1.4", null, "Whether the document is tagged"),
            new("Lang", "text string", false, "1.4", null, "The document's natural language"),
            new("SpiderInfo", "dictionary", false, "1.3", null, "Web Capture information"),
            new("OutputIntents", "array", false, "1.4", null, "Output color conditions, needed for PDF/A"),
            new("PieceInfo", "dictionary", false, "1.4", null, "Private data of the application that wrote it"),
            new("OCProperties", "dictionary", false, "1.5", null, "Optional content (layers)"),
            new("Perms", "dictionary", false, "1.5", null, "Permission handlers"),
            new("Legal", "dictionary", false, "1.5", null, "Content that may affect a signature's legal meaning"),
            new("Requirements", "array", false, "1.7", null, "Features a viewer needs to show the document"),
            new("Collection", "dictionary", false, "1.7", null, "Presents the document as a portfolio"),
            new("NeedsRendering", "boolean", false, "1.7", null, "Whether an XFA form must be rendered"),
        ]),
        new("Page", "7.7.3.3, Table 30", typeof(PdfPage),
        [
            new("Type", "name", true, "1.0", ByPdfOmnibus, "Page"),
            new("Parent", "dictionary", true, "1.0", ByPdfOmnibus, "The page tree node above it"),
            new("LastModified", "date", false, "1.3", null, "When the page last changed"),
            new("Resources", "dictionary", true, "1.0", "Content", "Fonts, images and graphics states the content uses; inheritable"),
            new("MediaBox", "rectangle", true, "1.0", "Width, Height", "The page's size; inheritable"),
            new("CropBox", "rectangle", false, "1.0", null, "The visible region; inheritable"),
            new("BleedBox", "rectangle", false, "1.3", null, "The region to clip to in production"),
            new("TrimBox", "rectangle", false, "1.3", null, "The finished page's size after trimming"),
            new("ArtBox", "rectangle", false, "1.3", null, "The meaningful content's extent"),
            new("BoxColorInfo", "dictionary", false, "1.4", null, "Colors for showing the boxes"),
            new("Contents", "stream or array", false, "1.0", "Content", "The content stream"),
            new("Rotate", "integer", false, "1.0", "Rotation", "Clockwise rotation in multiples of 90; inheritable"),
            new("Group", "dictionary", false, "1.4", null, "The page's transparency group"),
            new("Thumb", "stream", false, "1.0", null, "A thumbnail image"),
            new("B", "array", false, "1.1", null, "Article beads"),
            new("Dur", "number", false, "1.1", null, "Seconds the page shows in a presentation"),
            new("Trans", "dictionary", false, "1.1", null, "The transition effect in a presentation"),
            new("Annots", "array", false, "1.0", "AddLink", "The annotations, such as links"),
            new("AA", "dictionary", false, "1.2", null, "Actions when the page opens or closes"),
            new("Metadata", "stream", false, "1.4", null, "The page's XMP metadata"),
            new("PieceInfo", "dictionary", false, "1.3", null, "Private data of the application that wrote it"),
            new("StructParents", "integer", false, "1.3", null, "The page's key in the structure tree's parent tree"),
            new("ID", "byte string", false, "1.3", null, "Web Capture identifier"),
            new("PZ", "number", false, "1.3", null, "Preferred zoom for Web Capture"),
            new("SeparationInfo", "dictionary", false, "1.3", null, "Color separation information"),
            new("Tabs", "name", false, "1.5", null, "The tab order of the annotations"),
            new("TemplateInstantiated", "name", false, "1.5", null, "The template the page was made from"),
            new("PresSteps", "dictionary", false, "1.5", null, "Presentation steps"),
            new("UserUnit", "number", false, "1.6", null, "The size of a user space unit, in 1/72 inch"),
            new("VP", "array", false, "1.6", null, "Viewports and their measurement units"),
        ]),
        new("Document information", "14.3.3, Table 317", typeof(DocumentInfo),
        [
            new("Title", "text string", false, "1.1", "Title", "The document's title"),
            new("Author", "text string", false, "1.0", "Author", "Who wrote it"),
            new("Subject", "text string", false, "1.1", "Subject", "What it is about"),
            new("Keywords", "text string", false, "1.1", "Keywords", "Keywords"),
            new("Creator", "text string", false, "1.0", "Creator", "The application that made the original content"),
            new("Producer", "text string", false, "1.0", "Producer", "The application that wrote the PDF"),
            new("CreationDate", "date", false, "1.0", "CreationDate", "When it was created"),
            new("ModDate", "date", false, "1.1", "ModificationDate", "When it last changed"),
            new("Trapped", "name", false, "1.3", null, "Whether it has been trapped for printing"),
        ]),
        new("Outline", "12.3.3, Table 152", typeof(Outline),
        [
            new("Type", "name", false, "1.0", ByPdfOmnibus, "Outlines"),
            new("First", "dictionary", false, "1.0", "Add, Items", "The first top-level bookmark"),
            new("Last", "dictionary", false, "1.0", ByPdfOmnibus, "The last top-level bookmark"),
            new("Count", "integer", false, "1.0", ByPdfOmnibus, "How many bookmarks are visible"),
        ]),
        new("Outline item (bookmark)", "12.3.3, Table 153", typeof(OutlineItem),
        [
            new("Title", "text string", true, "1.0", "Title", "The text shown"),
            new("Parent", "dictionary", true, "1.0", ByPdfOmnibus, "The item above it"),
            new("Prev", "dictionary", false, "1.0", ByPdfOmnibus, "The item before it"),
            new("Next", "dictionary", false, "1.0", ByPdfOmnibus, "The item after it"),
            new("First", "dictionary", false, "1.0", "Add, Children", "Its first child"),
            new("Last", "dictionary", false, "1.0", ByPdfOmnibus, "Its last child"),
            new("Count", "integer", false, "1.0", "IsOpen", "Items visible below it; negative when closed"),
            new("Dest", "name, string or array", false, "1.0", "Add", "Where it goes"),
            new("A", "dictionary", false, "1.1", "Add, FileDestination", "An action instead of a destination, such as opening another file"),
            new("SE", "dictionary", false, "1.3", null, "The structure element it refers to"),
            new("C", "array", false, "1.4", "Color", "The title's RGB color"),
            new("F", "integer", false, "1.4", "IsBold, IsItalic", "Bold and italic flags"),
        ]),
        new("Link annotation", "12.5.2, Table 164; 12.5.6.5, Table 173", typeof(LinkAnnotation),
        [
            new("Type", "name", false, "1.0", ByPdfOmnibus, "Annot"),
            new("Subtype", "name", true, "1.0", ByPdfOmnibus, "Link"),
            new("Rect", "rectangle", true, "1.0", ByPdfOmnibus, "Where the link is on the page"),
            new("Contents", "text string", false, "1.0", null, "Alternate text"),
            new("P", "dictionary", false, "1.3", null, "The page it is on"),
            new("NM", "text string", false, "1.4", null, "A name unique on the page"),
            new("M", "date or string", false, "1.1", null, "When it last changed"),
            new("F", "integer", false, "1.1", null, "Flags: hidden, print, no zoom and more"),
            new("AP", "dictionary", false, "1.2", null, "Appearance streams"),
            new("Border", "array", false, "1.0", ByPdfOmnibus, "The border; PdfOmnibus draws none"),
            new("C", "array", false, "1.1", null, "The border's color"),
            new("StructParent", "integer", false, "1.3", null, "Its key in the structure tree's parent tree"),
            new("OC", "dictionary", false, "1.5", null, "Optional content it belongs to"),
            new("A", "dictionary", false, "1.1", "Uri, FileDestination, NewWindow", "The action, such as opening a web address or another file"),
            new("Dest", "name, string or array", false, "1.0", "Destination", "Where it goes"),
            new("H", "name", false, "1.2", null, "How it highlights when clicked"),
            new("PA", "dictionary", false, "1.3", null, "The URI action it came from"),
            new("QuadPoints", "array", false, "1.6", null, "Quadrilaterals that make up the link"),
            new("BS", "dictionary", false, "1.6", null, "Border style"),
        ]),
        new("Viewer preferences", "12.2, Table 150", typeof(ViewerPreferences),
        [
            new("HideToolbar", "boolean", false, "1.0", "HideToolbar", "Hide the toolbars"),
            new("HideMenubar", "boolean", false, "1.0", "HideMenubar", "Hide the menu bar"),
            new("HideWindowUI", "boolean", false, "1.0", "HideWindowUI", "Hide scroll bars and navigation controls"),
            new("FitWindow", "boolean", false, "1.0", "FitWindow", "Size the window to the first page"),
            new("CenterWindow", "boolean", false, "1.0", "CenterWindow", "Center the window on the screen"),
            new("DisplayDocTitle", "boolean", false, "1.4", "DisplayDocTitle", "Show the title, not the file name"),
            new("NonFullScreenPageMode", "name", false, "1.0", null, "The page mode after leaving full screen"),
            new("Direction", "name", false, "1.3", "Direction", "The pages' reading order"),
            new("ViewArea", "name", false, "1.4", null, "The page box shown"),
            new("ViewClip", "name", false, "1.4", null, "The page box content is clipped to"),
            new("PrintArea", "name", false, "1.4", null, "The page box printed"),
            new("PrintClip", "name", false, "1.4", null, "The page box print is clipped to"),
            new("PrintScaling", "name", false, "1.6", null, "Whether printing scales pages"),
            new("Duplex", "name", false, "1.7", null, "Single or double-sided printing"),
            new("PickTrayByPDFSize", "boolean", false, "1.7", null, "Choose the paper tray by page size"),
            new("PrintPageRange", "array", false, "1.7", null, "The pages printed by default"),
            new("NumCopies", "integer", false, "1.7", null, "How many copies to print"),
        ]),
    ];

    /// <summary>docs/reference/pdf-keys.md: one table per wrapper.</summary>
    public static string ToMarkdown()
    {
        var text = new StringBuilder();
        text.Append("# PDF keys in PdfOmnibus\n\n");
        text.Append("Which keys each dictionary PdfOmnibus wraps has (ISO 32000-1), and how PdfOmnibus handles them: by the members named,\n");
        text.Append("by itself (\"written by PdfOmnibus\"), or not yet (\"—\": use the wrapper's `Dictionary`). Generated from\n");
        text.Append("`src/PdfOmnibus/Reference/PdfKeyReference.cs` by `PdfKeyReferenceTests`; don't edit by hand.\n");
        foreach (WrapperKeys wrapper in All)
        {
            int handled = wrapper.Keys.Count(key => key.Handled is not null);
            text.Append($"\n## {wrapper.Dictionary}: `{wrapper.Wrapper.Name}`\n\n");
            text.Append($"ISO 32000-1, {wrapper.Table}. PdfOmnibus handles {handled} of {wrapper.Keys.Length} keys.\n\n");
            text.Append("| Key | Type | Required | Since | PdfOmnibus | What it is for |\n");
            text.Append("|---|---|---|---|---|---|\n");
            foreach (PdfKey key in wrapper.Keys)
            {
                string handledBy = key.Handled switch
                {
                    null => "—",
                    ByPdfOmnibus => ByPdfOmnibus,
                    var members => string.Join(", ", members.Split(", ").Select(member => $"`{member}`")),
                };
                text.Append($"| `/{key.Name}` | {key.Type} | {(key.Required ? "yes" : "")} | {key.Since} | {handledBy} | {key.Description} |\n");
            }
        }

        return text.ToString();
    }
}
