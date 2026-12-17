using PdfOmnibus.Objects;
using PdfOmnibus.Reading;

namespace PdfOmnibus.Redaction;

/// <summary>
/// The resource names content uses (ISO 32000-1, 7.8.3), by category: after redaction, what its resources keep. A
/// font only removed text used, or an image an area covered, then leaves them, and the file.
/// </summary>
/// <remarks>
/// <para>A form XObject without /Resources of its own uses those of what draws it (a habit 7.8.3 allows in older
/// files): its names count too.</para>
/// <para>A font that is still set (Tf) but shows no glyph any more, its text all removed, is replaced by a stub:
/// Helvetica, with no program and no ToUnicode map. The Tf stays, for the size its TJ numbers are measured in; the
/// font's glyph shapes and its map of characters, which tell what it was used for, go.</para>
/// </remarks>
internal sealed class ResourceUse : IContentListener, IOperatorListener
{
    /// <summary>The categories whose unused entries go: those that can draw, or describe what was drawn.</summary>
    public static readonly string[] Prunable = ["Font", "XObject", "ExtGState", "Pattern", "Shading", "Properties"];

    private const string Shown = "Font shown"; // fonts glyphs are shown with, not only set

    private readonly PdfObjectTable _objects;
    private readonly HashSet<PdfStream> _forms = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, HashSet<PdfName>> _names = [];
    private ContentInterpreter? _interpreter;

    private ResourceUse(PdfObjectTable objects) => _objects = objects;

    /// <summary>The names <paramref name="contents"/> use in <paramref name="resources"/>, by category.</summary>
    public static Dictionary<string, HashSet<PdfName>> Of(PdfObjectTable objects, IEnumerable<byte[]> contents, PdfDictionary? resources)
    {
        var use = new ResourceUse(objects);
        foreach (byte[] content in contents)
        {
            use.Run(content, resources);
        }

        return use._names;
    }

    /// <summary>
    /// Takes out of <paramref name="resources"/> the entries of the prunable categories that
    /// <paramref name="contents"/> don't use, and returns them, for the document to discard.
    /// </summary>
    public static List<PdfObject> Prune(PdfObjectTable objects, IRedactionResources resources, IEnumerable<byte[]> contents)
    {
        Dictionary<string, HashSet<PdfName>> used = Of(objects, contents, resources.Current);
        var gone = new List<PdfObject>();
        foreach (string category in Prunable)
        {
            if (objects.Resolve<PdfDictionary>(resources.Current?[category]) is not { } entries)
            {
                continue;
            }

            foreach (var (name, value) in entries.ToList())
            {
                if (!Uses(used, category, name))
                {
                    gone.Add(value);
                    resources.Remove(category, name);
                }
                else if (category == "Font" && !Uses(used, Shown, name) && !IsStub(objects.Resolve<PdfDictionary>(value)))
                {
                    gone.Add(value);
                    resources.Set(category, name, Stub());
                }
            }
        }

        return gone;
    }

    /// <summary>Whether <paramref name="names"/> has <paramref name="name"/> in <paramref name="category"/>.</summary>
    public static bool Uses(Dictionary<string, HashSet<PdfName>> names, string category, PdfName name) =>
        names.TryGetValue(category, out HashSet<PdfName>? used) && used.Contains(name);

    private void Run(byte[] content, PdfDictionary? resources)
    {
        ContentInterpreter? outer = _interpreter;
        _interpreter = new ContentInterpreter(_objects, this) { Operators = this, Strict = true };
        _interpreter.Run(content, resources, Matrix.Identity);
        _interpreter = outer;
    }

    void IContentListener.ShowText(TextEvent text)
    {
        if (text.Glyphs.Count > 0)
        {
            Add(Shown, new PdfName(text.FontResource));
        }
    }

    void IContentListener.PaintPath(PathEvent path)
    {
    }

    void IContentListener.DrawImage(ImageEvent image)
    {
    }

    // A font that shows nothing: a standard one, which no file embeds (9.6.2.2).
    private static PdfDictionary Stub() => new()
    {
        ["Type"] = new PdfName("Font"),
        ["Subtype"] = new PdfName("Type1"),
        ["BaseFont"] = new PdfName("Helvetica"),
        ["Encoding"] = new PdfName("WinAnsiEncoding"),
    };

    private static bool IsStub(PdfDictionary? font) => font is { Count: 4 } && font["Subtype"] is PdfName { Value: "Type1" }
        && font["BaseFont"] is PdfName { Value: "Helvetica" } && font["Encoding"] is PdfName { Value: "WinAnsiEncoding" };

    void IOperatorListener.Operator(string name, IReadOnlyList<PdfObject> operands, byte[] content, int start, int end)
    {
        PdfName? last = operands.Count > 0 ? operands[^1] as PdfName : null;
        switch (name)
        {
            case "Tf" when operands.Count >= 2 && operands[^2] is PdfName font:
                Add("Font", font);
                break;
            case "Do" when last is not null:
                Add("XObject", last);
                Borrowed(last);
                break;
            case "gs" when last is not null:
                Add("ExtGState", last);
                break;
            case "sh" when last is not null:
                Add("Shading", last);
                break;
            case "scn" or "SCN" when last is not null:
                Add("Pattern", last);
                break;
            case "BDC" or "DP" when last is not null:
                Add("Properties", last);
                break;
        }
    }

    // A form without resources of its own draws with these: its names are theirs.
    private void Borrowed(PdfName name)
    {
        PdfDictionary? resources = _interpreter!.Resources;
        if (_objects.Resolve<PdfStream>(_objects.Resolve<PdfDictionary>(resources?["XObject"])?[name]) is not { } form
            || _objects.Resolve<PdfName>(form.Dictionary["Subtype"])?.Value != "Form"
            || form.Dictionary["Resources"] is not null
            || !_forms.Add(form))
        {
            return;
        }

        Run(Filters.StreamFilters.Decode(form, _objects, forRedaction: true), resources);
    }

    private void Add(string category, PdfName name)
    {
        if (!_names.TryGetValue(category, out HashSet<PdfName>? names))
        {
            _names[category] = names = [];
        }

        names.Add(name);
    }
}
