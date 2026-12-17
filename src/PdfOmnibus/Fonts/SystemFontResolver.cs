using System.Buffers.Binary;
using System.Text;

namespace PdfOmnibus.Fonts;

/// <summary>
/// Finds the fonts installed on this machine (or in folders you name) by family and style, for documents that name
/// fonts the way word processors and XSL-FO stylesheets do: <c>Arial</c>, bold.
/// </summary>
/// <remarks>
/// <para>The folders are read once, on first use: each OpenType font file and collection (.ttf, .otf, .ttc) gives its
/// family name and style from its own name and OS/2 tables, not from its file name. Where a family's style is
/// installed with both TrueType and CFF outlines, the TrueType font is chosen, which can also stand in for a standard
/// font in PDF/A. Variable fonts with CFF2 outlines are left out, as PdfOmnibus doesn't embed them.</para>
/// <para>As with <see cref="FontRegistry"/>, styles must match: asking for bold where only a regular face is
/// installed returns null.</para>
/// <para>Output then depends on what is installed, which <see cref="IFontResolver"/> is there to avoid. Use it
/// where the machine's fonts are the point, and a <see cref="FontRegistry"/> where output must be the same
/// everywhere.</para>
/// </remarks>
public sealed class SystemFontResolver : IFontResolver
{
    private static readonly string[] Extensions = [".ttf", ".otf", ".ttc"];
    private readonly Lazy<Dictionary<string, List<Face>>> _faces;

    /// <summary>The operating system's font folders, the user's own included.</summary>
    public SystemFontResolver()
        : this(DefaultFolders())
    {
    }

    /// <summary>The fonts in these folders and their subfolders.</summary>
    public SystemFontResolver(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        string[] list = [.. folders];
        _faces = new Lazy<Dictionary<string, List<Face>>>(() => Index(list));
    }

    /// <summary>The families found, in no particular order.</summary>
    public IReadOnlyCollection<string> Families => _faces.Value.Keys;

    /// <inheritdoc/>
    public FontSource? Resolve(string family, FontStyle style)
    {
        ArgumentNullException.ThrowIfNull(family);
        if (!_faces.Value.TryGetValue(family.Trim(), out List<Face>? faces))
        {
            return null;
        }

        // The face of this style; of several (a font installed twice), the one closest to regular or bold weight,
        // TrueType before CFF.
        int weight = style.HasFlag(FontStyle.Bold) ? 700 : 400;
        Face? face = faces.Where(f => f.Style == style).OrderBy(f => Math.Abs(f.Weight - weight)).ThenBy(f => f.Cff).FirstOrDefault();
        return face is null ? null : new FontSource(File.ReadAllBytes(face.Path), face.Index, face.Path);
    }

    // Windows: the system folder and the user's; macOS: the system, local and user library folders; elsewhere the
    // freedesktop folders.
    private static IEnumerable<string> DefaultFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            yield break;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return Path.Combine(home, "Library", "Fonts");
            yield break;
        }

        yield return "/usr/share/fonts";
        yield return "/usr/local/share/fonts";
        yield return Path.Combine(home, ".local", "share", "fonts");
        yield return Path.Combine(home, ".fonts");
    }

    private static Dictionary<string, List<Face>> Index(string[] folders)
    {
        var faces = new Dictionary<string, List<Face>>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in folders.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string path in files.Where(p => Extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)))
            {
                foreach (Face face in Read(path))
                {
                    if (!faces.TryGetValue(face.Family, out List<Face>? list))
                    {
                        faces[face.Family] = list = [];
                    }

                    list.Add(face);
                }
            }
        }

        return faces;
    }

    // The faces of a font file, from the name and OS/2 tables of each: only those tables are read, not the file.
    private static List<Face> Read(string path)
    {
        var faces = new List<Face>();
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
            byte[] header = Bytes(file, 0, 12);
            var offsets = new List<long>();
            if (header.AsSpan().StartsWith("ttcf"u8))
            {
                int count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)), 256);
                byte[] table = Bytes(file, 12, count * 4);
                for (int i = 0; i < count; i++)
                {
                    offsets.Add(BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i * 4)));
                }
            }
            else
            {
                offsets.Add(0);
            }

            for (int index = 0; index < offsets.Count; index++)
            {
                if (ReadFace(file, offsets[index], path, index) is { } face)
                {
                    faces.Add(face);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            // A font file that can't be read is left out, as the system's own font list leaves it out.
        }

        return faces;
    }

    private static Face? ReadFace(FileStream file, long offset, string path, int index)
    {
        byte[] offsetTable = Bytes(file, offset, 12);
        uint version = BinaryPrimitives.ReadUInt32BigEndian(offsetTable);
        if (version is not (0x00010000 or 0x74727565 or 0x4F54544F)) // TrueType outlines ("true" on old Apple fonts), or CFF ("OTTO")
        {
            return null;
        }

        int tables = BinaryPrimitives.ReadUInt16BigEndian(offsetTable.AsSpan(4));
        byte[] directory = Bytes(file, offset + 12, tables * 16);
        (long Offset, int Length)? name = null, os2 = null;
        bool cff2 = false;
        for (int i = 0; i < tables; i++)
        {
            ReadOnlySpan<byte> record = directory.AsSpan(i * 16, 16);
            cff2 |= record[..4].SequenceEqual("CFF2"u8);
            var location = ((long)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(record[12..]), 1 << 20));
            if (record[..4].SequenceEqual("name"u8))
            {
                name = location;
            }
            else if (record[..4].SequenceEqual("OS/2"u8))
            {
                os2 = location;
            }
        }

        if (name is not { } nameTable || cff2)
        {
            return null;
        }

        Dictionary<int, string> names = Names(Bytes(file, nameTable.Offset, nameTable.Length));
        string family = names.GetValueOrDefault(16) ?? names.GetValueOrDefault(1) ?? "";
        string subfamily = names.GetValueOrDefault(17) ?? names.GetValueOrDefault(2) ?? "";
        if (family.Length == 0)
        {
            return null;
        }

        int weight = 400;
        bool italic = subfamily.Contains("Italic", StringComparison.OrdinalIgnoreCase) || subfamily.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
        if (os2 is { Length: >= 64 } os2Table)
        {
            byte[] table = Bytes(file, os2Table.Offset, 64);
            weight = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(4));
            italic |= (BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(62)) & 1) != 0; // fsSelection bit 0: italic
        }

        bool bold = weight >= 600 || (weight == 400 && subfamily.Contains("Bold", StringComparison.OrdinalIgnoreCase));
        FontStyle style = (bold ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);
        return new Face(family, style, weight, path, index, version == 0x4F54544F);
    }

    // The family and subfamily names, typographic ones (16, 17) included: English (Windows en-US or Macintosh Roman)
    // when there is one, else the first.
    private static Dictionary<int, string> Names(byte[] table)
    {
        var english = new Dictionary<int, string>();
        var any = new Dictionary<int, string>();
        if (table.Length < 6)
        {
            return english;
        }

        int count = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(2));
        int storage = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(4));
        for (int i = 0; i < count && 6 + ((i + 1) * 12) <= table.Length; i++)
        {
            ReadOnlySpan<byte> record = table.AsSpan(6 + (i * 12), 12);
            int platform = BinaryPrimitives.ReadUInt16BigEndian(record);
            int language = BinaryPrimitives.ReadUInt16BigEndian(record[4..]);
            int id = BinaryPrimitives.ReadUInt16BigEndian(record[6..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(record[8..]);
            int start = storage + BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
            if (id is not (1 or 2 or 16 or 17) || platform is not (1 or 3) || start + length > table.Length)
            {
                continue;
            }

            string text = platform == 1 ? Encoding.Latin1.GetString(table, start, length) : Encoding.BigEndianUnicode.GetString(table, start, length);
            any.TryAdd(id, text);
            if ((platform, language) is (1, 0) or (3, 0x409))
            {
                english.TryAdd(id, text);
            }
        }

        foreach (var (id, text) in any)
        {
            english.TryAdd(id, text);
        }

        return english;
    }

    private static byte[] Bytes(FileStream file, long offset, int count)
    {
        if (offset < 0 || count < 0 || offset + count > file.Length)
        {
            throw new InvalidDataException("A table lies outside the file.");
        }

        var bytes = new byte[count];
        file.Position = offset;
        file.ReadExactly(bytes);
        return bytes;
    }

    private sealed record Face(string Family, FontStyle Style, int Weight, string Path, int Index, bool Cff);
}
