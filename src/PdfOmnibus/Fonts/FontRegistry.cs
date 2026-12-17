using System.Reflection;

namespace PdfOmnibus.Fonts;

/// <summary>
/// A font resolver you fill yourself: each family and style points to a file, an embedded resource
/// or bytes in memory.
/// <code>
/// var fonts = new FontRegistry()
///     .AddFile("Noto Sans", FontStyle.Regular, "fonts/NotoSans-Regular.ttf")
///     .AddFile("Noto Sans", FontStyle.Bold, "fonts/NotoSans-Bold.ttf")
///     .AddResource("Brand", FontStyle.Regular, typeof(App).Assembly, "App.Fonts.Brand.ttf");
/// </code>
/// </summary>
/// <remarks>
/// <para>Family names match without regard to case. Styles must match exactly: asking for Bold when
/// only Regular is registered returns null, so a missing face is noticed instead of silently replaced.
/// Faces may also be added by weight, 100 to 900; <see cref="Resolve(string, int, bool)"/> finds the
/// nearest one as CSS does.</para>
/// <para>Files and resources are read on first use and then kept. Adding the same family and style
/// again replaces the earlier entry.</para>
/// </remarks>
public sealed class FontRegistry : IWeightedFontResolver
{
    private readonly Dictionary<(string Family, FontStyle Style), Lazy<FontSource>> _fonts = [];
    private readonly Dictionary<string, List<(int Weight, bool Italic, Lazy<FontSource> Source)>> _faces = [];

    /// <summary>A face by weight, from a file on disk: 400 is regular, 700 bold.</summary>
    public FontRegistry AddFile(string family, int weight, bool italic, string path, int faceIndex = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Font file not found: {fullPath}", fullPath);
        }

        return AddFace(family, weight, italic, faceIndex, new Lazy<FontSource>(() => new FontSource(File.ReadAllBytes(fullPath), faceIndex, fullPath)));
    }

    /// <summary>A face by weight, already in memory: 400 is regular, 700 bold. The array is not copied.</summary>
    public FontRegistry AddBytes(string family, int weight, bool italic, byte[] data, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        var source = new FontSource(data, faceIndex, $"{family} {weight}{(italic ? " italic" : "")} (bytes)");
        return AddFace(family, weight, italic, faceIndex, new Lazy<FontSource>(() => source));
    }

    /// <inheritdoc/>
    public FontSource? Resolve(string family, int weight, bool italic)
    {
        ArgumentNullException.ThrowIfNull(family);
        if (!_faces.TryGetValue(family.Trim().ToUpperInvariant(), out var faces) || faces.Count == 0)
        {
            return null;
        }

        // The style first: italic faces for italic text if there are any, upright ones otherwise; then the weight.
        var styled = faces.Where(f => f.Italic == italic).ToList();
        if (styled.Count == 0)
        {
            styled = faces;
        }

        return styled.MinBy(f => WeightOrder(weight, f.Weight)).Source.Value;
    }

    // How far down CSS's order of preference a face's weight is for the one asked for (CSS Fonts 4, 5.2, step 4).
    private static int WeightOrder(int wanted, int weight)
    {
        if (weight == wanted)
        {
            return 0;
        }

        if (wanted is >= 400 and <= 500)
        {
            return weight > wanted && weight <= 500 ? weight - wanted
                : weight < wanted ? 1000 + (wanted - weight)
                : 2000 + (weight - wanted);
        }

        return wanted < 400
            ? weight < wanted ? wanted - weight : 1000 + (weight - wanted)
            : weight > wanted ? weight - wanted : 1000 + (wanted - weight);
    }

    private FontRegistry AddFace(string family, int weight, bool italic, int faceIndex, Lazy<FontSource> source)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(faceIndex);
        ArgumentOutOfRangeException.ThrowIfLessThan(weight, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(weight, 1000);
        string key = Key(family, FontStyle.Regular).Item1;
        if (!_faces.TryGetValue(key, out var faces))
        {
            _faces[key] = faces = [];
        }

        faces.RemoveAll(f => f.Weight == weight && f.Italic == italic);
        faces.Add((weight, italic, source));
        if (weight is 400 or 700)
        {
            _fonts[Key(family, (weight == 700 ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular))] = source;
        }

        return this;
    }

    /// <summary>A font file on disk. The file must exist now; it is read the first time the font is used.</summary>
    public FontRegistry AddFile(string family, FontStyle style, string path, int faceIndex = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Font file not found: {fullPath}", fullPath);
        }

        return Add(family, style, faceIndex, () => new FontSource(File.ReadAllBytes(fullPath), faceIndex, fullPath));
    }

    /// <summary>A font embedded in an assembly. The resource must exist now; it is read the first time the font is used.</summary>
    public FontRegistry AddResource(string family, FontStyle style, Assembly assembly, string resourceName, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrEmpty(resourceName);
        if (assembly.GetManifestResourceInfo(resourceName) is null)
        {
            throw new ArgumentException(
                $"Assembly {assembly.GetName().Name} has no embedded resource named {resourceName}.", nameof(resourceName));
        }

        return Add(family, style, faceIndex, () =>
        {
            using Stream stream = assembly.GetManifestResourceStream(resourceName)!;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return new FontSource(buffer.ToArray(), faceIndex, $"{assembly.GetName().Name}:{resourceName}");
        });
    }

    /// <summary>A font already in memory. The array is not copied, so don't change it afterwards.</summary>
    public FontRegistry AddBytes(string family, FontStyle style, byte[] data, int faceIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(data);
        var source = new FontSource(data, faceIndex, $"{family} {style} (bytes)");
        return Add(family, style, faceIndex, () => source);
    }

    /// <inheritdoc/>
    public FontSource? Resolve(string family, FontStyle style)
    {
        ArgumentNullException.ThrowIfNull(family);
        return _fonts.TryGetValue(Key(family, style), out Lazy<FontSource>? font) ? font.Value : null;
    }

    private FontRegistry Add(string family, FontStyle style, int faceIndex, Func<FontSource> load)
    {
        _ = Key(family, style); // a family and a style it knows
        return AddFace(family, style.HasFlag(FontStyle.Bold) ? 700 : 400, style.HasFlag(FontStyle.Italic), faceIndex, new Lazy<FontSource>(load));
    }

    private static (string, FontStyle) Key(string family, FontStyle style)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        if (style is < FontStyle.Regular or > FontStyle.BoldItalic)
        {
            throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown font style.");
        }

        return (family.Trim().ToUpperInvariant(), style);
    }
}
