namespace PdfOmnibus.Html.Css;

/// <summary>A selector's specificity (Selectors 4, 17): ids, then classes, attributes and pseudo-classes, then types.</summary>
internal readonly record struct Specificity(int A, int B, int C) : IComparable<Specificity>
{
    public static Specificity operator +(Specificity x, Specificity y) => new(x.A + y.A, x.B + y.B, x.C + y.C);

    public int CompareTo(Specificity other) => A != other.A ? A.CompareTo(other.A) : B != other.B ? B.CompareTo(other.B) : C.CompareTo(other.C);

    public static Specificity Max(IEnumerable<Specificity> values) => values.DefaultIfEmpty().Max();
}

/// <summary>
/// A complex selector (Selectors 4): compound selectors joined by combinators, and the pseudo-element it ends with.
/// Matching goes from the right, the element's own compound first.
/// </summary>
internal sealed class CssSelector
{
    internal CssSelector(List<CssCompound> compounds, List<char> combinators, string? pseudoElement)
    {
        Compounds = compounds;
        Combinators = combinators;
        PseudoElement = pseudoElement;
        Specificity = compounds.Aggregate(new Specificity(0, 0, pseudoElement is null ? 0 : 1), (s, c) => s + c.Specificity);
    }

    /// <summary>The compounds, left to right.</summary>
    public List<CssCompound> Compounds { get; }

    /// <summary>Between compound i and i + 1: ' ' (descendant), '>' (child), '+' (next sibling), '~' (a later sibling).</summary>
    public List<char> Combinators { get; }

    /// <summary>before, after, marker, first-line or first-letter; null for the element itself.</summary>
    public string? PseudoElement { get; }

    public Specificity Specificity { get; }

    public bool Matches(HtmlElement element) => Matches(element, Compounds.Count - 1);

    private bool Matches(HtmlElement element, int index)
    {
        if (!Compounds[index].Matches(element))
        {
            return false;
        }

        if (index == 0)
        {
            return true;
        }

        switch (Combinators[index - 1])
        {
            case '>':
                return element.Parent is HtmlElement parent && Matches(parent, index - 1);
            case '+':
                return Previous(element) is { } previous && Matches(previous, index - 1);
            case '~':
                for (HtmlElement? sibling = Previous(element); sibling is not null; sibling = Previous(sibling))
                {
                    if (Matches(sibling, index - 1))
                    {
                        return true;
                    }
                }

                return false;
            default:
                for (HtmlNode? ancestor = element.Parent; ancestor is HtmlElement a; ancestor = a.Parent)
                {
                    if (Matches(a, index - 1))
                    {
                        return true;
                    }
                }

                return false;
        }
    }

    internal static HtmlElement? Previous(HtmlElement element)
    {
        if (element.Parent is not { } parent)
        {
            return null;
        }

        HtmlElement? previous = null;
        foreach (HtmlNode child in parent.Children)
        {
            if (child == element)
            {
                return previous;
            }

            if (child is HtmlElement e)
            {
                previous = e;
            }
        }

        return null;
    }
}

/// <summary>A compound selector: an optional type and conditions every one of which the element must meet.</summary>
internal sealed class CssCompound(string? type, List<CssCondition> conditions)
{
    /// <summary>The element type, as written; null for any.</summary>
    public string? Type { get; } = type;

    public List<CssCondition> Conditions { get; } = conditions;

    public Specificity Specificity => Conditions.Aggregate(new Specificity(0, 0, Type is null ? 0 : 1), (s, c) => s + c.Specificity);

    public bool Matches(HtmlElement element)
    {
        // Type selectors match HTML elements whatever their case, others as written (HTML, 4.16.2).
        if (Type is not null && !(element.Namespace == HtmlNamespace.Html
            ? string.Equals(element.Name, Type, StringComparison.OrdinalIgnoreCase)
            : element.Name == Type))
        {
            return false;
        }

        return Conditions.TrueForAll(c => c.Matches(element));
    }
}

/// <summary>A simple selector other than a type: an id, class, attribute or pseudo-class.</summary>
internal abstract class CssCondition
{
    public virtual Specificity Specificity => new(0, 1, 0);

    public abstract bool Matches(HtmlElement element);
}

internal sealed class IdCondition(string id) : CssCondition
{
    public override Specificity Specificity => new(1, 0, 0);

    public override bool Matches(HtmlElement element) => element.Id == id;
}

internal sealed class ClassCondition(string name) : CssCondition
{
    public override bool Matches(HtmlElement element) => element.Classes.Contains(name);
}

/// <summary>[name], [name=value] and the other operators (Selectors 4, 6), with the i and s flags.</summary>
internal sealed class AttributeCondition(string name, string? op, string value, bool? ignoreCase) : CssCondition
{
    // Attributes whose values HTML matches whatever their case, unless the selector says s (HTML, 4.16.2).
    private static readonly HashSet<string> CaseInsensitive =
    [
        "accept", "accept-charset", "align", "alink", "axis", "bgcolor", "charset", "checked", "clear", "codetype", "color",
        "compact", "declare", "defer", "dir", "direction", "disabled", "enctype", "face", "frame", "hreflang", "http-equiv",
        "lang", "language", "link", "media", "method", "multiple", "nohref", "noresize", "noshade", "nowrap", "readonly",
        "rel", "rev", "rules", "scope", "scrolling", "selected", "shape", "target", "text", "type", "valign", "valuetype",
        "vlink",
    ];

    public override bool Matches(HtmlElement element)
    {
        string? actual = element.Namespace == HtmlNamespace.Html
            ? element.Attributes.FirstOrDefault(a => a.Prefix is null && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))?.Value
            : element.GetAttribute(name);
        if (actual is null)
        {
            return false;
        }

        if (op is null)
        {
            return true;
        }

        bool insensitive = ignoreCase ?? (element.Namespace == HtmlNamespace.Html && CaseInsensitive.Contains(name.ToLowerInvariant()));
        StringComparison comparison = insensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return op switch
        {
            "=" => string.Equals(actual, value, comparison),
            "~=" => value.Length > 0 && !value.Any(IsSpace) && actual.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries).Any(word => string.Equals(word, value, comparison)),
            "|=" => string.Equals(actual, value, comparison) || actual.StartsWith(value + "-", comparison),
            "^=" => value.Length > 0 && actual.StartsWith(value, comparison),
            "$=" => value.Length > 0 && actual.EndsWith(value, comparison),
            "*=" => value.Length > 0 && actual.Contains(value, comparison),
            _ => false,
        };
    }

    private static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';
}

/// <summary>A pseudo-class without arguments: structural ones, and those of states print never has.</summary>
internal sealed class PseudoClassCondition(string name) : CssCondition
{
    public static readonly HashSet<string> Known =
    [
        "root", "first-child", "last-child", "only-child", "first-of-type", "last-of-type", "only-of-type", "empty",
        "link", "any-link", "checked", "disabled", "enabled", "required", "optional", "read-only", "read-write",
        "defined", "scope",
        "visited", "hover", "active", "focus", "focus-within", "focus-visible", "target", "target-within", "indeterminate",
        "placeholder-shown", "default", "valid", "invalid", "in-range", "out-of-range", "autofill", "fullscreen", "modal",
        "playing", "paused", "local-link", "user-invalid", "user-valid", "popover-open", "open", "closed",
    ];

    public override bool Matches(HtmlElement element) => name switch
    {
        "root" or "scope" => element.Parent is HtmlDocument,
        "first-child" => Siblings(element).First() == element,
        "last-child" => Siblings(element).Last() == element,
        "only-child" => Siblings(element).Count() == 1,
        "first-of-type" => Siblings(element).First(e => SameType(e, element)) == element,
        "last-of-type" => Siblings(element).Last(e => SameType(e, element)) == element,
        "only-of-type" => Siblings(element).Count(e => SameType(e, element)) == 1,
        "empty" => element.Children.All(child => child is HtmlComment || (child is HtmlText text && text.Data.Length == 0)),
        "link" or "any-link" => element.Namespace == HtmlNamespace.Html && element.Name is "a" or "area" && element.GetAttribute("href") is not null,
        "checked" => (element.Is("input") && element.GetAttribute("checked") is not null) || (element.Is("option") && element.GetAttribute("selected") is not null),
        "disabled" => IsFormControl(element) && element.GetAttribute("disabled") is not null,
        "enabled" => IsFormControl(element) && element.GetAttribute("disabled") is null,
        "required" => IsFormControl(element) && element.GetAttribute("required") is not null,
        "optional" => IsFormControl(element) && element.GetAttribute("required") is null,
        "read-only" => !IsEditable(element),
        "read-write" => IsEditable(element),
        "defined" => true,
        _ => false, // states a printed page doesn't have: hovered, focused, visited, ...
    };

    private static bool IsFormControl(HtmlElement e) => e.Namespace == HtmlNamespace.Html && e.Name is "input" or "button" or "select" or "textarea" or "option" or "optgroup" or "fieldset";

    private static bool IsEditable(HtmlElement e) =>
        (e.Namespace == HtmlNamespace.Html && e.Name is "input" or "textarea" && e.GetAttribute("readonly") is null && e.GetAttribute("disabled") is null)
        || e.GetAttribute("contenteditable") is "" or "true";

    internal static IEnumerable<HtmlElement> Siblings(HtmlElement element) =>
        element.Parent is { } parent ? parent.Children.OfType<HtmlElement>() : [element];

    internal static bool SameType(HtmlElement a, HtmlElement b) => a.Name == b.Name && a.Namespace == b.Namespace;
}

/// <summary>:nth-child(An+B [of S]), :nth-last-child, :nth-of-type, :nth-last-of-type (Selectors 4, 14.4).</summary>
internal sealed class NthCondition(int a, int b, bool last, bool ofType, List<CssSelector>? of) : CssCondition
{
    public override Specificity Specificity => new Specificity(0, 1, 0) + (of is null ? default : Specificity.Max(of.Select(s => s.Specificity)));

    public override bool Matches(HtmlElement element)
    {
        if (of is not null && !of.Exists(s => s.Matches(element)))
        {
            return false;
        }

        List<HtmlElement> siblings = [.. PseudoClassCondition.Siblings(element)
            .Where(e => (!ofType || PseudoClassCondition.SameType(e, element)) && (of is null || of.Exists(s => s.Matches(e))))];
        int index = siblings.IndexOf(element);
        int position = last ? siblings.Count - index : index + 1;
        return Fits(a, b, position);
    }

    // Whether position is a·n + b for some n ≥ 0.
    internal static bool Fits(int a, int b, int position) => a == 0 ? position == b : (position - b) % a == 0 && (position - b) / a >= 0;
}

/// <summary>:not(), :is() and :where() with their selector lists; :has() with its relative ones.</summary>
internal sealed class LogicalCondition(string name, List<CssSelector> selectors, List<char>? relations = null) : CssCondition
{
    public override Specificity Specificity => name == "where" ? default : Specificity.Max(selectors.Select(s => s.Specificity));

    public override bool Matches(HtmlElement element) => name switch
    {
        "not" => !selectors.Exists(s => s.Matches(element)),
        "has" => Enumerable.Range(0, selectors.Count).Any(i => Has(element, selectors[i], relations![i])),
        _ => selectors.Exists(s => s.Matches(element)),
    };

    // :has(): the relative selector, anchored at this element (its leading combinator relating them), matches an
    // element after it: one of its descendants, or for + and ~ one of its later siblings or what is inside them.
    private static bool Has(HtmlElement element, CssSelector relative, char relation)
    {
        var anchored = new CssSelector([new CssCompound(null, [new SameElementCondition(element)]), .. relative.Compounds], [relation, .. relative.Combinators], null);
        IEnumerable<HtmlElement> candidates = relation is '+' or '~'
            ? PseudoClassCondition.Siblings(element).SkipWhile(e => e != element).Skip(1).SelectMany(e => e.Descendants().Prepend(e))
            : element.Descendants();
        return candidates.Any(anchored.Matches);
    }
}

/// <summary>One element: where a :has() argument starts.</summary>
internal sealed class SameElementCondition(HtmlElement element) : CssCondition
{
    public override Specificity Specificity => default;

    public override bool Matches(HtmlElement candidate) => candidate == element;
}

/// <summary>:lang() (Selectors 4, 7.2): the element's language, from the nearest lang attribute, or a subtag of it.</summary>
internal sealed class LangCondition(List<string> ranges) : CssCondition
{
    public override bool Matches(HtmlElement element)
    {
        string? language = null;
        for (HtmlNode? node = element; node is HtmlElement e; node = e.Parent)
        {
            language = e.GetAttribute("lang") ?? e.Attributes.FirstOrDefault(a => a.Prefix == "xml" && a.Name == "lang")?.Value;
            if (language is not null)
            {
                break;
            }
        }

        return language is not null && ranges.Exists(range => range == "*"
            || string.Equals(language, range, StringComparison.OrdinalIgnoreCase)
            || language.StartsWith(range + "-", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>A selector that can match nothing: a pseudo-class this parser doesn't know makes its rule invalid instead.</summary>
internal sealed class NeverCondition : CssCondition
{
    public override bool Matches(HtmlElement element) => false;
}
