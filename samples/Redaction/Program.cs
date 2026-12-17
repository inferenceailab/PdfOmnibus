// A letter with personal data, and the same letter redacted: the recipient's name wherever the page shows it, an
// account number, which shows "Withheld" instead, the signature, an image, the address label on a photo of her parcel,
// a JPEG, her name and signature on a scan of the delivery note she signed, a CCITT fax image, her name and account
// number on a scanned bank statement, JBIG2 whose two pages share one dictionary of symbols, and her name and member
// number on a colour scan of her library card, JPEG 2000. They are removed from the file, not covered: the text after
// them stays where it was, the rest of the photo and of the scans too, and the document's title, which named the
// recipient, goes. The statement's other page is coded anew without the shared symbols, which held the shapes of what
// was redacted; the card, coded lossily, also loses the few pixels around each mark where its coding left traces.
// `dotnet run --project samples/Redaction` writes letter.pdf, letter-marked.pdf (the marks, for review) and
// letter-redacted.pdf. CI checks the redacted letter: pypdf, poppler and MuPDF extract none of what was redacted, the
// decompressed file doesn't hold it, the areas render black, and the rest of the page renders as before
// (tools/validate). The people and the bank account are made up.
using PdfOmnibus;
using PdfOmnibus.Annotations;
using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Images;
using PdfOmnibus.Reading;

// The letter: a letterhead, an address, a few lines, a signature drawn as an image with a soft mask, and a photo.
var letter = new PdfDocument { Info = { Title = "Letter to Ada Lovelace", Author = "PdfOmnibus samples" } };
PdfPage page = letter.AddPage(PageSize.A4);
page.Content.BeginText().SetFont(StandardFont.HelveticaBold, 16).MoveTextPosition(72, 770).ShowText("Lumen Paper Co.").EndText();
page.Content.BeginText().SetFont(StandardFont.Helvetica, 11).SetLeading(16).MoveTextPosition(72, 690)
    .ShowText("Ada Lovelace").NextLineAndShowText("12 Analytical Lane").NextLineAndShowText("London").EndText();
page.Content.BeginText().SetFont(StandardFont.Helvetica, 11).SetLeading(16).MoveTextPosition(72, 590)
    .ShowText("Dear Ada Lovelace,")
    .NextLine()
    .NextLineAndShowText("We have closed your account NL91 ABNA 0417 1643 00 as you asked.")
    .NextLineAndShowText("The balance of EUR 1,815.12 was paid out on 2 December 2026.")
    .NextLine()
    .NextLineAndShowText("Kind regards,").EndText();
page.Content.DrawImage(Signature(), 72, 440, 150, 50);
page.Content.BeginText().SetFont(StandardFont.Helvetica, 11).MoveTextPosition(72, 420).ShowText("Customer service").EndText();

// The photo, 320 by 200 pixels, drawn 180 by 112.5 points: its address label is pixels 190 to 300 across, 40 to 110 down.
page.Content.DrawImage(PdfImage.FromJpeg(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "assets", "parcel.jpg"))), 360, 600, 180, 112.5);
page.Content.BeginText().SetFont(StandardFont.Helvetica, 9).MoveTextPosition(360, 588).ShowText("Your parcel, as it was delivered").EndText();

// The scan of the delivery note she signed, as a scanner writes one: the page a single image, one bit a pixel at
// 150 dpi, coded as CCITT Group 4 (drawn by tools/fixtures/make_ccitt_fixtures.py).
letter.ImportPages(PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "assets", "delivery-note.pdf")).Pages);

// Her bank's closing statement, scanned with JBIG2's symbol coding: each page an image whose letters are symbols of
// one dictionary the two pages share (/JBIG2Globals), drawn by tools/fixtures/make_jbig2_fixtures.py.
letter.ImportPages(PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "assets", "statement.pdf")).Pages);

// Her library card, scanned in colour at 300 dpi and coded as JPEG 2000 at 20:1, as scanners code colour (drawn by
// tools/fixtures/make_jpx_fixtures.py).
letter.ImportPages(PdfDocument.Open(Path.Combine(AppContext.BaseDirectory, "assets", "membership-card.pdf")).Pages);
string original = Path.GetFullPath("letter.pdf");
letter.Save(original);

// The marks, made on the saved letter as on any file: the name wherever it is, the account number, the signature.
PdfDocument marked = PdfDocument.Open(original);
PdfPage first = marked.Pages[0];
IReadOnlyList<PdfAnnotation> names = first.MarkForRedaction("Ada Lovelace", new RedactionOptions { Subject = "Personal data" });
IReadOnlyList<PdfAnnotation> account = first.MarkForRedaction("NL91 ABNA 0417 1643 00", new RedactionOptions { OverlayText = "Withheld", Alignment = PdfOmnibus.Text.TextAlignment.Center, Subject = "Account" });
PdfAnnotation signature = first.AddRedaction(68, 436, 158, 58, new RedactionOptions { Subject = "Signature" });
// The label is pixels 190 to 300 across and 40 to 110 down; the mark takes pixels 184 to 304 and 40 to 112, the 8×8
// blocks it lies in, which a JPEG redaction clears whole (0.5625 points a pixel).
PdfAnnotation label = first.AddRedaction(463.5, 649.5, 67.5, 40.5, new RedactionOptions { Subject = "Address label" });
// On the scan (0.48 points a pixel), her name, pixels 420 to 602 across and 438 to 460 down, and her signature, 167 to
// 525 across and 1056 to 1162 down. A CCITT image loses just the pixels the marks reach.
PdfPage scan = marked.Pages[1];
PdfAnnotation scannedName = scan.AddRedaction(198, 618, 94, 17, new RedactionOptions { Subject = "Personal data" });
PdfAnnotation scannedSignature = scan.AddRedaction(76, 281, 180, 57, new RedactionOptions { Subject = "Signature" });
// On the statement's first page (0.48 points a pixel), her name, pixels 450 to 620 across and 306 to 326 down, and her
// account number, 450 to 777 and 361 to 380. Its second page shares the symbols, so it is coded anew without them.
PdfPage statement = marked.Pages[2];
PdfAnnotation statementName = statement.AddRedaction(213, 682, 88, 16, new RedactionOptions { Subject = "Personal data" });
PdfAnnotation statementAccount = statement.AddRedaction(213, 656, 163, 16, new RedactionOptions { Subject = "Account" });
// On the card (0.24 points a pixel, its top-left corner at 72, 770), her name, pixels 370 to 651 across and 274 to
// 306 down, and her member number, 370 to 682 and 386 to 416, each mark 4 pixels wider all round. The JPEG 2000 image
// loses the pixels the marks reach and the 8 around them, where its lossy coding left traces of what was there.
PdfPage card = marked.Pages[4]; // after the statement's two pages
PdfAnnotation cardName = card.AddRedaction(159.84, 695.6, 69.36, 9.6, new RedactionOptions { Subject = "Personal data" });
PdfAnnotation cardNumber = card.AddRedaction(159.84, 669.2, 76.8, 9.12, new RedactionOptions { Subject = "Member number" });
marked.Save(Path.GetFullPath("letter-marked.pdf"));

// Applied: the content goes, the areas are filled, the marks go; the title, which named her, goes with the metadata.
PdfDocument redacted = PdfDocument.Open(Path.GetFullPath("letter-marked.pdf"));
RedactionReport report = redacted.ApplyRedactions(new RedactionCleanup { RemoveMetadata = true });
redacted.Save(Path.GetFullPath("letter-redacted.pdf"));

// What CI checks: what must be gone, what must stay, the black areas, and the rest looking as before.
File.WriteAllLines(Path.GetFullPath("letter-redacted.redacted-text.txt"), ["Ada Lovelace", "Lovelace", "NL91 ABNA 0417 1643 00", "0417 1643"]);
File.WriteAllLines(Path.GetFullPath("letter-redacted.expected-text.txt"),
    ["Lumen Paper Co.", "12 Analytical Lane", "The balance of EUR 1,815.12 was paid out on 2 December 2026.", "Kind regards,", "Withheld"]);
string Area(int page, Quad q, string text = "") => FormattableString.Invariant($"{page} {q.Left:0.##} {q.Bottom:0.##} {q.Right:0.##} {q.Top:0.##}{text}");
File.WriteAllLines(Path.GetFullPath("letter-redacted.redacted-areas.txt"),
[
    .. names.Append(signature).Append(label).SelectMany(mark => mark.QuadPoints).Select(q => Area(1, q)),
    .. account.SelectMany(mark => mark.QuadPoints).Select(q => Area(1, q, " text")),
    .. new[] { scannedName, scannedSignature }.SelectMany(mark => mark.QuadPoints).Select(q => Area(2, q)),
    .. new[] { statementName, statementAccount }.SelectMany(mark => mark.QuadPoints).Select(q => Area(3, q)),
    .. new[] { cardName, cardNumber }.SelectMany(mark => mark.QuadPoints).Select(q => Area(5, q)),
]);
File.WriteAllText(Path.GetFullPath("letter-redacted.renders-like.txt"), "letter.pdf\n");
File.WriteAllLines(Path.GetFullPath("letter-marked.expected-annotations.txt"),
    [.. first.Annotations.Select(a => $"1 {a.Subtype}"), .. scan.Annotations.Select(a => $"2 {a.Subtype}"), .. statement.Annotations.Select(a => $"3 {a.Subtype}"),
        .. card.Annotations.Select(a => $"5 {a.Subtype}")]);
File.WriteAllText(Path.GetFullPath("letter-redacted.expected-annotations.txt"), "");

Console.WriteLine($"Wrote {original}, its marks and the redacted letter: {report.Applied} marks applied, {report.GlyphsRemoved} glyphs and {report.ImagesRemoved} image removed, {report.ImagesCleared} images cleared where marked");
foreach (string warning in report.Warnings)
{
    Console.WriteLine($"  {warning}");
}

// A signature: a few strokes in dark blue on a transparent background, 300 by 100 pixels.
static PdfImage Signature()
{
    const int width = 300, height = 100;
    var color = new byte[width * height * 3];
    var alpha = new byte[width * height];
    for (int i = 0; i < width * height; i++)
    {
        (color[(i * 3) + 0], color[(i * 3) + 1], color[(i * 3) + 2]) = (20, 30, 110);
    }

    for (int x = 10; x < 290; x++)
    {
        double t = x / 290.0;
        int y = (int)(50 + (25 * Math.Sin(t * 14)) - (15 * t));
        for (int dy = -2; dy <= 2; dy++)
        {
            if (y + dy is >= 0 and < height)
            {
                alpha[((y + dy) * width) + x] = 255;
            }
        }
    }

    return PdfImage.FromPixels(width, height, DeviceColorSpace.DeviceRgb, color, alpha);
}
