using PdfOmnibus.Annotations;
using PdfOmnibus.Objects;

namespace PdfOmnibus;

public sealed partial class PdfPage
{
    /// <summary>
    /// Flattens the page's annotations: draws each one's normal appearance into the page's content, where it showed,
    /// and removes it, so it can't be changed and every viewer prints it alike. Hidden annotations and those that
    /// don't print are removed without being drawn; a removed annotation's popup goes with it. An annotation without
    /// an appearance stays: there is nothing to draw it from, and removing it would lose it.
    /// </summary>
    /// <param name="subtypes">
    /// The types to flatten, such as "Highlight" or "Stamp"; none for every type but links, which stay to be clicked, and
    /// redaction marks, which apply as redactions, not as drawings.
    /// Form fields' widgets are flattened through <see cref="Forms.PdfForm.Flatten(string[])"/>.
    /// </param>
    /// <returns>How many annotations were drawn into the page.</returns>
    public int FlattenAnnotations(params string[] subtypes)
    {
        ArgumentNullException.ThrowIfNull(subtypes);
        var chosen = new HashSet<string>(subtypes, StringComparer.Ordinal);
        if (chosen.Contains("Widget"))
        {
            throw new ArgumentException("Widgets belong to form fields: flatten them with document.Form.Flatten().", nameof(subtypes));
        }

        int drawn = 0;
        var removed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (PdfAnnotation annotation in Annotations)
        {
            string subtype = annotation.Subtype;
            bool flatten = chosen.Count == 0 ? subtype is not ("Link" or "Widget" or "Popup" or "Redact") : chosen.Contains(subtype) && subtype != "Popup";
            if (!flatten)
            {
                continue;
            }

            Flattening.Outcome outcome = Flattening.Draw(_document, this, annotation.Dictionary);
            if (outcome == Flattening.Outcome.NoAppearance)
            {
                continue;
            }

            drawn += outcome == Flattening.Outcome.Drawn ? 1 : 0;
            removed.Add(annotation.Dictionary);
            if (Objects.Resolve<PdfDictionary>(annotation.Dictionary["Popup"]) is { } popup)
            {
                removed.Add(popup);
            }
        }

        RemoveAnnotations(removed);
        return drawn;
    }

    /// <summary>Takes annotations off the page's /Annots, the array itself when it is left empty.</summary>
    internal void RemoveAnnotations(ISet<PdfDictionary> annotations)
    {
        if (annotations.Count == 0 || Objects.Resolve<PdfArray>(Dictionary["Annots"]) is not { } array)
        {
            return;
        }

        var gone = new List<PdfObject>();
        for (int i = array.Count - 1; i >= 0; i--)
        {
            if (Objects.Resolve<PdfDictionary>(array[i]) is { } entry && annotations.Contains(entry))
            {
                gone.Add(array[i]);
                array.RemoveAt(i);
            }
        }

        _document.Discard(gone);
        if (array.Count == 0)
        {
            _document.Discard(Dictionary["Annots"]);
            Dictionary.Remove("Annots");
        }
    }
}
