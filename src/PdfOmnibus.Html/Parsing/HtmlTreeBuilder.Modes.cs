namespace PdfOmnibus.Html.Parsing;

/// <summary>The insertion modes (WHATWG HTML, 13.2.6.4.1 to 13.2.6.4.23).</summary>
internal sealed partial class HtmlTreeBuilder
{
    // 13.2.6.4.1
    private void Initial(HtmlToken token)
    {
        if (Whitespace(token))
        {
            return;
        }

        if (token.Type == TokenType.Comment)
        {
            InsertComment(token, _document);
            return;
        }

        if (token.Type == TokenType.Doctype)
        {
            _document.Append(new HtmlDocumentType(token.Name ?? "", token.PublicId, token.SystemId));
            _document.QuirksMode = QuirksOf(token);
            _mode = InsertionMode.BeforeHtml;
            return;
        }

        Error("missing-doctype");
        _document.QuirksMode = HtmlQuirksMode.Quirks;
        Reprocess(InsertionMode.BeforeHtml, token);
    }

    // 13.2.6.4.2
    private void BeforeHtml(HtmlToken token)
    {
        if (token.Type == TokenType.Doctype || Whitespace(token))
        {
            return;
        }

        if (token.Type == TokenType.Comment)
        {
            InsertComment(token, _document);
            return;
        }

        if (Start(token, "html"))
        {
            HtmlElement html = Create(token, HtmlNamespace.Html);
            _document.Append(html);
            _open.Add(html);
            _mode = InsertionMode.BeforeHead;
            return;
        }

        if (token.Type == TokenType.EndTag && !End(token, "head", "body", "html", "br"))
        {
            Error("unexpected-end-tag");
            return;
        }

        var element = new HtmlElement("html", HtmlNamespace.Html, []);
        _document.Append(element);
        _open.Add(element);
        Reprocess(InsertionMode.BeforeHead, token);
    }

    // 13.2.6.4.3
    private void BeforeHead(HtmlToken token)
    {
        if (Whitespace(token) || token.Type == TokenType.Doctype)
        {
            return;
        }

        if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
            return;
        }

        if (Start(token, "html"))
        {
            InBody(token);
            return;
        }

        if (Start(token, "head"))
        {
            _head = Insert(token);
            _mode = InsertionMode.InHead;
            return;
        }

        if (token.Type == TokenType.EndTag && !End(token, "head", "body", "html", "br"))
        {
            Error("unexpected-end-tag");
            return;
        }

        _head = Insert("head");
        Reprocess(InsertionMode.InHead, token);
    }

    // 13.2.6.4.4
    private void InHead(HtmlToken token)
    {
        if (Whitespace(token))
        {
            InsertCharacters(token.Data);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
        }
        else if (token.Type == TokenType.Doctype)
        {
            Error("unexpected-doctype");
        }
        else if (Start(token, "html"))
        {
            InBody(token);
        }
        else if (Start(token, "base", "basefont", "bgsound", "link", "meta"))
        {
            Insert(token);
            Pop();
        }
        else if (Start(token, "title"))
        {
            GenericText(token, TokenizerState.Rcdata);
        }
        else if (Start(token, "noframes", "style"))
        {
            GenericText(token, TokenizerState.Rawtext);
        }
        else if (Start(token, "noscript"))
        {
            Insert(token);
            _mode = InsertionMode.InHeadNoscript; // scripting is off
        }
        else if (Start(token, "script"))
        {
            GenericText(token, TokenizerState.ScriptData);
        }
        else if (End(token, "head"))
        {
            Pop();
            _mode = InsertionMode.AfterHead;
        }
        else if (Start(token, "template"))
        {
            Insert(token);
            _formatting.Add(null);
            _framesetOk = false;
            _mode = InsertionMode.InTemplate;
            _templateModes.Add(InsertionMode.InTemplate);
        }
        else if (End(token, "template"))
        {
            if (!Open("template"))
            {
                Error("unexpected-end-tag");
                return;
            }

            GenerateImpliedEndTags(thoroughly: true);
            PopUntil("template");
            ClearFormattingToMarker();
            _templateModes.RemoveAt(_templateModes.Count - 1);
            ResetInsertionMode();
        }
        else if (Start(token, "head") || (token.Type == TokenType.EndTag && !End(token, "body", "html", "br")))
        {
            Error("unexpected-token");
        }
        else
        {
            Pop();
            Reprocess(InsertionMode.AfterHead, token);
        }
    }

    private void GenericText(HtmlToken token, TokenizerState state)
    {
        Insert(token);
        _tokenizer.State = state;
        _original = _mode;
        _mode = InsertionMode.Text;
    }

    // 13.2.6.4.5
    private void InHeadNoscript(HtmlToken token)
    {
        if (token.Type == TokenType.Doctype)
        {
            return;
        }

        if (Start(token, "html"))
        {
            InBody(token);
        }
        else if (End(token, "noscript"))
        {
            Pop();
            _mode = InsertionMode.InHead;
        }
        else if (Whitespace(token) || token.Type == TokenType.Comment || Start(token, "basefont", "bgsound", "link", "meta", "noframes", "style"))
        {
            InHead(token);
        }
        else if (Start(token, "head", "noscript") || (token.Type == TokenType.EndTag && !End(token, "br")))
        {
            Error("unexpected-token");
        }
        else
        {
            Error("unexpected-token-in-noscript");
            Pop();
            Reprocess(InsertionMode.InHead, token);
        }
    }

    // 13.2.6.4.6
    private void AfterHead(HtmlToken token)
    {
        if (Whitespace(token))
        {
            InsertCharacters(token.Data);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
        }
        else if (token.Type == TokenType.Doctype)
        {
            Error("unexpected-doctype");
        }
        else if (Start(token, "html"))
        {
            InBody(token);
        }
        else if (Start(token, "body"))
        {
            Insert(token);
            _framesetOk = false;
            _mode = InsertionMode.InBody;
        }
        else if (Start(token, "frameset"))
        {
            Insert(token);
            _mode = InsertionMode.InFrameset;
        }
        else if (Start(token, "base", "basefont", "bgsound", "link", "meta", "noframes", "script", "style", "template", "title"))
        {
            Error("unexpected-start-tag");
            _open.Add(_head!);
            InHead(token);
            _open.Remove(_head!);
        }
        else if (End(token, "template"))
        {
            InHead(token);
        }
        else if (Start(token, "head") || (token.Type == TokenType.EndTag && !End(token, "body", "html", "br")))
        {
            Error("unexpected-token");
        }
        else
        {
            Insert("body");
            Reprocess(InsertionMode.InBody, token);
        }
    }

    // 13.2.6.4.7
    private void InBody(HtmlToken token)
    {
        switch (token.Type)
        {
            case TokenType.Characters:
                if (Null(token))
                {
                    Error("unexpected-null-character");
                    return;
                }

                Reconstruct();
                InsertCharacters(token.Data);
                if (!Whitespace(token))
                {
                    _framesetOk = false;
                }

                return;
            case TokenType.Comment:
                InsertComment(token);
                return;
            case TokenType.Doctype:
                Error("unexpected-doctype");
                return;
            case TokenType.EndOfFile:
                if (_templateModes.Count > 0)
                {
                    InTemplate(token);
                }
                else
                {
                    _stopped = true;
                }

                return;
            case TokenType.StartTag:
                InBodyStart(token);
                return;
            case TokenType.EndTag:
                InBodyEnd(token);
                return;
        }
    }

    private void InBodyStart(HtmlToken token)
    {
        switch (token.Name)
        {
            case "html":
                Error("unexpected-start-tag");
                if (!Open("template"))
                {
                    _open[0].AddMissing(token.Attributes);
                }

                break;
            case "base" or "basefont" or "bgsound" or "link" or "meta" or "noframes" or "script" or "style" or "template" or "title":
                InHead(token);
                break;
            case "body":
                Error("unexpected-start-tag");
                if (_open.Count > 1 && _open[1].Is("body") && !Open("template"))
                {
                    _framesetOk = false;
                    _open[1].AddMissing(token.Attributes);
                }

                break;
            case "frameset":
                Error("unexpected-start-tag");
                if (_open.Count > 1 && _open[1].Is("body") && _framesetOk)
                {
                    _open[1].Parent?.Remove(_open[1]);
                    while (_open.Count > 1)
                    {
                        Pop();
                    }

                    Insert(token);
                    _mode = InsertionMode.InFrameset;
                }

                break;
            case "address" or "article" or "aside" or "blockquote" or "center" or "details" or "dialog" or "dir" or "div" or "dl"
                or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "main" or "menu" or "nav" or "ol"
                or "p" or "search" or "section" or "summary" or "ul":
                CloseParagraphInButtonScope();
                Insert(token);
                break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                CloseParagraphInButtonScope();
                if (CurrentIs("h1", "h2", "h3", "h4", "h5", "h6"))
                {
                    Error("unexpected-start-tag");
                    Pop();
                }

                Insert(token);
                break;
            case "pre" or "listing":
                CloseParagraphInButtonScope();
                Insert(token);
                _skipNewline = true;
                _framesetOk = false;
                break;
            case "form":
                if (_form is not null && !Open("template"))
                {
                    Error("unexpected-start-tag");
                    break;
                }

                CloseParagraphInButtonScope();
                HtmlElement form = Insert(token);
                if (!Open("template"))
                {
                    _form = form;
                }

                break;
            case "li" or "dd" or "dt":
                ListItem(token);
                break;
            case "plaintext":
                CloseParagraphInButtonScope();
                Insert(token);
                _tokenizer.State = TokenizerState.Plaintext;
                break;
            case "button":
                if (InScope("button"))
                {
                    Error("unexpected-start-tag");
                    GenerateImpliedEndTags();
                    PopUntil("button");
                }

                Reconstruct();
                Insert(token);
                _framesetOk = false;
                break;
            case "a":
                for (int i = _formatting.Count - 1; i >= 0 && _formatting[i] is { } entry; i--)
                {
                    if (entry.Is("a"))
                    {
                        Error("unexpected-start-tag");
                        AdoptionAgency(new HtmlToken(TokenType.EndTag) { Name = "a" });
                        _formatting.Remove(entry);
                        _open.Remove(entry);
                        break;
                    }
                }

                Reconstruct();
                PushFormatting(Insert(token));
                break;
            case "b" or "big" or "code" or "em" or "font" or "i" or "s" or "small" or "strike" or "strong" or "tt" or "u":
                Reconstruct();
                PushFormatting(Insert(token));
                break;
            case "nobr":
                Reconstruct();
                if (InScope("nobr"))
                {
                    Error("unexpected-start-tag");
                    var end = new HtmlToken(TokenType.EndTag) { Name = "nobr" };
                    if (!AdoptionAgency(end))
                    {
                        AnyOtherEndTag(end);
                    }

                    Reconstruct();
                }

                PushFormatting(Insert(token));
                break;
            case "applet" or "marquee" or "object":
                Reconstruct();
                Insert(token);
                _formatting.Add(null);
                _framesetOk = false;
                break;
            case "table":
                if (_document.QuirksMode != HtmlQuirksMode.Quirks)
                {
                    CloseParagraphInButtonScope();
                }

                Insert(token);
                _framesetOk = false;
                _mode = InsertionMode.InTable;
                break;
            case "area" or "br" or "embed" or "img" or "keygen" or "wbr":
                Reconstruct();
                Insert(token);
                Pop();
                _framesetOk = false;
                break;
            case "input":
                if (InScope("select"))
                {
                    Error("unexpected-start-tag");
                    PopUntil("select");
                }

                Reconstruct();
                Insert(token);
                Pop();
                if (!string.Equals(token.GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase))
                {
                    _framesetOk = false;
                }

                break;
            case "param" or "source" or "track":
                Insert(token);
                Pop();
                break;
            case "hr":
                CloseParagraphInButtonScope();
                if (InScope("select"))
                {
                    GenerateImpliedEndTags();
                }

                Insert(token);
                Pop();
                _framesetOk = false;
                break;
            case "image":
                Error("unexpected-start-tag");
                token.Name = "img";
                Dispatch(token);
                break;
            case "textarea":
                Insert(token);
                _skipNewline = true;
                _tokenizer.State = TokenizerState.Rcdata;
                _original = _mode;
                _framesetOk = false;
                _mode = InsertionMode.Text;
                break;
            case "xmp":
                CloseParagraphInButtonScope();
                Reconstruct();
                _framesetOk = false;
                GenericText(token, TokenizerState.Rawtext);
                break;
            case "iframe":
                _framesetOk = false;
                GenericText(token, TokenizerState.Rawtext);
                break;
            case "noembed":
                GenericText(token, TokenizerState.Rawtext);
                break;
            case "select":
                // Since the standard's "customizable select" (2025), a select's content is parsed as the body is.
                if (InScope("select"))
                {
                    Error("unexpected-start-tag");
                    PopUntil("select");
                    break;
                }

                Reconstruct();
                Insert(token);
                _framesetOk = false;
                break;
            case "option" or "optgroup":
                if (InScope("select"))
                {
                    GenerateImpliedEndTags(token.Name == "option" ? "optgroup" : null);
                }
                else if (CurrentIs("option"))
                {
                    Pop();
                }

                Reconstruct();
                Insert(token);
                break;
            case "rb" or "rtc":
                if (InScope("ruby"))
                {
                    GenerateImpliedEndTags();
                }

                Insert(token);
                break;
            case "rp" or "rt":
                if (InScope("ruby"))
                {
                    GenerateImpliedEndTags("rtc");
                }

                Insert(token);
                break;
            case "math" or "svg":
                Reconstruct();
                HtmlNamespace ns = token.Name == "math" ? HtmlNamespace.MathML : HtmlNamespace.Svg;
                AdjustAttributes(token, ns);
                Insert(token, ns);
                if (token.SelfClosing)
                {
                    Pop();
                }

                break;
            case "caption" or "col" or "colgroup" or "frame" or "head" or "tbody" or "td" or "tfoot" or "th" or "thead" or "tr":
                Error("unexpected-start-tag");
                break;
            default:
                Reconstruct();
                Insert(token);
                break;
        }
    }

    // <li>, <dd>, <dt>: an open one of the same kind closes first (13.2.6.4.7).
    private void ListItem(HtmlToken token)
    {
        _framesetOk = false;
        string[] same = token.Name == "li" ? ["li"] : ["dd", "dt"];
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            HtmlElement node = _open[i];
            if (node.Namespace == HtmlNamespace.Html && same.Contains(node.Name))
            {
                GenerateImpliedEndTags(node.Name);
                if (!CurrentIs(node.Name))
                {
                    Error("unexpected-start-tag");
                }

                PopUntil(node.Name);
                break;
            }

            if (IsSpecial(node) && !(node.Namespace == HtmlNamespace.Html && node.Name is "address" or "div" or "p"))
            {
                break;
            }
        }

        CloseParagraphInButtonScope();
        Insert(token);
    }

    private void InBodyEnd(HtmlToken token)
    {
        switch (token.Name)
        {
            case "template":
                InHead(token);
                break;
            case "body":
                if (!InScope("body"))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                _mode = InsertionMode.AfterBody;
                break;
            case "html":
                if (!InScope("body"))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                Reprocess(InsertionMode.AfterBody, token);
                break;
            case "address" or "article" or "aside" or "blockquote" or "button" or "center" or "details" or "dialog" or "dir"
                or "div" or "dl" or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "listing"
                or "main" or "menu" or "nav" or "ol" or "pre" or "search" or "section" or "select" or "summary" or "ul":
                if (!InScope(token.Name))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                GenerateImpliedEndTags();
                PopUntil(token.Name);
                break;
            case "form":
                if (!Open("template"))
                {
                    HtmlElement? node = _form;
                    _form = null;
                    if (node is null || !InScope(e => e == node))
                    {
                        Error("unexpected-end-tag");
                        break;
                    }

                    GenerateImpliedEndTags();
                    _open.Remove(node);
                }
                else
                {
                    if (!InScope("form"))
                    {
                        Error("unexpected-end-tag");
                        break;
                    }

                    GenerateImpliedEndTags();
                    PopUntil("form");
                }

                break;
            case "p":
                if (!InScope("p", Scope.Button))
                {
                    Error("unexpected-end-tag");
                    Insert("p");
                }

                CloseParagraph();
                break;
            case "li":
                if (!InScope("li", Scope.ListItem))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                GenerateImpliedEndTags("li");
                PopUntil("li");
                break;
            case "dd" or "dt":
                if (!InScope(token.Name))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                GenerateImpliedEndTags(token.Name);
                PopUntil(token.Name);
                break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                if (!InScope(e => e.Namespace == HtmlNamespace.Html && e.Name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6"))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                GenerateImpliedEndTags();
                PopUntil("h1", "h2", "h3", "h4", "h5", "h6");
                break;
            case "a" or "b" or "big" or "code" or "em" or "font" or "i" or "nobr" or "s" or "small" or "strike" or "strong" or "tt" or "u":
                if (!AdoptionAgency(token))
                {
                    AnyOtherEndTag(token);
                }

                break;
            case "applet" or "marquee" or "object":
                if (!InScope(token.Name))
                {
                    Error("unexpected-end-tag");
                    break;
                }

                GenerateImpliedEndTags();
                PopUntil(token.Name);
                ClearFormattingToMarker();
                break;
            case "br":
                Error("unexpected-end-tag");
                InBodyStart(new HtmlToken(TokenType.StartTag) { Name = "br" });
                break;
            default:
                AnyOtherEndTag(token);
                break;
        }
    }

    private void AnyOtherEndTag(HtmlToken token)
    {
        for (int i = _open.Count - 1; i >= 0; i--)
        {
            HtmlElement node = _open[i];
            if (node.Is(token.Name!))
            {
                GenerateImpliedEndTags(token.Name);
                PopUntil(node);
                return;
            }

            if (IsSpecial(node))
            {
                Error("unexpected-end-tag");
                return;
            }
        }
    }

    // 13.2.6.4.8
    private void Text(HtmlToken token)
    {
        if (token.Type == TokenType.Characters)
        {
            InsertCharacters(token.Data);
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            Error("eof-in-element-that-can-contain-only-text");
            Pop();
            Reprocess(_original, token);
        }
        else if (token.Type == TokenType.EndTag)
        {
            Pop();
            _mode = _original;
        }
    }

    // 13.2.6.4.9
    private void InTable(HtmlToken token)
    {
        if (token.Type == TokenType.Characters && CurrentIs("table", "tbody", "template", "tfoot", "thead", "tr"))
        {
            _tableText.Clear();
            _tableTextOther = false;
            _original = _mode;
            Reprocess(InsertionMode.InTableText, token);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
        }
        else if (token.Type == TokenType.Doctype)
        {
            Error("unexpected-doctype");
        }
        else if (Start(token, "caption"))
        {
            ClearToTableContext();
            _formatting.Add(null);
            Insert(token);
            _mode = InsertionMode.InCaption;
        }
        else if (Start(token, "colgroup"))
        {
            ClearToTableContext();
            Insert(token);
            _mode = InsertionMode.InColumnGroup;
        }
        else if (Start(token, "col"))
        {
            ClearToTableContext();
            Insert("colgroup");
            Reprocess(InsertionMode.InColumnGroup, token);
        }
        else if (Start(token, "tbody", "tfoot", "thead"))
        {
            ClearToTableContext();
            Insert(token);
            _mode = InsertionMode.InTableBody;
        }
        else if (Start(token, "td", "th", "tr"))
        {
            ClearToTableContext();
            Insert("tbody");
            Reprocess(InsertionMode.InTableBody, token);
        }
        else if (Start(token, "table"))
        {
            Error("unexpected-start-tag");
            if (InScope("table", Scope.Table))
            {
                PopUntil("table");
                ResetInsertionMode();
                Dispatch(token);
            }
        }
        else if (End(token, "table"))
        {
            if (!InScope("table", Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            PopUntil("table");
            ResetInsertionMode();
        }
        else if (End(token, "body", "caption", "col", "colgroup", "html", "tbody", "td", "tfoot", "th", "thead", "tr"))
        {
            Error("unexpected-end-tag");
        }
        else if (Start(token, "style", "script", "template") || End(token, "template"))
        {
            InHead(token);
        }
        else if (Start(token, "input") && string.Equals(token.GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase))
        {
            Error("unexpected-start-tag");
            Insert(token);
            Pop();
        }
        else if (Start(token, "form"))
        {
            Error("unexpected-start-tag");
            if (!Open("template") && _form is null)
            {
                _form = Insert(token);
                Pop();
            }
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            InBody(token);
        }
        else
        {
            Error("unexpected-token-in-table");
            _fosterParenting = true;
            InBody(token);
            _fosterParenting = false;
        }
    }

    private void ClearToTableContext()
    {
        while (!CurrentIs("table", "template", "html"))
        {
            Pop();
        }
    }

    private bool _tableTextOther;

    // 13.2.6.4.10: text in a table goes where it belongs only if it is white space; any other text is fostered out.
    private void InTableText(HtmlToken token)
    {
        if (Null(token))
        {
            Error("unexpected-null-character");
            return;
        }

        if (token.Type == TokenType.Characters)
        {
            _tableText.Append(token.Data);
            _tableTextOther |= !Whitespace(token);
            return;
        }

        if (_tableText.Length > 0)
        {
            if (_tableTextOther)
            {
                Error("unexpected-character-in-table");
                _fosterParenting = true;
                Reconstruct();
                InsertCharacters(_tableText.ToString());
                _framesetOk = false;
                _fosterParenting = false;
            }
            else
            {
                InsertCharacters(_tableText.ToString());
            }
        }

        _tableText.Clear();
        Reprocess(_original, token);
    }

    // 13.2.6.4.11
    private void InCaption(HtmlToken token)
    {
        if (End(token, "caption"))
        {
            if (!InScope("caption", Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            GenerateImpliedEndTags();
            PopUntil("caption");
            ClearFormattingToMarker();
            _mode = InsertionMode.InTable;
        }
        else if (Start(token, "caption", "col", "colgroup", "tbody", "td", "tfoot", "th", "thead", "tr") || End(token, "table"))
        {
            if (!InScope("caption", Scope.Table))
            {
                Error("unexpected-token");
                return;
            }

            GenerateImpliedEndTags();
            PopUntil("caption");
            ClearFormattingToMarker();
            Reprocess(InsertionMode.InTable, token);
        }
        else if (End(token, "body", "col", "colgroup", "html", "tbody", "td", "tfoot", "th", "thead", "tr"))
        {
            Error("unexpected-end-tag");
        }
        else
        {
            InBody(token);
        }
    }

    // 13.2.6.4.12
    private void InColumnGroup(HtmlToken token)
    {
        if (Whitespace(token))
        {
            InsertCharacters(token.Data);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
        }
        else if (token.Type == TokenType.Doctype)
        {
            Error("unexpected-doctype");
        }
        else if (Start(token, "html"))
        {
            InBody(token);
        }
        else if (Start(token, "col"))
        {
            Insert(token);
            Pop();
        }
        else if (End(token, "colgroup"))
        {
            if (!CurrentIs("colgroup"))
            {
                Error("unexpected-end-tag");
                return;
            }

            Pop();
            _mode = InsertionMode.InTable;
        }
        else if (End(token, "col"))
        {
            Error("unexpected-end-tag");
        }
        else if (Start(token, "template") || End(token, "template"))
        {
            InHead(token);
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            InBody(token);
        }
        else
        {
            if (!CurrentIs("colgroup"))
            {
                Error("unexpected-token");
                return;
            }

            Pop();
            Reprocess(InsertionMode.InTable, token);
        }
    }

    // 13.2.6.4.13
    private void InTableBody(HtmlToken token)
    {
        if (Start(token, "tr"))
        {
            ClearToTableBodyContext();
            Insert(token);
            _mode = InsertionMode.InRow;
        }
        else if (Start(token, "th", "td"))
        {
            Error("unexpected-start-tag");
            ClearToTableBodyContext();
            Insert("tr");
            Reprocess(InsertionMode.InRow, token);
        }
        else if (End(token, "tbody", "tfoot", "thead"))
        {
            if (!InScope(token.Name!, Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            ClearToTableBodyContext();
            Pop();
            _mode = InsertionMode.InTable;
        }
        else if (Start(token, "caption", "col", "colgroup", "tbody", "tfoot", "thead") || End(token, "table"))
        {
            if (!InScope(e => e.Namespace == HtmlNamespace.Html && e.Name is "tbody" or "thead" or "tfoot", Scope.Table))
            {
                Error("unexpected-token");
                return;
            }

            ClearToTableBodyContext();
            Pop();
            Reprocess(InsertionMode.InTable, token);
        }
        else if (End(token, "body", "caption", "col", "colgroup", "html", "td", "th", "tr"))
        {
            Error("unexpected-end-tag");
        }
        else
        {
            InTable(token);
        }
    }

    private void ClearToTableBodyContext()
    {
        while (!CurrentIs("tbody", "tfoot", "thead", "template", "html"))
        {
            Pop();
        }
    }

    // 13.2.6.4.14
    private void InRow(HtmlToken token)
    {
        if (Start(token, "th", "td"))
        {
            ClearToRowContext();
            Insert(token);
            _mode = InsertionMode.InCell;
            _formatting.Add(null);
        }
        else if (End(token, "tr"))
        {
            if (!InScope("tr", Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            ClearToRowContext();
            Pop();
            _mode = InsertionMode.InTableBody;
        }
        else if (Start(token, "caption", "col", "colgroup", "tbody", "tfoot", "thead", "tr") || End(token, "table"))
        {
            if (!InScope("tr", Scope.Table))
            {
                Error("unexpected-token");
                return;
            }

            ClearToRowContext();
            Pop();
            Reprocess(InsertionMode.InTableBody, token);
        }
        else if (End(token, "tbody", "tfoot", "thead"))
        {
            if (!InScope(token.Name!, Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            if (!InScope("tr", Scope.Table))
            {
                return;
            }

            ClearToRowContext();
            Pop();
            Reprocess(InsertionMode.InTableBody, token);
        }
        else if (End(token, "body", "caption", "col", "colgroup", "html", "td", "th"))
        {
            Error("unexpected-end-tag");
        }
        else
        {
            InTable(token);
        }
    }

    private void ClearToRowContext()
    {
        while (!CurrentIs("tr", "template", "html"))
        {
            Pop();
        }
    }

    // 13.2.6.4.15
    private void InCell(HtmlToken token)
    {
        if (End(token, "td", "th"))
        {
            if (!InScope(token.Name!, Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            GenerateImpliedEndTags();
            PopUntil(token.Name!);
            ClearFormattingToMarker();
            _mode = InsertionMode.InRow;
        }
        else if (Start(token, "caption", "col", "colgroup", "tbody", "td", "tfoot", "th", "thead", "tr"))
        {
            if (!InScope("td", Scope.Table) && !InScope("th", Scope.Table))
            {
                Error("unexpected-start-tag");
                return;
            }

            CloseCell();
            Dispatch(token);
        }
        else if (End(token, "body", "caption", "col", "colgroup", "html"))
        {
            Error("unexpected-end-tag");
        }
        else if (End(token, "table", "tbody", "tfoot", "thead", "tr"))
        {
            if (!InScope(token.Name!, Scope.Table))
            {
                Error("unexpected-end-tag");
                return;
            }

            CloseCell();
            Dispatch(token);
        }
        else
        {
            InBody(token);
        }
    }

    private void CloseCell()
    {
        GenerateImpliedEndTags();
        PopUntil("td", "th");
        ClearFormattingToMarker();
        _mode = InsertionMode.InRow;
    }

    // 13.2.6.4.18
    private void InTemplate(HtmlToken token)
    {
        if (token.Type is TokenType.Characters or TokenType.Comment or TokenType.Doctype)
        {
            InBody(token);
        }
        else if (Start(token, "base", "basefont", "bgsound", "link", "meta", "noframes", "script", "style", "template", "title") || End(token, "template"))
        {
            InHead(token);
        }
        else if (token.Type == TokenType.StartTag)
        {
            InsertionMode next = token.Name switch
            {
                "caption" or "colgroup" or "tbody" or "tfoot" or "thead" => InsertionMode.InTable,
                "col" => InsertionMode.InColumnGroup,
                "tr" => InsertionMode.InTableBody,
                "td" or "th" => InsertionMode.InRow,
                _ => InsertionMode.InBody,
            };
            _templateModes[^1] = next;
            Reprocess(next, token);
        }
        else if (token.Type == TokenType.EndTag)
        {
            Error("unexpected-end-tag");
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            if (!Open("template"))
            {
                _stopped = true;
                return;
            }

            Error("eof-in-template");
            PopUntil("template");
            ClearFormattingToMarker();
            _templateModes.RemoveAt(_templateModes.Count - 1);
            ResetInsertionMode();
            Dispatch(token);
        }
    }

    // 13.2.6.4.19
    private void AfterBody(HtmlToken token)
    {
        if (Whitespace(token) || Start(token, "html"))
        {
            InBody(token);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token, _open[0]);
        }
        else if (token.Type == TokenType.Doctype)
        {
            Error("unexpected-doctype");
        }
        else if (End(token, "html"))
        {
            _mode = InsertionMode.AfterAfterBody;
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            _stopped = true;
        }
        else
        {
            Error("unexpected-token-after-body");
            Reprocess(InsertionMode.InBody, token);
        }
    }

    // 13.2.6.4.20
    private void InFrameset(HtmlToken token)
    {
        if (Whitespace(token))
        {
            InsertCharacters(token.Data);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
        }
        else if (Start(token, "html"))
        {
            InBody(token);
        }
        else if (Start(token, "frameset"))
        {
            Insert(token);
        }
        else if (End(token, "frameset"))
        {
            if (_open.Count == 1)
            {
                Error("unexpected-end-tag");
                return;
            }

            Pop();
            if (!CurrentIs("frameset"))
            {
                _mode = InsertionMode.AfterFrameset;
            }
        }
        else if (Start(token, "frame"))
        {
            Insert(token);
            Pop();
        }
        else if (Start(token, "noframes"))
        {
            InHead(token);
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            _stopped = true;
        }
        else
        {
            Error("unexpected-token-in-frameset");
        }
    }

    // 13.2.6.4.21
    private void AfterFrameset(HtmlToken token)
    {
        if (Whitespace(token))
        {
            InsertCharacters(token.Data);
        }
        else if (token.Type == TokenType.Comment)
        {
            InsertComment(token);
        }
        else if (Start(token, "html"))
        {
            InBody(token);
        }
        else if (End(token, "html"))
        {
            _mode = InsertionMode.AfterAfterFrameset;
        }
        else if (Start(token, "noframes"))
        {
            InHead(token);
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            _stopped = true;
        }
        else
        {
            Error("unexpected-token-after-frameset");
        }
    }

    // 13.2.6.4.22
    private void AfterAfterBody(HtmlToken token)
    {
        if (token.Type == TokenType.Comment)
        {
            InsertComment(token, _document);
        }
        else if (token.Type == TokenType.Doctype || Whitespace(token) || Start(token, "html"))
        {
            InBody(token);
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            _stopped = true;
        }
        else
        {
            Error("unexpected-token-after-body");
            Reprocess(InsertionMode.InBody, token);
        }
    }

    // 13.2.6.4.23
    private void AfterAfterFrameset(HtmlToken token)
    {
        if (token.Type == TokenType.Comment)
        {
            InsertComment(token, _document);
        }
        else if (token.Type == TokenType.Doctype || Whitespace(token) || Start(token, "html"))
        {
            InBody(token);
        }
        else if (token.Type == TokenType.EndOfFile)
        {
            _stopped = true;
        }
        else if (Start(token, "noframes"))
        {
            InHead(token);
        }
    }
}
