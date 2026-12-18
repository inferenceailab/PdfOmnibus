using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

/// <summary>
/// The document's interactive form (ISO 32000-1, 12.7): its fields, which readers fill in on the page. Get it from
/// <see cref="PdfDocument.Form"/>; it wraps the catalog's /AcroForm dictionary, so what is set here is what is saved.
/// </summary>
/// <example><code>
/// PdfDocument document = PdfDocument.Open("application.pdf");
/// ((PdfTextField)document.Form["name"]!).Value = "Ada Lovelace";
/// ((PdfCheckBox)document.Form["agree"]!).IsChecked = true;
/// document.Save("filled.pdf");
/// </code></example>
/// <remarks>
/// <para><b>Fields form a tree:</b> a field's full name joins the names on its way down with dots, as "address.city".
/// <see cref="Fields"/> lists the fields that hold values (the tree's leaves), in the order of the tree.</para>
/// <para><b>Appearances:</b> a viewer shows a field through each widget's appearance stream, not through its value.
/// Setting a text or choice value draws new appearances in the field's font (12.7.3.3); a check box or radio
/// button switches to the appearance it already has for the state. When the field's font can't show the text
/// (letters outside its encoding), Helvetica or one of the <see cref="FallbackFonts"/> draws it; when none can, the
/// widgets lose their appearance and <see cref="NeedAppearances"/> asks viewers to draw it.</para>
/// <para><b>XFA:</b> forms made with Adobe LiveCycle can hold a second, XML form, which Acrobat shows instead. It
/// is removed the first time a value is set, as other tools do, so every viewer shows the values set here.</para>
/// </remarks>
public sealed partial class PdfForm
{
    private readonly PdfDocument _document;
    private List<PdfField>? _fields;

    internal PdfForm(PdfDocument document) => _document = document;

    /// <summary>The /AcroForm dictionary, or null when the document has no form.</summary>
    public PdfDictionary? Dictionary => Objects.Resolve<PdfDictionary>(_document.Catalog["AcroForm"]);

    /// <summary>The fields that hold values, in the order of the field tree; empty without a form.</summary>
    public IReadOnlyList<PdfField> Fields => _fields ??= ReadFields();

    // The fields change when one is added: they are read again.
    private void FieldsChanged() => _fields = null;

    /// <summary>The field with this full name (as "address.city"), or null.</summary>
    public PdfField? this[string name] => Fields.FirstOrDefault(field => field.Name == name);

    /// <summary>
    /// Whether viewers should draw the fields' appearances themselves (/NeedAppearances), instead of showing the
    /// appearance streams in the file. Set when PdfOmnibus can't draw a value; most viewers honor it.
    /// </summary>
    public bool NeedAppearances
    {
        get => Objects.Resolve<PdfBoolean>(Dictionary?["NeedAppearances"])?.Value ?? false;
        set
        {
            if (Dictionary is { } form)
            {
                form["NeedAppearances"] = PdfBoolean.From(value);
            }
        }
    }

    /// <summary>
    /// Fonts for values that neither a field's own font nor Helvetica can show, such as Chinese, Japanese, Korean,
    /// Greek or Cyrillic text. The first one with a glyph for every character of the value draws it; it is embedded
    /// once a value needs it, with only the glyphs used. Empty by default: such values are then left to viewers.
    /// </summary>
    /// <example><code>
    /// PdfDocument document = PdfDocument.Open("application.pdf");
    /// document.Form.FallbackFonts.Add(new FontSource(File.ReadAllBytes("NotoSansSC-Regular.otf")));
    /// ((PdfTextField)document.Form["name"]!).Value = "李雷";
    /// </code></example>
    /// <remarks>
    /// <para>Add fonts before setting values: a value already set isn't drawn again.</para>
    /// <para>A field draws one glyph per character, left to right. Text that runs right to left or needs shaping
    /// (Hebrew, Arabic, Devanagari, Thai and other scripts of South and Southeast Asia) is still left to viewers, as
    /// is a value that no one font can show whole.</para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">Adding null.</exception>
    /// <exception cref="FormatException">Adding data that isn't an OpenType font.</exception>
    /// <exception cref="NotSupportedException">Adding a variable font with CFF2 outlines.</exception>
    /// <exception cref="InvalidOperationException">Adding a font whose license forbids embedding.</exception>
    public IList<FontSource> FallbackFonts => FallbackFontList;

    internal FallbackFontList FallbackFontList { get; } = [];

    internal PdfObjectTable Objects => _document.Objects;

    internal PdfDocument Document => _document;

    /// <summary>The form's default resources (/DR): the fonts appearances use.</summary>
    internal PdfDictionary? Resources => Objects.Resolve<PdfDictionary>(Dictionary?["DR"]);

    // What changes once a value is set: the XFA form goes, as it would show the old values (see the remarks).
    internal void ValueChanged() => Dictionary?.Remove("XFA");

    private List<PdfField> ReadFields()
    {
        var fields = new List<PdfField>();
        if (Objects.Resolve<PdfArray>(Dictionary?["Fields"]) is { } roots)
        {
            var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            foreach (PdfObject root in roots)
            {
                Collect(Objects.Resolve<PdfDictionary>(root), null, fields, seen, depth: 0);
            }
        }

        return fields;
    }

    // A field's kids are fields (they have a name, or kids of their own) or its widgets. A field without
    // field kids holds a value; one that is also a widget (a merged dictionary, 12.5.6.19) is its own widget.
    private void Collect(PdfDictionary? node, string? parentName, List<PdfField> fields, HashSet<PdfDictionary> seen, int depth)
    {
        const int MaxDepth = 64;
        if (node is null || depth > MaxDepth || !seen.Add(node))
        {
            return;
        }

        string? partial = Objects.Resolve<PdfString>(node["T"])?.ToText();
        string? name = partial is null ? parentName : parentName is null ? partial : $"{parentName}.{partial}";
        var widgets = new List<PdfDictionary>();
        var children = new List<PdfDictionary>();
        foreach (PdfObject kid in Objects.Resolve<PdfArray>(node["Kids"]) ?? [])
        {
            if (Objects.Resolve<PdfDictionary>(kid) is not { } child)
            {
                continue;
            }

            if (child.ContainsKey("T") || child.ContainsKey("Kids"))
            {
                children.Add(child);
            }
            else
            {
                widgets.Add(child);
            }
        }

        foreach (PdfDictionary child in children)
        {
            Collect(child, name, fields, seen, depth + 1);
        }

        if (children.Count > 0 && widgets.Count == 0)
        {
            return; // an inner node of the tree
        }

        if (PdfField.Create(this, node, name ?? "") is { } field)
        {
            fields.Add(field);
        }
    }
}
