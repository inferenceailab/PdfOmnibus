using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfOmnibus.Signatures;

/// <summary>
/// What signs a document: the signer's certificate, and the signature over a hash. Implement it to sign with a key
/// PdfOmnibus never sees, in a hardware security module, a smart card or a remote signing service; use
/// <see cref="CertificateSigner"/> for a certificate with its private key at hand.
/// </summary>
/// <remarks>
/// PdfOmnibus builds the CMS signature around what <see cref="Sign"/> returns (ISO 32000-1, 12.8.3.3; RFC 5652): it
/// hashes the signed attributes and asks for one signature over that hash, once per document signed.
/// </remarks>
public interface ISigner
{
    /// <summary>The signer's certificate; the public part is enough.</summary>
    X509Certificate2 Certificate { get; }

    /// <summary>Certificates between the signer's and a trusted root, to embed so readers can check the chain. May be empty.</summary>
    IReadOnlyList<X509Certificate2> Chain { get; }

    /// <summary>
    /// The signature over <paramref name="hash"/>, made with the certificate's private key: RSA with PKCS #1 v1.5
    /// padding, or ECDSA as r and s, each as long as the curve's order (IEEE P1363).
    /// </summary>
    byte[] Sign(byte[] hash, HashAlgorithmName hashAlgorithm);
}

/// <summary>Signs with a certificate that has its private key, such as one loaded from a .pfx file.</summary>
/// <example><code>
/// var certificate = X509CertificateLoader.LoadPkcs12FromFile("signer.pfx", password);
/// document.Sign("signed.pdf", new CertificateSigner(certificate));
/// </code></example>
public sealed class CertificateSigner : ISigner
{
    /// <param name="certificate">The signer's certificate, with its RSA or ECDSA private key.</param>
    /// <param name="chain">Certificates between it and a trusted root, to embed.</param>
    /// <exception cref="ArgumentException">The certificate has no RSA or ECDSA private key.</exception>
    public CertificateSigner(X509Certificate2 certificate, IEnumerable<X509Certificate2>? chain = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey || (certificate.GetRSAPublicKey() is null && certificate.GetECDsaPublicKey() is null))
        {
            throw new ArgumentException("The certificate needs its RSA or ECDSA private key.", nameof(certificate));
        }

        Certificate = certificate;
        Chain = [.. chain ?? []];
    }

    /// <inheritdoc/>
    public X509Certificate2 Certificate { get; }

    /// <inheritdoc/>
    public IReadOnlyList<X509Certificate2> Chain { get; }

    /// <inheritdoc/>
    public byte[] Sign(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        using RSA? rsa = Certificate.GetRSAPrivateKey();
        if (rsa is not null)
        {
            return rsa.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
        }

        using ECDsa ecdsa = Certificate.GetECDsaPrivateKey() ?? throw new InvalidOperationException("The certificate has no private key.");
        return ecdsa.SignHash(hash);
    }
}
