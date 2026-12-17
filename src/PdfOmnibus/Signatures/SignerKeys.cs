#if NET // the netstandard2.0 build signs with CmsWriter
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PdfOmnibus.Signatures;

/// <summary>
/// Keys that sign through an <see cref="ISigner"/>, so <see cref="System.Security.Cryptography.Pkcs.SignedCms"/>
/// builds the CMS structure while the private key stays wherever the signer keeps it. They know only the public
/// key, for checking the signature that comes back.
/// </summary>
internal static class SignerKeys
{
    public static AsymmetricAlgorithm For(ISigner signer, HashAlgorithmName hashAlgorithm)
    {
        if (signer.Certificate.GetRSAPublicKey() is { } rsa)
        {
            return new SignerRsa(signer, rsa);
        }

        return signer.Certificate.GetECDsaPublicKey() is { } ecdsa
            ? new SignerEcdsa(signer, ecdsa, hashAlgorithm)
            : throw new NotSupportedException("The signer's certificate has neither an RSA nor an ECDSA key.");
    }

    private sealed class SignerRsa : RSA
    {
        private readonly ISigner _signer;
        private readonly RSA _publicKey;

        public SignerRsa(ISigner signer, RSA publicKey)
        {
            _signer = signer;
            _publicKey = publicKey;
            KeySizeValue = publicKey.KeySize;
            LegalKeySizesValue = [new KeySizes(publicKey.KeySize, publicKey.KeySize, 0)];
        }

        public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            padding == RSASignaturePadding.Pkcs1
                ? _signer.Sign(hash, hashAlgorithm)
                : throw new CryptographicException("PdfOmnibus signs with PKCS #1 v1.5 padding.");

        public override bool VerifyHash(byte[] hash, byte[] signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) =>
            _publicKey.VerifyHash(hash, signature, hashAlgorithm, padding);

        public override RSAParameters ExportParameters(bool includePrivateParameters) =>
            includePrivateParameters ? throw new CryptographicException("The signer's private key isn't here.") : _publicKey.ExportParameters(false);

        public override void ImportParameters(RSAParameters parameters) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _publicKey.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class SignerEcdsa : ECDsa
    {
        private readonly ISigner _signer;
        private readonly ECDsa _publicKey;
        private readonly HashAlgorithmName _hashAlgorithm;

        public SignerEcdsa(ISigner signer, ECDsa publicKey, HashAlgorithmName hashAlgorithm)
        {
            _signer = signer;
            _publicKey = publicKey;
            _hashAlgorithm = hashAlgorithm;
            KeySizeValue = publicKey.KeySize;
            LegalKeySizesValue = [new KeySizes(publicKey.KeySize, publicKey.KeySize, 0)];
        }

        public override byte[] SignHash(byte[] hash) => _signer.Sign(hash, _hashAlgorithm);

        public override bool VerifyHash(byte[] hash, byte[] signature) => _publicKey.VerifyHash(hash, signature);

        public override ECParameters ExportParameters(bool includePrivateParameters) =>
            includePrivateParameters ? throw new CryptographicException("The signer's private key isn't here.") : _publicKey.ExportParameters(false);

        public override ECParameters ExportExplicitParameters(bool includePrivateParameters) =>
            includePrivateParameters ? throw new CryptographicException("The signer's private key isn't here.") : _publicKey.ExportExplicitParameters(false);

        public override void ImportParameters(ECParameters parameters) => throw new NotSupportedException();

        public override void GenerateKey(ECCurve curve) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _publicKey.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
#endif
