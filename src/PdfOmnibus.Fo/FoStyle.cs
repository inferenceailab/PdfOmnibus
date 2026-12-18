using System.Collections.Concurrent;
using System.Text;

namespace PdfOmnibus.Fo;

/// <summary>
/// What an element's name and specified properties come to under its parent's style. Everything computed from properties
/// depends on these alone, so elements with the same ones under the same style share an instance (<see cref="FoStyles"/>),
/// and what is computed for one holds for all. A long table has few styles however many cells it has.
/// </summary>
internal sealed class FoStyle(FoStyle? parent, string name, Dictionary<string, string> specified, FoOptions options)
{
    // From how many elements on a style keeps what was looked up and computed: for fewer it would take more memory than
    // it saves time, as in a document whose elements each have an id.
    private const int Shared = 16;
    private ConcurrentDictionary<string, string>? _values;

    public FoStyle? Parent { get; } = parent;

    public string Name { get; } = name;

    /// <summary>The properties specified, resolved (<see cref="FoProperties.Resolve"/>). Not to be changed: styles share them.</summary>
    public Dictionary<string, string> Specified { get; } = specified;

    public FoOptions Options { get; } = options;

    /// <summary>How many elements have the style.</summary>
    public int Elements { get; set; } = 1;

    /// <summary>The computed font size, line height and weight; NaN and 0 until an element computes them.</summary>
    public double FontSize { get; set; } = double.NaN;

    public double LineHeight { get; set; } = double.NaN;

    public int FontWeight { get; set; }

    /// <summary>The values of properties looked up before, where enough elements share the style; else null. Documents may be formatted in parallel.</summary>
    public ConcurrentDictionary<string, string>? Values =>
        Elements < Shared ? null : _values ?? Interlocked.CompareExchange(ref _values, new(1, 31, StringComparer.Ordinal), null) ?? _values;

    private FoBox? _box;
    private FoSides? _sides;
    private FoCellStyle? _cell;

    /// <summary>The box of an element with this style.</summary>
    public FoBox Box(FoElement element) => Kept(ref _box, element, FoBox.Compute);

    /// <summary>The borders of an element with this style.</summary>
    public FoSides Sides(FoElement element) => Kept(ref _sides, element, FoSides.Compute);

    /// <summary>What a table cell with this style asks for.</summary>
    public FoCellStyle Cell(FoElement element) => Kept(ref _cell, element, FoCellStyle.Compute);

    private T Kept<T>(ref T? kept, FoElement element, Func<FoElement, T> compute)
        where T : class =>
        Elements < Shared ? compute(element) : kept ??= compute(element);
}

/// <summary>The styles of a document while its tree is built: one for the elements that have the same name and properties under the same style.</summary>
internal sealed class FoStyles(FoOptions options)
{
    private readonly Dictionary<string, Dictionary<string, string>> _resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<(FoStyle? Parent, string Name, Dictionary<string, string> Specified), FoStyle> _styles = [];
    private readonly StringBuilder _key = new();

    /// <summary>The style of an element under a parent's.</summary>
    /// <param name="parent">The parent's style; null for the root.</param>
    /// <param name="name">The element's local name.</param>
    /// <param name="specified">Its attributes as it has them.</param>
    /// <param name="warn">Gets what isn't supported, for each element that has it.</param>
    public FoStyle Of(FoStyle? parent, string name, IReadOnlyDictionary<string, string> specified, Action<string> warn)
    {
        Dictionary<string, string> resolved = Resolve(specified, warn);
        if (_styles.TryGetValue((parent, name, resolved), out FoStyle? style))
        {
            style.Elements++;
            return style;
        }

        return _styles[(parent, name, resolved)] = new FoStyle(parent, name, resolved, options);
    }

    // The properties resolved, one set for the elements that specify the same.
    private Dictionary<string, string> Resolve(IReadOnlyDictionary<string, string> specified, Action<string> warn)
    {
        _key.Clear();
        foreach (var (name, value) in specified)
        {
            _key.Append(name).Append('\0').Append(value).Append('\0'); // a character XML can't have
        }

        string key = _key.ToString();
        if (_resolved.TryGetValue(key, out Dictionary<string, string>? known))
        {
            return known;
        }

        bool warned = false;
        Dictionary<string, string> resolved = FoProperties.Resolve(specified, message =>
        {
            warned = true;
            warn(message);
        });

        // What is warned about is said for each element, with its path: those sets are resolved each time.
        if (!warned)
        {
            _resolved[key] = resolved;
        }

        return resolved;
    }
}
