using PdfOmnibus.Objects;
using PdfOmnibus.Structure;

namespace PdfOmnibus.Content;

/// <summary>Tagging content (ISO 32000-1, 14.6, 14.7.4): marked-content sequences tied to structure elements, and artifacts.</summary>
public sealed partial class ContentBuilder
{
    // The open tag or artifact, if any, and whether it began inside a text object: it must end there too.
    private bool _tagOpen;
    private bool _tagInText;

    /// <summary>
    /// Begins content that belongs to a structure element: <c>/P &lt;&lt;/MCID 0&gt;&gt; BDC</c>. The content up to
    /// <see cref="EndTag"/> is the element's, in the order it is drawn; an element can own several such sequences,
    /// on one page or several.
    /// </summary>
    /// <example><code>
    /// page.Content.BeginTag(paragraph).BeginText().SetFont(font, 11).MoveTextPosition(72, 700).ShowText("Text").EndText().EndTag();
    /// </code></example>
    /// <exception cref="InvalidOperationException">A tag or artifact is open already: they don't nest (14.7.4.2).</exception>
    public ContentBuilder BeginTag(PdfStructureElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        Require(nameof(BeginTag), Level.Page | Level.Text);
        RequireNoTag(nameof(BeginTag));
        int mcid = _resources.Tag(element);
        new PdfName(element.Type).WriteTo(_output);
        _output.Write($" <</MCID {mcid}>> BDC\n");
        OpenTag();
        return this;
    }

    /// <summary>
    /// Begins content that isn't part of the document's meaning, such as a page number, a rule or a background: an
    /// artifact (14.8.2.2), which screen readers skip. Tagged PDF needs every piece of content tagged or an artifact.
    /// </summary>
    /// <exception cref="InvalidOperationException">A tag or artifact is open already.</exception>
    public ContentBuilder BeginArtifact()
    {
        Require(nameof(BeginArtifact), Level.Page | Level.Text);
        RequireNoTag(nameof(BeginArtifact));
        _output.Write("/Artifact BMC\n");
        OpenTag();
        return this;
    }

    /// <summary>Ends the tag or artifact: <c>EMC</c>.</summary>
    /// <exception cref="InvalidOperationException">None is open, or it began in a text object that has ended, or outside the one still open.</exception>
    public ContentBuilder EndTag()
    {
        if (!_tagOpen)
        {
            throw new InvalidOperationException("EndTag() without BeginTag() or BeginArtifact().");
        }

        if (_tagInText != (_level == Level.Text))
        {
            throw new InvalidOperationException("A tag must end where it began: inside the text object, or outside any.");
        }

        _output.Write("EMC\n");
        _tagOpen = false;
        return this;
    }

    private void OpenTag()
    {
        _tagOpen = true;
        _tagInText = _level == Level.Text;
    }

    private void RequireNoTag(string operation)
    {
        if (_tagOpen)
        {
            throw new InvalidOperationException($"{operation}() inside an open tag or artifact: end it with EndTag() first. Tagged content doesn't nest.");
        }
    }

    // A text object can't end inside a tag that began in it (marked content nests with BT and ET).
    private void RequireTagClosedInText()
    {
        if (_tagOpen && _tagInText)
        {
            throw new InvalidOperationException("EndText() inside a tag that began in the text object: call EndTag() first.");
        }
    }
}
