using System.Collections.ObjectModel;
using PdfOmnibus.Fonts;
using PdfOmnibus.Fonts.TrueType;

namespace PdfOmnibus.Forms;

/// <summary>
/// The fonts of <see cref="PdfForm.FallbackFonts"/>. Each is read as it is added, so a file that isn't a font fails
/// there and not when a value is set, and so which characters it has is known before it is embedded.
/// </summary>
internal sealed class FallbackFontList : Collection<FontSource>
{
    private readonly List<TrueTypeFont> _read = [];

    /// <summary>The fonts in order, each with what was read from it.</summary>
    public IEnumerable<(FontSource Source, TrueTypeFont Font)> Fonts => Items.Zip(_read);

    protected override void InsertItem(int index, FontSource item)
    {
        TrueTypeFont font = Read(item);
        base.InsertItem(index, item);
        _read.Insert(index, font);
    }

    protected override void SetItem(int index, FontSource item)
    {
        TrueTypeFont font = Read(item);
        base.SetItem(index, item);
        _read[index] = font;
    }

    protected override void RemoveItem(int index)
    {
        base.RemoveItem(index);
        _read.RemoveAt(index);
    }

    protected override void ClearItems()
    {
        base.ClearItems();
        _read.Clear();
    }

    private static TrueTypeFont Read(FontSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        TrueTypeFont font = TrueTypeFont.Parse(source);
        PdfFont.CheckEmbeddable(font);
        return font;
    }
}
