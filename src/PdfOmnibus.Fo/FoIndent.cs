namespace PdfOmnibus.Fo;

/// <summary>
/// start-indent and end-indent (XSL 1.1, 5.3.2, 7.11.11, 7.11.6): the distance from the containing reference area's
/// edge to an element's content. Unspecified, an element's is its parent's plus its own margin, border and padding,
/// which is what nested boxes give; specified, it fixes where the content starts, and the margin follows from it.
/// The list functions body-start() and label-end() (5.10.4) resolve against the closest fo:list-block.
/// </summary>
internal static class FoIndent
{
    // Areas that start the measure afresh: their content's edges are where indents count from.
    private static readonly HashSet<string> References = ["root", "page-sequence", "flow", "static-content", "table-cell", "block-container"];

    // Elements drawn as boxes, whose margin, border and padding move their content in.
    private static readonly HashSet<string> Boxes = ["block", "list-block", "table"];

    /// <summary>
    /// Whether a box's border and padding go outside its content on a side with no margin specified, so the content
    /// stays at its inherited indent: blocks and list blocks, as Antenna House places them.
    /// </summary>
    public static bool Outward(FoElement element) => element.Name is "block" or "list-block";

    /// <summary>The distance from the reference area's start edge to the element's content's start edge.</summary>
    public static double Start(FoElement element) => Edge(element, "start", "left");

    /// <summary>The distance from the reference area's end edge to the element's content's end edge.</summary>
    public static double End(FoElement element) => Edge(element, "end", "right");

    /// <summary>The margin on a side that puts a box's content where its specified indent says, or null when it has none.</summary>
    public static double? Margin(FoElement element, string indent, string side)
    {
        if (!element.IsSpecified($"{indent}-indent") || element.Parent is null)
        {
            return null;
        }

        return Resolve(element, $"{indent}-indent") - Edge(element.Parent, indent, side) - element.BorderWidth(side) - element.Points($"padding-{side}");
    }

    /// <summary>A specified start-indent or end-indent in points: a length, or body-start() for a start-indent.</summary>
    /// <exception cref="FoException">A value PdfOmnibus doesn't resolve, such as a percentage or label-end() outside a list item's label.</exception>
    public static double Resolve(FoElement element, string property)
    {
        string value = element.Get(property).Trim();
        if (value == "body-start()" && property == "start-indent")
        {
            FoElement list = List(element, value);
            return Start(list) + list.Points("provisional-distance-between-starts");
        }

        if (value.Contains('(', StringComparison.Ordinal) || value.EndsWith('%'))
        {
            throw new FoException($"{property}=\"{value}\" is not formatted yet: PdfOmnibus takes a length, body-start() as a start-indent, and label-end() as a list item label's end-indent (at {element.Path}).");
        }

        return element.Points(property);
    }

    /// <summary>The fo:list-block whose functions an indent uses: the closest one around the element.</summary>
    public static FoElement List(FoElement element, string function)
    {
        for (FoElement? e = element.Parent; e is not null; e = e.Parent)
        {
            if (e.Name == "list-block")
            {
                return e;
            }
        }

        throw new FoException($"{function} is used outside an fo:list-block (at {element.Path}).");
    }

    private static double Edge(FoElement element, string indent, string side)
    {
        if (References.Contains(element.Name) || element.Parent is null)
        {
            return 0;
        }

        if (element.IsSpecified($"{indent}-indent") && !(indent == "end" && element.Get("end-indent").Trim() == "label-end()"))
        {
            return Resolve(element, $"{indent}-indent");
        }

        // A box moves its content in by its margin, border and padding; one whose border and padding go outside, by
        // its margin's, only when it has one.
        double own = !Boxes.Contains(element.Name) || (Outward(element) && !element.IsSpecified($"margin-{side}")) ? 0
            : (element.Length($"margin-{side}") is { IsPercent: false } margin ? margin.Value : 0) + element.BorderWidth(side) + element.Points($"padding-{side}");
        return Edge(element.Parent, indent, side) + own;
    }
}
