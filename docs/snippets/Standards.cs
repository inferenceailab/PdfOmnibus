using PdfOmnibus;
using PdfOmnibus.Fonts;
using PdfOmnibus.Structure;
using PdfOmnibus.Text;

namespace Snippets;

/// <summary>The examples of docs/site/guide/standards.md.</summary>
internal static class Standards
{
    public static void Run()
    {
        #region pdfa
        // PDF/A embeds everything: the standard fonts are replaced by fonts with the same widths, from the resolver.
        var archive = new PdfDocument
        {
            PdfA = PdfAConformance.PdfA2b,
            FontResolver = new FontRegistry().AddFile("Helvetica", FontStyle.Regular, "LiberationSans-Regular.ttf"),
        };
        archive.Info.Title = "An archived document";
        PdfPage page = archive.AddPage(PageSize.A4);
        page.Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, page.Height - 72).ShowText("Kept for decades.").EndText();
        archive.Save("archive.pdf");
        #endregion

        #region pdfua
        // Tagged for assistive technology: a structure tree that says what each piece of content is, and in what order.
        var accessible = new PdfDocument
        {
            PdfUA = PdfUAConformance.PdfUA1,
            PdfA = PdfAConformance.PdfA2a,
            Language = "en",
            FontResolver = new FontRegistry().AddFile("Helvetica", FontStyle.Regular, "LiberationSans-Regular.ttf"),
        };
        accessible.Info.Title = "An accessible document";
        PdfPage first = accessible.AddPage(PageSize.A4);
        PdfStructureElement root = accessible.Structure.Root;

        PdfStructureElement heading = root.Add("H1");
        first.Content.BeginTag(heading)
            .DrawText(TextBlock.Create("A heading", new TextStyle(StandardFont.Helvetica, 20), 450), 72, first.Height - 72)
            .EndTag();

        PdfStructureElement paragraph = root.Add("P");
        first.Content.BeginTag(paragraph)
            .DrawText(TextBlock.Create("A paragraph, read after the heading.", new TextStyle(StandardFont.Helvetica, 11), 450), 72, first.Height - 110)
            .EndTag();

        // What isn't content, such as a rule, is marked as an artifact: readers skip it.
        first.Content.BeginArtifact().MoveTo(72, first.Height - 130).LineTo(522, first.Height - 130).Stroke().EndTag();
        accessible.Save("accessible.pdf");
        #endregion

        #region attachments
        // Files travel inside the PDF: a viewer lists them, and they come out byte for byte.
        var report = new PdfDocument();
        report.AddPage(PageSize.A4).Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 770).ShowText("Figures attached").EndText();
        report.Attachments.Add("figures.csv", "month;sales\n1;120\n2;135\n"u8.ToArray(), "text/csv", "The figures as a table");
        report.Save("report.pdf");

        foreach (PdfAttachment file in PdfDocument.Open("report.pdf").Attachments)
        {
            Console.WriteLine($"{file.Name}: {file.MimeType}, {file.GetData().Length} bytes");
        }
        #endregion

        #region einvoice
        // A ZUGFeRD / Factur-X invoice: PDF/A-3 pages for people, the CII XML inside for software.
        var invoice = new PdfDocument
        {
            PdfA = PdfAConformance.PdfA3b,
            FontResolver = new FontRegistry().AddFile("Helvetica", FontStyle.Regular, "LiberationSans-Regular.ttf"),
        };
        invoice.Info.Title = "Invoice INV-2026-0001";
        invoice.AddPage(PageSize.A4).Content.BeginText().SetFont(StandardFont.Helvetica, 12).MoveTextPosition(72, 770).ShowText("Invoice INV-2026-0001").EndText();
        PdfInvoice attached = invoice.AttachInvoice(File.ReadAllBytes("invoice.xml")); // its profile comes from the XML
        invoice.Save("einvoice.pdf");

        PdfInvoice? read = PdfDocument.Open("einvoice.pdf").Invoice;
        Console.WriteLine($"{read?.Attachment.Name}: {read?.Profile}, as attached: {attached.Profile}");
        #endregion
    }
}
