// Makes a form from scratch: a registration form with one field of each kind, for readers to fill in with any
// PDF viewer.
//
//     dotnet run --project samples/CreateForm
//
// Writes form.pdf, the empty form, and form-filled.pdf, the same form filled in by the program, with
// form-filled.expected-fields.json for tools/validate/validate.py: pypdf must read each value, and poppler and
// MuPDF must show the text values.
using System.Text.Json;
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Forms;

var document = new PdfDocument();
document.Info.Title = "Workshop registration";
document.Info.Author = "PdfOmnibus sample";
PdfPage page = document.AddPage(PageSize.A4);
PdfForm form = document.Form;
double top = page.Height - 72;

page.Content.BeginText().SetFont(StandardFont.HelveticaBold, 20).MoveTextPosition(72, top).ShowText("Workshop registration").EndText();

// A label to the left of each field, on the field's baseline.
void Label(string text, double y) =>
    page.Content.BeginText().SetFont(StandardFont.Helvetica, 11).MoveTextPosition(72, y + 6).ShowText(text).EndText();

var light = new PdfFieldStyle { BackgroundColor = Color.Rgb(0.93, 0.95, 1), BorderColor = Color.Rgb(0.4, 0.45, 0.6) };

Label("Name", top - 50);
PdfTextField name = form.AddTextField("person.name", page, 180, top - 54, 250, 20, light);
name.Tooltip = "Your full name";
name.IsRequired = true;

Label("Email", top - 80);
form.AddTextField("person.email", page, 180, top - 84, 250, 20, light).Tooltip = "Where we send the confirmation";

Label("Member number", top - 110);
PdfTextField member = form.AddTextField("member", page, 180, top - 114, 120, 20, light with { FontSize = 14 });
member.MaxLength = 6;
member.IsComb = true;

Label("Session", top - 140);
PdfRadioGroup session = form.AddRadioGroup("session");
string[] sessions = ["Morning", "Afternoon", "Evening"];
for (int i = 0; i < sessions.Length; i++)
{
    session.AddButton(page, 180 + (i * 90), top - 142, 14, sessions[i].ToLowerInvariant(), light);
    page.Content.BeginText().SetFont(StandardFont.Helvetica, 10).MoveTextPosition(198 + (i * 90), top - 138).ShowText(sessions[i]).EndText();
}

Label("Country", top - 170);
form.AddComboBox("country", page, 180, top - 174, 160, 20,
    [new PdfChoiceOption("BE", "Belgium"), new PdfChoiceOption("MA", "Morocco"), new PdfChoiceOption("NL", "Netherlands")], light);

Label("Topics", top - 200);
PdfChoiceField topics = form.AddListBox("topics", page, 180, top - 264, 160, 70, ["Parsing", "Fonts", "Forms", "Signatures"], light);
topics.IsMultiSelect = true;

Label("Comments", top - 290);
form.AddTextField("comments", page, 180, top - 354, 250, 70, light with { FontSize = 10 }).IsMultiline = true;

Label("I agree to the terms", top - 380);
form.AddCheckBox("agree", page, 180, top - 382, 14, light);

string empty = Path.GetFullPath("form.pdf");
document.Save(empty);
Console.WriteLine($"Wrote {empty}: {form.Fields.Count} fields");

// The same form filled in.
name.Value = "Ada Lovelace";
((PdfTextField)form["person.email"]!).Value = "ada@example.org";
member.Value = "1815";
session.Value = "afternoon";
((PdfChoiceField)form["country"]!).Value = "MA";
topics.SetValues(["Fonts", "Forms"]);
((PdfTextField)form["comments"]!).Value = "Vegetarian lunch, please.\nArriving by train.";
((PdfCheckBox)form["agree"]!).IsChecked = true;

string filled = Path.GetFullPath("form-filled.pdf");
document.Save(filled);
var expected = new
{
    fields = new Dictionary<string, object?>
    {
        ["person.name"] = "Ada Lovelace",
        ["person.email"] = "ada@example.org",
        ["member"] = "1815",
        ["session"] = "/afternoon",
        ["country"] = "MA",
        ["topics"] = new[] { "Fonts", "Forms" },
        ["comments"] = "Vegetarian lunch, please.\nArriving by train.",
        ["agree"] = "/Yes",
    },
    shown = new[] { "Ada Lovelace", "ada@example.org", "1815", "Morocco", "Vegetarian lunch, please.", "Arriving by train." },
};
File.WriteAllText(Path.GetFullPath("form-filled.expected-fields.json"), JsonSerializer.Serialize(expected, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Wrote {filled}");
