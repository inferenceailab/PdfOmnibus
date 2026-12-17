using System.Text;
using System.Text.Json;
using PdfOmnibus.Forms;
using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Tests;

/// <summary>
/// Reading and filling existing form fields (ISO 32000-1, 12.7): the field tree, the values of each kind of field,
/// and the appearances that show them. The fixtures are reportlab's form and a nested version pypdf made, with what
/// pypdf reads from them: tools/fixtures/make_form_fixtures.py.
/// </summary>
public class FormFillTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures", "forms");

    private static JsonElement Expected(string file) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "forms.json"))).RootElement.GetProperty(file);

    private static PdfDocument Open(string file) => PdfDocument.Open(Path.Combine(Folder, file));

    private static PdfDocument Reopened(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray(), new PdfOpenOptions { Strict = true });
    }

    private static T Field<T>(PdfDocument document, string name)
        where T : PdfField => Assert.IsType<T>(document.Form[name]);

    // The text an appearance stream draws, through the content interpreter.
    private static string AppearanceText(PdfDocument document, PdfDictionary widget)
    {
        var appearance = (PdfStream)document.Objects.Resolve((PdfReference)((PdfDictionary)widget["AP"]!)["N"]!);
        var collector = new TextCollector();
        new ContentInterpreter(document.Objects, collector).Run(appearance.GetDecodedData(), (PdfDictionary)appearance.Dictionary["Resources"]!, Matrix.Identity);
        return collector.Text.ToString();
    }

    private sealed class TextCollector : IContentListener
    {
        public StringBuilder Text { get; } = new();

        public void ShowText(TextEvent text) => Text.Append(text.Text);
    }

    public static TheoryData<string> Files() => ["reportlab.pdf", "nested.pdf"];

    [Theory]
    [MemberData(nameof(Files))]
    public void Fields_read_as_pypdf_reads_them(string file)
    {
        JsonElement expected = Expected(file);
        PdfForm form = Open(file).Form;

        Assert.Equal(expected.EnumerateObject().Select(f => f.Name).Order(), form.Fields.Select(f => f.Name).Order());
        foreach (JsonProperty entry in expected.EnumerateObject())
        {
            PdfField field = form[entry.Name]!;
            Assert.Equal(entry.Value.GetProperty("flags").GetInt32(), field.Flags);
            string type = entry.Value.GetProperty("type").GetString()!;
            JsonElement value = entry.Value.GetProperty("value");
            switch (field)
            {
                case PdfTextField text:
                    Assert.Equal("/Tx", type);
                    Assert.Equal(value.GetString(), text.Value);
                    break;
                case PdfCheckBox box:
                    Assert.Equal("/Btn", type);
                    Assert.Equal(value.GetString() != "/Off", box.IsChecked);
                    break;
                case PdfRadioGroup radio:
                    Assert.Equal("/Btn", type);
                    Assert.Equal(value.GetString(), "/" + radio.Value);
                    Assert.Equal(entry.Value.GetProperty("options").EnumerateArray().Select(o => o.GetString()).Where(o => o != "/Off"), radio.Options.Select(o => "/" + o));
                    break;
                case PdfChoiceField choice:
                    Assert.Equal("/Ch", type);
                    Assert.Equal(value.GetString(), choice.Value);
                    Assert.Equal(
                        entry.Value.GetProperty("options").EnumerateArray().Select(o => o.ValueKind == JsonValueKind.Array ? $"{o[0]}={o[1]}" : $"{o}={o}"),
                        choice.Options.Select(o => $"{o.Value}={o.Text}"));
                    break;
                default:
                    Assert.Fail($"{entry.Name} is a {field.GetType().Name}");
                    break;
            }
        }
    }

    [Fact]
    public void A_nested_field_has_the_full_name_and_a_field_with_two_widgets_has_both()
    {
        PdfForm form = Open("nested.pdf").Form;

        Assert.IsType<PdfTextField>(form["address.street"]);
        Assert.IsType<PdfChoiceField>(form["address.city"]);
        Assert.Null(form["address"]);
        Assert.Equal(2, form["comments"]!.Widgets.Count);
        Assert.Equal(3, form["colour"]!.Widgets.Count);
        Assert.Equal("Your name", form["address.street"]!.Tooltip);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Filled_values_read_back_after_saving(string file)
    {
        PdfDocument document = Open(file);
        string street = file == "nested.pdf" ? "address.street" : "name";
        string city = file == "nested.pdf" ? "address.city" : "city";

        Field<PdfTextField>(document, street).Value = "Ada Lovelace";
        Field<PdfTextField>(document, "comments").Value = "Line one\nLine two is longer than the field is wide, so it wraps onto the next line";
        Field<PdfTextField>(document, "pin").Value = "1234";
        Field<PdfTextField>(document, "code").Value = "AB12";
        Field<PdfCheckBox>(document, "agree").IsChecked = true;
        Field<PdfRadioGroup>(document, "colour").Value = "blue";
        Field<PdfChoiceField>(document, "country").Value = "Morocco"; // by its text: the value is MA
        Field<PdfChoiceField>(document, city).Value = "Casablanca"; // editable: any text
        Field<PdfChoiceField>(document, "fruit").SetValues(["Apple", "Cherry"]);
        PdfDocument reopened = Reopened(document);

        Assert.Equal("Ada Lovelace", Field<PdfTextField>(reopened, street).Value);
        Assert.StartsWith("Line one\nLine two", Field<PdfTextField>(reopened, "comments").Value, StringComparison.Ordinal);
        Assert.Equal("1234", Field<PdfTextField>(reopened, "pin").Value);
        Assert.Equal("AB12", Field<PdfTextField>(reopened, "code").Value);
        Assert.True(Field<PdfCheckBox>(reopened, "agree").IsChecked);
        Assert.Equal("blue", Field<PdfRadioGroup>(reopened, "colour").Value);
        Assert.Equal("MA", Field<PdfChoiceField>(reopened, "country").Value);
        Assert.Equal("Casablanca", Field<PdfChoiceField>(reopened, city).Value);
        Assert.Equal(["Apple", "Cherry"], Field<PdfChoiceField>(reopened, "fruit").Values);
    }

    [Fact]
    public void Text_fields_get_appearances_that_show_the_value()
    {
        PdfDocument document = Open("reportlab.pdf");
        Field<PdfTextField>(document, "name").Value = "Ada Lovelace";
        Field<PdfTextField>(document, "pin").Value = "1234";
        Field<PdfTextField>(document, "code").Value = "AB12";
        Field<PdfChoiceField>(document, "country").Value = "MA";
        PdfDocument reopened = Reopened(document);

        Assert.Equal("Ada Lovelace", AppearanceText(reopened, reopened.Form["name"]!.Widgets[0]));
        Assert.Equal("****", AppearanceText(reopened, reopened.Form["pin"]!.Widgets[0])); // a password shows asterisks
        Assert.Equal("AB12", AppearanceText(reopened, reopened.Form["code"]!.Widgets[0]));
        Assert.Equal("Morocco", AppearanceText(reopened, reopened.Form["country"]!.Widgets[0])); // the option's text
        Assert.False(reopened.Form.NeedAppearances);
    }

    [Fact]
    public void Each_widget_of_a_field_shows_the_value()
    {
        PdfDocument document = Open("nested.pdf");
        Field<PdfTextField>(document, "comments").Value = "Shown twice";
        PdfDocument reopened = Reopened(document);

        Assert.All(reopened.Form["comments"]!.Widgets, widget => Assert.Equal("Shown twice", AppearanceText(reopened, widget)));
    }

    [Fact]
    public void A_comb_field_puts_each_character_in_its_own_cell()
    {
        PdfDocument document = Open("reportlab.pdf");
        Field<PdfTextField>(document, "code").Value = "AB12";

        var letters = Reopened(document) is var reopened
            ? GetLetters(reopened, reopened.Form["code"]!.Widgets[0])
            : null!;

        // 6 cells across the 120-point field: each character centered in a 20-point cell.
        Assert.Equal(4, letters.Count);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal((20 * i) + 10, (letters[i].Box.Left + letters[i].Box.Right) / 2, 0.5);
        }
    }

    [Fact]
    public void Several_lines_wrap_inside_the_field_from_the_top()
    {
        PdfDocument document = Open("reportlab.pdf");
        Field<PdfTextField>(document, "comments").Value = "Line one\nLine two is longer than the field is wide, so it wraps onto the next line";
        PdfDocument reopened = Reopened(document);

        List<Letter> letters = GetLetters(reopened, reopened.Form["comments"]!.Widgets[0]);
        var baselines = letters.Select(l => Math.Round(l.Y, 1)).Distinct().ToList();

        Assert.True(baselines.Count >= 3, $"{baselines.Count} lines");
        Assert.True(baselines.SequenceEqual(baselines.OrderDescending()), "top to bottom");
        Assert.All(letters, l => Assert.InRange(l.Box.Right, 0, 250)); // inside the 250-point width
        Assert.True(baselines[0] > 60, "the first line is at the top of the 80-point field");
    }

    [Fact]
    public void Alignment_and_automatic_size_follow_the_field()
    {
        PdfDocument document = Open("reportlab.pdf");
        PdfField name = document.Form["name"]!;
        name.Dictionary["Q"] = new PdfInteger(2); // right
        name.Dictionary["DA"] = PdfString.FromText("/Helv 0 Tf 0 0 1 rg"); // automatic size, blue
        Field<PdfTextField>(document, "name").Value = "Right";
        PdfDocument reopened = Reopened(document);

        List<Letter> letters = GetLetters(reopened, reopened.Form["name"]!.Widgets[0]);

        Assert.InRange(letters[^1].Box.Right, 240, 248); // 2 points in from the border, on the right of the 250-point field
        Assert.InRange(letters[0].FontSize, 12, 22); // as large as the 22-point height allows
    }

    [Fact]
    public void A_list_box_shows_its_options_with_the_chosen_ones_highlighted()
    {
        PdfDocument document = Open("reportlab.pdf");
        Field<PdfChoiceField>(document, "fruit").SetValues(["Banana", "Date"]);
        PdfDocument reopened = Reopened(document);
        PdfDictionary widget = reopened.Form["fruit"]!.Widgets[0];

        Assert.Equal("AppleBananaCherryDate", AppearanceText(reopened, widget));
        string content = Encoding.Latin1.GetString(((PdfStream)reopened.Objects.Resolve((PdfReference)((PdfDictionary)widget["AP"]!)["N"]!)).GetDecodedData());
        Assert.Equal(2, content.Split("0.6 0.75686 0.8549 rg").Length - 1);
        Assert.Equal([1, 3], ((PdfArray)reopened.Form["fruit"]!.Dictionary["I"]!).Select(i => (int)((PdfInteger)i).Value));
    }

    [Fact]
    public void Check_boxes_and_radio_buttons_switch_to_the_appearance_of_their_state()
    {
        PdfDocument document = Open("reportlab.pdf");
        Field<PdfCheckBox>(document, "agree").IsChecked = true;
        Field<PdfRadioGroup>(document, "colour").Value = "red";
        PdfDocument reopened = Reopened(document);

        Assert.Equal("Yes", ((PdfName)reopened.Form["agree"]!.Widgets[0]["AS"]!).Value);
        Assert.Equal(["red", "Off", "Off"], reopened.Form["colour"]!.Widgets.Select(w => ((PdfName)w["AS"]!).Value));

        Field<PdfRadioGroup>(reopened, "colour").Value = null;
        Field<PdfCheckBox>(reopened, "agree").IsChecked = false;
        Assert.Null(Field<PdfRadioGroup>(reopened, "colour").Value);
        Assert.All(reopened.Form["colour"]!.Widgets, w => Assert.Equal("Off", ((PdfName)w["AS"]!).Value));
        Assert.Equal("Off", ((PdfName)reopened.Form["agree"]!.Widgets[0]["AS"]!).Value);
    }

    [Fact]
    public void A_turned_widget_gets_a_turned_appearance()
    {
        PdfDocument document = Open("nested.pdf");
        Field<PdfTextField>(document, "pin").Value = "42";
        var appearance = (PdfStream)document.Objects.Resolve((PdfReference)((PdfDictionary)document.Form["pin"]!.Widgets[0]["AP"]!)["N"]!);

        // The 100 x 22 field turned by 90 degrees: the appearance is 22 wide and 100 high, turned back by its matrix.
        Assert.Equal([0, 0, 22, 100], ((PdfArray)appearance.Dictionary["BBox"]!).Select(n => ((PdfNumber)n).ToDouble()));
        Assert.Equal([0, 1, -1, 0, 0, 0], ((PdfArray)appearance.Dictionary["Matrix"]!).Select(n => ((PdfNumber)n).ToDouble()));
    }

    [Fact]
    public void Setting_a_value_removes_the_XFA_form_and_keeps_the_rest_of_the_form()
    {
        PdfDocument document = Open("nested.pdf");
        Assert.True(document.Form.Dictionary!.ContainsKey("XFA"));

        Field<PdfTextField>(document, "pin").Value = "1";

        Assert.False(document.Form.Dictionary!.ContainsKey("XFA"));
        Assert.True(document.Form.Dictionary!.ContainsKey("DR"));
    }

    [Fact]
    public void Text_the_fields_font_can_not_show_is_left_to_viewers()
    {
        PdfDocument document = Open("reportlab.pdf");
        Field<PdfTextField>(document, "name").Value = "Café € 5"; // WinAnsi has these
        Assert.False(document.Form.NeedAppearances);

        Field<PdfTextField>(document, "name").Value = "Ωμέγα";
        PdfDocument reopened = Reopened(document);

        Assert.Equal("Ωμέγα", Field<PdfTextField>(reopened, "name").Value);
        Assert.True(reopened.Form.NeedAppearances);
        Assert.False(((PdfDictionary)reopened.Form["name"]!.Widgets[0]["AP"]!).ContainsKey("N")); // the old value isn't shown
    }

    [Fact]
    public void Values_that_do_not_fit_the_field_are_refused()
    {
        PdfDocument document = Open("reportlab.pdf");

        Assert.Throws<ArgumentException>(() => Field<PdfTextField>(document, "code").Value = "1234567"); // MaxLen 6
        Assert.Throws<ArgumentException>(() => Field<PdfRadioGroup>(document, "colour").Value = "purple");
        Assert.Throws<ArgumentException>(() => Field<PdfChoiceField>(document, "country").Value = "France"); // not editable
        Assert.Throws<ArgumentException>(() => Field<PdfChoiceField>(document, "country").SetValues(["BE", "NL"])); // one value
        Assert.Equal("NL", Field<PdfChoiceField>(document, "country").Value); // unchanged
    }

    [Fact]
    public void A_filled_form_can_be_saved_as_an_update()
    {
        byte[] original = File.ReadAllBytes(Path.Combine(Folder, "reportlab.pdf"));
        PdfDocument document = PdfDocument.Open(original);
        Field<PdfTextField>(document, "name").Value = "Ada";
        using var stream = new MemoryStream();
        document.SaveIncremental(stream);

        Assert.Equal(original, stream.ToArray()[..original.Length]);
        Assert.Equal("Ada", Field<PdfTextField>(PdfDocument.Open(stream.ToArray()), "name").Value);
    }

    [Fact]
    public void A_document_without_a_form_has_no_fields()
    {
        Assert.Empty(new PdfDocument().Form.Fields);
        Assert.Null(new PdfDocument().Form.Dictionary);
    }

    // The letters an appearance draws, in its own space.
    private static List<Letter> GetLetters(PdfDocument document, PdfDictionary widget)
    {
        var appearance = (PdfStream)document.Objects.Resolve((PdfReference)((PdfDictionary)widget["AP"]!)["N"]!);
        var letters = new LetterCollector();
        new ContentInterpreter(document.Objects, letters).Run(appearance.GetDecodedData(), (PdfDictionary)appearance.Dictionary["Resources"]!, Matrix.Identity);
        return letters.Letters;
    }

    private sealed class LetterCollector : IContentListener
    {
        public List<Letter> Letters { get; } = [];

        public void ShowText(TextEvent text) => Letters.AddRange(Letter.From(text));
    }
}
