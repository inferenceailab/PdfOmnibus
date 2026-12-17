// A hybrid e-invoice, ZUGFeRD 2 / Factur-X 1: a PDF/A-3 invoice people read, with the same invoice inside as CII XML
// (EN 16931 profile) for software to read. One list of lines makes both: the table on the page and the XML.
// `dotnet run --project samples/EInvoice` writes einvoice.pdf; every party, number and account is made up.
//
// PdfOmnibus attaches the XML as ZUGFeRD and Factur-X say (factur-x.xml, related as Alternative, the Factur-X XMP), but
// doesn't check what the XML says: CI validates einvoice.pdf with veraPDF and tools/validate/validate.py.
using System.Globalization;
using System.Xml.Linq;
using PdfOmnibus;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;
using PdfOmnibus.Text;

const string Number = "2026-0043";
var issued = new DateOnly(2026, 12, 1);
(string Name, int Quantity, decimal Price)[] lines =
[
    ("Copy paper A4, 500 sheets", 10, 4.95m),
    ("Ballpoint pens, box of 50", 2, 12.50m),
    ("Lever arch files", 12, 2.35m),
    ("Printer toner, black", 1, 64.00m),
];
const decimal VatRate = 21m;
decimal net = lines.Sum(line => line.Quantity * line.Price), vat = Math.Round(net * VatRate / 100, 2), total = net + vat;
string Money(decimal amount) => "€ " + amount.ToString("N2", CultureInfo.InvariantCulture);

// The pages, in the fluent layout API; PDF/A-3b embeds Liberation Sans for Helvetica.
string fonts = Path.Combine(AppContext.BaseDirectory, "assets", "liberation");
var document = new PdfDocument
{
    PdfA = PdfAConformance.PdfA3b,
    FontResolver = new FontRegistry()
        .AddFile("Helvetica", FontStyle.Regular, Path.Combine(fonts, "LiberationSans-Regular.ttf"))
        .AddFile("Helvetica", FontStyle.Bold, Path.Combine(fonts, "LiberationSans-Bold.ttf")),
    Info = { Title = $"Invoice {Number}", Author = "Lumen Paper Co." },
};
document.Compose(PageSize.A4, page =>
{
    page.Margin(56).DefaultTextStyle(text => text with { Size = 10 });
    page.Content().Column(column =>
    {
        column.Spacing(16).Item().Row(row =>
        {
            row.RelativeItem().Text(t => { t.Span("Lumen Paper Co.\n").FontSize(16).Bold(); t.Span("1 Example Street\n1234 AB Exampletown\nVAT NL123456789B01"); });
            row.ConstantItem(180).Text(t => { t.AlignRight().Span("INVOICE\n").FontSize(16).Bold(); t.Span($"Number {Number}\nDate 1 December 2026\nDue 31 December 2026"); });
        });
        column.Item().Text(t => { t.Span("Bill to\n").Bold(); t.Span("A Customer Ltd.\n2 Sample Road\n5678 CD Sampleville"); });
        column.Item().Table(table =>
        {
            table.Columns(RowWidth.Relative(), RowWidth.Constant(36), RowWidth.Constant(70), RowWidth.Constant(70)).CellPadding(5);
            void Cells(Func<LayoutSlot> cell, params string[] texts) => texts.Select((text, c) => cell().Text(text).Alignment(c == 0 ? TextAlignment.Start : TextAlignment.Right)).ToList();
            Cells(() => table.HeaderCell(background: Color.Gray(0.85)).DefaultTextStyle(text => text with { FontStyle = FontStyle.Bold }), "Description", "Qty", "Unit price", "Amount");
            foreach (var (name, quantity, price) in lines)
            {
                Cells(() => table.Cell(), name, $"{quantity}", Money(price), Money(quantity * price));
            }

            foreach (var (label, amount) in new[] { ("Net", net), ($"VAT {VatRate}%", vat), ("Total due", total) })
            {
                table.Cell(columnSpan: 3).Text(label).AlignRight();
                table.Cell().Text(Money(amount)).AlignRight();
            }
        });
        column.Item().Text("Please pay by 31 December 2026 to IBAN NL91 ABNA 0417 1643 00, quoting the invoice number.");
    });
});

// The same invoice as CII XML, EN 16931 profile (Factur-X 1.07, chapter 7): what PdfOmnibus attaches, it doesn't write.
XNamespace rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
XNamespace ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
XNamespace udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
string Amount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);
XElement Date(XName name, DateOnly date) => new(name, new XElement(udt + "DateTimeString", new XAttribute("format", "102"), date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)));
XElement Party(string role, string name, string street, string postcode, string city, string? vatId) => new(ram + role,
    new XElement(ram + "Name", name),
    new XElement(ram + "PostalTradeAddress", new XElement(ram + "PostcodeCode", postcode), new XElement(ram + "LineOne", street),
        new XElement(ram + "CityName", city), new XElement(ram + "CountryID", "NL")),
    vatId is null ? null : new XElement(ram + "SpecifiedTaxRegistration", new XElement(ram + "ID", new XAttribute("schemeID", "VA"), vatId)));

var xml = new XDocument(new XElement(rsm + "CrossIndustryInvoice",
    new XAttribute(XNamespace.Xmlns + "rsm", rsm), new XAttribute(XNamespace.Xmlns + "ram", ram), new XAttribute(XNamespace.Xmlns + "udt", udt),
    new XElement(rsm + "ExchangedDocumentContext", new XElement(ram + "GuidelineSpecifiedDocumentContextParameter", new XElement(ram + "ID", "urn:cen.eu:en16931:2017"))),
    new XElement(rsm + "ExchangedDocument", new XElement(ram + "ID", Number), new XElement(ram + "TypeCode", "380"), Date(ram + "IssueDateTime", issued)),
    new XElement(rsm + "SupplyChainTradeTransaction",
        lines.Select((line, i) => new XElement(ram + "IncludedSupplyChainTradeLineItem",
            new XElement(ram + "AssociatedDocumentLineDocument", new XElement(ram + "LineID", i + 1)),
            new XElement(ram + "SpecifiedTradeProduct", new XElement(ram + "Name", line.Name)),
            new XElement(ram + "SpecifiedLineTradeAgreement", new XElement(ram + "NetPriceProductTradePrice", new XElement(ram + "ChargeAmount", Amount(line.Price)))),
            new XElement(ram + "SpecifiedLineTradeDelivery", new XElement(ram + "BilledQuantity", new XAttribute("unitCode", "C62"), line.Quantity)),
            new XElement(ram + "SpecifiedLineTradeSettlement",
                new XElement(ram + "ApplicableTradeTax", new XElement(ram + "TypeCode", "VAT"), new XElement(ram + "CategoryCode", "S"), new XElement(ram + "RateApplicablePercent", VatRate)),
                new XElement(ram + "SpecifiedTradeSettlementLineMonetarySummation", new XElement(ram + "LineTotalAmount", Amount(line.Quantity * line.Price)))))),
        new XElement(ram + "ApplicableHeaderTradeAgreement",
            Party("SellerTradeParty", "Lumen Paper Co.", "1 Example Street", "1234 AB", "Exampletown", "NL123456789B01"),
            Party("BuyerTradeParty", "A Customer Ltd.", "2 Sample Road", "5678 CD", "Sampleville", null)),
        new XElement(ram + "ApplicableHeaderTradeDelivery", new XElement(ram + "ActualDeliverySupplyChainEvent", Date(ram + "OccurrenceDateTime", issued))),
        new XElement(ram + "ApplicableHeaderTradeSettlement",
            new XElement(ram + "InvoiceCurrencyCode", "EUR"),
            new XElement(ram + "SpecifiedTradeSettlementPaymentMeans", new XElement(ram + "TypeCode", "58"),
                new XElement(ram + "PayeePartyCreditorFinancialAccount", new XElement(ram + "IBANID", "NL91ABNA0417164300"))),
            new XElement(ram + "ApplicableTradeTax", new XElement(ram + "CalculatedAmount", Amount(vat)), new XElement(ram + "TypeCode", "VAT"),
                new XElement(ram + "BasisAmount", Amount(net)), new XElement(ram + "CategoryCode", "S"), new XElement(ram + "RateApplicablePercent", VatRate)),
            new XElement(ram + "SpecifiedTradePaymentTerms", Date(ram + "DueDateDateTime", issued.AddDays(30))),
            new XElement(ram + "SpecifiedTradeSettlementHeaderMonetarySummation",
                new XElement(ram + "LineTotalAmount", Amount(net)), new XElement(ram + "TaxBasisTotalAmount", Amount(net)),
                new XElement(ram + "TaxTotalAmount", new XAttribute("currencyID", "EUR"), Amount(vat)),
                new XElement(ram + "GrandTotalAmount", Amount(total)), new XElement(ram + "DuePayableAmount", Amount(total)))))));

using var bytes = new MemoryStream();
xml.Save(bytes);
PdfInvoice invoice = document.AttachInvoice(bytes.ToArray());

string path = Path.GetFullPath("einvoice.pdf");
document.Save(path);
File.WriteAllLines(Path.GetFullPath("einvoice.expected-text.txt"), [$"Number {Number}", "Total due"]);
Console.WriteLine($"Wrote {path}: {invoice.Profile}, {invoice.Attachment.Name} ({invoice.Attachment.Relationship}), total {Money(total)}");
