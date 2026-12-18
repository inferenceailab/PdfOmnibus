using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// Formats an XSL-FO document into pages of a PDF document: each page-sequence's flow fills the body regions of the
/// pages its page masters give, page after page, and each page's other regions show their static content.
/// </summary>
/// <example><code>
/// FoDocument fo = FoDocument.Transform(File.OpenRead("order.xml"), "invoice.xsl");
/// var pdf = new PdfDocument();
/// new FoFormatter(fo, new SystemFontResolver()).Format(pdf);
/// pdf.Save("invoice.pdf");
/// </code></example>
/// <remarks>
/// Pages are counted first, as layout that depends on the page count or the last page needs: passes that draw
/// nothing run until the count stays the same, then the pages are drawn.
/// </remarks>
public sealed class FoFormatter
{
    private const int MaxPages = 100_000, MaxCountingPasses = 4;
    private readonly FoDocument _document;
    private readonly IFontResolver[] _fonts;
    private readonly List<string> _warnings = [];

    /// <summary>A formatter for the document, finding fonts through these resolvers in order.</summary>
    public FoFormatter(FoDocument document, params IEnumerable<IFontResolver> fonts)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _fonts = [.. fonts ?? []];
    }

    /// <summary>The document's warnings and those of formatting: what was left out or stood in for something.</summary>
    public IReadOnlyList<string> Warnings => [.. _document.Warnings, .. _warnings];

    /// <summary>Adds the formatted pages to <paramref name="output"/>.</summary>
    /// <returns>The pages added.</returns>
    /// <exception cref="FoException">The document can't be formatted: a page master is missing, or content doesn't fit an empty page.</exception>
    public IReadOnlyList<PdfPage> Format(PdfDocument output)
    {
        ArgumentNullException.ThrowIfNull(output);
        FoElement root = _document.Root;
        FoElement masterSet = root.ElementsNamed("layout-master-set").SingleOrDefault() ?? throw new FoException("/root: no fo:layout-master-set.");
        var masters = masterSet.ElementsNamed("simple-page-master").ToDictionary(m => m.Get("master-name"), FoPageMaster.Read, StringComparer.Ordinal);
        var sequenceMasters = masterSet.ElementsNamed("page-sequence-master").ToDictionary(m => m.Get("master-name"), m => m, StringComparer.Ordinal);

        var fonts = root.Options.GenericFamilies is { } generic ? new FoFontSelector(output, _fonts) { GenericFamilies = generic } : new FoFontSelector(output, _fonts);
        var state = new FoState(fonts, root.Options) { Output = output };
        foreach (var (name, value) in _document.DocumentInfo)
        {
            switch (name)
            {
                case "title": output.Info.Title = value; break;
                case "subject": output.Info.Subject = value; break;
                case "author": output.Info.Author = value; break;
                case "keywords": output.Info.Keywords = value; break;
                case "creator": output.Info.Creator = value; break;
                case "producer": output.Info.Producer = value; break;
            }
        }

        var sequences = root.ElementsNamed("page-sequence").Select(sequence => new Sequence(sequence, masters, sequenceMasters, state)).ToList();
        if (sequences.Count == 0)
        {
            throw new FoException("/root: no fo:page-sequence.");
        }

        state.Building = false;

        // Count the pages until the count, and the pages ids are on, stay the same: a last-page master can change how
        // much fits, and a citation shows the page an id was on in the pass before.
        int[] counts = [.. sequences.Select(_ => -1)];
        var cited = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int pass = 0; pass < MaxCountingPasses; pass++)
        {
            int total = counts.Where(c => c > 0).Sum();
            (state.Cited, state.Pages) = (cited, new Dictionary<string, int>(StringComparer.Ordinal));
            (state.Sheet, state.Simulating) = (0, false);
            state.Marks.Clear();
            int[] counted = [.. Run(sequences, counts, total, null)];
            bool settled = counted.SequenceEqual(counts) && state.Pages.Count == cited.Count && !state.Pages.Except(cited).Any();
            (counts, cited) = (counted, state.Pages);
            if (settled)
            {
                break;
            }
        }

        (state.Cited, state.Pages) = (cited, new Dictionary<string, int>(StringComparer.Ordinal));
        foreach (FoElement citation in Descendants(root).Where(e => e.Name == "page-number-citation"))
        {
            if (!cited.ContainsKey(citation.Get("ref-id")))
            {
                state.Warn($"No formatting object has id=\"{citation.Get("ref-id")}\" for the page-number-citation to cite; it shows nothing (at {citation.Path}).");
            }
        }

        var pages = new List<PdfPage>();
        state.Places.Clear();
        state.Links.Clear();
        state.Marks.Clear();
        state.Sheet = 0;
        Run(sequences, counts, counts.Sum(), master =>
        {
            PdfPage page = output.AddPage(new PageSize(master.Width, master.Height));
            page.Content.Compact = true;
            pages.Add(page);
            return page;
        });
        AddLinks(state);
        foreach (FoElement tree in root.ElementsNamed("bookmark-tree"))
        {
            AddBookmarks(tree, (title, destination) => output.Outline.Add(title, destination), state);
        }
        _warnings.AddRange(state.Warnings.Concat(state.Fonts.Warnings).Where(w => !_warnings.Contains(w)));
        return pages;
    }

    private static IEnumerable<FoElement> Descendants(FoElement element) => element.Elements.SelectMany(child => Descendants(child).Prepend(child));

    // fo:basic-link (6.9.2): each rectangle of its text a link annotation, to the place of the element with its
    // internal-destination's id, or to the web address of its external-destination.
    private static void AddLinks(FoState state)
    {
        var made = new HashSet<(PdfPage, double, double, double, double, FoElement)>();
        foreach (var link in state.Links.Where(made.Add))
        {
            var (page, left, bottom, width, height, element) = link;
            if (Destination(element, state) is { } destination)
            {
                page.AddLink(left, bottom, width, height, destination);
            }
            else if (Address(element) is { } address)
            {
                page.AddLink(left, bottom, width, height, address);
            }
        }
    }

    // Where an internal-destination leads: the top left of its element's area; null without one, or with a warning
    // when no element has that id.
    private static Destination? Destination(FoElement element, FoState state)
    {
        string id = element.Get("internal-destination").Trim();
        if (id.Length == 0)
        {
            return null;
        }

        if (state.Places.TryGetValue(id, out var place))
        {
            return PdfOmnibus.Destination.At(place.Page, place.Left, place.Top);
        }

        state.Warn($"No formatting object has id=\"{id}\" for the link to lead to; it leads nowhere (at {element.Path}).");
        return null;
    }

    // An external-destination's web address: url('...'), url("..."), url(...) or the address as it is; null without one
    // or when it isn't an absolute address.
    private static Uri? Address(FoElement element)
    {
        string value = element.Get("external-destination").Trim();
        if (value.StartsWith("url(", StringComparison.Ordinal) && value.EndsWith(')'))
        {
            value = value[4..^1].Trim().Trim('\'', '"');
        }

        return value.Length > 0 && Uri.TryCreate(value, UriKind.Absolute, out Uri? address) ? address : null;
    }

    // fo:bookmark (6.12.2): an outline item titled by its fo:bookmark-title, leading where its internal-destination
    // does, open unless starting-state="hide", with its child bookmarks under it.
    private static int AddBookmarks(FoElement parent, Func<string, Destination, OutlineItem> add, FoState state)
    {
        int added = 0;
        foreach (FoElement bookmark in parent.ElementsNamed("bookmark"))
        {
            string title = string.Concat(bookmark.ElementsNamed("bookmark-title").SelectMany(t => t.Children.OfType<FoText>()).Select(t => t.Text)).Trim();
            title = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (Destination(bookmark, state) is not { } destination)
            {
                if (bookmark.Get("external-destination").Length > 0)
                {
                    state.Warn($"A bookmark to a web address isn't formatted yet; \"{title}\" was left out (at {bookmark.Path}).");
                }

                continue;
            }

            OutlineItem item = add(title, destination);
            added++;
            if (AddBookmarks(bookmark, item.Add, state) > 0)
            {
                item.IsOpen = bookmark.Get("starting-state") != "hide"; // a bookmark with children opens or not
            }
        }

        return added;
    }

    // Lays out every sequence, adding pages when there is somewhere to add them; returns each sequence's page count.
    private static List<int> Run(List<Sequence> sequences, int[] counts, int total, Func<FoPageMaster, PdfPage>? addPage)
    {
        var result = new List<int>();
        int folio = 0;
        for (int s = 0; s < sequences.Count; s++)
        {
            folio = sequences[s].FirstFolio(folio);
            int pages = sequences[s].Run(folio, counts[s], total, addPage);
            result.Add(pages);
            folio += pages - 1;
        }

        return result;
    }

    // A page-sequence: its master selector, flow and static contents, laid out page after page.
    private sealed class Sequence
    {
        private readonly FoElement _sequence;
        private readonly FoMasterSelector _selector;
        private readonly LayoutElement _flow = null!; // the flow as one, when no child spans the columns
        private readonly List<FoContent.FoPart>? _parts; // the flow in parts, when children span the columns
        private readonly Dictionary<string, LayoutElement> _static;
        private readonly FoState _state;
        private readonly double _largestBody; // the most room any master's body gives

        public Sequence(FoElement sequence, Dictionary<string, FoPageMaster> masters, Dictionary<string, FoElement> sequenceMasters, FoState state)
        {
            _sequence = sequence;
            _state = state;
            _largestBody = masters.Values.Select(m => m.Body.Width * m.Body.Height).DefaultIfEmpty(0).Max();
            _selector = new FoMasterSelector(sequence.Get("master-reference"), masters, sequenceMasters, sequence.Path);
            FoElement flow = sequence.ElementsNamed("flow").SingleOrDefault() ?? throw new FoException($"{sequence.Path}: a page-sequence needs one fo:flow.");
            if (FoContent.HasSpans(flow) && masters.Values.Any(master => master.Body.Columns > 1))
            {
                _parts = FoContent.FlowParts(flow, state);
            }
            else
            {
                _flow = FoContent.Flow(flow, state, area: true);
            }

            _static = sequence.ElementsNamed("static-content").ToDictionary(s => s.Get("flow-name"), s => FoContent.Flow(s, state), StringComparer.Ordinal);
        }

        // initial-page-number: a number, or auto (after the previous sequence's last page).
        public int FirstFolio(int previousLast) =>
            int.TryParse(_sequence.Get("initial-page-number"), out int first) ? first : previousLast + 1;

        // Lays out the pages; knownCount, from a counting pass, says which page is last (-1 when not yet known). The flow
        // fills the body's columns in turn (6.4.14: column-count, column-gap), then goes on to the next page.
        public int Run(int firstFolio, int knownCount, int total, Func<FoPageMaster, PdfPage>? addPage)
        {
            _state.Separator = _static.GetValueOrDefault("xsl-footnote-separator");
            if (_parts is not null)
            {
                return RunParts(firstFolio, knownCount, total, addPage);
            }

            _flow.Reset();
            int skipped = 0; // pages in a row whose body took nothing
            for (int index = 0; index < MaxPages; index++)
            {
                int folio = firstFolio + index;
                _state.Folio = folio;
                _state.Sheet++;
                _state.Sequence = _sequence;
                FoPageMaster master = _selector.Select(index, folio, last: index == knownCount - 1);
                var context = new LayoutContext(folio, total);
                FoRegion body = master.Body;
                _state.BeginFootnotes(body.Width);
                FoArea[] columns = Columns(master, body);
                var space = new Size(columns[0].Width, body.Height);

                _flow.BeginPage(context);
                SpacePlan plan = Measure(space);

                // Nothing fits this page's body, but another master's has more room (a cover page's body may have none):
                // the page shows its static content, and the flow goes on to the next.
                bool skip = plan.Kind == SpacePlanKind.Wrap && body.Width * body.Height < _largestBody && ++skipped <= 4;
                if (plan.Kind == SpacePlanKind.Wrap && !skip)
                {
                    throw new FoException($"{_sequence.Path}: content doesn't fit an empty page's body ({space.Width:0.#} by {space.Height:0.#} points).");
                }

                if (!skip)
                {
                    skipped = 0;
                }

                if (plan.Kind == SpacePlanKind.Empty && index > 0)
                {
                    return index;
                }

                PdfPage? page = addPage?.Invoke(master);
                _state.Page = new FoArea(0, master.Height, master.Width, master.Height);
                bool done = plan.Kind is SpacePlanKind.FullRender or SpacePlanKind.Empty;
                for (int c = 0; c < columns.Length && plan.Draws; c++)
                {
                    if (c > 0)
                    {
                        plan = Measure(space);
                        if (plan.Kind == SpacePlanKind.Wrap)
                        {
                            throw new FoException($"{_sequence.Path}: content doesn't fit an empty column ({space.Width:0.#} by {space.Height:0.#} points).");
                        }

                        if (!plan.Draws)
                        {
                            done = true;
                            break;
                        }
                    }

                    _state.References.Push(columns[c]);
                    _state.PageBreak = false;
                    _flow.Draw(LayoutCanvas.For(page, columns[c].Left, columns[c].Top, context), space);
                    _state.References.Pop();

                    // Footnotes drawn on the page took room the measure before couldn't know of: what is left says.
                    done = plan.Kind == SpacePlanKind.FullRender && (_state.PageFootnotes.Count == 0 || !_flow.Measure(space).Draws);
                    _state.Relaxed = false;
                    if (done || _state.PageBreak)
                    {
                        break;
                    }
                }

                DrawFootnotes(page, master, context);
                foreach (FoRegion region in master.Regions)
                {
                    if (_static.TryGetValue(region.Name, out LayoutElement? content))
                    {
                        DrawStatic(content, page, master, region, context);
                    }
                }

                _state.Relaxed = false;
                if (done)
                {
                    return index + 1;
                }
            }

            throw new FoException($"{_sequence.Path}: more than {MaxPages} pages; something keeps saying a part fits without finishing.");
        }

        // What of the flow fits an empty column: kept as asked, or, when nothing can start that way, with keeps, widows
        // and orphans giving way.
        private SpacePlan Measure(Size space) => Measure(_flow, space);

        private SpacePlan Measure(LayoutElement content, Size space)
        {
            _state.Relaxed = false;
            SpacePlan plan = content.Measure(space);
            if (plan.Kind == SpacePlanKind.Wrap)
            {
                _state.Relaxed = true;
                plan = content.Measure(space);
            }

            return plan;
        }

        // Pages of a flow whose children span the columns in places (7.21.6), as Antenna House makes them: each page's
        // body is filled from the top by the parts in turn. A spanning part takes the body's width. A column part fills
        // the columns in turn; before a spanning part, the columns that end on this page are balanced, the first as
        // tall as any, and the spanning part goes under the tallest. At the end of the flow they aren't balanced.
        private int RunParts(int firstFolio, int knownCount, int total, Func<FoPageMaster, PdfPage>? addPage)
        {
            List<FoContent.FoPart> parts = _parts!;
            var drawn = new List<Size>[parts.Count]; // each part's draws on earlier pages, to replay it to where it was
            for (int p = 0; p < parts.Count; p++)
            {
                parts[p].Part.Reset();
                drawn[p] = [];
            }

            int current = 0;
            for (int index = 0; index < MaxPages; index++)
            {
                int folio = firstFolio + index;
                _state.Folio = folio;
                _state.Sheet++;
                _state.Sequence = _sequence;
                FoPageMaster master = _selector.Select(index, folio, last: index == knownCount - 1);
                var context = new LayoutContext(folio, total);
                FoRegion body = master.Body;
                _state.BeginFootnotes(body.Width);
                FoArea[] columns = Columns(master, body);
                for (int p = current; p < parts.Count; p++)
                {
                    parts[p].Part.BeginPage(context);
                }

                while (current < parts.Count && Measure(parts[current].Part, new Size(body.Width, body.Height)).Kind == SpacePlanKind.Empty)
                {
                    current++; // nothing left of it, such as an empty block holding an id
                }

                if (current == parts.Count && index > 0)
                {
                    return index;
                }

                PdfPage? page = addPage?.Invoke(master);
                _state.Page = new FoArea(0, master.Height, master.Width, master.Height);
                double used = 0, top = master.Height - body.Y;
                bool pageEnds = false;
                while (current < parts.Count && !pageEnds)
                {
                    var (spans, part, breakBefore, breakAfter) = parts[current];
                    if (breakBefore && used > 0)
                    {
                        break; // the part starts the next page
                    }

                    double room = body.Height - used;
                    if (spans)
                    {
                        var space = new Size(body.Width, room);
                        SpacePlan plan = Measure(part, space);
                        if (plan.Kind == SpacePlanKind.Wrap)
                        {
                            pageEnds = used > 0 ? true : throw new FoException($"{_sequence.Path}: content doesn't fit an empty page's body ({space.Width:0.#} by {space.Height:0.#} points).");
                            continue;
                        }

                        _state.References.Push(new FoArea(body.X, top - used, body.Width, room));
                        _state.PageBreak = false;
                        part.Draw(LayoutCanvas.For(page, body.X, top - used, context), space);
                        _state.References.Pop();
                        drawn[current].Add(space);
                        used += plan.Height;
                        _state.Relaxed = false;
                        pageEnds = plan.Kind != SpacePlanKind.FullRender || _state.PageBreak || breakAfter;
                        if (plan.Kind is SpacePlanKind.FullRender or SpacePlanKind.Empty)
                        {
                            current++;
                        }

                        continue;
                    }

                    // Columns: balanced when a spanning part follows on this page and the rest fits it (not when a page break comes
                    // between them: Antenna House leaves those columns as they are).
                    double height = room;
                    bool balance = current + 1 < parts.Count && !breakAfter && !parts[current + 1].PageBreakBefore
                        && Simulate(current, drawn[current], columns.Length, columns[0].Width, room) is not null;
                    if (balance)
                    {
                        height = Balance(current, drawn[current], columns.Length, columns[0].Width, room);
                    }

                    Replay(current, drawn[current]);
                    double tallest = 0;
                    bool done = false;
                    for (int c = 0; c < columns.Length; c++)
                    {
                        var space = new Size(columns[c].Width, height);
                        SpacePlan plan = Measure(part, space);
                        if (plan.Kind == SpacePlanKind.Wrap)
                        {
                            if (used == 0 && c == 0)
                            {
                                throw new FoException($"{_sequence.Path}: content doesn't fit an empty column ({space.Width:0.#} by {space.Height:0.#} points).");
                            }

                            break;
                        }

                        if (plan.Kind == SpacePlanKind.Empty)
                        {
                            done = true;
                            break;
                        }

                        _state.References.Push(new FoArea(columns[c].Left, top - used, columns[c].Width, height));
                        _state.PageBreak = false;
                        part.Draw(LayoutCanvas.For(page, columns[c].Left, top - used, context), space);
                        _state.References.Pop();
                        drawn[current].Add(space);
                        _state.Relaxed = false;
                        tallest = Math.Max(tallest, plan.Height);
                        done = plan.Kind == SpacePlanKind.FullRender;
                        if (done || _state.PageBreak)
                        {
                            break;
                        }
                    }

                    if (done)
                    {
                        used += tallest;
                        current++;
                        pageEnds = breakAfter;
                    }
                    else
                    {
                        pageEnds = true;
                    }
                }

                DrawFootnotes(page, master, context);
                foreach (FoRegion region in master.Regions)
                {
                    if (_static.TryGetValue(region.Name, out LayoutElement? content))
                    {
                        DrawStatic(content, page, master, region, context);
                    }
                }

                _state.Relaxed = false;
                if (current == parts.Count)
                {
                    return index + 1;
                }
            }

            throw new FoException($"{_sequence.Path}: more than {MaxPages} pages; something keeps saying a part fits without finishing.");
        }

        // The part back where its draws on earlier pages left it, drawing them again with nowhere to draw.
        private void Replay(int part, List<Size> drawn)
        {
            // Drawn again only to get back where it was: markers drawn the first time aren't recorded twice.
            bool simulating = _state.Simulating;
            _state.Simulating = true;
            LayoutElement content = _parts![part].Part;
            content.Reset();
            content.BeginPage(new LayoutContext(_state.Folio, 0));
            foreach (Size space in drawn)
            {
                Measure(content, space);
                content.Draw(LayoutCanvas.For(null, 0, 0, new LayoutContext(_state.Folio, 0)), space);
                _state.Relaxed = false;
            }

            _state.Simulating = simulating;
        }

        // Whether what is left of a column part fits the columns at this height; the tallest column it takes, if so.
        private double? Simulate(int part, List<Size> drawn, int count, double width, double height)
        {
            _state.Simulating = true; // only trying: markers aren't recorded
            try
            {
                return Try(part, drawn, count, width, height);
            }
            finally
            {
                _state.Simulating = false;
            }
        }

        private double? Try(int part, List<Size> drawn, int count, double width, double height)
        {
            Replay(part, drawn);
            LayoutElement content = _parts![part].Part;
            double tallest = 0;
            for (int c = 0; c < count; c++)
            {
                var space = new Size(width, height);
                SpacePlan plan = Measure(content, space);
                if (plan.Kind == SpacePlanKind.Empty)
                {
                    return tallest;
                }

                if (plan.Kind == SpacePlanKind.Wrap)
                {
                    return null;
                }

                _state.PageBreak = false;
                content.Draw(LayoutCanvas.For(null, 0, 0, new LayoutContext(_state.Folio, 0)), space);
                _state.Relaxed = false;
                tallest = Math.Max(tallest, plan.Height);
                if (plan.Kind == SpacePlanKind.FullRender)
                {
                    return tallest;
                }

                if (_state.PageBreak)
                {
                    _state.PageBreak = false;
                    return null;
                }
            }

            return null;
        }

        // The least column height at which the rest of the part fits the columns, to a hundredth of a point.
        private double Balance(int part, List<Size> drawn, int count, double width, double room)
        {
            double low = 0, high = room;
            while (high - low > 0.01)
            {
                double middle = (low + high) / 2;
                if (Simulate(part, drawn, count, width, middle) is not null)
                {
                    high = middle;
                }
                else
                {
                    low = middle;
                }
            }

            return high;
        }

        // The body's columns, left to right, as areas of the page; each the same width, column-gap between them.
        private static FoArea[] Columns(FoPageMaster master, FoRegion body)
        {
            int count = Math.Max(1, body.Columns);
            double width = (body.Width - ((count - 1) * body.ColumnGap)) / count;
            if (count > 1 && width <= 0)
            {
                throw new FoException($"{master.Name}: {count} columns {body.ColumnGap:0.#} points apart don't fit a body {body.Width:0.#} points wide.");
            }

            return [.. Enumerable.Range(0, count).Select(c => new FoArea(body.X + (c * (width + body.ColumnGap)), master.Height - body.Y, width, body.Height))];
        }

        // Static content is laid out anew on every page, in its region, all of it: what goes past the region's extent is
        // drawn there too (a region's overflow is auto, visible as Antenna House shows it), or clipped to the region
        // when its overflow is hidden.
        private void DrawStatic(LayoutElement content, PdfPage? page, FoPageMaster master, FoRegion region, LayoutContext context)
        {
            content.Reset();
            content.BeginPage(context);
            var space = new Size(region.Width, FoContainer.Unbounded);
            (_state.Relaxed, _state.Repeating) = (true, true);
            SpacePlan plan = content.Measure(space);
            if (plan.Draws)
            {
                FoArea area = Area(master, region);
                if (page is not null && region.Clip)
                {
                    page.Content.SaveStateAndClip(area.Left, area.Top - area.Height, area.Width, area.Height);
                }

                _state.References.Push(area);
                content.Draw(Canvas(page, master, region, context), space);
                _state.References.Pop();
                if (page is not null && region.Clip)
                {
                    page.Content.RestoreState();
                }
            }

            (_state.Relaxed, _state.Repeating) = (false, false);
        }

        // The page's footnotes at the body's foot (6.10.3), in the order of their citations, under the separator's static
        // content: the room the body gave up for them, set in its width.
        private void DrawFootnotes(PdfPage? page, FoPageMaster master, LayoutContext context)
        {
            if (_state.PageFootnotes.Count == 0)
            {
                return;
            }

            FoRegion body = master.Body;
            double top = master.Height - body.Y - body.Height + _state.FootnoteRoom;
            var space = new Size(body.Width, FoContainer.Unbounded);
            _state.References.Push(new FoArea(body.X, top, body.Width, _state.FootnoteRoom));
            if (_state.Separator is { } separator)
            {
                separator.Reset();
                separator.BeginPage(context);
                double height = separator.Measure(space).Height;
                separator.Draw(LayoutCanvas.For(page, body.X, top, context), space);
                top -= height;
            }

            foreach (FoElement footnote in _state.PageFootnotes)
            {
                LayoutElement note = FoContent.Cell(footnote.ElementsNamed("footnote-body").First(), _state);
                note.BeginPage(context);
                SpacePlan plan = note.Measure(space);
                note.Draw(LayoutCanvas.For(page, body.X, top, context), space);
                top -= plan.Height;
            }

            _state.References.Pop();
        }

        private static FoArea Area(FoPageMaster master, FoRegion region) => new(region.X, master.Height - region.Y, region.Width, region.Height);

        private static LayoutCanvas Canvas(PdfPage? page, FoPageMaster master, FoRegion region, LayoutContext context) =>
            LayoutCanvas.For(page, region.X, master.Height - region.Y, context);
    }
}
