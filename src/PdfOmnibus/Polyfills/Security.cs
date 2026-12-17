using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PdfOmnibus.Signatures;

namespace System.Security.Cryptography
{
    /// <summary>.NET 5's signature formats for DSA and ECDSA, for the netstandard2.0 build.</summary>
    internal enum DSASignatureFormat
    {
        IeeeP1363FixedFieldConcatenation,
        Rfc3279DerSequence,
    }
}

namespace System
{
    /// <summary>What .NET 5 to 7 added to keys, certificates and HttpClient, and PdfOmnibus uses, for the netstandard2.0 build.</summary>
    internal static class SecurityPolyfills
    {
        extension(ECDsa ecdsa)
        {
            public bool VerifyData(byte[] data, byte[] signature, HashAlgorithmName hashAlgorithm, DSASignatureFormat signatureFormat) =>
                ecdsa.VerifyData(data, signatureFormat == DSASignatureFormat.Rfc3279DerSequence ? EcdsaSignature.ToP1363(signature, ecdsa.KeySize) : signature, hashAlgorithm);
        }

        extension(X509Certificate2 certificate)
        {
            /// <summary>The serial number big-endian, as in the certificate: .NET Framework's GetSerialNumber gives it little-endian.</summary>
            public ReadOnlyMemory<byte> SerialNumberBytes
            {
                get
                {
                    byte[] serial = certificate.GetSerialNumber();
                    Array.Reverse(serial);
                    return serial;
                }
            }
        }

        // .NET 5's synchronous HTTP: here the asynchronous call, waited for off the caller's synchronization context.
        extension(HttpClient client)
        {
            public HttpResponseMessage Send(HttpRequestMessage request) => Threading.Tasks.Task.Run(() => client.SendAsync(request)).GetAwaiter().GetResult();
        }

        extension(HttpContent content)
        {
            public IO.Stream ReadAsStream() => Threading.Tasks.Task.Run(content.ReadAsStreamAsync).GetAwaiter().GetResult();
        }
    }
}
