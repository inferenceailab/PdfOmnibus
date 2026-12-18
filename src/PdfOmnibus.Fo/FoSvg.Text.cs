using System.Globalization;
using System.Text;
using System.Xml.Linq;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;

namespace PdfOmnibus.Fo;

/// <summary>
/// Text (SVG 1.1, 10): text and tspan elements, each character where x, y, dx, dy and rotate put it, anchored by
/// text-anchor, in the fonts an <see cref="FoFontSelector"/> finds.
/// </summary>
/// <remarks>
/// <para><b>Placing:</b> x, y, dx, dy and rotate are lists, one value per character after white space is dealt with
/// (xml:space); the nearest element with a value for a character gives it. An x or y starts a new chunk, which
/// text-anchor places as a whole. x, y, dx and dy may be percentages, or in em.</para>
/// <para><b>As Antenna House draws it:</b> text isn't kerned, and baseline-shift moves the characters directly in its
/// element, on text as on tspan, without adding to the shift around it.</para>
/// <para><b>Fonts:</b> a character the first font of the family list lacks is drawn in the first font after it that has
/// it, as in XSL-FO. Scripts that need shaping or run right to left are refused, as are textPath, textLength,
/// vertical text, decorations and text filled with a pattern.</para>
/// </remarks>
internal sealed partial class FoSvg
{
    /// <summary>
    /// The font and spacing an element's text has, its own or inherited. Unsupported holds the properties PdfOmnibus can't
    /// draw at the value they have, each as name="value": they are refused where text has them.
    /// </summary>
    private sealed record TextStyle(string Family, double Size, int Weight, bool Italic, string Anchor, double LetterSpacing, double WordSpacing, string[] Unsupported)
    {
        // What browsers make of them, in pixels (CSS Fonts 4, 2.5).
        private static readonly Dictionary<string, double> Sizes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["xx-small"] = 9,
            ["x-small"] = 10,
            ["small"] = 13,
            ["medium"] = 16,
            ["large"] = 18,
            ["x-large"] = 24,
            ["xx-large"] = 32,
            ["xxx-large"] = 48,
        };

        public static TextStyle Initial { get; } = new("serif", 16, 400, false, "start", 0, 0, []);

        public TextStyle With(string name, string value) => value == "inherit" ? this : name switch
        {
            "font-family" => this with { Family = value },
            "font-size" => SizeOf(value) is { } size and >= 0 ? Known(name) with { Size = size } : Unknown(name, value),
            "font-weight" => WeightOf(value) is { } weight ? Known(name) with { Weight = weight } : Unknown(name, value),
            "font-style" => this with { Italic = value.Equals("italic", StringComparison.OrdinalIgnoreCase) || value.Equals("oblique", StringComparison.OrdinalIgnoreCase) },
            "text-anchor" => this with { Anchor = value },
            "letter-spacing" => SpacingOf(value) is { } spacing ? Known(name) with { LetterSpacing = spacing } : Unknown(name, value),
            "word-spacing" => SpacingOf(value) is { } spacing ? Known(name) with { WordSpacing = spacing } : Unknown(name, value),
            "font" => Unknown(name, value),
            "font-variant" => Only(name, value, "normal"),
            "text-decoration" => Only(name, value, "none"),
            "writing-mode" => Only(name, value, "lr-tb", "lr", "horizontal-tb"),
            "direction" => Only(name, value, "ltr"),
            "dominant-baseline" => Only(name, value, "auto", "alphabetic", "use-script", "no-change"),
            "alignment-baseline" => Only(name, value, "auto", "baseline", "alphabetic"),
            _ => this,
        };

        /// <summary>A length in em, in user units; null for another one, or when the font size isn't known.</summary>
        public double? Ems(string value) => value.EndsWith("em", StringComparison.Ordinal) ? OfSize(FoValues.Number(value[..^2])) : null;

        // A property drawn only at these values.
        private TextStyle Only(string name, string value, params string[] drawn) => drawn.Contains(value) ? Known(name) : Unknown(name, value);

        private TextStyle Unknown(string name, string value) => this with { Unsupported = [.. Known(name).Unsupported, $"{name}=\"{value}\""] };

        private TextStyle Known(string name) => IsKnown(name) ? this : this with { Unsupported = [.. Unsupported.Where(property => !Names(property, name))] };

        private bool IsKnown(string name) => !Unsupported.Any(property => Names(property, name));

        private static bool Names(string property, string name) => property.StartsWith(name + "=", StringComparison.Ordinal);

        private double? OfSize(double? times) => IsKnown("font-size") ? times * Size : null;

        private double? SizeOf(string value) => value switch
        {
            "larger" => OfSize(1.2),
            "smaller" => OfSize(1 / 1.2),
            _ when Sizes.TryGetValue(value, out double size) => size,
            _ when value.EndsWith('%') => OfSize(FoValues.Number(value[..^1]) / 100),
            _ => Ems(value) ?? TryLength(value),
        };

        private double? SpacingOf(string value) => value == "normal" ? 0 : Ems(value) ?? TryLength(value);

        private int? WeightOf(string value) => value switch
        {
            "normal" => 400,
            "bold" => 700,
            "bolder" or "lighter" when !IsKnown("font-weight") => null,
            "bolder" => Weight < 400 ? 400 : Weight < 600 ? 700 : 900,
            "lighter" => Weight < 600 ? 100 : Weight < 800 ? 400 : 700,
            _ => FoValues.Number(value) is { } weight and >= 1 and <= 1000 ? (int)weight : null,
        };
    }

    /// <summary>The x, y, dx, dy and rotate lists of a text or tspan element, one value per character in it.</summary>
    private sealed class Placement(Placement? outer, double[] x, double[] y, double[] dx, double[] dy, double[] rotate)
    {
        private int _first = -1; // the first character in the element, counted in the whole text

        private Placement? Outer => outer;

        private (double[] X, double[] Y, double[] Dx, double[] Dy, double[] Rotate) Lists => (x, y, dx, dy, rotate);

        /// <summary>Tells the element, and those around it, that this character is in it.</summary>
        public void Enter(int character)
        {
            for (Placement? at = this; at is { _first: < 0 }; at = at.Outer)
            {
                at._first = character;
            }
        }

        public double? X(int character) => Find(character, p => p.Lists.X);

        public double? Y(int character) => Find(character, p => p.Lists.Y);

        public double Dx(int character) => Find(character, p => p.Lists.Dx) ?? 0;

        public double Dy(int character) => Find(character, p => p.Lists.Dy) ?? 0;

        /// <summary>The character's angle in degrees; the last one of a list goes on for the characters after it (10.5).</summary>
        public double Rotation(int character)
        {
            for (Placement? at = this; at is not null; at = at.Outer)
            {
                if (at.Lists.Rotate is { Length: > 0 } angles)
                {
                    return angles[Math.Min(character - at._first, angles.Length - 1)];
                }
            }

            return 0;
        }

        private double? Find(int character, Func<Placement, double[]> list)
        {
            for (Placement? at = this; at is not null; at = at.Outer)
            {
                if (character - at._first < list(at).Length)
                {
                    return list(at)[character - at._first];
                }
            }

            return null;
        }
    }

    /// <summary>A character as read, with what the elements around it say about it.</summary>
    private readonly record struct Letter(Rune Character, Paint Paint, double Shift, Placement Placement, bool Preserved, string At)
    {
        public bool IsSpace => Character.Value == ' ';
    }

    /// <summary>Characters drawn one after another in one style: moved by (Dx, Dy) first, raised by Shift, turned by Rotation.</summary>
    private sealed record Run(StringBuilder Characters, Paint Paint, double Shift, double Dx, double Dy, double Rotation);

    /// <summary>Runs placed as a whole by text-anchor, from an x or y (or both) on.</summary>
    private sealed record Chunk(double? X, double? Y, string Anchor, List<Run> Runs);

    private void ReadText(XElement element, Dictionary<string, string> declared, Context context, string at)
    {
        var read = new List<Letter>();
        bool preserved = element.Ancestors().Select(Preserves).FirstOrDefault(p => p is not null) ?? false;
        ReadLetters(element, declared, context, outer: null, preserved, read, at);
        List<Letter> letters = Collapse(read);
        var chunks = new List<Chunk>();
        for (int i = 0; i < letters.Count; i++)
        {
            Letter letter = letters[i];
            letter.Placement.Enter(i);
            RefuseUndrawnText(letter);
            double? x = letter.Placement.X(i) ?? (i == 0 ? 0 : null), y = letter.Placement.Y(i) ?? (i == 0 ? 0 : null);
            double dx = letter.Placement.Dx(i), dy = letter.Placement.Dy(i), rotation = letter.Placement.Rotation(i);
            if (x is not null || y is not null)
            {
                chunks.Add(new Chunk(x, y, letter.Paint.Text.Anchor, []));
            }

            // A character goes on the run before it unless something moves or turns it, or its style or shift differs.
            List<Run> runs = chunks[^1].Runs;
            if (runs.Count == 0 || dx != 0 || dy != 0 || rotation != 0 || runs[^1].Rotation != 0 || runs[^1].Shift != letter.Shift || !ReferenceEquals(runs[^1].Paint, letter.Paint))
            {
                runs.Add(new Run(new StringBuilder(), letter.Paint, letter.Shift, dx, dy, rotation));
            }

            runs[^1].Characters.Append(letter.Character.ToString());
        }

        if (chunks.Count > 0)
        {
            _items.Add(new Text(chunks, context.Matrix, context.Clips));
        }
    }

    // The characters of a text or tspan element and of the tspans in it.
    private static void ReadLetters(XElement element, Dictionary<string, string> declared, Context context, Placement? outer, bool preserved, List<Letter> letters, string at)
    {
        if (declared.ContainsKey("textLength"))
        {
            throw new FoException($"SVG textLength isn't supported (at {at}).");
        }

        Paint paint = context.Paint;
        double[] List(string name, double whole) => [.. Values(Attribute(element, name) ?? "").Select(value => paint.Text.Ems(value) ?? Extent(value, whole, $"{at} {name}"))];
        double[] rotate = [.. Values(Attribute(element, "rotate") ?? "").Select(value => Length(value, $"{at} rotate"))];
        var placement = new Placement(outer, List("x", context.Width), List("y", context.Height), List("dx", context.Width), List("dy", context.Height), rotate);
        preserved = Preserves(element) ?? preserved;
        double shift = Shift(declared, paint.Text.Size, at);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (XNode node in element.Nodes())
        {
            if (node is XText text)
            {
                foreach (Rune character in text.Value.EnumerateRunes())
                {
                    // xml:space (10.15): both make a tab a space; a line break is one when preserved, and nothing by default.
                    bool lineBreak = character.Value is '\n' or '\r';
                    if (!lineBreak || preserved)
                    {
                        letters.Add(new Letter(lineBreak || character.Value == '\t' ? new Rune(' ') : character, paint, shift, placement, preserved, at));
                    }
                }
            }
            else if (node is XElement child && IsSvgName(child) && !Skipped.Contains(child.Name.LocalName))
            {
                string name = child.Name.LocalName;
                counts[name] = counts.GetValueOrDefault(name) + 1;
                string where = $"{at}/{name}[{counts[name]}]";
                Dictionary<string, string> own = Declared(child);
                if (own.GetValueOrDefault("display") == "none")
                {
                    continue;
                }

                if (name != "tspan")
                {
                    throw new FoException($"SVG <{name}> in text isn't supported (at {where}); PdfOmnibus draws tspan.");
                }

                ReadLetters(child, own, context.With(own, where), placement, preserved, letters, where);
            }
        }
    }

    // xml:space="default" (10.15): spaces in a row are one, and none starts or ends the text.
    private static List<Letter> Collapse(List<Letter> letters)
    {
        var kept = new List<Letter>(letters.Count);
        foreach (Letter letter in letters)
        {
            if (letter.Preserved || !letter.IsSpace || (kept.Count > 0 && !kept[^1].IsSpace))
            {
                kept.Add(letter);
            }
        }

        while (kept.Count > 0 && kept[^1] is { IsSpace: true, Preserved: false })
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return kept;
    }

    private static bool? Preserves(XElement element) => element.Attribute(XNamespace.Xml + "space")?.Value switch
    {
        "preserve" => true,
        "default" => false,
        _ => null,
    };

    // How far baseline-shift raises an element's own characters, in user units; a percentage is of the font size.
    private static double Shift(Dictionary<string, string> declared, double size, string at) => declared.GetValueOrDefault("baseline-shift") switch
    {
        null or "baseline" => 0,
        "sub" => -0.2 * size,
        "super" => 0.4 * size,
        var value when value.EndsWith('%') && FoValues.Number(value[..^1]) is { } percent => size * percent / 100,
        var value => Length(value, $"{at} baseline-shift"),
    };

    private static void RefuseUndrawnText(Letter letter)
    {
        if (letter.IsSpace)
        {
            return;
        }

        if (letter.Paint.Text.Unsupported is [var property, ..])
        {
            throw new FoException($"SVG text with {property} isn't supported (at {letter.At}).");
        }

        letter.Paint.RefuseUnknownDashes(letter.At);

        if (letter.Paint.Visible && (letter.Paint.FillServer ?? letter.Paint.StrokeServer) is { } id)
        {
            throw new FoException($"SVG text painted with #{id} isn't supported (at {letter.At}); PdfOmnibus draws text in colors.");
        }

        if (NeedsShaping(letter.Character.Value))
        {
            throw new FoException($"SVG text with U+{letter.Character.Value:X4} isn't supported (at {letter.At}): its script runs right to left or needs shaping.");
        }
    }

    // Right-to-left letters, the joiners, and the scripts whose letters change shape or order.
    private static bool NeedsShaping(int character) => character is 0x200C or 0x200D
        or (>= 0x0590 and <= 0x109F) or (>= 0x1100 and <= 0x11FF) or (>= 0x1700 and <= 0x1C4F) or (>= 0x1CD0 and <= 0x1CFF)
        or (>= 0xA800 and <= 0xAAFF) or (>= 0xABC0 and <= 0xABFF) or (>= 0xD7B0 and <= 0xD7FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFC)
        or (>= 0x10800 and <= 0x11FFF) or (>= 0x1E800 and <= 0x1EFFF);

    /// <summary>A text element: its chunks in its own user units. Its size depends on the fonts, which come when it is drawn.</summary>
    private sealed record Text(List<Chunk> Chunks, Matrix Transform, IReadOnlyList<ClipRegion> Clips) : Item(Transform, Clips)
    {
        public override bool Shows => true;

        public override (double Left, double Top, double Right, double Bottom)? Bounds(Matrix to) =>
            throw new FoException("A clipPath with clipPathUnits=\"objectBoundingBox\" around text isn't supported.");

        public override int Size => Chunks.Sum(chunk => chunk.Runs.Sum(run => run.Characters.Length));

        protected override void DrawInPlace(ContentBuilder output, Means means)
        {
            double x = 0, y = 0;
            Paint? paint = null; // the one set, in a state and a text object of its own
            (Font? Font, double Spacing) set = default;
            foreach (Chunk chunk in Chunks)
            {
                List<(Run Run, List<(string Text, Font Font, double Width)> Pieces)> runs = [.. chunk.Runs.Select(run => (run, Pieces(run, means.Fonts)))];
                double width = runs.Sum(r => r.Run.Dx + r.Pieces.Sum(p => p.Width));
                x = (chunk.X ?? x) - (width * chunk.Anchor switch { "middle" => 0.5, "end" => 1, _ => 0 });
                y = chunk.Y ?? y;
                foreach (var (run, pieces) in runs)
                {
                    (x, y) = (x + run.Dx, y + run.Dy);
                    TextStyle style = run.Paint.Text;
                    Color? fill = run.Paint.Fill, stroke = run.Paint.StrokeWidth > 0 ? run.Paint.Stroke : null;
                    bool shows = run.Paint.Visible && style.Size > 0 && (fill is not null || stroke is not null);
                    foreach (var (text, font, advance) in pieces)
                    {
                        if (shows)
                        {
                            if (!ReferenceEquals(run.Paint, paint))
                            {
                                End(output, paint);
                                (paint, set) = (run.Paint, default);
                                output.SaveState();
                                paint.Set(output, means.Color, fill, stroke);
                                output.BeginText();
                                if (stroke is not null)
                                {
                                    output.SetTextRenderingMode(fill is null ? TextRenderingMode.Stroke : TextRenderingMode.FillAndStroke);
                                }
                            }

                            if (!ReferenceEquals(font, set.Font))
                            {
                                output.SetFont(font, style.Size);
                            }

                            if (style.LetterSpacing != set.Spacing)
                            {
                                output.SetCharacterSpacing(style.LetterSpacing);
                            }

                            set = (font, style.LetterSpacing);
                            Show(output, run, text, x, y);
                        }

                        x += advance;
                    }
                }
            }

            End(output, paint);
        }

        private static void End(ContentBuilder output, Paint? paint)
        {
            if (paint is not null)
            {
                output.EndText().RestoreState();
            }
        }

        // Glyphs are drawn y up, in user units that run y down.
        private static void Show(ContentBuilder output, Run run, string text, double x, double y)
        {
            TextStyle style = run.Paint.Text;
            double angle = run.Rotation * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
            output.SetTextMatrix(cos, sin, sin, -cos, x, y - run.Shift);
            if (style.WordSpacing == 0 || !text.Contains(' ', StringComparison.Ordinal))
            {
                output.ShowText(text);
                return;
            }

            // PDF's word spacing doesn't reach embedded fonts (ISO 32000-1, 9.3.3): what follows a space is moved instead.
            output.ShowTextWithAdjustments(text, Enumerable.Range(0, text.Length).Where(i => text[i] == ' ').Select(i => new TextAdjustment(i + 1, style.WordSpacing * 1000 / style.Size)));
        }

        // A run in the fonts that have its characters, with how far each piece goes.
        private static List<(string Text, Font Font, double Width)> Pieces(Run run, FoFontSelector selector)
        {
            TextStyle style = run.Paint.Text;
            string text = run.Characters.ToString();
            IReadOnlyList<Font> fonts = selector.SelectAll(style.Family, style.Weight, style.Italic);
            if (fonts[0].CanShow(text))
            {
                return [(text, fonts[0], Width(text, fonts[0], style))];
            }

            var pieces = new List<(string Text, Font Font)>();
            foreach (Rune character in text.EnumerateRunes())
            {
                string shown = character.ToString();
                Font? font = fonts.FirstOrDefault(f => f.CanShow(shown));
                if (font is null)
                {
                    if (Rune.GetUnicodeCategory(character) == UnicodeCategory.Format)
                    {
                        continue; // a zero-width character shows nothing
                    }

                    selector.Warn($"No font for \"{style.Family}\" has U+{character.Value:X4}; it was drawn as \"?\".");
                    (shown, font) = ("?", fonts.First(f => f.CanShow("?")));
                }

                if (pieces.Count > 0 && ReferenceEquals(pieces[^1].Font, font))
                {
                    pieces[^1] = (pieces[^1].Text + shown, font);
                }
                else
                {
                    pieces.Add((shown, font));
                }
            }

            return [.. pieces.Select(p => (p.Text, p.Font, Width(p.Text, p.Font, style)))];
        }

        private static double Width(string text, Font font, TextStyle style) =>
            font.MeasureText(text, style.Size) + (style.LetterSpacing * text.EnumerateRunes().Count()) + (style.WordSpacing * text.Count(c => c == ' '));
    }
}
