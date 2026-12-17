using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

/// <summary>
/// A form field that holds a value (ISO 32000-1, 12.7.3): a text field, a check box, a radio group, a combo or list
/// box, a push button or a signature field. It wraps the field's dictionary and the widgets that show it on pages.
/// </summary>
/// <remarks>Entries a field doesn't have itself (its type, flags, value) come from its ancestors in the field tree (12.7.3.1).</remarks>
public abstract class PdfField
{
    private protected PdfField(PdfForm form, PdfDictionary dictionary, string name)
    {
        Form = form;
        Dictionary = dictionary;
        Name = name;
    }

    /// <summary>The field's dictionary.</summary>
    public PdfDictionary Dictionary { get; }

    /// <summary>The full name: the partial names from the root of the field tree, joined by dots, as "address.city".</summary>
    public string Name { get; }

    /// <summary>The name for people (/TU): what a viewer shows as the field's tooltip, or null.</summary>
    public string? Tooltip
    {
        get => Objects.Resolve<PdfString>(Inherited("TU"))?.ToText();
        set => Set("TU", value is null ? null : PdfString.FromText(value));
    }

    /// <summary>The field's flags (/Ff, Tables 221, 226, 228 and 230).</summary>
    public int Flags => (int)(Objects.Resolve<PdfInteger>(Inherited("Ff"))?.Value ?? 0);

    /// <summary>Whether readers may not change the value. PdfOmnibus still may.</summary>
    public bool IsReadOnly
    {
        get => (Flags & 1) != 0;
        set => SetFlag(1, value);
    }

    /// <summary>Whether the value must be filled in before the form is submitted.</summary>
    public bool IsRequired
    {
        get => (Flags & 2) != 0;
        set => SetFlag(2, value);
    }

    /// <summary>
    /// The widget annotations that show the field on pages: one for most fields, one per button of a radio group.
    /// They are the field's kids that aren't fields, or the field itself when it is its own widget (12.7.3.1).
    /// </summary>
    internal IReadOnlyList<PdfDictionary> Widgets
    {
        get
        {
            List<PdfDictionary> widgets = [.. (Objects.Resolve<PdfArray>(Dictionary["Kids"]) ?? []).Select(Objects.Resolve<PdfDictionary>).OfType<PdfDictionary>()
                .Where(kid => !kid.ContainsKey("T") && !kid.ContainsKey("Kids"))];
            if (widgets.Count == 0 && Objects.Resolve<PdfName>(Dictionary["Subtype"])?.Value == "Widget")
            {
                widgets.Add(Dictionary);
            }

            return widgets;
        }
    }

    /// <summary>Sets or clears flags on the field itself, starting from the ones it has or inherits.</summary>
    private protected void SetFlag(int bits, bool on) =>
        Dictionary["Ff"] = new PdfInteger(on ? Flags | bits : Flags & ~bits);

    private protected void Set(PdfName key, PdfObject? value)
    {
        if (value is null)
        {
            Dictionary.Remove(key);
        }
        else
        {
            Dictionary[key] = value;
        }
    }

    internal PdfForm Form { get; }

    private protected PdfObjectTable Objects => Form.Objects;

    // The type of a field that holds a value comes from /FT and the flags (12.7.4 to 12.7.5).
    internal static PdfField? Create(PdfForm form, PdfDictionary dictionary, string name)
    {
        string? type = form.Objects.Resolve<PdfName>(Inherited(form.Objects, dictionary, "FT"))?.Value;
        int flags = (int)(form.Objects.Resolve<PdfInteger>(Inherited(form.Objects, dictionary, "Ff"))?.Value ?? 0);
        return type switch
        {
            "Tx" => new PdfTextField(form, dictionary, name),
            "Btn" when (flags & PdfButtonFlags.PushButton) != 0 => new PdfPushButton(form, dictionary, name),
            "Btn" when (flags & PdfButtonFlags.Radio) != 0 => new PdfRadioGroup(form, dictionary, name),
            "Btn" => new PdfCheckBox(form, dictionary, name),
            "Ch" => new PdfChoiceField(form, dictionary, name),
            "Sig" => new PdfSignatureField(form, dictionary, name),
            _ => null,
        };
    }

    /// <summary>The entry as the field has it, or as its nearest ancestor does.</summary>
    private protected PdfObject? Inherited(PdfName key) => Inherited(Objects, Dictionary, key);

    private static PdfObject? Inherited(PdfObjectTable objects, PdfDictionary field, PdfName key)
    {
        const int MaxDepth = 64;
        PdfDictionary? node = field;
        for (int depth = 0; node is not null && depth < MaxDepth; depth++)
        {
            if (node[key] is { } value and not PdfNull)
            {
                return value;
            }

            node = objects.Resolve<PdfDictionary>(node["Parent"]);
        }

        return null;
    }

    /// <summary>
    /// The value entry's owner: the field itself. A value goes on the field even when an ancestor held the old
    /// one, so siblings keep theirs.
    /// </summary>
    private protected void SetValue(PdfObject? value)
    {
        if (value is null)
        {
            Dictionary.Remove("V");
        }
        else
        {
            Dictionary["V"] = value;
        }

        Form.ValueChanged();
    }

    private protected PdfObject? RawValue => Objects.Resolve<PdfObject>(Inherited("V"));

    /// <summary>
    /// Whether a widget has something to show: for a check box or radio button, its "on" state; for another field, a
    /// value. A push button has no value, and a signature shows only what its appearance draws.
    /// </summary>
    internal bool Shows(PdfDictionary widget) => this switch
    {
        PdfPushButton or PdfSignatureField => false,
        PdfCheckBox or PdfRadioGroup => (Objects.Resolve<PdfName>(widget["AS"]) ?? RawValue as PdfName) is { Value: not "Off" },
        _ => RawValue switch
        {
            null or PdfNull => false,
            PdfString text => text.Bytes.Length > 0,
            PdfStream stream => stream.Data.Length > 0,
            PdfArray array => array.Count > 0,
            _ => true,
        },
    };

    /// <summary>A widget's normal appearances (/AP /N): for a button, one stream per state.</summary>
    private protected PdfDictionary? NormalAppearances(PdfDictionary widget) =>
        Objects.Resolve<PdfDictionary>(Objects.Resolve<PdfDictionary>(widget["AP"])?["N"]);

    /// <summary>The name of a button widget's "on" state: its normal appearance other than /Off.</summary>
    private protected string? OnState(PdfDictionary widget) =>
        NormalAppearances(widget)?.Select(entry => entry.Key.Value).FirstOrDefault(state => state != "Off");

    /// <summary>Draws the text widgets anew for the value set. See <see cref="PdfForm"/> on what happens when they can't be.</summary>
    private protected void DrawWidgets(Func<PdfDictionary, FieldAppearance.Text> text)
    {
        bool drawn = true;
        foreach (PdfDictionary widget in Widgets)
        {
            drawn &= FieldAppearance.Draw(this, widget, text(widget));
        }

        if (!drawn)
        {
            Form.NeedAppearances = true;
        }
    }

    /// <summary>A widget's default appearance string (/DA): its own, the field's or an ancestor's, or the form's.</summary>
    internal string DefaultAppearance(PdfDictionary widget) =>
        (Objects.Resolve<PdfString>(widget["DA"]) ?? Objects.Resolve<PdfString>(Inherited("DA")) ?? Objects.Resolve<PdfString>(Form.Dictionary?["DA"]))?.ToText()
        ?? "/Helv 0 Tf 0 g";

    /// <summary>How text is placed: 0 left, 1 centered, 2 right (/Q).</summary>
    internal int WidgetAlignment(PdfDictionary widget) =>
        (int)(Objects.Resolve<PdfInteger>(widget["Q"] ?? Inherited("Q") ?? Form.Dictionary?["Q"])?.Value ?? 0);

    /// <inheritdoc/>
    public override string ToString() => $"{GetType().Name} {Name}";
}

internal static class PdfButtonFlags
{
    public const int NoToggleToOff = 1 << 14;
    public const int Radio = 1 << 15;
    public const int PushButton = 1 << 16;
}

/// <summary>A text field (12.7.4.3): one line, several lines, a password, or a row of single-character cells (comb).</summary>
public sealed class PdfTextField : PdfField
{
    internal PdfTextField(PdfForm form, PdfDictionary dictionary, string name)
        : base(form, dictionary, name)
    {
    }

    /// <summary>
    /// The text, "" when empty. Setting it draws the field anew, as the remarks of <see cref="PdfForm"/> say.
    /// A rich text value (/RV) goes, as it would contradict the new text.
    /// </summary>
    /// <exception cref="ArgumentException">Longer than <see cref="MaxLength"/>.</exception>
    public string Value
    {
        get => RawValue switch
        {
            PdfString text => text.ToText(),
            PdfStream stream => System.Text.Encoding.UTF8.GetString(stream.GetDecodedData()), // 12.7.3.4: text may come in a stream
            _ => "",
        };
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (MaxLength is int max && value.Length > max)
            {
                throw new ArgumentException($"The field {Name} takes at most {max} characters.", nameof(value));
            }

            SetValue(PdfString.FromText(value));
            Dictionary.Remove("RV");
            Redraw();
        }
    }

    /// <summary>The most characters the field takes (/MaxLen), or null for no limit.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to 0 or less.</exception>
    public int? MaxLength
    {
        get => Objects.Resolve<PdfInteger>(Inherited("MaxLen")) is { Value: > 0 and <= int.MaxValue } max ? (int)max.Value : null;
        set
        {
            if (value is int max)
            {
                ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max, nameof(value));
            }

            Set("MaxLen", value is int length ? new PdfInteger(length) : null);
            Redraw();
        }
    }

    /// <summary>Whether the text may run over several lines.</summary>
    public bool IsMultiline
    {
        get => (Flags & Multiline) != 0;
        set => SetFlagAndRedraw(Multiline, value);
    }

    /// <summary>Whether the text is a password: viewers show asterisks, and so do the appearances PdfOmnibus draws.</summary>
    public bool IsPassword
    {
        get => (Flags & Password) != 0;
        set => SetFlagAndRedraw(Password, value);
    }

    /// <summary>
    /// Whether the field is a row of <see cref="MaxLength"/> cells, one character in each. It takes a maximum
    /// length, and isn't multi-line or a password (12.7.4.3).
    /// </summary>
    /// <exception cref="InvalidOperationException">Set without a <see cref="MaxLength"/>.</exception>
    public bool IsComb
    {
        get => (Flags & Comb) != 0 && MaxLength is not null && !IsMultiline && !IsPassword;
        set
        {
            if (value && MaxLength is null)
            {
                throw new InvalidOperationException($"A comb field needs a maximum length: set MaxLength of {Name} first.");
            }

            SetFlagAndRedraw(Comb, value);
        }
    }

    /// <summary>Where the text sits in the field (/Q): left, center or right.</summary>
    /// <exception cref="ArgumentException">An alignment other than left, center and right.</exception>
    public Text.TextAlignment Alignment
    {
        get => Objects.Resolve<PdfInteger>(Inherited("Q"))?.Value switch
        {
            1 => Text.TextAlignment.Center,
            2 => Text.TextAlignment.Right,
            _ => Text.TextAlignment.Left,
        };
        set
        {
            Dictionary["Q"] = new PdfInteger(value switch
            {
                Text.TextAlignment.Left => 0,
                Text.TextAlignment.Center => 1,
                Text.TextAlignment.Right => 2,
                _ => throw new ArgumentException("A text field is aligned left, center or right.", nameof(value)),
            });
            foreach (PdfDictionary widget in Widgets.Where(w => w != Dictionary))
            {
                widget.Remove("Q"); // a widget's own alignment would win
            }

            Redraw();
        }
    }

    private const int Multiline = 1 << 12, Password = 1 << 13, Comb = 1 << 24;

    private void SetFlagAndRedraw(int bit, bool on)
    {
        SetFlag(bit, on);
        Redraw();
    }

    // The widgets drawn for the value: asterisks for a password, cells for a comb field.
    internal void Redraw()
    {
        string value = Value;
        DrawWidgets(_ => new FieldAppearance.Text(IsPassword ? new string('*', value.Length) : value, IsMultiline, IsComb ? MaxLength : null));
    }
}

/// <summary>A check box (12.7.4.2.3): on or off. Its "on" state has a name of the form's choosing, often /Yes.</summary>
public sealed class PdfCheckBox : PdfField
{
    internal PdfCheckBox(PdfForm form, PdfDictionary dictionary, string name)
        : base(form, dictionary, name)
    {
    }

    /// <summary>The name of the "on" state: what the value is when the box is checked.</summary>
    public string OnValue => Widgets.Select(OnState).FirstOrDefault(state => state is not null) ?? "Yes";

    /// <summary>Whether the box is checked. Setting it sets the value and switches every widget to the state's appearance.</summary>
    public bool IsChecked
    {
        get => RawValue is PdfName { Value: not "Off" };
        set
        {
            string state = value ? OnValue : "Off";
            SetValue(new PdfName(state));
            foreach (PdfDictionary widget in Widgets)
            {
                widget["AS"] = new PdfName(value && NormalAppearances(widget)?.ContainsKey(state) != false ? state : "Off");
            }
        }
    }
}

/// <summary>
/// A group of radio buttons (12.7.4.2.4): at most one is on, and the group's value is that button's state name.
/// </summary>
public sealed class PdfRadioGroup : PdfField
{
    internal PdfRadioGroup(PdfForm form, PdfDictionary dictionary, string name)
        : base(form, dictionary, name)
    {
    }

    /// <summary>
    /// The buttons' values, in the order of their widgets: their "on" state names, or, when the group has /Opt,
    /// the export values it lists for them.
    /// </summary>
    public IReadOnlyList<string> Options => [.. Widgets.Select(OnState).OfType<string>().Select(Export).Distinct()];

    /// <summary>
    /// The value of the button that is on, or null when none is. Setting it turns that button on and the others
    /// off; null turns them all off.
    /// </summary>
    /// <exception cref="ArgumentException">Not one of the <see cref="Options"/>.</exception>
    public string? Value
    {
        get => RawValue is PdfName { Value: not "Off" } state ? Export(state.Value) : null;
        set
        {
            string? state = value is null ? null : StateOf(value) ?? throw new ArgumentException(
                $"The radio group {Name} has no button {value}. Its buttons are {string.Join(", ", Options)}.", nameof(value));
            SetValue(new PdfName(state ?? "Off"));
            foreach (PdfDictionary widget in Widgets)
            {
                widget["AS"] = new PdfName(state is not null && OnState(widget) == state ? state : "Off");
            }
        }
    }

    // With /Opt, the state names are the buttons' indexes and /Opt holds what they stand for (12.7.4.2.4).
    private string Export(string state) =>
        int.TryParse(state, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index)
            && Objects.Resolve<PdfArray>(Inherited("Opt")) is { } options && index < options.Count && Objects.Resolve<PdfString>(options[index]) is { } text
            ? text.ToText()
            : state;

    private string? StateOf(string value) => Widgets.Select(OnState).OfType<string>().FirstOrDefault(state => Export(state) == value);

    /// <summary>
    /// Adds a button to the group: a circle <paramref name="size"/> points across on the page, standing for
    /// <paramref name="value"/>, off. Each button of a group has a value of its own.
    /// </summary>
    /// <example><code>
    /// PdfRadioGroup size = document.Form.AddRadioGroup("size");
    /// size.AddButton(page, 150, 600, 14, "small");
    /// size.AddButton(page, 200, 600, 14, "large");
    /// size.Value = "small";
    /// </code></example>
    /// <exception cref="ArgumentException">The value is empty, "Off" or another button's, or the page is another document's.</exception>
    public void AddButton(PdfPage page, double x, double y, double size, string value, PdfFieldStyle? style = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        if (value == "Off" || StateOf(value) is not null)
        {
            throw new ArgumentException($"The radio group {Name} already has a button {value}, or the value is Off, which means none.", nameof(value));
        }

        style ??= PdfFieldStyle.Default;
        style.Validate();
        PdfDictionary widget = Form.NewWidget(page, x, y, size, size, style, "ZaDb");
        ((PdfDictionary)widget["MK"]!)["CA"] = PdfString.FromText("l"); // ZapfDingbats' dot, for viewers that draw it
        ButtonAppearance.Draw(Form, widget, value, style, radio: true);
        widget["Parent"] = Reference;
        PdfReference reference = Objects.Add(widget);
        (Objects.Resolve<PdfArray>(Dictionary["Kids"]) ?? Dictionary.GetOrAddArray("Kids")).Add(reference);
        page.AddAnnotation(reference);
    }

    // The group's own object: the parent its buttons point to.
    private PdfReference Reference =>
        Widgets.Select(widget => widget["Parent"]).OfType<PdfReference>().FirstOrDefault() ?? Form.ReferenceOf(Dictionary)
        ?? throw new InvalidOperationException($"The radio group {Name} isn't an object of the document.");
}

/// <summary>A push button (12.7.4.2.2): it does something when clicked, and holds no value.</summary>
public sealed class PdfPushButton : PdfField
{
    internal PdfPushButton(PdfForm form, PdfDictionary dictionary, string name)
        : base(form, dictionary, name)
    {
    }
}

/// <summary>A signature field (12.7.4.5): where a digital signature goes.</summary>
public sealed class PdfSignatureField : PdfField
{
    internal PdfSignatureField(PdfForm form, PdfDictionary dictionary, string name)
        : base(form, dictionary, name)
    {
    }

    /// <summary>Whether the field holds a signature.</summary>
    public bool IsSigned => RawValue is PdfDictionary;
}
