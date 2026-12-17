using PdfOmnibus.Annotations;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

public sealed partial class PdfForm
{
    /// <summary>
    /// Flattens form fields: draws each widget's appearance, as the field's value shows it, into its page's content, and
    /// removes the fields and their widgets, so the values can't be changed and every viewer prints them alike. With
    /// no names, every field but signature fields (a signature would no longer check out); the form itself goes when
    /// no field is left. Widgets that are hidden, don't print or show nothing, such as a box that isn't checked, are
    /// removed without being drawn. A field stays editable if a printable widget needs the viewer to draw its value.
    /// </summary>
    /// <param name="names">The fields' full names, such as "address.city"; none for all but signature fields.</param>
    /// <returns>How many widgets were drawn into their pages.</returns>
    /// <exception cref="ArgumentException">A name the form has no field for.</exception>
    public int Flatten(params string[] names)
    {
        ArgumentNullException.ThrowIfNull(names);
        List<PdfField> fields = names.Length == 0
            ? [.. Fields.Where(field => field is not PdfSignatureField)]
            : [.. names.Select(name => this[name] ?? throw new ArgumentException($"The form has no field \"{name}\".", nameof(names)))];
        if (fields.Count == 0)
        {
            return 0;
        }

        // Text fields drawn by viewers (/NeedAppearances) get appearances first, so they show their values.
        if (NeedAppearances)
        {
            foreach (PdfTextField text in fields.OfType<PdfTextField>())
            {
                text.Redraw();
            }
        }

        // A field's widgets share one value (12.7.3). Keep the whole field if one of them needs a viewer to show it. One
        // without an appearance because there is nothing to show, as most boxes that are off, needs none.
        fields.RemoveAll(field => field.Widgets.Any(widget => field.Shows(widget) && !Flattening.CanFlatten(_document, widget)));
        int drawn = 0;
        var widgets = new HashSet<PdfDictionary>(fields.SelectMany(field => field.Widgets), ReferenceEqualityComparer.Instance);
        foreach (PdfPage page in _document.Pages)
        {
            var onPage = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (PdfObject entry in Objects.Resolve<PdfArray>(page.Dictionary["Annots"]) ?? [])
            {
                if (Objects.Resolve<PdfDictionary>(entry) is { } widget && widgets.Contains(widget))
                {
                    drawn += Flattening.Draw(_document, page, widget) == Flattening.Outcome.Drawn ? 1 : 0;
                    onPage.Add(widget);
                }
            }

            page.RemoveAnnotations(onPage);
        }

        foreach (PdfField field in fields)
        {
            Remove(field.Dictionary);
        }

        if (Dictionary is { } form && (Objects.Resolve<PdfArray>(form["Fields"])?.Count ?? 0) == 0)
        {
            _document.Discard(_document.Catalog["AcroForm"]);
            _document.Catalog.Remove("AcroForm");
        }

        FieldsChanged();
        return drawn;
    }

    /// <summary>
    /// Removes fields with their widgets, drawing nothing: for redaction, when a widget showed a value in a redacted
    /// area. The form goes when no field is left; an XFA form, which would show the values again, goes at once.
    /// </summary>
    internal void Remove(IReadOnlyCollection<PdfField> fields)
    {
        if (fields.Count == 0)
        {
            return;
        }

        var widgets = new HashSet<PdfDictionary>(fields.SelectMany(field => field.Widgets), ReferenceEqualityComparer.Instance);
        foreach (PdfPage page in _document.Pages)
        {
            page.RemoveAnnotations(widgets);
        }

        foreach (PdfField field in fields)
        {
            Remove(field.Dictionary);
        }

        ValueChanged();
        if (Dictionary is { } form && (Objects.Resolve<PdfArray>(form["Fields"])?.Count ?? 0) == 0)
        {
            _document.Discard(_document.Catalog["AcroForm"]);
            _document.Catalog.Remove("AcroForm");
        }

        FieldsChanged();
    }

    // Detach widgets of removed pages (12.5.6.19). The pages' /Annots say where a widget shows; its /P is optional, and
    // can be out of date, so it counts only for a widget no page lists.
    internal void RemovePages(IReadOnlyList<PdfPage> pages)
    {
        if (pages.Count == 0 || Dictionary is null)
        {
            return;
        }

        var removed = new HashSet<PdfDictionary>(pages.Select(page => page.Dictionary), ReferenceEqualityComparer.Instance);
        HashSet<PdfDictionary> Listed(IEnumerable<PdfPage> on) => new(on.SelectMany(page => page.Annotations).Select(a => a.Dictionary), ReferenceEqualityComparer.Instance);
        HashSet<PdfDictionary> leaving = Listed(pages), staying = Listed(_document.Pages);
        bool OnRemovedPage(PdfDictionary widget) => !staying.Contains(widget)
            && (leaving.Contains(widget) || (Objects.Resolve<PdfDictionary>(widget["P"]) is { } page && removed.Contains(page)));

        var gone = new List<PdfField>();
        foreach (PdfField field in Fields)
        {
            IReadOnlyList<PdfDictionary> widgets = field.Widgets;
            if (!widgets.Any(OnRemovedPage))
            {
                continue;
            }

            // A field can have widgets of its own next to fields below it, which may show on pages that stay.
            var kids = Objects.Resolve<PdfArray>(field.Dictionary["Kids"]);
            bool hasFields = kids?.Select(Objects.Resolve<PdfDictionary>).Any(kid => kid is not null && !widgets.Contains(kid)) == true;
            if (!hasFields && widgets.All(OnRemovedPage))
            {
                gone.Add(field);
            }
            else if (kids is not null)
            {
                for (int i = kids.Count - 1; i >= 0; i--)
                {
                    if (Objects.Resolve<PdfDictionary>(kids[i]) is { } widget && widgets.Contains(widget) && OnRemovedPage(widget))
                    {
                        _document.Discard(kids[i]);
                        kids.RemoveAt(i);
                    }
                }

                if (field is PdfRadioGroup radio && radio.Value is { } value && !radio.Options.Contains(value))
                {
                    radio.Value = null;
                }
            }
        }

        FieldsChanged();
        Remove(gone);
    }

    // Takes a field out of its parent's /Kids, or the form's /Fields; a parent left without kids goes too.
    private void Remove(PdfDictionary field)
    {
        // The calculation order also holds references to fields (12.7.2).
        if (Objects.Resolve<PdfArray>(Dictionary?["CO"]) is { } order)
        {
            for (int i = order.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(Objects.Resolve<PdfDictionary>(order[i]), field))
                {
                    order.RemoveAt(i);
                }
            }
        }

        PdfDictionary? parent = Objects.Resolve<PdfDictionary>(field["Parent"]);
        PdfArray? siblings = parent is not null ? Objects.Resolve<PdfArray>(parent["Kids"]) : Objects.Resolve<PdfArray>(Dictionary?["Fields"]);
        if (siblings is null)
        {
            return;
        }

        for (int i = siblings.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(Objects.Resolve<PdfDictionary>(siblings[i]), field))
            {
                _document.Discard(siblings[i]);
                siblings.RemoveAt(i);
            }
        }

        if (parent is not null && siblings.Count == 0)
        {
            Remove(parent);
        }
    }
}
