using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PdfOmnibus.Barcodes;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Fo;

/// <summary>A drawing in fo:instream-foreign-object: its size in points and how to draw it into a box.</summary>
internal interface IFoDrawing
{
    /// <summary>The drawing's width in points.</summary>
    double Width { get; }

    /// <summary>The drawing's height in points.</summary>
    double Height { get; }

    /// <summary>Called once the formatter's fonts and options are known, before the drawing is drawn.</summary>
    void Prepare(FoState state);

    /// <summary>Draws the drawing into the box whose bottom-left corner is (x, y), scaled to its size.</summary>
    void Draw(ContentBuilder output, double x, double y, double width, double height, Func<Color, Color> color);
}

/// <summary>
/// A barcode in fo:instream-foreign-object, in Barcode4J's XML (http://barcode4j.krysalis.org/ns), the vocabulary
/// Apache FOP's barcode extension reads:
/// <code>
/// &lt;barcode:barcode xmlns:barcode="http://barcode4j.krysalis.org/ns" message="PDF-2026-0042"&gt;
///   &lt;barcode:code128&gt;&lt;barcode:height&gt;10mm&lt;/barcode:height&gt;&lt;/barcode:code128&gt;
/// &lt;/barcode:barcode&gt;
/// </code>
/// </summary>
/// <remarks>
/// <para><b>Symbologies:</b> code128, ean-128, code39, ean-13, ean-8, upc-a, intl2of5, itf-14, datamatrix and qr, with
/// Barcode4J 2.1's defaults (and its trunk's for qr): heights, module widths, quiet zones, Helvetica 8pt under the bars.</para>
/// <para><b>Settings:</b> height, module-width, quiet-zone, checksum, human-readable (placement bottom or none,
/// font-name, font-size), shape and a fixed symbol size for datamatrix, ec-level and encoding for qr; the barcode's
/// orientation (counter-clockwise, as reference-orientation turns). wide-factor is read but PdfOmnibus draws wide elements
/// three times the narrow ones, and says so. Anything else is refused by name.</para>
/// </remarks>
internal sealed partial class FoBarcode : IFoDrawing
{
    public const string Namespace = "http://barcode4j.krysalis.org/ns";
    private const double PointsPerMillimetre = 72 / 25.4;

    private readonly Barcode _barcode;
    private readonly int _orientation;
    private readonly double _module, _quietZone, _bars, _fontSize;
    private readonly string? _fontFamily;
    private Font? _font;

    private FoBarcode(Barcode barcode, int orientation, double module, double quietZone, double bars, string? fontFamily, double fontSize)
    {
        (_barcode, _orientation, _module, _quietZone, _bars, _fontFamily, _fontSize) = (barcode, orientation, module, quietZone, bars, fontFamily, fontSize);
        double width = barcode is MatrixBarcode matrix ? (matrix.Columns * module) + (2 * quietZone) : ((barcode.Width - (2 * barcode.QuietZone)) * module) + (2 * quietZone);
        double height = barcode is MatrixBarcode m ? (m.Rows * module) + (2 * quietZone) : bars + (fontFamily is null ? 0 : fontSize * 1.1);
        (Width, Height) = orientation % 180 == 0 ? (width, height) : (height, width);
        (UprightWidth, UprightHeight) = (width, height);
    }

    public double Width { get; }

    public double Height { get; }

    private double UprightWidth { get; }

    private double UprightHeight { get; }

    /// <summary>Whether the element is Barcode4J's barcode element.</summary>
    public static bool IsBarcode(XElement element) => element.Name == XName.Get("barcode", Namespace);

    /// <summary>Reads a barcode element.</summary>
    /// <exception cref="FoException">A symbology, setting or value PdfOmnibus doesn't draw, or a message the symbology can't hold.</exception>
    public static FoBarcode Read(XElement root, string path, Action<string> warn)
    {
        string message = Message(root.Attribute("message")?.Value ?? throw new FoException($"barcode:barcode has no message (at {path})."), path);
        int orientation = root.Attribute("orientation")?.Value.Trim() switch
        {
            null or "0" => 0,
            "90" or "-270" => 90,
            "180" or "-180" => 180,
            "270" or "-90" => 270,
            var other => throw new FoException($"barcode:barcode orientation=\"{other}\" isn't 0, 90, 180, 270 or their negatives (at {path})."),
        };
        foreach (XAttribute attribute in root.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName is not "message" and not "orientation"))
        {
            throw new FoException($"barcode:barcode {attribute.Name.LocalName}=\"{attribute.Value}\" isn't supported (at {path}).");
        }

        XElement symbology = root.Elements().ToList() is [{ } only] ? only
            : throw new FoException($"barcode:barcode holds {root.Elements().Count()} elements; it takes one symbology, such as barcode:code128 (at {path}).");
        string name = symbology.Name.LocalName;
        path = $"{path}/barcode:{name}";
        var settings = new Settings(symbology, path);
        try
        {
            FoBarcode result = name switch
            {
                "datamatrix" => Matrix(settings, DataMatrixOf(message, settings), orientation, 0.352777, 1),
                "qr" => Matrix(settings, QrOf(message, settings), orientation, 0.352777, 4),
                _ => Linear(settings, Linear(name, message, settings, path), orientation, name),
            };
            if (settings.Take("wide-factor") is { } wide && double.TryParse(wide, CultureInfo.InvariantCulture, out double factor) && factor != 3)
            {
                warn($"PdfOmnibus draws {name}'s wide elements three times the narrow ones; wide-factor {wide} was not followed (at {path}).");
            }

            settings.Warnings.ForEach(warn);
            settings.RefuseTheRest();
            return result;
        }
        catch (ArgumentException e)
        {
            throw new FoException($"{e.Message.Split(" (Parameter")[0]} (at {path}).", e);
        }
    }

    // Java's escapes, as Barcode4J reads them: \u001D for a group separator; \\u for a backslash and u.
    private static string Message(string message, string path)
    {
        if (message.Contains("#page-number", StringComparison.Ordinal))
        {
            throw new FoException($"barcode:barcode's message \"{message}\" asks for the page number, which only FOP fills in (at {path}).");
        }

        return Escape().Replace(message, m => m.Value == @"\\u" ? @"\u"
            : m.Groups[1].Success ? ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()
            : throw new FoException($"barcode:barcode's message has an incomplete escape \"{m.Value}\" (at {path})."));
    }

#if NET
    [GeneratedRegex(EscapeText)]
    private static partial Regex Escape();
#else
    private static readonly Regex EscapeRegex = new(EscapeText, RegexOptions.Compiled);

    private static Regex Escape() => EscapeRegex;
#endif

    private const string EscapeText = @"\\\\u|\\u([0-9A-Fa-f]{4})|\\u.{0,4}";

    private static LinearBarcode Linear(string name, string message, Settings settings, string path)
    {
        string checksum = settings.Take("checksum") ?? "auto";
        if (checksum is not ("auto" or "add" or "check" or "ignore"))
        {
            throw new FoException($"checksum \"{checksum}\" isn't add, check, ignore or auto (at {path}).");
        }

        string? codesets = settings.Take("codesets");
        if (codesets is not null and not "ABC")
        {
            throw new FoException($"codesets \"{codesets}\" isn't supported: PdfOmnibus chooses among A, B and C itself (at {path}).");
        }

        return name switch
        {
            "code128" => LinearBarcode.Code128(message),
            "ean-128" => LinearBarcode.Gs1128(message),
            "code39" => checksum switch
            {
                "add" => LinearBarcode.Code39(message, checkDigit: true),
                "check" => Checked(LinearBarcode.Code39(message[..^1], checkDigit: true), message, path),
                _ => LinearBarcode.Code39(message),
            },
            "ean-13" => Gs1(LinearBarcode.Ean13, message, checksum, path),
            "ean-8" => Gs1(LinearBarcode.Ean8, message, checksum, path),
            "upc-a" => Gs1(LinearBarcode.UpcA, message, checksum, path),
            "itf-14" => Gs1(LinearBarcode.Itf14, message, checksum, path),
            "intl2of5" => checksum switch
            {
                "add" => LinearBarcode.Itf(message, checkDigit: true),
                "check" => Checked(LinearBarcode.Itf(message[..^1], checkDigit: true), message, path),
                _ => LinearBarcode.Itf(message.Length % 2 == 0 ? message : "0" + message), // a 0 first, as Barcode4J pads
            },
            _ => throw new FoException($"barcode:{name} isn't a symbology PdfOmnibus draws; it draws code128, ean-128, code39, ean-13, ean-8, upc-a, intl2of5, itf-14, datamatrix and qr (at {path})."),
        };
    }

    private static LinearBarcode Checked(LinearBarcode withCheck, string message, string path) =>
        withCheck.Text == message ? withCheck : throw new FoException($"The check character of \"{message}\" is wrong: it should be {withCheck.Text[^1]} (at {path}).");

    // EAN, UPC and ITF-14 add their check digit or check it, by the message's length.
    private static LinearBarcode Gs1(Func<string, LinearBarcode> make, string message, string checksum, string path) =>
        checksum == "ignore" ? throw new FoException($"checksum \"ignore\" isn't supported: this symbology always has its check digit (at {path}).") : make(message);

    private static FoBarcode Linear(Settings settings, LinearBarcode barcode, int orientation, string name)
    {
        // Barcode4J 2.1's defaults per symbology: bar height and module width.
        var (height, module) = name switch
        {
            "code39" => (15.0, 0.19),
            "ean-13" or "ean-8" or "upc-a" => (15.0, 0.33),
            "itf-14" => (32.0, 1.106),
            _ => (15.0, 0.21),
        };
        double modulePoints = settings.Length("module-width", null) ?? module * PointsPerMillimetre;
        double bars = settings.Length("height", modulePoints) ?? height * PointsPerMillimetre;
        double quiet = settings.QuietZone(modulePoints, 10);
        if (name == "itf-14" && settings.Take("bearer-box") is not ("false" or "no" or "off"))
        {
            settings.Warnings.Add($"PdfOmnibus draws ITF-14 without the bearer box Barcode4J draws around it (at {settings.Path}).");
        }

        _ = settings.Take("bearer-bar-width");
        foreach (var (setting, normal) in new[] { ("extended-charset", "false"), ("interchar-gap-width", "1mw") })
        {
            if (settings.Take(setting) is { } value && value != normal)
            {
                throw new FoException($"{setting} \"{value}\" isn't supported; PdfOmnibus draws {name} with {normal} (at {settings.Path}).");
            }
        }

        string? family = "Helvetica";
        double size = 8;
        if (settings.Element("human-readable") is { } readable)
        {
            var text = new Settings(readable, $"{settings.Path}/barcode:human-readable");
            string placement = text.Take("placement") ?? "bottom";
            family = placement switch
            {
                "bottom" => text.Take("font-name") ?? family,
                "none" => null,
                _ => throw new FoException($"human-readable placement \"{placement}\" isn't supported: PdfOmnibus puts the text at the bottom, or leaves it out with none (at {text.Path})."),
            };
            size = text.Length("font-size", null) ?? size;
            foreach (string flag in new[] { "display-start-stop", "display-checksum", "omit-brackets" })
            {
                if (text.Take(flag) is { } value && value is not ("false" or "no" or "off"))
                {
                    throw new FoException($"human-readable {flag} \"{value}\" isn't supported (at {text.Path}).");
                }
            }

            text.RefuseTheRest();
            settings.Take("human-readable");
        }

        return new FoBarcode(barcode, orientation, modulePoints, quiet, bars, family, size);
    }

    private static DataMatrix DataMatrixOf(string message, Settings settings)
    {
        DataMatrixShape shape = settings.Take("shape") switch
        {
            null or "force-none" => DataMatrixShape.Any,
            "force-square" => DataMatrixShape.Square,
            "force-rectangle" => DataMatrixShape.Rectangular,
            var other => throw new FoException($"shape \"{other}\" isn't force-none, force-square or force-rectangle (at {settings.Path})."),
        };
        string? min = settings.Take("min-symbol-size"), max = settings.Take("max-symbol-size");
        if (min is null && max is null)
        {
            return DataMatrix.Encode(message, shape);
        }

        if (min != max)
        {
            throw new FoException($"min-symbol-size and max-symbol-size are supported when they are the same size; here \"{min}\" and \"{max}\" (at {settings.Path}).");
        }

        // "26x26", or "26" for a square; Barcode4J writes columns × rows.
        string[] parts = min!.Split('x', StringSplitOptions.TrimEntries);
        int columns = int.Parse(parts[0], CultureInfo.InvariantCulture), rows = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : columns;
        return DataMatrix.Encode(message, rows, columns);
    }

    private static QrCode QrOf(string message, Settings settings)
    {
        QrErrorCorrection level = settings.Take("ec-level") switch
        {
            null or "L" => QrErrorCorrection.Low,
            "M" => QrErrorCorrection.Medium,
            "Q" => QrErrorCorrection.Quartile,
            "H" => QrErrorCorrection.High,
            var other => throw new FoException($"ec-level \"{other}\" isn't L, M, Q or H (at {settings.Path})."),
        };
        _ = settings.Take("encoding"); // PdfOmnibus writes ASCII as is and other text as UTF-8 behind an ECI: readers get the text either way
        return QrCode.Encode(message, level);
    }

    private static FoBarcode Matrix(Settings settings, MatrixBarcode barcode, int orientation, double moduleMillimetres, int quietModules)
    {
        double module = settings.Length("module-width", null) ?? moduleMillimetres * PointsPerMillimetre;
        return new FoBarcode(barcode, orientation, module, settings.QuietZone(module, quietModules), 0, null, 0);
    }

    public void Prepare(FoState state) => _font = _fontFamily is null ? null : state.Fonts.Select(_fontFamily, FontStyle.Regular);

    public void Draw(ContentBuilder output, double x, double y, double width, double height, Func<Color, Color> color)
    {
        output.SaveState().Transform(width / Width, 0, 0, height / Height, x, y);
        switch (_orientation) // the upright barcode turned counter-clockwise into the box
        {
            case 90:
                output.Transform(0, 1, -1, 0, UprightHeight, 0);
                break;
            case 180:
                output.Transform(-1, 0, 0, -1, UprightWidth, UprightHeight);
                break;
            case 270:
                output.Transform(0, -1, 1, 0, 0, UprightWidth);
                break;
        }

        // PdfOmnibus's own quiet zone in modules, moved so the bars start after this one.
        double offset = _quietZone - (_barcode.QuietZone * _module);
        var style = new BarcodeStyle { Color = color(Color.Black), TextFont = _barcode is LinearBarcode ? _font : null, TextSize = _fontSize };
        if (_barcode is MatrixBarcode)
        {
            output.DrawBarcode(_barcode, offset, offset, _barcode.Width * _module, _barcode.Height * _module, style);
        }
        else
        {
            output.DrawBarcode(_barcode, offset, 0, _barcode.Width * _module, UprightHeight, style);
        }

        output.RestoreState();
    }

    // A symbology element's settings: each child read at most once; what is left is refused by name.
    private sealed class Settings(XElement element, string path)
    {
        private readonly Dictionary<string, XElement> _children = element.Elements().ToDictionary(e => e.Name.LocalName, StringComparer.Ordinal);

        public string Path { get; } = path;

        public List<string> Warnings { get; } = [];

        public XElement? Element(string name) => _children.GetValueOrDefault(name);

        public string? Take(string name)
        {
            if (!_children.Remove(name, out XElement? child))
            {
                return null;
            }

            return child.Value.Trim();
        }

        // A length: a number and mm (the default), cm, pt or in, or mw (module widths) when a module width is given.
        public double? Length(string name, double? module) =>
            Take(name) is { Length: > 0 } value ? Parse(value, module, $"{Path}/barcode:{name}") : null; // empty: the default

        public double QuietZone(double module, int defaultModules)
        {
            XElement? quiet = Element("quiet-zone");
            bool enabled = quiet?.Attribute("enabled")?.Value.Trim() is null or "true" or "yes" or "on";
            double? given = Length("quiet-zone", module);
            return enabled ? given ?? defaultModules * module : 0;
        }

        public void RefuseTheRest()
        {
            if (_children.Count > 0)
            {
                throw new FoException($"{string.Join(", ", _children.Keys.Select(k => "barcode:" + k))} isn't supported in barcode:{element.Name.LocalName} (at {Path}).");
            }
        }

        private static double Parse(string value, double? module, string path)
        {
            Match match = LengthPattern().Match(value);
            if (!match.Success || (match.Groups[2].Value == "mw" && module is null))
            {
                throw new FoException($"\"{value}\" isn't a length in mm, cm, pt or in{(module is null ? "" : ", or mw")} (at {path}).");
            }

            double number = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            return match.Groups[2].Value switch
            {
                "" or "mm" => number * PointsPerMillimetre,
                "cm" => number * 10 * PointsPerMillimetre,
                "in" => number * 72,
                "pt" => number,
                _ => number * module!.Value,
            };
        }
    }

#if NET
    [GeneratedRegex(LengthPatternText)]
    private static partial Regex LengthPattern();
#else
    private static readonly Regex LengthPatternRegex = new(LengthPatternText, RegexOptions.Compiled);

    private static Regex LengthPattern() => LengthPatternRegex;
#endif

    private const string LengthPatternText = @"^\s*([0-9]*\.?[0-9]+)\s*(mm|cm|pt|in|mw)?\s*$";
}
