using System.Security.Cryptography;

namespace System
{
    // What .NET 5 to 7 added to cryptography, and PdfOmnibus uses, for the netstandard2.0 build. Each hash type
    // has a class of its own: their static extension members would collide in one. The classes are in System, so they
    // are found wherever the types are.
    internal static class MD5Polyfill
    {
        extension(MD5)
        {
            public static byte[] HashData(byte[] source) => CryptoPolyfills.Hash(MD5.Create(), source);

            public static byte[] HashData(ReadOnlySpan<byte> source) => CryptoPolyfills.Hash(MD5.Create(), source.ToArray());
        }
    }

    internal static class SHA1Polyfill
    {
        extension(SHA1)
        {
            public static byte[] HashData(byte[] source) => CryptoPolyfills.Hash(SHA1.Create(), source);

            public static byte[] HashData(ReadOnlySpan<byte> source) => CryptoPolyfills.Hash(SHA1.Create(), source.ToArray());
        }
    }

    internal static class SHA256Polyfill
    {
        extension(SHA256)
        {
            public static byte[] HashData(byte[] source) => CryptoPolyfills.Hash(SHA256.Create(), source);

            public static byte[] HashData(ReadOnlySpan<byte> source) => CryptoPolyfills.Hash(SHA256.Create(), source.ToArray());
        }
    }

    internal static class SHA384Polyfill
    {
        extension(SHA384)
        {
            public static byte[] HashData(byte[] source) => CryptoPolyfills.Hash(SHA384.Create(), source);

            public static byte[] HashData(ReadOnlySpan<byte> source) => CryptoPolyfills.Hash(SHA384.Create(), source.ToArray());
        }
    }

    internal static class SHA512Polyfill
    {
        extension(SHA512)
        {
            public static byte[] HashData(byte[] source) => CryptoPolyfills.Hash(SHA512.Create(), source);

            public static byte[] HashData(ReadOnlySpan<byte> source) => CryptoPolyfills.Hash(SHA512.Create(), source.ToArray());
        }
    }

    internal static class CryptoPolyfills
    {
        extension(RandomNumberGenerator)
        {
            public static byte[] GetBytes(int count)
            {
                byte[] bytes = new byte[count];
                using var random = RandomNumberGenerator.Create();
                random.GetBytes(bytes);
                return bytes;
            }

            public static void Fill(Span<byte> data) => RandomNumberGenerator.GetBytes(data.Length).CopyTo(data);
        }

        extension(SymmetricAlgorithm algorithm)
        {
            public byte[] EncryptCbc(byte[] plaintext, byte[] iv, PaddingMode padding = PaddingMode.PKCS7) => Transform(algorithm, CipherMode.CBC, padding, iv, plaintext, encrypt: true);

            public byte[] EncryptCbc(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> iv, PaddingMode padding = PaddingMode.PKCS7) =>
                Transform(algorithm, CipherMode.CBC, padding, iv.ToArray(), plaintext.ToArray(), encrypt: true);

            public byte[] DecryptCbc(byte[] ciphertext, byte[] iv, PaddingMode padding = PaddingMode.PKCS7) => Transform(algorithm, CipherMode.CBC, padding, iv, ciphertext, encrypt: false);

            public byte[] DecryptCbc(ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> iv, PaddingMode padding = PaddingMode.PKCS7) =>
                Transform(algorithm, CipherMode.CBC, padding, iv.ToArray(), ciphertext.ToArray(), encrypt: false);

            public byte[] EncryptEcb(byte[] plaintext, PaddingMode padding) => Transform(algorithm, CipherMode.ECB, padding, null, plaintext, encrypt: true);

            public byte[] DecryptEcb(byte[] ciphertext, PaddingMode padding) => Transform(algorithm, CipherMode.ECB, padding, null, ciphertext, encrypt: false);
        }

        extension(IncrementalHash hash)
        {
            public void AppendData(ReadOnlySpan<byte> data) => hash.AppendData(data.ToArray());
        }

        internal static byte[] Hash(HashAlgorithm algorithm, byte[] source)
        {
            using (algorithm)
            {
                return algorithm.ComputeHash(source);
            }
        }

        // A one-shot transform, as .NET's EncryptCbc and the others: the algorithm's own Mode and Padding are left as they were.
        private static byte[] Transform(SymmetricAlgorithm algorithm, CipherMode mode, PaddingMode padding, byte[]? iv, byte[] data, bool encrypt)
        {
            (CipherMode oldMode, PaddingMode oldPadding) = (algorithm.Mode, algorithm.Padding);
            try
            {
                (algorithm.Mode, algorithm.Padding) = (mode, padding);
                byte[] vector = iv ?? new byte[algorithm.BlockSize / 8];
                using ICryptoTransform transform = encrypt ? algorithm.CreateEncryptor(algorithm.Key, vector) : algorithm.CreateDecryptor(algorithm.Key, vector);
                return transform.TransformFinalBlock(data, 0, data.Length);
            }
            finally
            {
                (algorithm.Mode, algorithm.Padding) = (oldMode, oldPadding);
            }
        }
    }
}

namespace System.Security.Cryptography
{
    /// <summary>.NET Core's <c>CryptographicOperations</c>, the members PdfOmnibus uses.</summary>
    internal static class CryptographicOperations
    {
        public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            int difference = 0;
            for (int i = 0; i < left.Length; i++)
            {
                difference |= left[i] ^ right[i];
            }

            return difference == 0;
        }

        public static void ZeroMemory(Span<byte> buffer) => buffer.Clear();

        public static byte[] HashData(HashAlgorithmName algorithm, byte[] source)
        {
            using var hash = IncrementalHash.CreateHash(algorithm);
            hash.AppendData(source);
            return hash.GetHashAndReset();
        }

        public static byte[] HashData(HashAlgorithmName algorithm, ReadOnlySpan<byte> source) => HashData(algorithm, source.ToArray());
    }
}
