namespace PdfOmnibus.Html.Parsing;

/// <summary>Foreign content (WHATWG HTML, 13.2.6.5): SVG and MathML inside HTML; and quirks mode (13.2.6.4.1).</summary>
internal sealed partial class HtmlTreeBuilder
{
    // HTML elements that end foreign content (13.2.6.5).
    private static readonly HashSet<string> BreakOut =
    [
        "b", "big", "blockquote", "body", "br", "center", "code", "dd", "div", "dl", "dt", "em", "embed", "h1", "h2", "h3", "h4",
        "h5", "h6", "head", "hr", "i", "img", "li", "listing", "menu", "meta", "nobr", "ol", "p", "pre", "ruby", "s", "small",
        "span", "strong", "strike", "sub", "sup", "table", "tt", "u", "ul", "var",
    ];

    // SVG element names written in camel case (13.2.6.5, "adjust SVG tag names").
    private static readonly Dictionary<string, string> SvgNames = Map(
        "altGlyph", "altGlyphDef", "altGlyphItem", "animateColor", "animateMotion", "animateTransform", "clipPath", "feBlend",
        "feColorMatrix", "feComponentTransfer", "feComposite", "feConvolveMatrix", "feDiffuseLighting", "feDisplacementMap",
        "feDistantLight", "feDropShadow", "feFlood", "feFuncA", "feFuncB", "feFuncG", "feFuncR", "feGaussianBlur", "feImage",
        "feMerge", "feMergeNode", "feMorphology", "feOffset", "fePointLight", "feSpecularLighting", "feSpotLight", "feTile",
        "feTurbulence", "foreignObject", "glyphRef", "linearGradient", "radialGradient", "textPath");

    // SVG attribute names written in camel case ("adjust SVG attributes").
    private static readonly Dictionary<string, string> SvgAttributes = Map(
        "attributeName", "attributeType", "baseFrequency", "baseProfile", "calcMode", "clipPathUnits", "diffuseConstant",
        "edgeMode", "filterUnits", "glyphRef", "gradientTransform", "gradientUnits", "kernelMatrix", "kernelUnitLength",
        "keyPoints", "keySplines", "keyTimes", "lengthAdjust", "limitingConeAngle", "markerHeight", "markerUnits", "markerWidth",
        "maskContentUnits", "maskUnits", "numOctaves", "pathLength", "patternContentUnits", "patternTransform", "patternUnits",
        "pointsAtX", "pointsAtY", "pointsAtZ", "preserveAlpha", "preserveAspectRatio", "primitiveUnits", "refX", "refY",
        "repeatCount", "repeatDur", "requiredExtensions", "requiredFeatures", "specularConstant", "specularExponent",
        "spreadMethod", "startOffset", "stdDeviation", "stitchTiles", "surfaceScale", "systemLanguage", "tableValues", "targetX",
        "targetY", "textLength", "viewBox", "viewTarget", "xChannelSelector", "yChannelSelector", "zoomAndPan");

    // Attributes in the xlink, xml and xmlns namespaces ("adjust foreign attributes").
    private static readonly Dictionary<string, (string Prefix, string Name)> ForeignAttributes = new()
    {
        ["xlink:actuate"] = ("xlink", "actuate"),
        ["xlink:arcrole"] = ("xlink", "arcrole"),
        ["xlink:href"] = ("xlink", "href"),
        ["xlink:role"] = ("xlink", "role"),
        ["xlink:show"] = ("xlink", "show"),
        ["xlink:title"] = ("xlink", "title"),
        ["xlink:type"] = ("xlink", "type"),
        ["xml:lang"] = ("xml", "lang"),
        ["xml:space"] = ("xml", "space"),
        ["xmlns"] = ("xmlns", ""),
        ["xmlns:xlink"] = ("xmlns", "xlink"),
    };

    private static Dictionary<string, string> Map(params string[] names) => names.ToDictionary(name => name.ToLowerInvariant(), name => name);

    private static void AdjustAttributes(HtmlToken token, HtmlNamespace ns)
    {
        for (int i = 0; i < token.Attributes.Count; i++)
        {
            HtmlAttribute attribute = token.Attributes[i];
            if (ns == HtmlNamespace.MathML && attribute.Name == "definitionurl")
            {
                token.Attributes[i] = attribute with { Name = "definitionURL" };
            }
            else if (ns == HtmlNamespace.Svg && SvgAttributes.TryGetValue(attribute.Name, out string? svg))
            {
                token.Attributes[i] = attribute with { Name = svg };
            }

            if (ForeignAttributes.TryGetValue(token.Attributes[i].Name, out var foreign))
            {
                token.Attributes[i] = foreign.Name.Length == 0
                    ? token.Attributes[i] with { Name = "xmlns", Prefix = null }
                    : token.Attributes[i] with { Name = foreign.Name, Prefix = foreign.Prefix };
            }
        }
    }

    // The rules for parsing tokens in foreign content (13.2.6.5).
    private void Foreign(HtmlToken token)
    {
        switch (token.Type)
        {
            case TokenType.Characters when Null(token):
                Error("unexpected-null-character");
                InsertCharacters("�");
                return;
            case TokenType.Characters:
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
        }

        if ((token.Type == TokenType.StartTag && (BreakOut.Contains(token.Name!)
                || (token.Name == "font" && token.Attributes.Exists(a => a.Name is "color" or "face" or "size"))))
            || End(token, "br", "p"))
        {
            Error("unexpected-html-element-in-foreign-content");
            while (Current is { } current && !(IsMathMLTextIntegrationPoint(current) || IsHtmlIntegrationPoint(current) || current.Namespace == HtmlNamespace.Html))
            {
                Pop();
            }

            Apply(_mode, token);
            return;
        }

        if (token.Type == TokenType.StartTag)
        {
            HtmlNamespace ns = Current!.Namespace;
            if (ns == HtmlNamespace.Svg && SvgNames.TryGetValue(token.Name!, out string? name))
            {
                token.Name = name;
            }

            AdjustAttributes(token, ns);
            Insert(token, ns);
            if (token.SelfClosing)
            {
                Pop();
            }

            return;
        }

        // Any other end tag: up the stack to an element of that name, whatever its case, or to HTML's rules.
        for (int i = _open.Count - 1; i > 0; i--)
        {
            HtmlElement node = _open[i];
            if (i == _open.Count - 1 && !string.Equals(node.Name, token.Name, StringComparison.OrdinalIgnoreCase))
            {
                Error("unexpected-end-tag");
            }

            if (string.Equals(node.Name, token.Name, StringComparison.OrdinalIgnoreCase) && node.Namespace != HtmlNamespace.Html)
            {
                PopUntil(node);
                return;
            }

            if (_open[i - 1].Namespace == HtmlNamespace.Html)
            {
                Apply(_mode, token);
                return;
            }
        }
    }

    // --- Quirks mode (13.2.6.4.1) ---

    private static readonly string[] QuirkyPrefixes =
    [
        "+//silmaril//dtd html pro v0r11 19970101//", "-//as//dtd html 3.0 aswedit + extensions//",
        "-//advasoft ltd//dtd html 3.0 aswedit + extensions//", "-//ietf//dtd html 2.0 level 1//", "-//ietf//dtd html 2.0 level 2//",
        "-//ietf//dtd html 2.0 strict level 1//", "-//ietf//dtd html 2.0 strict level 2//", "-//ietf//dtd html 2.0 strict//",
        "-//ietf//dtd html 2.0//", "-//ietf//dtd html 2.1e//", "-//ietf//dtd html 3.0//", "-//ietf//dtd html 3.2 final//",
        "-//ietf//dtd html 3.2//", "-//ietf//dtd html 3//", "-//ietf//dtd html level 0//", "-//ietf//dtd html level 1//",
        "-//ietf//dtd html level 2//", "-//ietf//dtd html level 3//", "-//ietf//dtd html strict level 0//",
        "-//ietf//dtd html strict level 1//", "-//ietf//dtd html strict level 2//", "-//ietf//dtd html strict level 3//",
        "-//ietf//dtd html strict//", "-//ietf//dtd html//", "-//metrius//dtd metrius presentational//",
        "-//microsoft//dtd internet explorer 2.0 html strict//", "-//microsoft//dtd internet explorer 2.0 html//",
        "-//microsoft//dtd internet explorer 2.0 tables//", "-//microsoft//dtd internet explorer 3.0 html strict//",
        "-//microsoft//dtd internet explorer 3.0 html//", "-//microsoft//dtd internet explorer 3.0 tables//",
        "-//netscape comm. corp.//dtd html//", "-//netscape comm. corp.//dtd strict html//", "-//o'reilly and associates//dtd html 2.0//",
        "-//o'reilly and associates//dtd html extended 1.0//", "-//o'reilly and associates//dtd html extended relaxed 1.0//",
        "-//sq//dtd html 2.0 hotmetal + extensions//", "-//softquad software//dtd hotmetal pro 6.0::19990601::extensions to html 4.0//",
        "-//softquad//dtd hotmetal pro 4.0::19971010::extensions to html 4.0//", "-//spyglass//dtd html 2.0 extended//",
        "-//sun microsystems corp.//dtd hotjava html//", "-//sun microsystems corp.//dtd hotjava strict html//",
        "-//w3c//dtd html 3 1995-03-24//", "-//w3c//dtd html 3.2 draft//", "-//w3c//dtd html 3.2 final//", "-//w3c//dtd html 3.2//",
        "-//w3c//dtd html 3.2s draft//", "-//w3c//dtd html 4.0 frameset//", "-//w3c//dtd html 4.0 transitional//",
        "-//w3c//dtd html experimental 19960712//", "-//w3c//dtd html experimental 970421//", "-//w3c//dtd w3 html//",
        "-//w3o//dtd w3 html 3.0//", "-//webtechs//dtd mozilla html 2.0//", "-//webtechs//dtd mozilla html//",
    ];

    private static HtmlQuirksMode QuirksOf(HtmlToken doctype)
    {
        string? publicId = doctype.PublicId?.ToLowerInvariant();
        string? systemId = doctype.SystemId?.ToLowerInvariant();
        bool Starts(params string[] prefixes) => publicId is not null && prefixes.Any(prefix => publicId.StartsWith(prefix, StringComparison.Ordinal));
        if (doctype.ForceQuirks || doctype.Name != "html"
            || publicId is "-//w3o//dtd w3 html strict 3.0//en//" or "-/w3c/dtd html 4.0 transitional/en" or "html"
            || systemId == "http://www.ibm.com/data/dtd/v11/ibmxhtml1-transitional.dtd"
            || Starts(QuirkyPrefixes)
            || (systemId is null && Starts("-//w3c//dtd html 4.01 frameset//", "-//w3c//dtd html 4.01 transitional//")))
        {
            return HtmlQuirksMode.Quirks;
        }

        return Starts("-//w3c//dtd xhtml 1.0 frameset//", "-//w3c//dtd xhtml 1.0 transitional//")
            || (systemId is not null && Starts("-//w3c//dtd html 4.01 frameset//", "-//w3c//dtd html 4.01 transitional//"))
            ? HtmlQuirksMode.LimitedQuirks
            : HtmlQuirksMode.NoQuirks;
    }
}
