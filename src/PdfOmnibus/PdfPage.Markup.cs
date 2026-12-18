using System.Text;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus;

/// <summary>
/// Markup annotations: notes, replies, free text and text markup (ISO 32000-1, 12.5.6.4 to 12.5.6.10), each with
/// its own normal appearance, so every viewer shows it the same and PDF/A accepts it. They are printed (/F Print).
/// </summary>
public sealed partial class PdfPage
{
    private const double NoteSize = 20;

    /// <summary>
    /// A note: an icon at (x, y), its bottom-left corner, that opens <paramref name="text"/> when clicked (12.5.6.4).
    /// <code>
    /// PdfAnnotation note = page.AddNote(500, 700, "Is this figure right?", new MarkupOptions { Author = "Reviewer" });
    /// </code>
    /// </summary>
    public PdfAnnotation AddNote(double x, double y, string text, MarkupOptions? options = null, PdfNoteIcon icon = PdfNoteIcon.Note)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Note(x, y, text, options ?? new MarkupOptions(), icon, inReplyTo: null);
    }

    /// <summary>A reply to a markup annotation of this page, such as a note (/IRT, 12.5.6.2): viewers show it under the one it answers.</summary>
    /// <exception cref="ArgumentException">The annotation isn't on this page, or isn't markup.</exception>
    public PdfAnnotation AddReply(PdfAnnotation to, string text, MarkupOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(text);
        if (to.Reference is null || !Annotations.Any(a => a.Reference == to.Reference) || !to.IsMarkup)
        {
            throw new ArgumentException("A reply answers a markup annotation of the same page.", nameof(to));
        }

        // On its note's spot, in its note's icon, so viewers that draw replies show one icon there.
        var (left, bottom, _, _) = to.Rectangle;
        PdfNoteIcon icon = (to.Dictionary["Name"] as PdfName)?.Value == nameof(PdfNoteIcon.Comment) ? PdfNoteIcon.Comment : PdfNoteIcon.Note;
        return Note(left, bottom, text, options ?? new MarkupOptions(), icon, to);
    }

    /// <summary>
    /// Free text: text written straight on the page in a box (12.5.6.6), wrapped at its width, with a border and,
    /// if given, a background.
    /// </summary>
    public PdfAnnotation AddFreeText(double x, double y, double width, double height, string text, MarkupOptions? options = null,
        double fontSize = 12, Color? background = null, double borderWidth = 1)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fontSize);
        ArgumentOutOfRangeException.ThrowIfNegative(borderWidth);
        options ??= new MarkupOptions();
        Color color = options.Color ?? Color.Black;
        Font font = options.Font ?? StandardFont.Helvetica;

        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content;
        if (background is { } fill)
        {
            content.SaveState().SetFillColor(fill).Rectangle(0, 0, width, height).Fill().RestoreState();
        }

        if (borderWidth > 0)
        {
            content.SaveState().SetStrokeColor(color).SetLineWidth(borderWidth)
                .Rectangle(borderWidth / 2, borderWidth / 2, width - borderWidth, height - borderWidth).Stroke().RestoreState();
        }

        double padding = borderWidth + 2, line = fontSize * 1.2;
        content.SaveState().Rectangle(padding, padding, Math.Max(0, width - (2 * padding)), Math.Max(0, height - (2 * padding))).Clip().EndPath();
        content.BeginText().SetFont(font, fontSize).SetFillColor(color);
        double baseline = height - padding - (font.Ascender * fontSize / 1000);
        foreach (string row in Wrap(text, font, fontSize, width - (2 * padding)))
        {
            content.SetTextMatrix(1, 0, 0, 1, padding, baseline).ShowText(row);
            baseline -= line;
        }

        content.EndText().RestoreState();

        PdfDictionary annotation = Markup("FreeText", (x, y, x + width, y + height), options, color, PdfAnnotationFlags.Print);
        annotation["Contents"] = PdfString.FromText(text);
        annotation["DA"] = PdfString.FromText(FormattableString.Invariant($"/Helv {PdfFormat.Real(fontSize)} Tf {ColorOperator(color)}"));
        annotation["BS"] = new PdfDictionary { ["W"] = new PdfReal(borderWidth), ["S"] = new PdfName("S") };
        if (background is { } back)
        {
            annotation["C"] = ColorArray(back); // free text's /C is its background
        }
        else
        {
            annotation.Remove("C");
        }

        return Add(annotation, appearance.Finish(0, 0, width, height));
    }

    /// <summary>Text markup over a rectangle of the page, (x, y) its bottom-left corner: one line of text.</summary>
    public PdfAnnotation AddTextMarkup(PdfTextMarkupType type, double x, double y, double width, double height, MarkupOptions? options = null) =>
        AddTextMarkup(type, [new Quad((x, y), (x + width, y), (x + width, y + height), (x, y + height))], options);

    /// <summary>
    /// Text markup over quadrilaterals of the page, one per line of text (12.5.6.10): a letter's <see cref="Letter.Box"/>,
    /// or a line's.
    /// </summary>
    /// <exception cref="ArgumentException">No quadrilaterals.</exception>
    public PdfAnnotation AddTextMarkup(PdfTextMarkupType type, IEnumerable<Quad> quads, MarkupOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(quads);
        Quad[] lines = [.. quads];
        if (lines.Length == 0)
        {
            throw new ArgumentException("Text markup needs at least one quadrilateral to cover.", nameof(quads));
        }

        options ??= new MarkupOptions();
        Color color = options.Color ?? type switch
        {
            PdfTextMarkupType.Highlight => Color.Rgb(1, 0.9, 0),
            PdfTextMarkupType.Underline => Color.Rgb(0, 0.35, 1),
            _ => Color.Rgb(0.9, 0, 0),
        };

        // Drawn where the quadrilaterals are, in page space: the bounding box is the rectangle, so no matrix is needed.
        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content;
        content.SaveState();
        if (type == PdfTextMarkupType.Highlight)
        {
            content.ApplyGraphicsState(appearance.BlendMode("Multiply")).SetFillColor(color);
            foreach (Quad q in lines)
            {
                content.MoveTo(q.BottomLeft.X, q.BottomLeft.Y).LineTo(q.BottomRight.X, q.BottomRight.Y)
                    .LineTo(q.TopRight.X, q.TopRight.Y).LineTo(q.TopLeft.X, q.TopLeft.Y).ClosePath();
            }

            content.Fill();
        }
        else
        {
            content.SetStrokeColor(color);
            foreach (Quad q in lines)
            {
                // Along the line and up it, so rotated text is marked along its own direction.
                (double X, double Y) along = Unit(q.BottomLeft, q.BottomRight), up = Unit(q.BottomLeft, q.TopLeft);
                double height = Distance(q.BottomLeft, q.TopLeft), length = Distance(q.BottomLeft, q.BottomRight);
                double width = Math.Max(0.5, height / (type == PdfTextMarkupType.Squiggly ? 18 : 14));
                content.SetLineWidth(width);
                (double X, double Y) At(double a, double u) => (q.BottomLeft.X + (along.X * a) + (up.X * u), q.BottomLeft.Y + (along.Y * a) + (up.Y * u));
                if (type == PdfTextMarkupType.StrikeOut)
                {
                    var (sx, sy) = At(0, height * 0.42);
                    var (ex, ey) = At(length, height * 0.42);
                    content.MoveTo(sx, sy).LineTo(ex, ey);
                }
                else if (type == PdfTextMarkupType.Underline)
                {
                    var (sx, sy) = At(0, (height * 0.06) + (width / 2));
                    var (ex, ey) = At(length, (height * 0.06) + (width / 2));
                    content.MoveTo(sx, sy).LineTo(ex, ey);
                }
                else
                {
                    double step = Math.Max(1, height / 8), wave = step;
                    var (sx, sy) = At(0, width);
                    content.MoveTo(sx, sy);
                    for (double a = step, k = 1; a <= length + 1e-9; a += step, k++)
                    {
                        var (px, py) = At(Math.Min(a, length), width + (k % 2 == 1 ? wave : 0));
                        content.LineTo(px, py);
                    }
                }

                content.Stroke(); // each line in its own width, as tall as its text
            }
        }

        content.RestoreState();
        var points = lines.SelectMany(q => new[] { q.BottomLeft, q.BottomRight, q.TopRight, q.TopLeft }).ToList();
        double margin = type == PdfTextMarkupType.Highlight ? 0 : 1;
        var rect = (points.Min(p => p.X) - margin, points.Min(p => p.Y) - margin, points.Max(p => p.X) + margin, points.Max(p => p.Y) + margin);
        PdfDictionary annotation = Markup(type.ToString(), rect, options, color, PdfAnnotationFlags.Print);

        // In the order viewers read them: top left, top right, bottom left, bottom right.
        annotation["QuadPoints"] = PdfArray.FromNumbers([.. lines.SelectMany(q => new[]
        {
            q.TopLeft.X, q.TopLeft.Y, q.TopRight.X, q.TopRight.Y, q.BottomLeft.X, q.BottomLeft.Y, q.BottomRight.X, q.BottomRight.Y,
        })]);
        return Add(annotation, appearance.Finish(rect.Item1, rect.Item2, rect.Item3, rect.Item4));
    }

    /// <summary>
    /// Text markup over every place the page shows <paramref name="text"/>, found among its letters
    /// (<see cref="GetLetters"/>) whatever the spacing between words: one annotation per place, covering each of its
    /// lines. Empty when the page doesn't show the text.
    /// </summary>
    public IReadOnlyList<PdfAnnotation> MarkText(PdfTextMarkupType type, string text, MarkupOptions? options = null, StringComparison comparison = StringComparison.Ordinal) =>
        [.. FindText(text, comparison).Select(lines => AddTextMarkup(type, lines, options))];

    /// <summary>
    /// Every place the page shows the text, found among its letters (<see cref="GetLetters"/>) whatever the spacing
    /// between words: for each, a quadrilateral per line it takes, from its first letter's box to its last's.
    /// </summary>
    internal List<List<Quad>> FindText(string text, StringComparison comparison, bool wholeLines = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        IReadOnlyList<Letter> letters = GetLetters();

        // The letters' text without spaces, each character knowing its letter.
        var shown = new StringBuilder();
        var owner = new List<int>();
        for (int i = 0; i < letters.Count; i++)
        {
            foreach (char c in letters[i].Text.Where(c => !char.IsWhiteSpace(c)))
            {
                shown.Append(c);
                owner.Add(i);
            }
        }

        string haystack = shown.ToString(), needle = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        var places = new List<List<Quad>>();
        List<List<Reading.Word>>? textLines = null;
        var marked = new HashSet<Letter>(ReferenceEqualityComparer.Instance); // the first letters of whole lines marked
        for (int at = haystack.IndexOf(needle, comparison); at >= 0; at = haystack.IndexOf(needle, at + needle.Length, comparison))
        {
            List<Letter> found = [.. Enumerable.Range(owner[at], owner[at + needle.Length - 1] - owner[at] + 1).Select(i => letters[i]).Where(l => !string.IsNullOrWhiteSpace(l.Text))];
            var lines = new List<List<Letter>>();
            foreach (Letter letter in found)
            {
                if (lines.Count == 0 || Math.Abs(lines[^1][^1].Y - letter.Y) > letter.FontSize / 2 || letter.X < lines[^1][^1].X - 1e-6)
                {
                    lines.Add([]);
                }

                lines[^1].Add(letter);
            }

            if (wholeLines)
            {
                // Each line the text is on, from its first letter to its last, as text extraction reads lines.
                textLines ??= Reading.TextExtraction.Lines(letters);
                lines = [.. lines
                    .Select(line => textLines.FirstOrDefault(words => words.Any(word => word.Letters.Contains(line[0]))) is { } whole
                        ? [.. whole.SelectMany(word => word.Letters)]
                        : line)
                    .Where(line => marked.Add(line[0]))];
                if (lines.Count == 0)
                {
                    continue; // its lines are marked already
                }
            }

            places.Add([.. lines.Select(line => new Quad(line[0].Box.BottomLeft, line[^1].Box.BottomRight, line[^1].Box.TopRight, line[0].Box.TopLeft))]);
        }

        return places;
    }

    private PdfAnnotation Note(double x, double y, string text, MarkupOptions options, PdfNoteIcon icon, PdfAnnotation? inReplyTo)
    {
        Color color = options.Color ?? Color.Rgb(1, 0.85, 0.1);
        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content;
        content.SaveState().SetFillColor(color).SetStrokeColor(Color.Gray(0.2)).SetLineWidth(0.8);
        if (icon == PdfNoteIcon.Comment)
        {
            content.RoundedRectangle(2, 6, 16, 12, 3).MoveTo(6, 6.4).LineTo(4.5, 2).LineTo(10, 6.4).FillAndStroke();
            content.MoveTo(5, 14).LineTo(15, 14).MoveTo(5, 11).LineTo(15, 11).MoveTo(5, 8.4).LineTo(11, 8.4).Stroke();
        }
        else
        {
            content.MoveTo(3, 1).LineTo(17, 1).LineTo(17, 15).LineTo(13, 19).LineTo(3, 19).ClosePath().FillAndStroke();
            content.MoveTo(13, 19).LineTo(13, 15).LineTo(17, 15).Stroke();
            content.MoveTo(5.5, 12).LineTo(14.5, 12).MoveTo(5.5, 9).LineTo(14.5, 9).MoveTo(5.5, 6).LineTo(14.5, 6).MoveTo(5.5, 3.5).LineTo(11, 3.5).Stroke();
        }

        content.RestoreState();
        PdfDictionary annotation = Markup("Text", (x, y, x + NoteSize, y + NoteSize), options, color,
            PdfAnnotationFlags.Print | PdfAnnotationFlags.NoZoom | PdfAnnotationFlags.NoRotate);
        annotation["Contents"] = PdfString.FromText(text);
        annotation["Name"] = new PdfName(icon.ToString());
        annotation["Open"] = PdfBoolean.False;
        if (inReplyTo is not null)
        {
            annotation["IRT"] = inReplyTo.Reference!;
        }

        PdfAnnotation added = Add(annotation, appearance.Finish(0, 0, NoteSize, NoteSize));
        if (inReplyTo is not null)
        {
            PdfAnnotation.Reply(added, inReplyTo);
        }

        return added;
    }

    // What every markup annotation has: its type and place, flags, page, color, author, subject, name, dates, opacity.
    private PdfDictionary Markup(string subtype, (double Left, double Bottom, double Right, double Top) rect, MarkupOptions options, Color color, PdfAnnotationFlags flags)
    {
        if (options.Opacity is < 0 or > 1 || double.IsNaN(options.Opacity))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Opacity, "Opacity is 0 to 1.");
        }

        string date = PdfFormat.Date(options.Date ?? DateTimeOffset.Now);
        var annotation = new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName(subtype),
            ["Rect"] = PdfArray.FromNumbers(rect.Left, rect.Bottom, rect.Right, rect.Top),
            ["F"] = new PdfInteger((int)flags),
            ["P"] = Reference,
            ["C"] = ColorArray(color),
            ["M"] = PdfString.FromText(date),
            ["CreationDate"] = PdfString.FromText(date),
        };
        if (options.Author is { } author)
        {
            annotation["T"] = PdfString.FromText(author);
        }

        if (options.Subject is { } subject)
        {
            annotation["Subj"] = PdfString.FromText(subject);
        }

        if (options.Name is { } name)
        {
            annotation["NM"] = PdfString.FromText(name);
        }

        if (options.Opacity < 1)
        {
            annotation["CA"] = new PdfReal(options.Opacity);
        }

        return annotation;
    }

    private PdfAnnotation Add(PdfDictionary annotation, PdfReference appearance)
    {
        annotation["AP"] = new PdfDictionary { ["N"] = appearance };
        PdfReference reference = _document.Objects.Add(annotation);
        AddAnnotation(reference);
        return new PdfAnnotation(annotation, reference);
    }

    private static PdfArray ColorArray(Color color) => PdfArray.FromNumbers([.. color.Components]);

    private static string ColorOperator(Color color) => string.Join(' ', color.Components.Select(value => PdfFormat.Real(value))) + color.Space switch
    {
        DeviceColorSpace.DeviceGray => " g",
        DeviceColorSpace.DeviceRgb => " rg",
        _ => " k",
    };

    private static (double X, double Y) Unit((double X, double Y) from, (double X, double Y) to)
    {
        double length = Distance(from, to);
        return length > 0 ? ((to.X - from.X) / length, (to.Y - from.Y) / length) : (1, 0);
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Y - a.Y) * (b.Y - a.Y)));

    // Lines that fit the width, broken at spaces (a word longer than the width stands alone) and at line feeds.
    private static IEnumerable<string> Wrap(string text, Font font, double size, double width)
    {
        foreach (string paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string current = "";
            foreach (string word in paragraph.Split(' '))
            {
                string candidate = current.Length == 0 ? word : current + " " + word;
                if (current.Length > 0 && font.MeasureText(candidate, size) > width)
                {
                    yield return current;
                    current = word;
                }
                else
                {
                    current = candidate;
                }
            }

            yield return current;
        }
    }
}
