using System.Text;

namespace PdfOmnibus.Html.Parsing;

internal enum InsertionMode
{
    Initial,
    BeforeHtml,
    BeforeHead,
    InHead,
    InHeadNoscript,
    AfterHead,
    InBody,
    Text,
    InTable,
    InTableText,
    InCaption,
    InColumnGroup,
    InTableBody,
    InRow,
    InCell,
    InTemplate,
    AfterBody,
    InFrameset,
    AfterFrameset,
    AfterAfterBody,
    AfterAfterFrameset,
}

/// <summary>
/// Tree construction (WHATWG HTML, 13.2.6): tokens in, the document a browser builds out, each insertion mode as the
/// standard writes it. Scripting is off, as it is for PdfOmnibus: noscript holds markup, scripts are kept as text.
/// Fragment parsing (innerHTML) isn't needed and isn't here.
/// </summary>
internal sealed partial class HtmlTreeBuilder
{
    private readonly HtmlTokenizer _tokenizer;
    private readonly HtmlDocument _document = new();
    private readonly List<HtmlElement> _open = []; // the stack of open elements, the current node last
    private readonly List<HtmlElement?> _formatting = []; // the list of active formatting elements; null is a marker
    private readonly List<InsertionMode> _templateModes = [];
    private readonly StringBuilder _tableText = new();
    private InsertionMode _mode = InsertionMode.Initial;
    private InsertionMode _original;
    private HtmlElement? _head;
    private HtmlElement? _form;
    private bool _framesetOk = true;
    private bool _fosterParenting;
    private bool _skipNewline;
    private bool _stopped;

    private HtmlTreeBuilder(string html)
    {
        _tokenizer = new HtmlTokenizer(html) { InForeignContent = () => Current is { Namespace: not HtmlNamespace.Html } };
    }

    public static HtmlDocument Parse(string html)
    {
        var builder = new HtmlTreeBuilder(html);
        while (!builder._stopped)
        {
            HtmlToken token = builder._tokenizer.Next();
            if (builder._skipNewline)
            {
                // After <pre>, <listing> and <textarea>, a newline right away doesn't count (13.2.6.4.7).
                builder._skipNewline = false;
                if (token.Type == TokenType.Characters && token.Data.StartsWith('\n'))
                {
                    if (token.Data.Length == 1)
                    {
                        continue;
                    }

                    token.Data = token.Data[1..];
                }
            }

            builder.Process(token);
            if (token.Type == TokenType.EndOfFile)
            {
                break;
            }
        }

        builder._document.Errors = builder._tokenizer.Errors;
        return builder._document;
    }

    private HtmlElement? Current => _open.Count > 0 ? _open[^1] : null;

    // Characters go through the modes in runs of one kind: white space, a NULL, or anything else.
    private void Process(HtmlToken token)
    {
        if (token.Type != TokenType.Characters)
        {
            Dispatch(token);
            return;
        }

        string data = token.Data;
        for (int start = 0; start < data.Length && !_stopped;)
        {
            int end = start + 1;
            if (data[start] != '\0')
            {
                bool white = IsWhitespace(data[start]);
                while (end < data.Length && data[end] != '\0' && IsWhitespace(data[end]) == white)
                {
                    end++;
                }
            }

            Dispatch(new HtmlToken(TokenType.Characters) { Data = data[start..end] });
            start = end;
        }
    }

    // The tree construction dispatcher (13.2.6): HTML's rules, or those of foreign content.
    private void Dispatch(HtmlToken token)
    {
        HtmlElement? adjusted = Current;
        if (adjusted is null || adjusted.Namespace == HtmlNamespace.Html
            || (IsMathMLTextIntegrationPoint(adjusted) && ((token.Type == TokenType.StartTag && token.Name is not ("mglyph" or "malignmark")) || token.Type == TokenType.Characters))
            || (adjusted is { Namespace: HtmlNamespace.MathML, Name: "annotation-xml" } && token is { Type: TokenType.StartTag, Name: "svg" })
            || (IsHtmlIntegrationPoint(adjusted) && token.Type is TokenType.StartTag or TokenType.Characters)
            || token.Type == TokenType.EndOfFile)
        {
            Apply(_mode, token);
        }
        else
        {
            Foreign(token);
        }
    }

    private void Reprocess(InsertionMode mode, HtmlToken token)
    {
        _mode = mode;
        Dispatch(token);
    }

    private void Apply(InsertionMode mode, HtmlToken token)
    {
        switch (mode)
        {
            case InsertionMode.Initial: Initial(token); break;
            case InsertionMode.BeforeHtml: BeforeHtml(token); break;
            case InsertionMode.BeforeHead: BeforeHead(token); break;
            case InsertionMode.InHead: InHead(token); break;
            case InsertionMode.InHeadNoscript: InHeadNoscript(token); break;
            case InsertionMode.AfterHead: AfterHead(token); break;
            case InsertionMode.InBody: InBody(token); break;
            case InsertionMode.Text: Text(token); break;
            case InsertionMode.InTable: InTable(token); break;
            case InsertionMode.InTableText: InTableText(token); break;
            case InsertionMode.InCaption: InCaption(token); break;
            case InsertionMode.InColumnGroup: InColumnGroup(token); break;
            case InsertionMode.InTableBody: InTableBody(token); break;
            case InsertionMode.InRow: InRow(token); break;
            case InsertionMode.InCell: InCell(token); break;
            case InsertionMode.InTemplate: InTemplate(token); break;
            case InsertionMode.AfterBody: AfterBody(token); break;
            case InsertionMode.InFrameset: InFrameset(token); break;
            case InsertionMode.AfterFrameset: AfterFrameset(token); break;
            case InsertionMode.AfterAfterBody: AfterAfterBody(token); break;
            case InsertionMode.AfterAfterFrameset: AfterAfterFrameset(token); break;
        }
    }

    // --- Token tests ---

    private static bool IsWhitespace(char c) => c is '\t' or '\n' or '\f' or '\r' or ' ';

    private static bool Whitespace(HtmlToken token) => token.Type == TokenType.Characters && token.Data.Length > 0 && IsWhitespace(token.Data[0]);

    private static bool Null(HtmlToken token) => token.Type == TokenType.Characters && token.Data == "\0";

    private static bool Start(HtmlToken token, params ReadOnlySpan<string> names) => token.Type == TokenType.StartTag && Contains(names, token.Name!);

    private static bool End(HtmlToken token, params ReadOnlySpan<string> names) => token.Type == TokenType.EndTag && Contains(names, token.Name!);

    private static bool Contains(ReadOnlySpan<string> names, string name)
    {
        if (names.Length == 0)
        {
            return true;
        }

        foreach (string n in names)
        {
            if (n == name)
            {
                return true;
            }
        }

        return false;
    }

    private void Error(string name) => _tokenizer.Errors.Add(name);

    // --- Inserting nodes (13.2.6.1) ---

    // The appropriate place for inserting a node: inside the target, or, while foster parenting, before the table.
    private (HtmlNode Parent, HtmlNode? Before) Place(HtmlElement? target = null)
    {
        target ??= Current!;
        (HtmlNode Parent, HtmlNode? Before) place = (target, null);
        if (_fosterParenting && target.Namespace == HtmlNamespace.Html && target.Name is "table" or "tbody" or "tfoot" or "thead" or "tr")
        {
            int template = _open.FindLastIndex(e => e.Is("template"));
            int table = _open.FindLastIndex(e => e.Is("table"));
            if (template >= 0 && (table < 0 || template > table))
            {
                place = (_open[template], null);
            }
            else if (table < 0)
            {
                place = (_open[0], null);
            }
            else if (_open[table].Parent is { } parent)
            {
                place = (parent, _open[table]);
            }
            else
            {
                place = (_open[table - 1], null);
            }
        }

        return place.Parent is HtmlElement { Content: { } content } ? (content, null) : place;
    }

    private static HtmlElement Create(HtmlToken token, HtmlNamespace ns) => new(token.Name!, ns, token.Attributes);

    private HtmlElement Insert(HtmlToken token, HtmlNamespace ns = HtmlNamespace.Html)
    {
        HtmlElement element = Create(token, ns);
        var (parent, before) = Place();
        parent.InsertBefore(element, before);
        _open.Add(element);
        return element;
    }

    private HtmlElement Insert(string name) => Insert(new HtmlToken(TokenType.StartTag) { Name = name });

    private void InsertCharacters(string data)
    {
        var (parent, before) = Place();
        if (parent is HtmlDocument)
        {
            return;
        }

        if (parent.Before(before) is HtmlText text)
        {
            text.Add(data);
        }
        else
        {
            parent.InsertBefore(new HtmlText(data), before);
        }
    }

    private void InsertComment(HtmlToken token, HtmlNode? parent = null)
    {
        if (parent is not null)
        {
            parent.Append(new HtmlComment(token.Data));
            return;
        }

        var (place, before) = Place();
        place.InsertBefore(new HtmlComment(token.Data), before);
    }

    // --- The stack of open elements (13.2.4.3) ---

    // Elements in the special category (13.2.4.2).
    private static readonly HashSet<string> Special =
    [
        "address", "applet", "area", "article", "aside", "base", "basefont", "bgsound", "blockquote", "body", "br", "button",
        "caption", "center", "col", "colgroup", "dd", "details", "dir", "div", "dl", "dt", "embed", "fieldset", "figcaption",
        "figure", "footer", "form", "frame", "frameset", "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hgroup", "hr",
        "html", "iframe", "img", "input", "keygen", "li", "link", "listing", "main", "marquee", "menu", "meta", "nav",
        "noembed", "noframes", "noscript", "object", "ol", "p", "param", "plaintext", "pre", "script", "search", "section",
        "select", "source", "style", "summary", "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead",
        "title", "tr", "track", "ul", "wbr", "xmp",
    ];

    private static bool IsSpecial(HtmlElement e) => e.Namespace switch
    {
        HtmlNamespace.Html => Special.Contains(e.Name),
        HtmlNamespace.MathML => e.Name is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml",
        _ => e.Name is "foreignObject" or "desc" or "title",
    };

    private enum Scope
    {
        Default,
        ListItem,
        Button,
        Table,
    }

    private static bool Boundary(HtmlElement e, Scope scope) => scope switch
    {
        Scope.Table => e.Namespace == HtmlNamespace.Html && e.Name is "html" or "table" or "template",
        _ => (e.Namespace == HtmlNamespace.Html && e.Name is "applet" or "caption" or "html" or "table" or "td" or "th" or "marquee" or "object" or "select" or "template")
            || (e.Namespace == HtmlNamespace.MathML && e.Name is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml")
            || (e.Namespace == HtmlNamespace.Svg && e.Name is "foreignObject" or "desc" or "title")
            || (scope == Scope.ListItem && e.Namespace == HtmlNamespace.Html && e.Name is "ol" or "ul")
            || (scope == Scope.Button && e.Is("button")),
    };

    private bool InScope(string name, Scope scope = Scope.Default) => InScope(e => e.Is(name), scope);

    private bool InScope(Func<HtmlElement, bool> target, Scope scope = Scope.Default)
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            if (target(_open[i]))
            {
                return true;
            }

            if (Boundary(_open[i], scope))
            {
                return false;
            }
        }

        return false;
    }

    private bool Open(string name) => _open.Exists(e => e.Is(name));

    private void Pop() => _open.RemoveAt(_open.Count - 1);

    private void PopUntil(params string[] names)
    {
        while (_open.Count > 0)
        {
            HtmlElement popped = _open[^1];
            Pop();
            if (popped.Namespace == HtmlNamespace.Html && names.Contains(popped.Name))
            {
                return;
            }
        }
    }

    private void PopUntil(HtmlElement element)
    {
        while (_open.Count > 0 && _open[^1] != element)
        {
            Pop();
        }

        if (_open.Count > 0)
        {
            Pop();
        }
    }

    private bool CurrentIs(params ReadOnlySpan<string> names) => Current is { Namespace: HtmlNamespace.Html } current && Contains(names, current.Name);

    // Generating implied end tags (13.2.6.3), thoroughly or not, except for one name.
    private void GenerateImpliedEndTags(string? except = null, bool thoroughly = false)
    {
        while (Current is { Namespace: HtmlNamespace.Html } current && current.Name != except
            && (current.Name is "dd" or "dt" or "li" or "optgroup" or "option" or "p" or "rb" or "rp" or "rt" or "rtc"
                || (thoroughly && current.Name is "caption" or "colgroup" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr")))
        {
            Pop();
        }
    }

    private void CloseParagraph()
    {
        GenerateImpliedEndTags("p");
        if (!CurrentIs("p"))
        {
            Error("unexpected-end-tag");
        }

        PopUntil("p");
    }

    private void CloseParagraphInButtonScope()
    {
        if (InScope("p", Scope.Button))
        {
            CloseParagraph();
        }
    }

    // --- The list of active formatting elements (13.2.4.3) ---

    private void PushFormatting(HtmlElement element)
    {
        // Noah's Ark: no more than three of the same element, attributes and all, since the last marker.
        int same = 0, earliest = -1;
        for (int i = _formatting.Count - 1; i >= 0 && _formatting[i] is { } entry; i--)
        {
            if (entry.Name == element.Name && entry.Namespace == element.Namespace && SameAttributes(entry, element))
            {
                same++;
                earliest = i;
            }
        }

        if (same >= 3)
        {
            _formatting.RemoveAt(earliest);
        }

        _formatting.Add(element);
    }

    private static bool SameAttributes(HtmlElement a, HtmlElement b) =>
        a.Attributes.Count == b.Attributes.Count && a.Attributes.All(attribute => b.Attributes.Contains(attribute));

    private void Reconstruct()
    {
        if (_formatting.Count == 0 || _formatting[^1] is null || _open.Contains(_formatting[^1]!))
        {
            return;
        }

        int index = _formatting.Count - 1;
        while (index > 0 && _formatting[index - 1] is { } entry && !_open.Contains(entry))
        {
            index--;
        }

        for (; index < _formatting.Count; index++)
        {
            HtmlElement entry = _formatting[index]!;
            HtmlElement element = Insert(new HtmlToken(TokenType.StartTag) { Name = entry.Name }.With(entry.Attributes));
            _formatting[index] = element;
        }
    }

    private void ClearFormattingToMarker()
    {
        while (_formatting.Count > 0)
        {
            HtmlElement? entry = _formatting[^1];
            _formatting.RemoveAt(_formatting.Count - 1);
            if (entry is null)
            {
                return;
            }
        }
    }

    // --- The adoption agency algorithm (13.2.6.4.7): misnested formatting, mended as browsers do ---

    private bool AdoptionAgency(HtmlToken token)
    {
        string subject = token.Name!;
        if (Current is { } current && current.Is(subject) && !_formatting.Contains(current))
        {
            Pop();
            return true;
        }

        for (int outer = 0; outer < 8; outer++)
        {
            int formattingIndex = -1;
            for (int i = _formatting.Count - 1; i >= 0 && _formatting[i] is { } entry; i--)
            {
                if (entry.Is(subject))
                {
                    formattingIndex = i;
                    break;
                }
            }

            if (formattingIndex < 0)
            {
                return false; // the caller acts as for any other end tag
            }

            HtmlElement formatting = _formatting[formattingIndex]!;
            int stackIndex = _open.IndexOf(formatting);
            if (stackIndex < 0)
            {
                Error("adoption-agency-1.2");
                _formatting.RemoveAt(formattingIndex);
                return true;
            }

            if (!InScope(e => e == formatting))
            {
                Error("adoption-agency-4.4");
                return true;
            }

            if (formatting != Current)
            {
                Error("adoption-agency-1.3");
            }

            int furthestIndex = -1;
            for (int i = stackIndex + 1; i < _open.Count; i++)
            {
                if (IsSpecial(_open[i]))
                {
                    furthestIndex = i;
                    break;
                }
            }

            if (furthestIndex < 0)
            {
                while (_open.Count > stackIndex)
                {
                    Pop();
                }

                _formatting.Remove(formatting);
                return true;
            }

            HtmlElement furthest = _open[furthestIndex];
            HtmlElement common = _open[stackIndex - 1];
            int bookmark = formattingIndex;
            HtmlElement node = furthest, last = furthest;
            int nodeIndex = furthestIndex;
            for (int inner = 1; ; inner++)
            {
                nodeIndex--;
                node = _open[nodeIndex];
                if (node == formatting)
                {
                    break;
                }

                int entryIndex = _formatting.IndexOf(node);
                if (inner > 3 && entryIndex >= 0)
                {
                    _formatting.RemoveAt(entryIndex);
                    if (entryIndex < bookmark)
                    {
                        bookmark--;
                    }

                    entryIndex = -1;
                }

                if (entryIndex < 0)
                {
                    _open.RemoveAt(nodeIndex);
                    continue;
                }

                var replacement = new HtmlElement(node.Name, HtmlNamespace.Html, node.Attributes);
                _formatting[entryIndex] = replacement;
                _open[nodeIndex] = replacement;
                node = replacement;
                if (last == furthest)
                {
                    bookmark = entryIndex + 1;
                }

                node.Append(last);
                last = node;
            }

            var (parent, before) = Place(common);
            parent.InsertBefore(last, before);
            var element = new HtmlElement(formatting.Name, HtmlNamespace.Html, formatting.Attributes);
            foreach (HtmlNode child in furthest.Children.ToList())
            {
                element.Append(child);
            }

            furthest.Append(element);
            int oldIndex = _formatting.IndexOf(formatting);
            _formatting.RemoveAt(oldIndex);
            if (oldIndex < bookmark)
            {
                bookmark--;
            }

            _formatting.Insert(Math.Min(bookmark, _formatting.Count), element);
            _open.Remove(formatting);
            _open.Insert(_open.IndexOf(furthest) + 1, element);
        }

        return true;
    }

    // --- Resetting the insertion mode (13.2.4.1) ---

    private void ResetInsertionMode()
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            HtmlElement node = _open[i];
            bool last = i == 0;
            if (node.Namespace != HtmlNamespace.Html)
            {
                continue;
            }

            switch (node.Name)
            {
                case "td" or "th" when !last:
                    _mode = InsertionMode.InCell;
                    return;
                case "tr":
                    _mode = InsertionMode.InRow;
                    return;
                case "tbody" or "thead" or "tfoot":
                    _mode = InsertionMode.InTableBody;
                    return;
                case "caption":
                    _mode = InsertionMode.InCaption;
                    return;
                case "colgroup":
                    _mode = InsertionMode.InColumnGroup;
                    return;
                case "table":
                    _mode = InsertionMode.InTable;
                    return;
                case "template":
                    _mode = _templateModes[^1];
                    return;
                case "head" when !last:
                    _mode = InsertionMode.InHead;
                    return;
                case "body":
                    _mode = InsertionMode.InBody;
                    return;
                case "frameset":
                    _mode = InsertionMode.InFrameset;
                    return;
                case "html":
                    _mode = _head is null ? InsertionMode.BeforeHead : InsertionMode.AfterHead;
                    return;
            }

            if (last)
            {
                _mode = InsertionMode.InBody;
                return;
            }
        }

        _mode = InsertionMode.InBody;
    }

    // --- Integration points (13.2.6.5) ---

    private static bool IsMathMLTextIntegrationPoint(HtmlElement e) => e.Namespace == HtmlNamespace.MathML && e.Name is "mi" or "mo" or "mn" or "ms" or "mtext";

    private static bool IsHtmlIntegrationPoint(HtmlElement e) =>
        (e.Namespace == HtmlNamespace.MathML && e.Name == "annotation-xml"
            && e.GetAttribute("encoding") is { } encoding
            && (encoding.Equals("text/html", StringComparison.OrdinalIgnoreCase) || encoding.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase)))
        || (e.Namespace == HtmlNamespace.Svg && e.Name is "foreignObject" or "desc" or "title");
}

internal static class HtmlTokenExtensions
{
    public static HtmlToken With(this HtmlToken token, IEnumerable<HtmlAttribute> attributes)
    {
        token.Attributes.AddRange(attributes);
        return token;
    }
}
