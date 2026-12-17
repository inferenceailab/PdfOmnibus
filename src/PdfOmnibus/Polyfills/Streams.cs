using System.Buffers;
using System.IO.Compression;

namespace System.IO
{
    /// <summary>What .NET Core added to streams, files and folders, for the netstandard2.0 build.</summary>
    internal static class StreamPolyfills
    {
        extension(Stream stream)
        {
            public void Write(ReadOnlySpan<byte> buffer)
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
                try
                {
                    buffer.CopyTo(rented);
                    stream.Write(rented, 0, buffer.Length);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }

            public int Read(Span<byte> buffer)
            {
                byte[] rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
                try
                {
                    int read = stream.Read(rented, 0, buffer.Length);
                    rented.AsSpan(0, read).CopyTo(buffer);
                    return read;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }

            public void ReadExactly(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    int read = stream.Read(buffer, offset, count);
                    if (read == 0)
                    {
                        throw new EndOfStreamException("The stream ended before the bytes asked for.");
                    }

                    offset += read;
                    count -= read;
                }
            }

            public void ReadExactly(Span<byte> buffer)
            {
                byte[] read = new byte[buffer.Length];
                stream.ReadExactly(read, 0, read.Length);
                read.CopyTo(buffer);
            }
        }

        extension(File)
        {
            /// <summary>Moves a file, over one already there when <paramref name="overwrite"/>: by File.Replace, which swaps it in one step on NTFS.</summary>
            public static void Move(string sourceFileName, string destFileName, bool overwrite)
            {
                if (overwrite && File.Exists(destFileName))
                {
                    File.Replace(sourceFileName, destFileName, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(sourceFileName, destFileName);
                }
            }
        }

        extension(Directory)
        {
            public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions options)
            {
                var folders = new Stack<string>([path]);
                while (folders.Count > 0)
                {
                    string folder = folders.Pop();
                    string[] files, subfolders;
                    try
                    {
                        files = Directory.GetFiles(folder, searchPattern);
                        subfolders = options.RecurseSubdirectories ? Directory.GetDirectories(folder) : [];
                    }
                    catch (Exception e) when (options.IgnoreInaccessible && e is UnauthorizedAccessException or IOException)
                    {
                        continue;
                    }

                    foreach (string file in files)
                    {
                        yield return file;
                    }

                    for (int i = subfolders.Length - 1; i >= 0; i--)
                    {
                        folders.Push(subfolders[i]);
                    }
                }
            }
        }
    }

    /// <summary>.NET Core's <c>EnumerationOptions</c>, the two options PdfOmnibus sets.</summary>
    internal sealed class EnumerationOptions
    {
        public bool RecurseSubdirectories { get; set; }

        public bool IgnoreInaccessible { get; set; } = true;
    }
}

namespace System.IO.Compression
{
    /// <summary>
    /// .NET 6's <c>ZLibStream</c> (RFC 1950) for the netstandard2.0 build: the Deflate data of
    /// <see cref="DeflateStream"/> between a two-byte header and the Adler-32 checksum of what was compressed. Reading
    /// skips the header and stops at the end of the Deflate data, as .NET's does.
    /// </summary>
    internal sealed class ZLibStream : Stream
    {
        private const uint AdlerModulus = 65521;

        private readonly Stream _stream;
        private readonly DeflateStream _deflate;
        private readonly bool _compressing;
        private readonly bool _leaveOpen;
        private bool _started, _disposed;
        private uint _a = 1, _b;

        public ZLibStream(Stream stream, CompressionMode mode, bool leaveOpen = false)
            : this(stream, mode, CompressionLevel.Optimal, leaveOpen)
        {
        }

        public ZLibStream(Stream stream, CompressionLevel level, bool leaveOpen = false)
            : this(stream, CompressionMode.Compress, level, leaveOpen)
        {
        }

        private ZLibStream(Stream stream, CompressionMode mode, CompressionLevel level, bool leaveOpen)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            _compressing = mode == CompressionMode.Compress;
            _leaveOpen = leaveOpen;
            _deflate = _compressing ? new DeflateStream(stream, level, leaveOpen: true) : new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
            if (_compressing)
            {
                // CMF 0x78: Deflate with a 32 KB window; FLG: the level, and the check bits that make CMF FLG divisible by 31.
                _stream.WriteByte(0x78);
                _stream.WriteByte(level switch { CompressionLevel.Fastest => 0x01, CompressionLevel.NoCompression => 0x01, _ => 0x9C });
            }
        }

        public override bool CanRead => !_compressing;

        public override bool CanWrite => _compressing;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_started)
            {
                _started = true;
                int cmf = _stream.ReadByte(), flg = _stream.ReadByte();
                if (cmf < 0 || flg < 0 || (cmf & 0x0F) != 8 || ((cmf << 8) | flg) % 31 != 0)
                {
                    throw new InvalidDataException("The data doesn't start with a zlib header.");
                }

                if ((flg & 0x20) != 0)
                {
                    throw new InvalidDataException("The data asks for a preset dictionary, which PdfOmnibus doesn't have.");
                }
            }

            return _deflate.Read(buffer, offset, count);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            for (int i = offset; i < offset + count; i++)
            {
                _a = (_a + buffer[i]) % AdlerModulus;
                _b = (_b + _a) % AdlerModulus;
            }

            _deflate.Write(buffer, offset, count);
        }

        public override void Flush() => _deflate.Flush();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _deflate.Dispose();
                if (_compressing)
                {
                    uint adler = (_b << 16) | _a;
                    _stream.Write([(byte)(adler >> 24), (byte)(adler >> 16), (byte)(adler >> 8), (byte)adler], 0, 4);
                }

                if (!_leaveOpen)
                {
                    _stream.Dispose();
                }
            }

            base.Dispose(disposing);
        }
    }
}
