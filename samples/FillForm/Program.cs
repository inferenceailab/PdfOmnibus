// Fills in an existing form: lists its fields, sets a value in each kind of field, and saves the result.
//
//     dotnet run --project samples/FillForm                  # reportlab's form from the fixtures
//     dotnet run --project samples/FillForm -- form.pdf      # list another form's fields, and fill its text fields
//
// Writes filled.pdf, and filled.expected-fields.json for tools/validate/validate.py: pypdf must read each value,
// and the text a viewer shows (each widget's appearance, flattened onto the page) must hold the text values.
using System.Text.Json;
using PdfOmnibus;
using PdfOmnibus.Forms;

string input = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "assets", "form.pdf");
PdfDocument document = PdfDocument.Open(input);

Console.WriteLine($"{input}: {document.Form.Fields.Count} field(s)");
foreach (PdfField field in document.Form.Fields)
{
    string value = field switch
    {
        PdfTextField text => $"\"{text.Value}\"",
        PdfCheckBox box => box.IsChecked ? "checked" : "not checked",
        PdfRadioGroup radio => $"{radio.Value ?? "none"} of {string.Join(", ", radio.Options)}",
        PdfChoiceField choice => $"{string.Join(", ", choice.Values)} of {string.Join(", ", choice.Options.Select(o => o.Text))}",
        _ => "",
    };
    Console.WriteLine($"  {field.GetType().Name,-18} {field.Name,-12} {value}");
}

// The values to set: for reportlab's form, one of each kind; for another form, its text fields.
var values = new Dictionary<string, object>();
if (args.Length == 0)
{
    ((PdfTextField)document.Form["name"]!).Value = "Ada Lovelace";
    ((PdfTextField)document.Form["comments"]!).Value = "Filled in by PdfOmnibus.\nA second line, long enough to wrap onto a third.";
    ((PdfTextField)document.Form["pin"]!).Value = "2468";
    ((PdfTextField)document.Form["code"]!).Value = "PDF20";
    ((PdfCheckBox)document.Form["agree"]!).IsChecked = true;
    ((PdfRadioGroup)document.Form["colour"]!).Value = "blue";
    ((PdfChoiceField)document.Form["country"]!).Value = "Morocco";
    ((PdfChoiceField)document.Form["city"]!).Value = "Casablanca";
    ((PdfChoiceField)document.Form["fruit"]!).SetValues(["Apple", "Cherry"]);
}
else
{
    foreach (PdfTextField text in document.Form.Fields.OfType<PdfTextField>().Where(f => !f.IsReadOnly))
    {
        string value = text.MaxLength is int max ? "Filled"[..Math.Min(6, max)] : "Filled by PdfOmnibus";
        text.Value = value;
    }
}

// What validate.py checks: each field's value as pypdf reads it (/V), and the text the appearances show.
var expected = new Dictionary<string, object?>();
var shown = new List<string>();
foreach (PdfField field in document.Form.Fields)
{
    switch (field)
    {
        case PdfTextField text:
            expected[field.Name] = text.Value;
            if (!text.IsPassword && !text.IsMultiline && text.Value.Length > 0)
            {
                shown.Add(text.Value);
            }

            break;
        case PdfCheckBox box:
            expected[field.Name] = "/" + (box.IsChecked ? box.OnValue : "Off");
            break;
        case PdfRadioGroup radio:
            expected[field.Name] = "/" + (radio.Value ?? "Off");
            break;
        case PdfChoiceField choice:
            expected[field.Name] = choice.IsMultiSelect ? choice.Values : choice.Value;
            if (choice.IsComboBox && choice.Value is { } chosen)
            {
                shown.Add(choice.Options.FirstOrDefault(o => o.Value == chosen)?.Text ?? chosen);
            }

            break;
    }
}

string output = Path.GetFullPath("filled.pdf");
document.Save(output);
File.WriteAllText(Path.GetFullPath("filled.expected-fields.json"), JsonSerializer.Serialize(new { fields = expected, shown }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Wrote {output}");
