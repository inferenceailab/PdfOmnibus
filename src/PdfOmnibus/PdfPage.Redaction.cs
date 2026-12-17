using System.Globalization;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.IO;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;
using PdfOmnibus.Redaction;
using PdfOmnibus.Text;

namespace PdfOmnibus;

/// <summary>
/// Redaction marks (ISO 32000-1, 12.5.6.23): areas whose content is to be removed, shown outlined until the
/// redactions are applied. Marking removes nothing.
/// </summary>
public sealed partial class PdfPage
{
    /// <summary>Marks a rectangle of the page for redaction, (x, y) its bottom-left corner.</summary>
    public PdfAnnotation AddRedaction(double x, double y, double width, double height, RedactionOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return AddRedaction([new Quad((x, y), (x + width, y), (x + width, y + height), (x, y + height))], options);
    }

    /// <summary>Marks quadrilaterals of the page for redaction, such as the lines of a passage: one redaction for them all.</summary>
    /// <exception cref="ArgumentException">No quadrilaterals.</exception>
    public PdfAnnotation AddRedaction(IEnumerable<Quad> quads, RedactionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(quads);
        Quad[] areas = [.. quads];
        if (areas.Length == 0)
        {
            throw new ArgumentException("A redaction needs at least one quadrilateral to cover.", nameof(quads));
        }

        options ??= new RedactionOptions();
        var points = areas.SelectMany(q => new[] { q.BottomLeft, q.BottomRight, q.TopRight, q.TopLeft }).ToList();
        (double Left, double Bottom, double Right, double Top) rect = (points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y));

        // While only marked: each area outlined, its inside left as it is, so the reader sees what will go.
        var appearance = new AppearanceStream(_document);
        ContentBuilder content = appearance.Content.SaveState().SetStrokeColor(options.MarkColor).SetLineWidth(1);
        foreach (Quad q in areas)
        {
            content.MoveTo(q.BottomLeft.X, q.BottomLeft.Y).LineTo(q.BottomRight.X, q.BottomRight.Y)
                .LineTo(q.TopRight.X, q.TopRight.Y).LineTo(q.TopLeft.X, q.TopLeft.Y).ClosePath();
        }

        content.Stroke().RestoreState();

        string date = PdfFormat.Date(options.Date ?? DateTimeOffset.Now);
        var annotation = new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Redact"),
            ["Rect"] = PdfArray.FromNumbers(rect.Left, rect.Bottom, rect.Right, rect.Top),
            ["QuadPoints"] = PdfArray.FromNumbers([.. areas.SelectMany(q => new[]
            {
                q.TopLeft.X, q.TopLeft.Y, q.TopRight.X, q.TopRight.Y, q.BottomLeft.X, q.BottomLeft.Y, q.BottomRight.X, q.BottomRight.Y,
            })]),
            ["F"] = new PdfInteger((int)PdfAnnotationFlags.Print),
            ["P"] = Reference,
            ["C"] = ColorArray(options.MarkColor),
            ["M"] = PdfString.FromText(date),
            ["CreationDate"] = PdfString.FromText(date),
        };
        if (options.Fill is { } fill)
        {
            annotation["IC"] = ColorArray(fill);
        }

        if (options.OverlayText is { } overlay)
        {
            annotation["OverlayText"] = PdfString.FromText(overlay);
            annotation["Repeat"] = PdfBoolean.From(options.RepeatOverlay);
            annotation["DA"] = PdfString.FromText(FormattableString.Invariant($"/Helv {PdfFormat.Real(options.FontSize)} Tf {ColorOperator(options.TextColor)}"));
            annotation["Q"] = new PdfInteger(options.Alignment switch { TextAlignment.Center => 1, TextAlignment.Right => 2, _ => 0 });
        }

        if (options.Author is { } author)
        {
            annotation["T"] = PdfString.FromText(author);
        }

        if (options.Subject is { } subject)
        {
            annotation["Subj"] = PdfString.FromText(subject);
        }

        return Add(annotation, appearance.Finish(rect.Left - 1, rect.Bottom - 1, rect.Right + 1, rect.Top + 1));
    }

    /// <summary>
    /// Marks every place the page shows <paramref name="text"/> for redaction, found among its letters whatever the
    /// spacing between words: one redaction per place, covering each line it takes. Empty when the page doesn't show it.
    /// </summary>
    public IReadOnlyList<PdfAnnotation> MarkForRedaction(string text, RedactionOptions? options = null, StringComparison comparison = StringComparison.Ordinal) =>
        [.. FindText(text, comparison, options?.WholeLines == true).Select(lines => AddRedaction(lines, options))];

    // JBIG2 images anywhere in the file that share symbol dictionaries (/JBIG2Globals) with an image the redaction
    // cleared or removed: coded anew in place as CCITT Group 4, every pixel as it was, so the dictionaries, which hold the
    // shapes of what was redacted, are used no more and go when the file is saved (docs/research/jbig2-redaction.md,
    // section 9.3). One that can't be stays as it is, and the report says the dictionaries stay with it.
    private void RecodeSharingJbig2(RedactionContext context)
    {
        if (context.Jbig2Globals.Count == 0)
        {
            return;
        }

        foreach (var (reference, value) in Objects.Entries.ToList())
        {
            if (value is PdfStream image && Objects.Resolve<PdfName>(image.Dictionary["Subtype"])?.Value == "Image"
                && ImageRedaction.Jbig2Globals(image, Objects, masks: false).Any(context.Jbig2Globals.Contains)
                && !ImageRedaction.RecodeJbig2(image, Objects, out string? reason))
            {
                context.Report.Warn($"The JBIG2 image {reference.ObjectNumber} shares symbol dictionaries (/JBIG2Globals) with a redacted image and was kept as it was, as {reason} The dictionaries, which hold the shapes of what was redacted, stay in the file with it.");
            }
        }
    }

    /// <summary>
    /// Applies the page's redaction marks (12.5.6.23), those made here and those of other tools: what lies in their
    /// areas is removed from the page's content and from the forms it draws (glyphs, the parts of paths, the pixels
    /// of images), each area is filled with its color and overlay text, and the marks go. What the areas don't reach
    /// stays as it was, byte for byte.
    /// </summary>
    /// <returns>What was removed, what was removed whole, and what couldn't be taken apart.</returns>
    /// <remarks>
    /// A glyph goes when an area reaches the inner 80% of its box: not a neighbor whose edge it grazes, nor a glyph of
    /// the line above whose box dips into it. An image goes whole where PdfOmnibus can't read its pixels, or where viewers
    /// would show it differently (the rare codings of each format it doesn't decode, and the cases the research notes
    /// list). A lossily coded JPEG 2000 image also loses the 8 pixels around each area, where its coding left traces of
    /// what was in it; <see cref="PdfDocument.ApplyRedactions"/> takes other settings.
    /// Redaction throws if the page content or a required form cannot be decoded. In that case discard the
    /// document and reopen the original before retrying.
    /// </remarks>
    public RedactionReport ApplyRedactions() => ApplyRedactions(ImagePolicy.Default);

    // The same, with lossily coded JPEG 2000 images treated as the document's cleanup options say.
    internal RedactionReport ApplyRedactions(ImagePolicy images)
    {
        var report = new RedactionReport();
        List<PdfAnnotation> marks = [.. Annotations.Where(annotation => annotation.Subtype == "Redact")];
        if (marks.Count == 0)
        {
            return report;
        }

        var context = new RedactionContext(Objects, [.. marks.SelectMany(RedactedAreas)], report, images);
        var resources = new PageRedactionResources(this);
        bool changed = false;
        ContentRedactor Redact(byte[] content)
        {
            ContentRedactor redactor = ContentRedactor.Run(context, content, resources, Matrix.Identity);
            changed |= redactor.Changed;
            return redactor;
        }

        if (_contentStream is null)
        {
            // A page of an opened file: its own content becomes one stream; what was drawn on it here stays apart.
            ContentRedactor own = Redact(OwnContent(forRedaction: true));
            if (own.Changed)
            {
                PdfObject? before = Dictionary["Contents"];
                _document.Discard([before, .. Objects.Resolve<PdfArray>(before) ?? []]);
                var stream = new PdfStream(own.Output());
                stream.CompressFlate();
                Dictionary["Contents"] = Objects.Add(stream);
                _stamp = null;
                _underlay = null;
                _wrapped = null;
            }
        }

        if (Underlay.ToArray().Length > 0)
        {
            ContentRedactor under = Redact(Underlay.ToArray());
            if (under.Changed)
            {
                Underlay.Replace(under.Output());
            }
        }

        if (_contentStream is not null || Content.ToArray().Length > 0)
        {
            ContentRedactor drawn = Redact(Content.ToArray());
            if (drawn.Changed)
            {
                Content.Replace(drawn.Output());
            }
        }

        // The resources keep what the content uses now: a font only removed text used, an image an area covered, go.
        if (changed)
        {
            byte[][] contents = _contentStream is null ? [OwnContent(forRedaction: true), Underlay.ToArray(), Content.ToArray()] : [Underlay.ToArray(), Content.ToArray()];
            _document.Discard(ResourceUse.Prune(Objects, resources, contents));
        }

        _document.Discard(context.Replaced);
        RecodeSharingJbig2(context);

        // What else on the page showed what the areas cover: annotations in them, with their popups and replies, and
        // form fields with a widget in them; the page's thumbnail; a creator's private data (/PieceInfo, 14.5), which
        // can hold the page as it was. The structure tree stops describing what went.
        HashSet<PdfDictionary> removed = RemoveAnnotationsIn(marks, context.Areas, report);
        _document.Discard(Dictionary["Thumb"], Dictionary["PieceInfo"]);
        Dictionary.Remove("Thumb");
        Dictionary.Remove("PieceInfo");
        StructureRedaction.Apply(Objects, _document.Catalog, Dictionary, context.Mcids, removed);
        foreach (PdfAnnotation mark in marks)
        {
            DrawOverlay(mark);
        }

        report.Applied = marks.Count;
        _document.Redacted = true;
        return report;
    }

    // Removes the marks, and the annotations in the areas with their popups and replies (/IRT, 12.5.6.2); a form field
    // with a widget in an area goes whole, with its value and its other widgets. Returns what went.
    private HashSet<PdfDictionary> RemoveAnnotationsIn(List<PdfAnnotation> marks, IReadOnlyList<RedactedArea> areas, RedactionReport report)
    {
        var gone = new HashSet<PdfDictionary>(marks.Select(mark => mark.Dictionary), ReferenceEqualityComparer.Instance);
        var widgets = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<PdfAnnotation> annotations = Annotations;
        foreach (PdfAnnotation annotation in annotations)
        {
            if (annotation.Subtype is "Redact" or "Popup" || !InAreas(annotation, areas))
            {
                continue;
            }

            if (annotation.Subtype == "Widget")
            {
                widgets.Add(annotation.Dictionary);
            }
            else
            {
                gone.Add(annotation.Dictionary);
                report.AnnotationsRemoved++;
            }
        }

        for (bool more = true; more;)
        {
            more = false;
            foreach (PdfAnnotation annotation in annotations)
            {
                if (!gone.Contains(annotation.Dictionary) && Objects.Resolve<PdfDictionary>(annotation.Dictionary["IRT"]) is { } answered && gone.Contains(answered))
                {
                    gone.Add(annotation.Dictionary);
                    report.AnnotationsRemoved++;
                    more = true;
                }
            }
        }

        foreach (PdfDictionary annotation in gone.ToList())
        {
            if (Objects.Resolve<PdfDictionary>(annotation["Popup"]) is { } popup)
            {
                gone.Add(popup);
            }
        }

        RemoveAnnotations(gone);
        if (widgets.Count > 0)
        {
            List<Forms.PdfField> fields = [.. _document.Form.Fields.Where(field => field.Widgets.Any(widgets.Contains))];
            foreach (Forms.PdfField field in fields)
            {
                report.Warn($"The form field \"{field.Name}\" showed its value in a redacted area: it was removed, with its other widgets.");
                gone.UnionWith(field.Widgets);
            }

            report.FieldsRemoved += fields.Count;
            _document.Form.Remove(fields);
            RemoveAnnotations(widgets); // widgets of no field
            gone.UnionWith(widgets);
        }

        return gone;
    }

    // Whether an annotation's rectangle, or its quadrilaterals, reach an area.
    private static bool InAreas(PdfAnnotation annotation, IReadOnlyList<RedactedArea> areas)
    {
        IReadOnlyList<Quad> quads = annotation.QuadPoints;
        if (quads.Count == 0)
        {
            var (left, bottom, right, top) = annotation.Rectangle;
            quads = [new Quad((left, bottom), (right, bottom), (right, top), (left, top))];
        }

        return quads.Any(quad => areas.Any(area => area.MayMeet(quad.Left, quad.Bottom, quad.Right, quad.Top)
            && (area.Overlap([quad.BottomLeft, quad.BottomRight, quad.TopRight, quad.TopLeft]) > 1e-9
                || area.Contains(((quad.Left + quad.Right) / 2, (quad.Bottom + quad.Top) / 2)))));
    }

    // A mark's areas: its quadrilaterals, or its rectangle without them; one without area takes nothing.
    private static IEnumerable<RedactedArea> RedactedAreas(PdfAnnotation mark)
    {
        IReadOnlyList<Quad> quads = mark.QuadPoints;
        if (quads.Count == 0)
        {
            var (left, bottom, right, top) = mark.Rectangle;
            quads = [new Quad((left, bottom), (right, bottom), (right, top), (left, top))];
        }

        foreach (Quad quad in quads)
        {
            RedactedArea? area;
            try
            {
                area = new RedactedArea([quad.BottomLeft, quad.BottomRight, quad.TopRight, quad.TopLeft]);
            }
            catch (ArgumentException)
            {
                area = null;
            }

            if (area is not null)
            {
                yield return area;
            }
        }
    }

    // What shows where a mark was (12.5.6.23): its overlay form (/RO) in its rectangle, as an appearance is drawn; or
    // its areas filled with /IC and its /OverlayText written in them, in Helvetica, size and color from /DA.
    private void DrawOverlay(PdfAnnotation mark)
    {
        PdfDictionary dictionary = mark.Dictionary;
        if (Objects.Resolve<PdfStream>(dictionary["RO"]) is not null)
        {
            var overlay = new PdfDictionary
            {
                ["Rect"] = dictionary["Rect"]!,
                ["AP"] = new PdfDictionary { ["N"] = dictionary["RO"]! },
            };
            Flattening.Draw(_document, this, overlay);
            return;
        }

        Color? fill = ReadColor(Objects.Resolve<PdfArray>(dictionary["IC"]));
        string? text = Objects.Resolve<PdfString>(dictionary["OverlayText"])?.ToText();
        if (fill is null && string.IsNullOrEmpty(text))
        {
            return;
        }

        var (size, color) = OverlayStyle(Objects.Resolve<PdfString>(dictionary["DA"])?.ToText());
        int alignment = Objects.Resolve<PdfNumber>(dictionary["Q"]) is { } q ? (int)q.ToDouble() : 0;
        bool repeat = Objects.Resolve<PdfBoolean>(dictionary["Repeat"])?.Value == true;
        IReadOnlyList<Quad> quads = mark.QuadPoints;
        if (quads.Count == 0)
        {
            var (left, bottom, right, top) = mark.Rectangle;
            quads = [new Quad((left, bottom), (right, bottom), (right, top), (left, top))];
        }

        foreach (Quad quad in quads)
        {
            Content.SaveState();
            if (fill is { } background)
            {
                Content.SetFillColor(background).MoveTo(quad.BottomLeft.X, quad.BottomLeft.Y).LineTo(quad.BottomRight.X, quad.BottomRight.Y)
                    .LineTo(quad.TopRight.X, quad.TopRight.Y).LineTo(quad.TopLeft.X, quad.TopLeft.Y).ClosePath().Fill();
            }

            if (!string.IsNullOrEmpty(text))
            {
                OverlayText(quad, text, size, color, alignment, repeat);
            }

            Content.RestoreState();
        }
    }

    // The overlay text in one quadrilateral, along its bottom edge, clipped to it.
    private void OverlayText(Quad quad, string text, double size, Color color, int alignment, bool repeat)
    {
        var (ax, ay) = (quad.BottomRight.X - quad.BottomLeft.X, quad.BottomRight.Y - quad.BottomLeft.Y);
        var (bx, by) = (quad.TopLeft.X - quad.BottomLeft.X, quad.TopLeft.Y - quad.BottomLeft.Y);
        double width = Math.Sqrt((ax * ax) + (ay * ay)), height = Math.Sqrt((bx * bx) + (by * by));
        if (width < 1e-3 || height < 1e-3)
        {
            return;
        }

        (ax, ay, bx, by) = (ax / width, ay / width, bx / height, by / height);
        StandardFontMetrics metrics = StandardFontMetrics.For(StandardFont.Helvetica);
        if (size <= 0)
        {
            // Fits the area: 70% of its height, smaller when the text is wider than it.
            size = height * 0.7;
            double measured = metrics.MeasureText(text, size);
            if (!repeat && measured > width)
            {
                size *= width / measured;
            }
        }

        Content.MoveTo(quad.BottomLeft.X, quad.BottomLeft.Y).LineTo(quad.BottomRight.X, quad.BottomRight.Y)
            .LineTo(quad.TopRight.X, quad.TopRight.Y).LineTo(quad.TopLeft.X, quad.TopLeft.Y).ClosePath().Clip().EndPath();
        Content.BeginText().SetFont(StandardFont.Helvetica, size).SetFillColor(color);
        void Line(string line, double x, double y) => Content
            .SetTextMatrix(ax, ay, bx, by, quad.BottomLeft.X + (ax * x) + (bx * y), quad.BottomLeft.Y + (ay * x) + (by * y))
            .ShowText(line);

        if (!repeat)
        {
            double measured = metrics.MeasureText(text, size);
            double x = alignment switch { 1 => (width - measured) / 2, 2 => width - measured, _ => 0 };
            Line(text, x, (height - (size * 0.7)) / 2); // the capitals centered
        }
        else
        {
            string unit = text + " ";
            string line = string.Concat(Enumerable.Repeat(unit, (int)Math.Ceiling(width / Math.Max(metrics.MeasureText(unit, size), 1e-3)) + 1));
            for (double y = height - size; y > -size; y -= size * 1.2)
            {
                Line(line, 0, y);
            }
        }

        Content.EndText();
    }

    // /DA's font size and fill color (12.7.3.3): "/Helv 9 Tf 1 g"; 0 and black when it doesn't say.
    private static (double Size, Color Color) OverlayStyle(string? appearance)
    {
        string[] tokens = (appearance ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        double size = 0;
        Color color = Color.Black;
        double Number(int index) => index >= 0 && double.TryParse(tokens[index], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? Math.Clamp(value, 0, 1) : 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            switch (tokens[i])
            {
                case "Tf" when i >= 1 && double.TryParse(tokens[i - 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double tf):
                    size = Math.Max(0, tf);
                    break;
                case "g" when i >= 1:
                    color = Color.Gray(Number(i - 1));
                    break;
                case "rg" when i >= 3:
                    color = Color.Rgb(Number(i - 3), Number(i - 2), Number(i - 1));
                    break;
                case "k" when i >= 4:
                    color = Color.Cmyk(Number(i - 4), Number(i - 3), Number(i - 2), Number(i - 1));
                    break;
            }
        }

        return (size, color);
    }

    // A color array (/IC, /C): gray, RGB or CMYK by its length; none for an empty one.
    private Color? ReadColor(PdfArray? array)
    {
        double[] values = [.. (array ?? []).Select(Objects.Resolve<PdfNumber>).Select(n => Math.Clamp(n?.ToDouble() ?? 0, 0, 1))];
        return values.Length switch
        {
            1 => Color.Gray(values[0]),
            3 => Color.Rgb(values[0], values[1], values[2]),
            4 => Color.Cmyk(values[0], values[1], values[2], values[3]),
            _ => null,
        };
    }

    // The page's resources as a redactor files XObjects in them: through the page's own copy, never a shared one.
    private sealed class PageRedactionResources(PdfPage page) : IRedactionResources
    {
        public PdfDictionary? Dictionary => page.Objects.Resolve<PdfDictionary>(page.Inherited("Resources", page.Dictionary));

        public PdfDictionary? Current => Dictionary;

        public PdfName AddXObject(PdfReference xobject) => page.GetResourceName("XObject", "Rd", xobject);

        public PdfName AddProperties(PdfReference properties) => page.GetResourceName("Properties", "Rd", properties);

        public void Remove(string category, PdfName name) => page.Own(page.Own(page.Dictionary, "Resources"), category).Remove(name);

        public void Set(string category, PdfName name, PdfObject value) => page.Own(page.Own(page.Dictionary, "Resources"), category)[name] = value;
    }
}
