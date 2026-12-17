using PdfOmnibus.Objects;

namespace PdfOmnibus.Forms;

/// <summary>An option of a combo or list box: the value the form submits, and the text it shows (the same, often).</summary>
public sealed record PdfChoiceOption(string Value, string Text);

/// <summary>
/// A combo box (one line that opens a list, perhaps also taking text of its own) or a list box (a scrolling list,
/// perhaps allowing several choices) (12.7.4.4).
/// </summary>
public sealed class PdfChoiceField : PdfField
{
    internal PdfChoiceField(PdfForm form, PdfDictionary dictionary, string name)
        : base(form, dictionary, name)
    {
    }

    /// <summary>Whether this is a combo box; otherwise it is a list box.</summary>
    public bool IsComboBox => (Flags & (1 << 17)) != 0;

    /// <summary>Whether a combo box also takes text that isn't one of its options.</summary>
    /// <exception cref="InvalidOperationException">Set on a list box.</exception>
    public bool IsEditable
    {
        get => IsComboBox && (Flags & Edit) != 0;
        set => SetFlag(IsComboBox || !value ? Edit : throw new InvalidOperationException($"{Name} is a list box: only combo boxes take text of their own."), value);
    }

    /// <summary>Whether a list box allows several choices at once.</summary>
    /// <exception cref="InvalidOperationException">Set on a combo box.</exception>
    public bool IsMultiSelect
    {
        get => !IsComboBox && (Flags & MultiSelect) != 0;
        set => SetFlag(!IsComboBox || !value ? MultiSelect : throw new InvalidOperationException($"{Name} is a combo box: only list boxes allow several choices."), value);
    }

    private const int Edit = 1 << 18, MultiSelect = 1 << 21;

    /// <summary>The options (/Opt): each a string, or a pair of the value to submit and the text to show.</summary>
    public IReadOnlyList<PdfChoiceOption> Options => [.. (Objects.Resolve<PdfArray>(Dictionary["Opt"] ?? Inherited("Opt")) ?? []).Select(Option).OfType<PdfChoiceOption>()];

    /// <summary>The value chosen (the first, when several are), or null.</summary>
    /// <exception cref="ArgumentException">Not the value or text of an option, and the field takes no text of its own.</exception>
    public string? Value
    {
        get => Values.Count > 0 ? Values[0] : null;
        set => SetValues(value is null ? [] : [value]);
    }

    /// <summary>The values chosen: none, one, or for a multi-select list box several.</summary>
    public IReadOnlyList<string> Values => RawValue switch
    {
        PdfString text => [text.ToText()],
        PdfArray array => [.. array.Select(item => Objects.Resolve<PdfString>(item)?.ToText()).OfType<string>()],
        _ => [],
    };

    /// <summary>
    /// Chooses these values, by option value or text, and draws the field anew: a combo box shows the option's text,
    /// a list box highlights the chosen options.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A value that is no option's value or text (unless the combo box is editable), or several for a field that
    /// takes one.
    /// </exception>
    public void SetValues(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > 1 && !IsMultiSelect)
        {
            throw new ArgumentException($"The field {Name} takes one value.", nameof(values));
        }

        IReadOnlyList<PdfChoiceOption> options = Options;
        var chosen = new List<string>();
        var indexes = new SortedSet<int>();
        foreach (string value in values)
        {
            int index = FindIndex(options, option => option.Value == value);
            index = index >= 0 ? index : FindIndex(options, option => option.Text == value);
            if (index < 0 && !IsEditable)
            {
                throw new ArgumentException(
                    $"The field {Name} has no option {value}. Its options are {string.Join(", ", options.Select(o => o.Value))}.", nameof(values));
            }

            chosen.Add(index >= 0 ? options[index].Value : value);
            if (index >= 0)
            {
                indexes.Add(index);
            }
        }

        SetValue(chosen.Count switch
        {
            0 => null,
            1 when !IsMultiSelect => PdfString.FromText(chosen[0]),
            _ => new PdfArray(chosen.Select(PdfString.FromText)),
        });

        // /I, the chosen options' indexes, settles which of two equal options is meant (12.7.4.4).
        if (indexes.Count > 0 && !IsComboBox)
        {
            Dictionary["I"] = new PdfArray(indexes.Select(i => new PdfInteger(i)));
        }
        else
        {
            Dictionary.Remove("I");
        }

        Redraw();
    }

    // A combo box shows the chosen option's text (or the text typed in); a list box its options, the chosen ones
    // highlighted (by /I when it is there, else by value).
    internal void Redraw()
    {
        IReadOnlyList<PdfChoiceOption> options = Options;
        IReadOnlyList<string> chosen = Values;
        var indexes = new SortedSet<int>(Objects.Resolve<PdfArray>(Dictionary["I"]) is { } selected
            ? selected.Select(Objects.Resolve<PdfInteger>).OfType<PdfInteger>().Select(i => (int)i.Value)
            : chosen.Select(value => FindIndex(options, o => o.Value == value)).Where(i => i >= 0));
        string shown = chosen.Count == 0 ? "" : FindIndex(options, o => o.Value == chosen[0]) is int first and >= 0 ? options[first].Text : chosen[0];
        int top = (int)(Objects.Resolve<PdfInteger>(Dictionary["TI"])?.Value ?? 0);
        DrawWidgets(_ => IsComboBox
            ? new FieldAppearance.Text(shown, Multiline: false, Comb: null)
            : new FieldAppearance.Text("", Multiline: false, Comb: null, List: [.. options.Select(o => o.Text)], Selected: indexes, TopIndex: top));
    }

    private static int FindIndex(IReadOnlyList<PdfChoiceOption> options, Func<PdfChoiceOption, bool> match)
    {
        for (int i = 0; i < options.Count; i++)
        {
            if (match(options[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private PdfChoiceOption? Option(PdfObject item) => Objects.Resolve<PdfObject>(item) switch
    {
        PdfString text => new PdfChoiceOption(text.ToText(), text.ToText()),
        PdfArray { Count: >= 2 } pair when Objects.Resolve<PdfString>(pair[0]) is { } value && Objects.Resolve<PdfString>(pair[1]) is { } shown =>
            new PdfChoiceOption(value.ToText(), shown.ToText()),
        _ => null,
    };
}
