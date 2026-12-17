using System.Text;
using PdfOmnibus.Content;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Adding form fields (ISO 32000-1, 12.7.3, 12.7.4, 12.5.6.19): text fields, check boxes, radio groups, combo and
/// list boxes, each one dictionary that is both field and widget (a radio group's buttons are its widgets), with
/// appearances from the start. The CreateForm sample's file is read by pypdf, poppler and MuPDF in CI.
/// </summary>
public class FormCreateTests
{
    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static PdfStream Normal(PdfDocument document, PdfDictionary widget, string? state = null)
    {
        PdfObject normal = document.Objects.Resolve<PdfObject>(((PdfDictionary)document.Objects.Resolve<PdfObject>(widget["AP"])!)["N"])!;
        return (PdfStream)(state is null ? normal : document.Objects.Resolve<PdfObject>(((PdfDictionary)normal)[state])!);
    }

    private static string Drawn(PdfDocument document, PdfStream appearance)
    {
        var collector = new TextCollector();
        new ContentInterpreter(document.Objects, collector).Run(appearance.GetDecodedData(), (PdfDictionary)document.Objects.Resolve<PdfObject>(appearance.Dictionary["Resources"])!, Reading.Matrix.Identity);
        return collector.Text.ToString();
    }

    private sealed class TextCollector : IContentListener
    {
        public StringBuilder Text { get; } = new();

        public void ShowText(TextEvent text) => Text.Append(text.Text);
    }

    // One of each kind of field, on the page.
    private static PdfDocument Form()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        PdfForm form = document.Form;
        form.AddTextField("name", page, 150, 700, 200, 20).Tooltip = "Your name";
        form.AddCheckBox("agree", page, 150, 660, 14);
        PdfRadioGroup size = form.AddRadioGroup("size");
        size.AddButton(page, 150, 620, 14, "small");
        size.AddButton(page, 200, 620, 14, "large");
        form.AddComboBox("country", page, 150, 580, 200, 20, [new PdfChoiceOption("BE", "Belgium"), new PdfChoiceOption("MA", "Morocco")]);
        form.AddListBox("fruit", page, 150, 480, 200, 80, ["Apple", "Banana", "Cherry"]).IsMultiSelect = true;
        form.AddTextField("address.city", page, 150, 440, 200, 20);
        return document;
    }

    [Fact]
    public void Every_kind_of_field_reads_back_after_saving()
    {
        PdfForm form = Reopened(Form()).Form;

        Assert.Equal(["name", "agree", "size", "country", "fruit", "address.city"], form.Fields.Select(f => f.Name));
        Assert.IsType<PdfTextField>(form["name"]);
        Assert.Equal("Your name", form["name"]!.Tooltip);
        Assert.False(Assert.IsType<PdfCheckBox>(form["agree"]).IsChecked);
        Assert.Equal("Yes", ((PdfCheckBox)form["agree"]!).OnValue);
        Assert.Equal(["small", "large"], Assert.IsType<PdfRadioGroup>(form["size"]).Options);
        Assert.Null(((PdfRadioGroup)form["size"]!).Value);
        var country = Assert.IsType<PdfChoiceField>(form["country"]);
        Assert.True(country.IsComboBox);
        Assert.Equal([new PdfChoiceOption("BE", "Belgium"), new PdfChoiceOption("MA", "Morocco")], country.Options);
        var fruit = Assert.IsType<PdfChoiceField>(form["fruit"]);
        Assert.False(fruit.IsComboBox);
        Assert.True(fruit.IsMultiSelect);
        Assert.IsType<PdfTextField>(form["address.city"]);
    }

    [Fact]
    public void A_field_shown_once_is_one_dictionary_with_its_widget()
    {
        PdfDocument document = Reopened(Form());
        PdfDictionary name = document.Form["name"]!.Dictionary;
        var annotations = (PdfArray)document.Objects.Resolve<PdfObject>(document.Pages[0].Dictionary["Annots"])!;

        Assert.Equal("Widget", ((PdfName)name["Subtype"]!).Value);
        Assert.Equal("Tx", ((PdfName)name["FT"]!).Value);
        Assert.Same(name, document.Form["name"]!.Widgets.Single());
        Assert.Contains(annotations, a => ReferenceEquals(document.Objects.Resolve<PdfObject>(a), name));
        Assert.Equal(document.Pages[0].Dictionary, document.Objects.Resolve<PdfObject>(name["P"]));
        // Two radio buttons, the name, the check box, two choice fields, the city: 7 widgets on the page.
        Assert.Equal(7, annotations.Count);
    }

    [Fact]
    public void A_radio_group_is_a_field_whose_buttons_are_its_widgets()
    {
        PdfDocument document = Reopened(Form());
        PdfField size = document.Form["size"]!;

        Assert.False(size.Dictionary.ContainsKey("Subtype"));
        Assert.Equal(2, size.Widgets.Count);
        Assert.All(size.Widgets, widget => Assert.Same(size.Dictionary, document.Objects.Resolve<PdfObject>(widget["Parent"])));
        Assert.Equal(["small", "large"], size.Widgets.Select(w => ((PdfDictionary)document.Objects.Resolve<PdfObject>(((PdfDictionary)w["AP"]!)["N"])!).Select(e => e.Key.Value).Single(k => k != "Off")));
    }

    [Fact]
    public void A_dotted_name_places_the_field_under_a_parent()
    {
        PdfDocument document = Form();
        document.Form.AddTextField("address.street", document.Pages[0], 150, 400, 200, 20);
        PdfDocument reopened = Reopened(document);

        Assert.Equal(["address.city", "address.street"], reopened.Form.Fields.Select(f => f.Name).Where(n => n.StartsWith("address.", StringComparison.Ordinal)));
        PdfDictionary city = reopened.Form["address.city"]!.Dictionary, street = reopened.Form["address.street"]!.Dictionary;
        Assert.Same(reopened.Objects.Resolve<PdfObject>(city["Parent"]), reopened.Objects.Resolve<PdfObject>(street["Parent"]));
        Assert.Equal("city", ((PdfString)city["T"]!).ToText());
    }

    [Fact]
    public void Created_fields_fill_in_and_show_their_values()
    {
        PdfDocument document = Form();
        PdfForm form = document.Form;
        ((PdfTextField)form["name"]!).Value = "Ada Lovelace";
        ((PdfCheckBox)form["agree"]!).IsChecked = true;
        ((PdfRadioGroup)form["size"]!).Value = "large";
        ((PdfChoiceField)form["country"]!).Value = "MA";
        ((PdfChoiceField)form["fruit"]!).SetValues(["Apple", "Cherry"]);
        PdfDocument reopened = Reopened(document);
        form = reopened.Form;

        Assert.Equal("Ada Lovelace", ((PdfTextField)form["name"]!).Value);
        Assert.Equal("Ada Lovelace", Drawn(reopened, Normal(reopened, form["name"]!.Widgets[0])));
        Assert.True(((PdfCheckBox)form["agree"]!).IsChecked);
        Assert.Equal("Yes", ((PdfName)form["agree"]!.Widgets[0]["AS"]!).Value);
        Assert.Equal("large", ((PdfRadioGroup)form["size"]!).Value);
        Assert.Equal(["Off", "large"], form["size"]!.Widgets.Select(w => ((PdfName)w["AS"]!).Value));
        Assert.Equal("Morocco", Drawn(reopened, Normal(reopened, form["country"]!.Widgets[0])));
        Assert.Equal(["Apple", "Cherry"], ((PdfChoiceField)form["fruit"]!).Values);
    }

    [Fact]
    public void Buttons_have_an_on_and_an_off_appearance()
    {
        PdfDocument document = Reopened(Form());
        PdfDictionary box = document.Form["agree"]!.Widgets[0];

        Assert.Equal("Off", ((PdfName)box["AS"]!).Value);
        Assert.Equal("✔", Drawn(document, Normal(document, box, "Yes"))); // ZapfDingbats' check mark, code 4
        Assert.Equal("", Drawn(document, Normal(document, box, "Off")));
        PdfDictionary small = document.Form["size"]!.Widgets[0];
        string on = Encoding.ASCII.GetString(Normal(document, small, "small").GetDecodedData());
        string off = Encoding.ASCII.GetString(Normal(document, small, "Off").GetDecodedData());
        Assert.Equal(4, on.Split(" c ").Length - off.Split(" c ").Length); // the dot: one more circle of four curves
        Assert.Equal(4, off.Split(" c ").Length - 1); // the border
        Assert.EndsWith("f\n", on, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_field_starts_with_an_appearance_of_its_border_and_background()
    {
        var document = new PdfDocument();
        PdfPage page = document.AddPage();
        var style = new PdfFieldStyle { BorderColor = Color.Rgb(0, 0, 1), BackgroundColor = Color.Gray(0.9), BorderWidth = 2, FontSize = 10 };
        PdfTextField field = document.Form.AddTextField("name", page, 100, 100, 120, 24, style);

        string content = Encoding.ASCII.GetString(Normal(document, field.Widgets[0]).GetDecodedData());

        Assert.Contains("0.9 g 0 0 120 24 re f", content, StringComparison.Ordinal);
        Assert.Contains("0 0 1 RG 2 w", content, StringComparison.Ordinal);
        Assert.Equal("/Helv 10 Tf 0 g", ((PdfString)field.Dictionary["DA"]!).ToText());
        Assert.Equal([0, 0, 1], ((PdfArray)((PdfDictionary)field.Dictionary["MK"]!)["BC"]!).Select(n => ((PdfNumber)n).ToDouble()));
    }

    [Fact]
    public void The_form_gets_its_fonts_and_default_appearance()
    {
        PdfDocument document = Reopened(Form());
        PdfDictionary form = document.Form.Dictionary!;
        var fonts = (PdfDictionary)document.Objects.Resolve<PdfObject>(((PdfDictionary)document.Objects.Resolve<PdfObject>(form["DR"])!)["Font"])!;

        Assert.Equal("Helvetica", ((PdfName)((PdfDictionary)document.Objects.Resolve<PdfObject>(fonts["Helv"])!)["BaseFont"]!).Value);
        Assert.Equal("ZapfDingbats", ((PdfName)((PdfDictionary)document.Objects.Resolve<PdfObject>(fonts["ZaDb"])!)["BaseFont"]!).Value);
        Assert.Equal("/Helv 0 Tf 0 g", ((PdfString)form["DA"]!).ToText());
        Assert.False(document.Form.NeedAppearances);
    }

    [Fact]
    public void Text_field_settings_change_how_the_value_is_drawn()
    {
        var document = new PdfDocument();
        PdfTextField code = document.Form.AddTextField("code", document.AddPage(), 100, 100, 120, 20);
        code.MaxLength = 6;
        code.IsComb = true;
        code.Value = "AB";
        Assert.Equal("AB", Drawn(document, Normal(document, code.Widgets[0])));
        string comb = Encoding.ASCII.GetString(Normal(document, code.Widgets[0]).GetDecodedData());
        Assert.Equal(5, comb.Split(" l S").Length - 1); // lines between the 6 cells

        code.IsComb = false;
        code.IsPassword = true;
        Assert.Equal("**", Drawn(document, Normal(document, code.Widgets[0])));

        code.IsPassword = false;
        code.Alignment = Text.TextAlignment.Center;
        Assert.Equal(1, ((PdfInteger)code.Dictionary["Q"]!).Value);
        Assert.Throws<ArgumentException>(() => code.Value = "1234567");
        Assert.Throws<ArgumentException>(() => code.Alignment = Text.TextAlignment.Justify);
    }

    [Fact]
    public void Names_must_be_new_and_well_formed()
    {
        PdfDocument document = Form();
        PdfPage page = document.Pages[0];

        Assert.Throws<ArgumentException>(() => document.Form.AddTextField("name", page, 0, 0, 10, 10));
        Assert.Throws<ArgumentException>(() => document.Form.AddRadioGroup("size"));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField("name.first", page, 0, 0, 10, 10)); // "name" holds a value
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField("a..b", page, 0, 0, 10, 10));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField("", page, 0, 0, 10, 10));
        Assert.Throws<ArgumentException>(() => ((PdfRadioGroup)document.Form["size"]!).AddButton(page, 0, 0, 10, "small"));
        Assert.Throws<ArgumentException>(() => document.Form.AddTextField("other", new PdfDocument().AddPage(), 0, 0, 10, 10));
        Assert.Throws<InvalidOperationException>(() => ((PdfChoiceField)document.Form["country"]!).IsMultiSelect = true);
    }

    [Fact]
    public void Fields_can_be_added_to_an_opened_form()
    {
        PdfDocument document = PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "Fixtures", "forms", "reportlab.pdf"));
        int before = document.Form.Fields.Count;
        document.Form.AddTextField("email", document.Pages[1], 72, 700, 200, 20).Value = "ada@example.org";
        PdfDocument reopened = Reopened(document);

        Assert.Equal(before + 1, reopened.Form.Fields.Count);
        Assert.Equal("ada@example.org", ((PdfTextField)reopened.Form["email"]!).Value);
        Assert.Equal("Rabat", ((PdfChoiceField)reopened.Form["city"]!).Value); // the form's own fields are as they were
    }
}
