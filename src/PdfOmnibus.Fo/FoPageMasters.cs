namespace PdfOmnibus.Fo;

/// <summary>A region of a page master, placed on the page (XSL 1.1, 6.4.13 to 6.4.19), in points from its top-left.</summary>
/// <param name="Name">The region's name, which static content and flows refer to.</param>
/// <param name="Kind">body, before, after, start or end.</param>
/// <param name="X">The left edge.</param>
/// <param name="Y">The top edge.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height.</param>
/// <param name="Columns">For the body: how many columns.</param>
/// <param name="ColumnGap">For the body: the space between columns.</param>
/// <param name="Clip">Whether what goes past the region is clipped (overflow hidden), or shown.</param>
public sealed record FoRegion(string Name, string Kind, double X, double Y, double Width, double Height, int Columns = 1, double ColumnGap = 0, bool Clip = false);

/// <summary>A simple-page-master (6.4.12): the page's size and its regions.</summary>
/// <param name="Name">Its master-name.</param>
/// <param name="Width">The page width in points.</param>
/// <param name="Height">The page height in points.</param>
/// <param name="Body">The body region, which the flow fills.</param>
/// <param name="Regions">The other regions, for static content.</param>
public sealed record FoPageMaster(string Name, double Width, double Height, FoRegion Body, IReadOnlyList<FoRegion> Regions)
{
    /// <summary>Reads a simple-page-master: margins, then the regions inside them, in lr-tb.</summary>
    internal static FoPageMaster Read(FoElement master)
    {
        foreach (FoElement turned in master.Elements.Prepend(master))
        {
            FoRotation.Refuse(turned);
        }

        double width = master.Points("page-width", auto: 595.276), height = master.Points("page-height", auto: 841.89); // auto: A4
        double left = master.Points("margin-left", width), top = master.Points("margin-top", height);
        double right = master.Points("margin-right", width), bottom = master.Points("margin-bottom", height);
        double contentWidth = width - left - right, contentHeight = height - top - bottom;
        if (contentWidth <= 0 || contentHeight <= 0)
        {
            throw new FoException($"{master.Path}: the margins leave no room on the page.");
        }

        FoElement body = master.ElementsNamed("region-body").SingleOrDefault() ?? throw new FoException($"{master.Path}: a simple-page-master needs a region-body.");
        FoElement? before = master.ElementsNamed("region-before").SingleOrDefault(), after = master.ElementsNamed("region-after").SingleOrDefault();
        FoElement? start = master.ElementsNamed("region-start").SingleOrDefault(), end = master.ElementsNamed("region-end").SingleOrDefault();
        // extent: a percentage of the content rectangle's height for before and after, its width for start and end.
        double Extent(FoElement? region) => region?.Points("extent", region.Name is "region-start" or "region-end" ? contentWidth : contentHeight) ?? 0;
        bool Precedence(FoElement? region) => region?.Get("precedence") == "true";

        // The body is the content rectangle less its own margins: before and after don't shrink it (6.4.13).
        double bodyLeft = body.Points("margin-left", contentWidth), bodyRight = body.Points("margin-right", contentWidth);
        double bodyTop = body.Points("margin-top", contentHeight), bodyBottom = body.Points("margin-bottom", contentHeight);
        int columns = int.TryParse(body.Get("column-count"), out int count) && count > 0 ? count : 1;
        // Margins may leave the body no room, as on a cover page all in region-before: then the flow starts on the next page.
        var bodyRegion = new FoRegion(RegionName(body, "xsl-region-body"), "body", left + bodyLeft, top + bodyTop,
            Math.Max(0, contentWidth - bodyLeft - bodyRight), Math.Max(0, contentHeight - bodyTop - bodyBottom), columns, body.Points("column-gap", contentWidth, 12));

        // precedence (on before and after only, 7.27.8): true, the region takes the corners and spans the content
        // rectangle's width; false, it gives the corners to start and end, which then span the height between.
        var regions = new List<FoRegion>();
        foreach (var (region, kind) in new[] { (before, "before"), (after, "after") })
        {
            if (region is null)
            {
                continue;
            }

            double x = left, w = contentWidth, extent = Extent(region);
            if (!Precedence(region))
            {
                x += Extent(start);
                w -= Extent(start) + Extent(end);
            }

            regions.Add(new FoRegion(RegionName(region, $"xsl-region-{kind}"), kind, x, kind == "before" ? top : top + contentHeight - extent, w, extent, Clip: Clips(region)));
        }

        foreach (var (region, kind) in new[] { (start, "start"), (end, "end") })
        {
            if (region is null)
            {
                continue;
            }

            double y = top, h = contentHeight, extent = Extent(region);
            if (Precedence(before))
            {
                y += Extent(before);
                h -= Extent(before);
            }

            if (Precedence(after))
            {
                h -= Extent(after);
            }

            regions.Add(new FoRegion(RegionName(region, $"xsl-region-{kind}"), kind, kind == "start" ? left : left + contentWidth - extent, y, extent, h, Clip: Clips(region)));
        }

        return new FoPageMaster(master.Get("master-name"), width, height, bodyRegion, regions);
    }

    private static bool Clips(FoElement region) => region.Get("overflow") is "hidden" or "scroll" or "error-if-overflow";

    private static string RegionName(FoElement region, string initial) => region.Get("region-name") is { Length: > 0 } name ? name : initial;
}

/// <summary>
/// Which page master each page of a page-sequence uses (6.4.7 to 6.4.11): a simple-page-master for all of them, or a
/// page-sequence-master's sub-sequences in order, alternatives chosen by the page's position and parity.
/// </summary>
internal sealed class FoMasterSelector
{
    private readonly FoPageMaster? _simple;
    private readonly List<(string Kind, int MaximumRepeats, FoElement Element)> _subsequences = [];
    private readonly IReadOnlyDictionary<string, FoPageMaster> _masters;
    private readonly string _where;

    public FoMasterSelector(string reference, IReadOnlyDictionary<string, FoPageMaster> masters, IReadOnlyDictionary<string, FoElement> sequenceMasters, string where)
    {
        _masters = masters;
        _where = where;
        if (masters.TryGetValue(reference, out FoPageMaster? simple))
        {
            _simple = simple;
            return;
        }

        if (!sequenceMasters.TryGetValue(reference, out FoElement? sequence))
        {
            throw new FoException($"{where}: no page master is named \"{reference}\".");
        }

        foreach (FoElement specifier in sequence.Elements)
        {
            int repeats = specifier.Name == "single-page-master-reference" ? 1
                : specifier.Get("maximum-repeats") is "no-limit" or "" ? int.MaxValue
                : int.TryParse(specifier.Get("maximum-repeats"), out int n) ? n : int.MaxValue;
            _subsequences.Add((specifier.Name, repeats, specifier));
        }
    }

    /// <summary>The master of the page at <paramref name="index"/> in the sequence (from 0), numbered <paramref name="number"/>.</summary>
    public FoPageMaster Select(int index, int number, bool last)
    {
        if (_simple is not null)
        {
            return _simple;
        }

        int remaining = index;
        foreach (var (kind, repeats, element) in _subsequences)
        {
            if (remaining >= repeats)
            {
                remaining -= repeats;
                continue;
            }

            return kind == "repeatable-page-master-alternatives" ? Alternative(element, index, number, last) : Master(element.Get("master-reference"), element.Path);
        }

        throw new FoException($"{_where}: the page-sequence-master has no master for page {index + 1} of the sequence.");
    }

    // The first conditional reference whose conditions all hold (6.4.11): page-position, odd-or-even; every page is
    // not blank, as PdfOmnibus makes no blank pages.
    private FoPageMaster Alternative(FoElement alternatives, int index, int number, bool last)
    {
        foreach (FoElement condition in alternatives.ElementsNamed("conditional-page-master-reference"))
        {
            bool position = condition.Get("page-position") switch
            {
                "first" => index == 0,
                "last" => last,
                "rest" => index > 0 && !last,
                "only" => index == 0 && last,
                _ => true,
            };
            bool parity = condition.Get("odd-or-even") switch
            {
                "odd" => number % 2 != 0,
                "even" => number % 2 == 0,
                _ => true,
            };
            bool blank = condition.Get("blank-or-not-blank") != "blank";
            if (position && parity && blank)
            {
                return Master(condition.Get("master-reference"), condition.Path);
            }
        }

        throw new FoException($"{alternatives.Path}: no alternative fits page {index + 1} (number {number}).");
    }

    private FoPageMaster Master(string name, string where) =>
        _masters.TryGetValue(name, out FoPageMaster? master) ? master : throw new FoException($"{where}: no simple-page-master is named \"{name}\".");
}
