using PdfOmnibus.Fonts;
using PdfOmnibus.Html.Css;
using PdfOmnibus.Html.Style;

namespace PdfOmnibus.Html.Layout;

/// <summary>
/// The fonts a document's @font-face rules give (CSS Fonts 4, 4): each a family's face by weight and style, from the
/// first of its sources PdfOmnibus can read: a TrueType, OpenType or collection file, relative to its stylesheet; a data:
/// URL; or an installed font, local(). Web fonts aren't fetched, and WOFF and WOFF2 files aren't read: each is warned
/// about, and the next source tried.
/// </summary>
internal static class FontFaces
{
    private static readonly Lazy<SystemFontResolver> Installed = new(() => new SystemFontResolver());

    /// <summary>A registry of the faces, which the formatter looks in before the fonts it was given.</summary>
    public static FontRegistry Load(IEnumerable<CssStyleSheet> sheets, Uri? document, Action<string> warn, Func<Uri, byte[]?>? load = null)
    {
        var registry = new FontRegistry();
        foreach (CssFontFaceRule rule in sheets.SelectMany(sheet => sheet.FontFaces))
        {
            List<CssComponent> Value(string name) =>
                rule.Descriptors.LastOrDefault(d => d.Name == name) is { } declaration ? CssValueReader.Tokens(declaration.Value) : [];

            string? family = Family(Value("font-family"));
            if (family is null)
            {
                warn("An @font-face rule without a font-family was left out.");
                continue;
            }

            int weight = Weight(Value("font-weight"));
            bool italic = Value("font-style").FirstOrDefault() is { } style && CssValueReader.Keyword(style) is "italic" or "oblique";
            bool loaded = false;
            foreach (List<CssComponent> source in CssProperties.Split(rule.Descriptors.LastOrDefault(d => d.Name == "src")?.Value ?? []))
            {
                if (Read(CssValueReader.Tokens(source), rule.Location ?? document, family, weight, italic, warn, load) is { } font)
                {
                    registry.AddBytes(family, weight, italic, font.Data, font.FaceIndex);
                    loaded = true;
                    break;
                }
            }

            if (!loaded)
            {
                warn($"No source of the @font-face for \"{family}\" could be read; the next family in font-family lists stands in.");
            }
        }

        return registry;
    }

    // A source: url() with an optional format(), or local().
    private static FontSource? Read(List<CssComponent> source, Uri? location, string family, int weight, bool italic, Action<string> warn, Func<Uri, byte[]?>? load)
    {
        switch (source.FirstOrDefault())
        {
            case CssFunction { Name: var name } local when name.Equals("local", StringComparison.OrdinalIgnoreCase):
                string? installed = Family(CssValueReader.Tokens(local.Arguments));
                FontStyle style = (weight >= 600 ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);
                return installed is null ? null : Installed.Value.Resolve(installed, style);
            case CssToken { Kind: CssTokenKind.Url } url:
                return Fetch(url.Value, location, family, warn, load);
            case CssFunction { Name: var name } function when name.Equals("url", StringComparison.OrdinalIgnoreCase)
                && CssValueReader.Tokens(function.Arguments) is [CssToken { Kind: CssTokenKind.String } address]:
                return Fetch(address.Value, location, family, warn, load);
            default:
                return null;
        }
    }

    private static FontSource? Fetch(string address, Uri? location, string family, Action<string> warn, Func<Uri, byte[]?>? load)
    {
        byte[] data;
        string trimmed = address.Trim();
        if (trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            int comma = trimmed.IndexOf(',', StringComparison.Ordinal);
            if (comma < 0 || !trimmed[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                warn($"A font for \"{family}\" in a data: URL that isn't base64 was left out.");
                return null;
            }

            try
            {
                data = Convert.FromBase64String(trimmed[(comma + 1)..]);
            }
            catch (FormatException)
            {
                warn($"A font for \"{family}\" in a data: URL isn't valid base64; it was left out.");
                return null;
            }
        }
        else
        {
            Uri? uri = location is not null && Uri.TryCreate(location, trimmed, out Uri? resolved) ? resolved
                : Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? absolute) ? absolute
                : new Uri(Path.GetFullPath(trimmed));
            if (load is not null)
            {
                if (load(uri) is not { } loaded)
                {
                    warn($"The font \"{uri}\" for \"{family}\" wasn't loaded; it was left out.");
                    return null;
                }

                data = loaded;
            }
            else if (!uri.IsFile)
            {
                warn($"The font \"{uri}\" for \"{family}\" isn't a local file; PdfOmnibus reads fonts from files and data: URLs.");
                return null;
            }
            else if (!File.Exists(uri.LocalPath))
            {
                warn($"The font file \"{uri.LocalPath}\" for \"{family}\" doesn't exist.");
                return null;
            }
            else
            {
                data = File.ReadAllBytes(uri.LocalPath);
            }
        }

        // TrueType (0x00010000 or "true"), OpenType ("OTTO") or a collection ("ttcf"); WOFF isn't read.
        string tag = data.Length >= 4 ? System.Text.Encoding.ASCII.GetString(data, 0, 4) : "";
        if (tag is "wOFF" or "wOF2")
        {
            warn($"The {(tag == "wOFF" ? "WOFF" : "WOFF2")} font for \"{family}\" isn't read; give a TrueType or OpenType source.");
            return null;
        }

        if (tag is not ("true" or "OTTO" or "ttcf") && !(data.Length >= 4 && data[0] == 0 && data[1] == 1 && data[2] == 0 && data[3] == 0))
        {
            warn($"A font for \"{family}\" isn't TrueType or OpenType; it was left out.");
            return null;
        }

        return new FontSource(data, 0, $"@font-face {family}");
    }

    // A family name: a string, or identifiers joined by single spaces.
    private static string? Family(List<CssComponent> tokens) => tokens switch
    {
        [CssToken { Kind: CssTokenKind.String } name] => name.Value,
        [_, ..] when tokens.All(t => t is CssToken { Kind: CssTokenKind.Ident }) => string.Join(" ", tokens.Cast<CssToken>().Select(t => t.Value)),
        _ => null,
    };

    // font-weight: normal, bold, a number, or a range, of which the first is taken.
    private static int Weight(List<CssComponent> tokens) => tokens.FirstOrDefault() switch
    {
        null => 400,
        var token when CssValueReader.Keyword(token) == "bold" => 700,
        var token when CssValueReader.Number(token) is { } number => (int)Math.Clamp(number, 1, 1000),
        _ => 400,
    };
}
