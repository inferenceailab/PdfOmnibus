using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus;
using PdfOmnibus.Fonts;
using PdfOmnibus.Forms;
using PdfOmnibus.Security;
using PdfOmnibus.Signatures;

namespace Snippets;

/// <summary>The examples of docs/site/guide/forms-and-signatures.md.</summary>
internal static class FormsAndSignatures
{
    public static void Run()
    {
        #region create-form
        var document = new PdfDocument();
        PdfPage page = document.AddPage(PageSize.A4);
        PdfForm form = document.Form;
        form.AddTextField("name", page, x: 180, y: 700, width: 250, height: 20);
        form.AddCheckBox("agree", page, x: 180, y: 670, size: 14);
        document.Save("form.pdf");
        #endregion

        #region fill-form
        PdfDocument filled = PdfDocument.Open("form.pdf");
        ((PdfTextField)filled.Form["name"]!).Value = "Ada Lovelace";
        ((PdfCheckBox)filled.Form["agree"]!).IsChecked = true;
        filled.Save("form-filled.pdf");   // PdfOmnibus draws the values, so every viewer shows them
        #endregion

        #region fallback-fonts
        // Text the field's font can't show, such as Greek or Chinese, is drawn in the first fallback font that has
        // every character: here Liberation Sans for Greek; for Chinese, a font such as Noto Sans SC.
        PdfDocument greek = PdfDocument.Open("form.pdf");
        greek.Form.FallbackFonts.Add(new FontSource(File.ReadAllBytes("LiberationSans-Regular.ttf")));
        ((PdfTextField)greek.Form["name"]!).Value = "Ωμέγα";
        greek.Save("form-greek.pdf");
        #endregion

        #region sign
        // A certificate of your own here; in practice, one from your certificate authority or a smart card.
        using RSA key = RSA.Create(3072);
        var request = new CertificateRequest("CN=Ada Lovelace", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        PdfDocument contract = PdfDocument.Open("form-filled.pdf");
        contract.Sign("signed.pdf", new CertificateSigner(certificate), new PdfSignatureOptions
        {
            Reason = "Approved",
            Location = "London",
        });
        #endregion

        #region verify
        foreach (PdfSignatureReport report in PdfDocument.Open("signed.pdf").VerifySignatures(new PdfSignatureVerificationOptions { TrustedRoots = [certificate] }))
        {
            Console.WriteLine($"{report.FieldName}: intact {report.DigestMatches && report.SignatureVerifies}, covers {report.Coverage}, trusted {report.Chain?.Trusted}");
        }
        #endregion

        #region encrypt
        PdfDocument secret = PdfDocument.Open("form-filled.pdf");
        secret.Encryption = new PdfEncryption("open sesame", "owner secret", PdfPermissions.Print);  // AES-256
        secret.Save("encrypted.pdf");

        PdfDocument opened = PdfDocument.Open("encrypted.pdf", new PdfOpenOptions { Password = "open sesame" });
        Console.WriteLine($"{opened.Pages.Count} page(s), decrypted");
        #endregion
    }
}
