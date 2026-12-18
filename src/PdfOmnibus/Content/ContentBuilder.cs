using PdfOmnibus.IO;

namespace PdfOmnibus.Content;

/// <summary>
/// Builds a page's content stream: the drawing instructions for the page.
/// Each instruction is written as operands followed by an operator (ISO 32000-1, 7.8.2), for example:
/// <code>
/// q                     save the graphics state
/// 1 0 0 1 72 700 cm     move the origin to (72, 700)
/// 0 0 100 50 re S       stroke a 100 x 50 rectangle
/// BT                    begin text object
/// /F1 24 Tf             font F1, size 24
/// (Hello World) Tj      show text
/// ET                    end text object
/// Q                     restore the graphics state
/// </code>
/// Coordinates are in points (1/72 inch). The origin (0, 0) is the bottom-left corner of the page.
/// </summary>
/// <remarks>
/// <para>
/// The operators are split over several files by category, the way ISO 32000-1, Table 51 groups them:
/// <c>ContentBuilder.GraphicsState.cs</c> (q, Q, cm), <c>ContentBuilder.Paths.cs</c> (m l c v y h re,
/// painting and clipping), <c>ContentBuilder.Shapes.cs</c> (circles, ellipses, rounded rectangles built
/// from those), <c>ContentBuilder.Color.cs</c> (g G rg RG k K),
/// <c>ContentBuilder.LineStyle.cs</c> (w J j M d), <c>ContentBuilder.Opacity.cs</c> (gs),
/// <c>ContentBuilder.Images.cs</c> (Do),
/// <c>ContentBuilder.TextState.cs</c> (Tf Tc Tw Tz TL Ts Tr) and
/// <c>ContentBuilder.Text.cs</c> (BT ET, Td Tm T*, Tj ' "). <c>ContentBuilder.Compact.cs</c> writes their coordinates.
/// This file holds what they share: the output buffer and the checks that keep the stream valid.
/// </para>
/// <para>The operators are collected in memory and copied into the page's /Contents stream on save (ADR 0001).</para>
/// </remarks>
public sealed partial class ContentBuilder
{
    // ISO 32000-1, Annex C.2: viewers support q/Q nesting up to 28 levels, and PDF/A requires it.
    private const int MaxStateDepth = 28;

    private readonly MemoryStream _buffer = new();
    private readonly PdfOutput _output;
    private readonly IPageResources _resources;
    private readonly Stack<SavedState> _savedStates = new();
    private GraphicsState _state = new() { Scale = 1 };
    private Level _level = Level.Page;
    private bool _clipPending;

    /// <param name="resources">
    /// The page's resource names (/F1, /GS1, ...). Content refers to fonts and other shared
    /// objects only by these short names.
    /// </param>
    internal ContentBuilder(IPageResources resources)
    {
        _resources = resources;
        _output = new PdfOutput(_buffer);
    }

    /// <summary>
    /// Where the content stream currently is (ISO 32000-1, 8.2, Figure 9).
    /// Each operator is allowed at some levels only.
    /// </summary>
    [Flags]
    private enum Level
    {
        /// <summary>Between objects: state changes, transforms, and starting text or a path.</summary>
        Page = 1,

        /// <summary>Between BT and ET.</summary>
        Text = 2,

        /// <summary>After m or re, until a painting operator ends the path.</summary>
        Path = 4,
    }

    /// <summary>
    /// Replaces what was written with other content that ends in the same state: for redaction, which takes out what
    /// was drawn in places and leaves the rest as it was.
    /// </summary>
    internal void Replace(byte[] content)
    {
        _ = ToArray(); // what was written is complete: no text object, path, tag or saved state open
        _buffer.SetLength(0);
        _output.Write(content);
    }

    internal byte[] ToArray()
    {
        switch (_level)
        {
            case Level.Text:
                throw new InvalidOperationException("Page content has BeginText() without a matching EndText().");
            case Level.Path:
                throw new InvalidOperationException(
                    "Page content has a path that was never painted. End it with Stroke(), Fill() or EndPath().");
        }

        if (_tagOpen)
        {
            throw new InvalidOperationException("Page content has BeginTag() or BeginArtifact() without a matching EndTag().");
        }

        // ISO 32000-1, 8.4.4: q and Q must be balanced within a page's content.
        if (_savedStates.Count > 0)
        {
            throw new InvalidOperationException(
                $"Page content has {_savedStates.Count} SaveState() call(s) without a matching RestoreState().");
        }

        return _buffer.ToArray();
    }

    /// <summary>Writes numeric operands, then the operator: <c>1 0 0 1 72 700 cm</c>.</summary>
    private void WriteOperator(string op, params ReadOnlySpan<double> operands)
    {
        foreach (double operand in operands)
        {
            WriteNumber(operand);
        }

        _output.Write(op);
        _output.Write((byte)'\n');
    }

    /// <summary>Throws unless the content stream is at one of the allowed levels.</summary>
    private void Require(string operation, Level allowed)
    {
        if ((allowed & _level) != 0)
        {
            return;
        }

        string problem = _level switch
        {
            Level.Text => $"{operation}() is not allowed between BeginText() and EndText().",
            Level.Path => $"{operation}() is not allowed while a path is open. " +
                          "Finish the path with Stroke(), Fill(), FillAndStroke() or EndPath() first.",
            _ when allowed == Level.Text => $"{operation}() is only valid between BeginText() and EndText().",
            _ => $"{operation}() needs an open path. Start one with MoveTo() or Rectangle().",
        };
        throw new InvalidOperationException($"{problem} (ISO 32000-1, 8.2)");
    }

    /// <summary>
    /// The parts of the graphics state that ContentBuilder checks. SaveState() pushes a copy,
    /// RestoreState() pops it (8.4.2). The font is part of the graphics state (9.3.1).
    /// EmbeddedFont is set when the current font is an embedded one, which changes how text is encoded.
    /// Scale is how much the transforms enlarge coordinates, at most; Origin is where the content stream's origin is in
    /// the caller's coordinates (see SaveStateAndClip).
    /// </summary>
    private record struct GraphicsState(bool FontSelected, Fonts.PdfFont? EmbeddedFont, Fonts.StandardFont StandardFont, double FontSize, double TextRise,
        double Scale, double OriginX, double OriginY);

    /// <summary>
    /// What a SaveState() saved. For a SaveStateAndClip(), also where it starts in the content and where it ends: a
    /// RestoreState() right there takes it back.
    /// </summary>
    private record struct SavedState(GraphicsState State, long Start = -1, long End = -1);
}
