"""Makes the interactive form fixtures in tests/PdfOmnibus.Tests/Fixtures/forms, with what pypdf reads from them.

    pip install reportlab==5.1.2 pypdf==7.2.0
    python tools/fixtures/make_form_fixtures.py

reportlab.pdf    reportlab's own form: a text field, a multi-line one, a password one, a comb field, a check box, a radio
                 group of three, a combo box, an editable combo box and a multi-select list box; some filled in.
nested.pdf       The same form, with pypdf moving two text fields under a parent field "address" (full names
                 "address.street" and "address.city"), giving one field two widgets on two pages, turning a
                 widget by 90 degrees and adding an /XFA entry, as forms from LiveCycle Designer have.
forms.json       For each file, every terminal field as pypdf's get_fields() reads it: full name, type, flags, value
                 and options. Values are text, a button state name, or a list.
"""
import json
from pathlib import Path

from pypdf import PdfReader, PdfWriter
from pypdf.generic import ArrayObject, DictionaryObject, NameObject, NumberObject, TextStringObject
from reportlab.lib.colors import black, lightgrey, white
from reportlab.pdfgen import canvas

OUT = Path(__file__).resolve().parents[2] / "tests" / "PdfOmnibus.Tests" / "Fixtures" / "forms"


def reportlab_form(path):
    c = canvas.Canvas(str(path), pagesize=(595, 842))
    c.setTitle("Form fixture")
    c.setAuthor("PdfLib")
    c.setCreator("make_form_fixtures.py")
    form = c.acroForm
    style = dict(borderColor=black, fillColor=white, textColor=black, forceBorder=True, fontName="Helvetica")
    c.drawString(72, 790, "Form fixture")

    c.drawString(72, 750, "Name")
    form.textfield(name="name", tooltip="Your name", x=160, y=740, width=250, height=22, fontSize=12, value="", **style)
    c.drawString(72, 710, "Comments")
    form.textfield(name="comments", x=160, y=640, width=250, height=80, fontSize=10, fieldFlags="multiline",
                   value="First line", **style)
    c.drawString(72, 610, "PIN")
    form.textfield(name="pin", x=160, y=600, width=100, height=22, fontSize=12, fieldFlags="password", **style)
    c.drawString(72, 570, "Code")
    form.textfield(name="code", x=160, y=560, width=120, height=22, fontSize=12, maxlen=6, fieldFlags="comb", **style)

    c.drawString(72, 530, "Agree")
    form.checkbox(name="agree", x=160, y=522, size=18, buttonStyle="check", checked=False, borderColor=black,
                  fillColor=white, textColor=black, forceBorder=True)
    c.drawString(72, 490, "Colour")
    for i, colour in enumerate(["red", "green", "blue"]):
        form.radio(name="colour", value=colour, selected=colour == "green", x=160 + i * 40, y=482, size=18,
                   buttonStyle="circle", borderColor=black, fillColor=white, textColor=black, forceBorder=True)

    c.drawString(72, 450, "Country")
    form.choice(name="country", options=[("Belgium", "BE"), ("Netherlands", "NL"), ("Morocco", "MA")], value="NL",
                x=160, y=440, width=200, height=22, fontSize=12, **style)
    c.drawString(72, 410, "City")
    form.choice(name="city", options=["Brussels", "Rabat"], value="Rabat", fieldFlags="combo edit",
                x=160, y=400, width=200, height=22, fontSize=12, **style)
    c.drawString(72, 370, "Fruit")
    form.listbox(name="fruit", options=["Apple", "Banana", "Cherry", "Date"], value=["Banana"], fieldFlags="multiSelect",
                 x=160, y=290, width=200, height=80, fontSize=12, **style)
    c.showPage()
    c.drawString(72, 790, "Second page")
    c.showPage()
    c.save()


def nested_form(source, path):
    writer = PdfWriter(clone_from=str(source))
    acroform = writer._root_object["/AcroForm"]
    fields = acroform["/Fields"]
    by_name = {f.get_object()["/T"]: f for f in fields}

    # "address" holds "street" (the name field, renamed) and "city" (the editable combo box).
    parent = DictionaryObject({NameObject("/T"): TextStringObject("address"), NameObject("/Kids"): ArrayObject()})
    parent_ref = writer._add_object(parent)
    for old, new in [("name", "street"), ("city", "city")]:
        ref = by_name[old]
        field = ref.get_object()
        field[NameObject("/T")] = TextStringObject(new)
        field[NameObject("/Parent")] = parent_ref
        parent["/Kids"].append(ref)
        fields.remove(ref)
    fields.append(parent_ref)

    # "comments" gets a second widget, on page 2: the field keeps its value, each widget its own place.
    comments = by_name["comments"].get_object()
    widget = DictionaryObject({k: v for k, v in comments.items() if k in ("/Type", "/Subtype", "/Rect", "/F", "/MK", "/BS", "/DA", "/AP")})
    widget[NameObject("/Rect")] = ArrayObject([NumberObject(72), NumberObject(600), NumberObject(322), NumberObject(680)])
    widget_on_page_one = DictionaryObject({k: v for k, v in comments.items() if k in ("/Type", "/Subtype", "/Rect", "/F", "/MK", "/BS", "/DA", "/AP", "/P")})
    for key in ("/Type", "/Subtype", "/Rect", "/F", "/MK", "/BS", "/AP", "/P"):
        if key in comments:
            del comments[key]
    comments[NameObject("/Kids")] = ArrayObject()
    page_one_ref = writer._add_object(widget_on_page_one)
    widget_on_page_one[NameObject("/Parent")] = by_name["comments"]
    page_two = writer.pages[1]
    widget[NameObject("/Parent")] = by_name["comments"]
    widget[NameObject("/P")] = page_two.indirect_reference
    widget_ref = writer._add_object(widget)
    comments["/Kids"].extend([page_one_ref, widget_ref])
    annots = writer.pages[0]["/Annots"]
    annots[annots.index(by_name["comments"])] = page_one_ref
    page_two[NameObject("/Annots")] = ArrayObject([widget_ref])

    # "pin" is shown turned by 90 degrees.
    pin = by_name["pin"].get_object()
    pin.setdefault(NameObject("/MK"), DictionaryObject())[NameObject("/R")] = NumberObject(90)

    acroform[NameObject("/XFA")] = ArrayObject()  # an empty XFA: forms that have one must lose it when filled
    writer.add_metadata({"/Title": "Nested form fixture"})
    with open(path, "wb") as file:
        writer.write(file)


def describe(path):
    reader = PdfReader(str(path))
    fields = {}
    for name, field in reader.get_fields().items():
        if field.get("/Kids") and all("/T" in kid.get_object() for kid in field["/Kids"]):
            continue  # not terminal
        value = field.get("/V")
        if isinstance(value, list):
            value = [str(v) for v in value]
        elif value is not None:
            value = str(value)
        options = field.get("/_States_", []) if field.get("/FT") == "/Btn" else field.get("/Opt", [])
        fields[name] = {
            "type": str(field.get("/FT")),
            "flags": int(field.get("/Ff", 0)),
            "value": value,
            "options": [[str(o) for o in option] if isinstance(option, list) else str(option) for option in options],
        }
    return fields


OUT.mkdir(parents=True, exist_ok=True)
reportlab_form(OUT / "reportlab.pdf")
nested_form(OUT / "reportlab.pdf", OUT / "nested.pdf")
expected = {name: describe(OUT / name) for name in ("reportlab.pdf", "nested.pdf")}
(OUT / "forms.json").write_text(json.dumps(expected, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
print(json.dumps(expected, indent=1))
