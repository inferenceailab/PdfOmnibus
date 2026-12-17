using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>
/// CSS counters as the document is walked in order (CSS Lists 3, 4): counter-reset makes a counter for the element,
/// its following siblings and what is inside them; counter-increment and counter-set change the innermost one. A list
/// item increments list-item by itself; HTML's ol start and reversed, and li value, set it (HTML, 15.3.8).
/// </summary>
internal sealed class Counters
{
    private readonly Dictionary<string, List<int>> _stacks = new(StringComparer.Ordinal);
    private readonly Stack<List<string>> _frames = new();

    public Counters() => _frames.Push([]);

    /// <summary>Applies an element's counter properties, before its content and its ::before (12.4).</summary>
    public void Apply(HtmlElement element, ComputedStyle style, bool listItem)
    {
        bool resetsListItem = false;
        if (style["counter-reset"] is ListValue resets)
        {
            foreach ((string name, int value) in Pairs(resets))
            {
                Reset(name, value);
                resetsListItem |= name == "list-item";
            }
        }

        if (element.Is("ol"))
        {
            // The list-item counter the user-agent stylesheet resets starts where start says (counting down when reversed).
            int count = element.Children.OfType<HtmlElement>().Count(e => e.Is("li"));
            bool reversed = element.GetAttribute("reversed") is not null;
            int start = int.TryParse(element.GetAttribute("start"), out int s) ? s : reversed ? count : 1;
            int before = reversed ? start + 1 : start - 1;
            if (resetsListItem)
            {
                Change("list-item", _ => before);
            }
            else
            {
                Reset("list-item", before);
            }
        }

        bool incrementsListItem = false;
        if (style["counter-increment"] is ListValue increments)
        {
            foreach ((string name, int value) in Pairs(increments))
            {
                Change(name, current => current + value);
                incrementsListItem |= name == "list-item";
            }
        }

        if (listItem && !incrementsListItem)
        {
            bool reversed = element.Parent is HtmlElement parent && parent.Is("ol") && parent.GetAttribute("reversed") is not null;
            Change("list-item", current => current + (reversed ? -1 : 1));
        }

        if (element.Is("li") && int.TryParse(element.GetAttribute("value"), out int fixedValue))
        {
            Change("list-item", _ => fixedValue);
        }

        if (style["counter-set"] is ListValue sets)
        {
            foreach ((string name, int value) in Pairs(sets))
            {
                Change(name, _ => value);
            }
        }
    }

    /// <summary>Starts an element's children: counters they reset end with them.</summary>
    public void Enter() => _frames.Push([]);

    /// <summary>Ends an element's children.</summary>
    public void Leave()
    {
        foreach (string name in _frames.Pop())
        {
            List<int> stack = _stacks[name];
            stack.RemoveAt(stack.Count - 1);
        }
    }

    /// <summary>The innermost counter's value; 0 for one that doesn't exist.</summary>
    public int Value(string name) => _stacks.TryGetValue(name, out List<int>? stack) && stack.Count > 0 ? stack[^1] : 0;

    /// <summary>Every counter of that name, outermost first, as counters() writes them.</summary>
    public IReadOnlyList<int> Values(string name) => _stacks.TryGetValue(name, out List<int>? stack) && stack.Count > 0 ? stack : [0];

    private void Reset(string name, int value)
    {
        if (!_stacks.TryGetValue(name, out List<int>? stack))
        {
            _stacks[name] = stack = [];
        }

        stack.Add(value);
        _frames.Peek().Add(name);
    }

    // A counter the element changes without one being in scope is made on it first (12.4.1).
    private void Change(string name, Func<int, int> change)
    {
        if (!_stacks.TryGetValue(name, out List<int>? stack) || stack.Count == 0)
        {
            Reset(name, 0);
            stack = _stacks[name];
        }

        stack[^1] = change(stack[^1]);
    }

    private static IEnumerable<(string Name, int Value)> Pairs(ListValue list) =>
        list.Items.OfType<ListValue>().Select(pair => (((StringValue)pair.Items[0]).Text, (int)((NumberValue)pair.Items[1]).Number));
}
