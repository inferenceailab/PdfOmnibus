using PdfOmnibus.Fonts;
using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

/// <summary>Adding fields (ISO 32000-1, 12.7.3, 12.5.6.19).</summary>
/// <remarks>
/// <para><b>One dictionary for field and widget:</b> a field shown in one place is a single dictionary that is
/// both the field and its widget annotation (12.7.3.1). A radio group is a field whose buttons are its widgets.</para>
/// <para><b>Names:</b> a name with dots places the field in the tree: "address.city" goes under a field "address",
/// made if there isn't one. A name can't be used twice.</para>
/// <para><b>Appearances:</b> each new field gets its appearances at once, as filled-in fields do, so viewers show it
/// as made; text is set in Helvetica, check marks and dots in ZapfDingbats, which every viewer has.</para>
/// </remarks>
public sealed partial class PdfForm
{
    private const int Print = 4; // annotation flag: printed with the page (12.5.3)

    /// <summary>Adds a text field to the page, in the rectangle at (<paramref name="x"/>, <paramref name="y"/>).</summary>
    /// <example><code>
    /// PdfTextField name = document.Form.AddTextField("name", page, 150, 700, 200, 20);
    /// name.Value = "Ada Lovelace";
    /// </code></example>
    /// <exception cref="ArgumentException">The name is empty or taken, or the page is another document's.</exception>
    public PdfTextField AddTextField(string name, PdfPage page, double x, double y, double width, double height, PdfFieldStyle? style = null)
    {
        style ??= PdfFieldStyle.Default;
        var (dictionary, fullName) = AddField(name, page, x, y, width, height, style, "Tx", "Helv");
        var field = new PdfTextField(this, dictionary, fullName);
        field.Redraw();
        return field;
    }

    /// <summary>Adds a check box, a square of <paramref name="size"/> points, unchecked. Checked, its value is /Yes.</summary>
    /// <exception cref="ArgumentException">The name is empty or taken, or the page is another document's.</exception>
    public PdfCheckBox AddCheckBox(string name, PdfPage page, double x, double y, double size, PdfFieldStyle? style = null)
    {
        style ??= PdfFieldStyle.Default;
        var (dictionary, fullName) = AddField(name, page, x, y, size, size, style, "Btn", "ZaDb");
        ((PdfDictionary)dictionary["MK"]!)["CA"] = PdfString.FromText("4"); // ZapfDingbats' check mark, for viewers that draw it
        dictionary["V"] = new PdfName("Off");
        ButtonAppearance.Draw(this, dictionary, "Yes", style, radio: false);
        return new PdfCheckBox(this, dictionary, fullName);
    }

    /// <summary>
    /// Adds a radio group without buttons: add them with <see cref="PdfRadioGroup.AddButton"/>. None is on at first,
    /// and once one is, readers can't turn them all off.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty or taken.</exception>
    public PdfRadioGroup AddRadioGroup(string name)
    {
        var (parent, partial, fullName) = Place(name);
        var dictionary = new PdfDictionary
        {
            ["FT"] = new PdfName("Btn"),
            ["Ff"] = new PdfInteger(PdfButtonFlags.Radio | PdfButtonFlags.NoToggleToOff),
            ["T"] = PdfString.FromText(partial),
            ["V"] = new PdfName("Off"),
            ["Kids"] = new PdfArray(),
        };
        Attach(dictionary, parent);
        return new PdfRadioGroup(this, dictionary, fullName);
    }

    /// <summary>Adds a combo box: one line that opens the list of options. Nothing is chosen at first.</summary>
    /// <exception cref="ArgumentException">The name is empty or taken, or the page is another document's.</exception>
    public PdfChoiceField AddComboBox(string name, PdfPage page, double x, double y, double width, double height, IEnumerable<string> options, PdfFieldStyle? style = null) =>
        AddChoice(name, page, x, y, width, height, Options(options), style, comboBox: true);

    /// <inheritdoc cref="AddComboBox(string, PdfPage, double, double, double, double, IEnumerable{string}, PdfFieldStyle?)"/>
    public PdfChoiceField AddComboBox(string name, PdfPage page, double x, double y, double width, double height, IEnumerable<PdfChoiceOption> options, PdfFieldStyle? style = null) =>
        AddChoice(name, page, x, y, width, height, options, style, comboBox: true);

    /// <summary>Adds a list box: the options in a scrolling list. Nothing is chosen at first.</summary>
    /// <exception cref="ArgumentException">The name is empty or taken, or the page is another document's.</exception>
    public PdfChoiceField AddListBox(string name, PdfPage page, double x, double y, double width, double height, IEnumerable<string> options, PdfFieldStyle? style = null) =>
        AddChoice(name, page, x, y, width, height, Options(options), style, comboBox: false);

    /// <inheritdoc cref="AddListBox(string, PdfPage, double, double, double, double, IEnumerable{string}, PdfFieldStyle?)"/>
    public PdfChoiceField AddListBox(string name, PdfPage page, double x, double y, double width, double height, IEnumerable<PdfChoiceOption> options, PdfFieldStyle? style = null) =>
        AddChoice(name, page, x, y, width, height, options, style, comboBox: false);

    private static IEnumerable<PdfChoiceOption> Options(IEnumerable<string> options) =>
        (options ?? throw new ArgumentNullException(nameof(options))).Select(option => new PdfChoiceOption(option, option));

    private PdfChoiceField AddChoice(string name, PdfPage page, double x, double y, double width, double height, IEnumerable<PdfChoiceOption> options, PdfFieldStyle? style, bool comboBox)
    {
        ArgumentNullException.ThrowIfNull(options);
        List<PdfChoiceOption> list = [.. options];
        style ??= PdfFieldStyle.Default;
        var (dictionary, fullName) = AddField(name, page, x, y, width, height, style, "Ch", "Helv");
        dictionary["Ff"] = new PdfInteger(comboBox ? 1 << 17 : 0);
        dictionary["Opt"] = new PdfArray(list.Select(option => option.Value == option.Text
            ? PdfString.FromText(option.Value)
            : (PdfObject)new PdfArray([PdfString.FromText(option.Value), PdfString.FromText(option.Text)])));
        var field = new PdfChoiceField(this, dictionary, fullName);
        field.Redraw();
        return field;
    }

    // A field that is its own widget, on the page and in the field tree, with the style's look and font.
    private (PdfDictionary Dictionary, string FullName) AddField(string name, PdfPage page, double x, double y, double width, double height, PdfFieldStyle style, string type, string font)
    {
        ArgumentNullException.ThrowIfNull(style);
        style.Validate();
        var (parent, partial, fullName) = Place(name);
        PdfDictionary widget = NewWidget(page, x, y, width, height, style, font);
        widget["FT"] = new PdfName(type);
        widget["T"] = PdfString.FromText(partial);
        widget["Ff"] = new PdfInteger(0);
        PdfReference reference = Attach(widget, parent);
        page.AddAnnotation(reference);
        return (widget, fullName);
    }

    /// <summary>A widget annotation on the page, not yet an object: its rectangle, flags, look and /DA.</summary>
    internal PdfDictionary NewWidget(PdfPage page, double x, double y, double width, double height, PdfFieldStyle style, string font)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (page.Document != _document)
        {
            throw new ArgumentException("The page belongs to another document.", nameof(page));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        EnsureForm(); // the form, its fonts and /DA, before anything refers to them
        var widget = new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"),
            ["Subtype"] = new PdfName("Widget"),
            ["Rect"] = PdfArray.FromNumbers(x, y, x + width, y + height),
            ["P"] = page.Reference,
            ["F"] = new PdfInteger(Print),
            ["DA"] = style.DefaultAppearance(font),
        };
        style.ApplyTo(widget);
        return widget;
    }

    // Where a new field goes: under the fields its name's dots lead through, made where missing. The last part
    // must be new there.
    private (PdfReference? Parent, string Partial, string FullName) Place(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        string[] parts = name.Split('.');
        if (parts.Any(part => part.Length == 0))
        {
            throw new ArgumentException($"\"{name}\" has an empty part: names are parts joined by dots, as \"address.city\".", nameof(name));
        }

        PdfReference? parent = null;
        foreach (string part in parts[..^1])
        {
            PdfReference? node = Kids(parent).FirstOrDefault(kid => PartialName(kid) == part);
            if (node is not null && Objects.Resolve<PdfDictionary>(node) is { } existing && (existing.ContainsKey("FT") || !existing.ContainsKey("Kids")))
            {
                throw new ArgumentException($"\"{name}\" can't go under the field \"{part}\", which holds a value.", nameof(name));
            }

            parent = node ?? Attach(new PdfDictionary { ["T"] = PdfString.FromText(part), ["Kids"] = new PdfArray() }, parent);
        }

        if (Kids(parent).Any(kid => PartialName(kid) == parts[^1]))
        {
            throw new ArgumentException($"The form already has a field \"{name}\".", nameof(name));
        }

        return (parent, parts[^1], name);
    }

    /// <summary>
    /// Adds an empty signature field, shown as a box on the page, to be signed into later with
    /// <see cref="PdfDocument.Sign(Stream, Signatures.ISigner, Signatures.PdfSignatureOptions?)"/> by its name.
    /// </summary>
    /// <remarks>
    /// Prepare every signature field before a certification signature: a visible signature field added after one
    /// can show anything, signed or not (the "sneaky signature" attack), so validators such as pyHanko and PdfOmnibus
    /// flag it, while signing into a field that was there is form filling the certification can allow.
    /// </remarks>
    /// <exception cref="ArgumentException">The name is empty or taken, or the page is another document's.</exception>
    public PdfSignatureField AddSignatureField(string name, PdfPage page, double x, double y, double width, double height, PdfFieldStyle? style = null)
    {
        style ??= PdfFieldStyle.Default;
        var (dictionary, fullName) = AddField(name, page, x, y, width, height, style, "Sig", "Helv");
        dictionary.Remove("Ff");
        dictionary["F"] = new PdfInteger(Print | Locked);
        FieldAppearance.DrawSignature(this, dictionary, []);
        return new PdfSignatureField(this, dictionary, fullName);
    }

    /// <summary>
    /// Puts a signature dictionary in the signature field <see cref="Signatures.PdfSignatureOptions.FieldName"/>: an
    /// empty one the form has, else a new one, visible where the options say or invisible. Sets /SigFlags: the
    /// document has signatures, and is to be changed only by appending (12.7.2).
    /// </summary>
    /// <exception cref="ArgumentException">The name is taken by a field that isn't an empty signature field.</exception>
    internal void AddSignature(Signatures.PdfSignatureOptions options, PdfReference signature, IReadOnlyList<string> lines)
    {
        PdfDictionary field;
        if (this[options.FieldName] is { } existing)
        {
            field = existing is PdfSignatureField { IsSigned: false }
                ? existing.Dictionary
                : throw new ArgumentException($"The field {options.FieldName} is signed already, or isn't a signature field: sign into another.", nameof(options));
        }
        else
        {
            var (parent, partial, _) = Place(options.FieldName);
            PdfPage page = options.Page ?? (_document.Pages.Count > 0 ? _document.Pages[0] : throw new InvalidOperationException("A document needs a page to be signed."));
            PdfDictionary widget;
            if (options.Page is null)
            {
                EnsureForm();
                widget = new PdfDictionary
                {
                    ["Type"] = new PdfName("Annot"),
                    ["Subtype"] = new PdfName("Widget"),
                    ["Rect"] = PdfArray.FromNumbers(0, 0, 0, 0),
                    ["P"] = page.Reference,
                };
            }
            else
            {
                widget = NewWidget(page, options.X, options.Y, options.Width, options.Height, PdfFieldStyle.Default with { FontSize = 0 }, "Helv");
            }

            widget["F"] = new PdfInteger(Print | Locked);
            widget["FT"] = new PdfName("Sig");
            widget["T"] = PdfString.FromText(partial);
            PdfReference reference = Attach(widget, parent);
            page.AddAnnotation(reference);
            field = widget;
        }

        field["V"] = signature;
        EnsureForm()["SigFlags"] = new PdfInteger(3);
        foreach (PdfDictionary widget in new PdfSignatureField(this, field, options.FieldName).Widgets)
        {
            FieldAppearance.DrawSignature(this, widget, lines);
        }

        FieldsChanged();
    }

    private const int Locked = 128; // annotation flag: can't be moved or deleted (12.5.3)

    /// <summary>The reference a field's dictionary is found under in the field tree, or null.</summary>
    internal PdfReference? ReferenceOf(PdfDictionary field)
    {
        var pending = new Stack<PdfObject>(Objects.Resolve<PdfArray>(Dictionary?["Fields"]) ?? []);
        var seen = new HashSet<PdfReference>();
        while (pending.TryPop(out PdfObject? item))
        {
            if (item is not PdfReference reference || !seen.Add(reference) || Objects.Resolve<PdfDictionary>(reference) is not { } node)
            {
                continue;
            }

            if (ReferenceEquals(node, field))
            {
                return reference;
            }

            foreach (PdfObject kid in Objects.Resolve<PdfArray>(node["Kids"]) ?? [])
            {
                pending.Push(kid);
            }
        }

        return null;
    }

    private IEnumerable<PdfReference> Kids(PdfReference? parent) =>
        (Objects.Resolve<PdfArray>(parent is null ? EnsureForm()["Fields"] : ((PdfDictionary)Objects.Resolve(parent))["Kids"]) ?? []).OfType<PdfReference>();

    private string? PartialName(PdfReference field) => Objects.Resolve<PdfString>(Objects.Resolve<PdfDictionary>(field)?["T"])?.ToText();

    // Makes the field an object, listed under its parent (or in /Fields), and returns its reference.
    private PdfReference Attach(PdfDictionary field, PdfReference? parent)
    {
        PdfReference reference = Objects.Add(field);
        if (parent is not null)
        {
            field["Parent"] = parent;
        }

        PdfDictionary owner = parent is null ? EnsureForm() : (PdfDictionary)Objects.Resolve(parent);
        PdfName key = parent is null ? "Fields" : "Kids";
        PdfArray list = Objects.Resolve<PdfArray>(owner[key]) ?? owner.GetOrAddArray(key);
        list.Add(reference);
        FieldsChanged();
        return reference;
    }

    // The /AcroForm dictionary, made if the document has none: an empty field list, Helvetica and ZapfDingbats in
    // its resources, and Helvetica as the default appearance (12.7.2).
    private PdfDictionary EnsureForm()
    {
        PdfDictionary form = Dictionary ?? AddForm();
        PdfDictionary resources = Objects.Resolve<PdfDictionary>(form["DR"]) ?? (PdfDictionary)(form["DR"] = new PdfDictionary());
        PdfDictionary fonts = Objects.Resolve<PdfDictionary>(resources["Font"]) ?? (PdfDictionary)(resources["Font"] = new PdfDictionary());
        if (!fonts.ContainsKey("Helv"))
        {
            fonts["Helv"] = _document.GetFontReference(StandardFont.Helvetica);
        }

        if (!fonts.ContainsKey("ZaDb"))
        {
            fonts["ZaDb"] = _document.GetFontReference(StandardFont.ZapfDingbats);
        }

        return form;
    }

    private PdfDictionary AddForm()
    {
        var form = new PdfDictionary
        {
            ["Fields"] = new PdfArray(),
            ["DA"] = PdfString.FromText("/Helv 0 Tf 0 g"),
        };
        _document.Catalog["AcroForm"] = Objects.Add(form);
        return form;
    }
}
