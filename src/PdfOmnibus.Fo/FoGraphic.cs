using PdfOmnibus.Content;
using PdfOmnibus.Fonts;
using PdfOmnibus.Layout;

namespace PdfOmnibus.Fo;

/// <summary>
/// An fo:external-graphic or fo:instream-foreign-object (6.6.5, 6.6.6): its image, SVG drawing or PDF page, sized as
/// its properties say and drawn in its viewport, alone on a line (<see cref="FoGraphicLine"/>) or within one.
/// </summary>
/// <remarks>
/// <para><b>Size</b> (7.15): the graphic's own: an image's from its pixels and resolution (or the options' when it
/// gives none), an SVG drawing's from its width and height, a file's without them from where it is (<see cref="FoSvgFile"/>);
/// content-width and content-height as lengths, percentages of that size, or scale-to-fit, scale-down-to-fit and
/// scale-up-to-fit against width and height, which size the viewport. Scaling is uniform unless scaling says
/// non-uniform. With overflow hidden, content larger than the viewport is clipped to it.</para>
/// </remarks>
internal sealed class FoGraphic
{
    private readonly FoElement _graphic;
    private readonly FoState _state;
    private readonly PdfOmnibus.Images.PdfImage? _image;
    private readonly IFoDrawing? _drawing;
    private readonly FoSvgFile? _file;
    private readonly Dictionary<Size, IFoDrawing> _sized = []; // a file's drawing for each size its content has been given
    private readonly PdfPageForm? _page;

    public FoGraphic(FoElement graphic, FoState state)
    {
        _graphic = graphic;
        _state = state;
        _drawing = graphic.Drawing;
        _drawing?.Prepare(state);
        (_image, _page, _file) = _drawing is null ? state.Graphic(graphic.Get("src"), graphic.Path) : (null, null, null);
    }

    /// <summary>The formatting object.</summary>
    public FoElement Element => _graphic;

    /// <summary>The viewport's size and the content's in it, in a line <paramref name="available"/> wide.</summary>
    public (Size Viewport, Size Content) Size(double available)
    {
        // A height in percent is of the reference area's (a block-container's, a region's), as Antenna House takes it.
        double? viewportWidth = _graphic.Length("width")?.Resolve(available);
        double? viewportHeight = _graphic.Length("height") is { } given && (!given.IsPercent || _state.References.Count > 0)
            ? given.Resolve(_state.References.Count > 0 ? _state.References.Peek().Height : 0) : null;
        IFoDrawing? drawing = _drawing ?? _file?.In(viewportWidth ?? available, viewportHeight ?? (_state.References.Count > 0 ? _state.References.Peek() : _state.Page).Height);
        (double intrinsicWidth, double intrinsicHeight) = drawing is not null ? (drawing.Width, drawing.Height) : _page is not null ? (_page.Width, _page.Height) : ImageSize(_image!);
        double? width = Dimension(_graphic.Get("content-width"), intrinsicWidth, viewportWidth, "content-width");
        double? height = Dimension(_graphic.Get("content-height"), intrinsicHeight, viewportHeight, "content-height");
        // Scaling uniformly from a side the graphic doesn't have (an SVG of zero width or height) leaves the other side
        // as it is, as Antenna House does.
        bool uniform = _graphic.Get("scaling") != "non-uniform";
        (double w, double h) = (width, height) switch
        {
            (null, null) => (intrinsicWidth, intrinsicHeight),
            (null, { } fixedHeight) => (uniform && intrinsicHeight > 0 ? fixedHeight * intrinsicWidth / intrinsicHeight : intrinsicWidth, fixedHeight),
            ({ } fixedWidth, null) => (fixedWidth, uniform && intrinsicWidth > 0 ? fixedWidth * intrinsicHeight / intrinsicWidth : intrinsicHeight),
            ({ } both, { } and) when uniform => Scale(both, and, intrinsicWidth, intrinsicHeight) is var scale ? (intrinsicWidth * scale, intrinsicHeight * scale) : default,
            ({ } both, { } and) => (both, and),
        };
        var content = new Size(w, h);
        if (drawing is not null)
        {
            _sized[content] = drawing;
        }

        return (new Size(viewportWidth ?? w, viewportHeight ?? h), content);
    }

    /// <summary>Draws the graphic, its viewport's top left corner at (<paramref name="x"/>, <paramref name="top"/>).</summary>
    public void Draw(ContentBuilder output, double x, double top, Size viewport, Size content)
    {
        bool clip = _graphic.Get("overflow") is "hidden" or "scroll" && (content.Width > viewport.Width || content.Height > viewport.Height);
        if (clip)
        {
            output.SaveStateAndClip(x, top - viewport.Height, viewport.Width, viewport.Height);
        }

        // The content in its viewport, placed by the graphic's text-align and display-align (7.15.2), as Antenna House
        // places it: both inherited, from the block when the graphic doesn't say.
        double spareWidth = viewport.Width - content.Width, spareHeight = viewport.Height - content.Height;
        x += _graphic.Get("text-align") switch { "center" => spareWidth / 2, "end" or "right" => spareWidth, _ => 0 };
        top -= _graphic.Get("display-align") switch { "center" => spareHeight / 2, "after" => spareHeight, _ => 0 };

        if (_sized.TryGetValue(content, out IFoDrawing? drawing))
        {
            drawing.Draw(output, x, top - content.Height, content.Width, content.Height, _graphic.Output);
        }
        else if (_page is not null)
        {
            output.DrawPage(_page, x, top - content.Height, content.Width, content.Height);
        }
        else
        {
            output.DrawImage(_image!, x, top - content.Height, content.Width, content.Height);
        }

        if (clip)
        {
            output.RestoreState();
        }
    }

    // The uniform scale that fits the graphic into both sides: the smaller of the two, counting only sides it has.
    private static double Scale(double width, double height, double intrinsicWidth, double intrinsicHeight) => (intrinsicWidth > 0, intrinsicHeight > 0) switch
    {
        (true, true) => Math.Min(width / intrinsicWidth, height / intrinsicHeight),
        (true, false) => width / intrinsicWidth,
        (false, true) => height / intrinsicHeight,
        _ => 1,
    };

    // An image's size in points, from its pixels and resolution.
    private (double Width, double Height) ImageSize(PdfOmnibus.Images.PdfImage image)
    {
        double dpiX = image.Resolution?.X ?? _state.Options.ImageResolution, dpiY = image.Resolution?.Y ?? _state.Options.ImageResolution;
        return (image.Width * 72 / dpiX, image.Height * 72 / dpiY);
    }

    // A content-width or content-height: null for auto (the image's own, or as scaling follows the other).
    private double? Dimension(string value, double intrinsic, double? viewport, string property) => value switch
    {
        "" or "auto" => null,
        "scale-to-fit" => viewport,
        "scale-down-to-fit" => viewport is { } most ? Math.Min(intrinsic, most) : null,
        "scale-up-to-fit" => viewport is { } least ? Math.Max(intrinsic, least) : null,
        _ => FoValues.Length($"{_graphic.Path}: {property}", value, _graphic.FontSize).Resolve(intrinsic),
    };
}

/// <summary>
/// An external-graphic or instream-foreign-object alone on its line: the graphic at its size, on the line's baseline,
/// placed by text-align. The line is as high as the graphic or the block's line, whichever is higher
/// (line-stacking-strategy max-height).
/// </summary>
internal sealed class FoGraphicLine(FoElement block, FoGraphic graphic, FoState state) : LayoutElement, IFoIntrinsic
{
    private bool _drawn;

    /// <inheritdoc/>
    public double? MaxContentWidth() => graphic.Size(0).Viewport.Width;

    /// <inheritdoc/>
    public double? MinContentWidth() => graphic.Size(0).Viewport.Width;

    /// <inheritdoc/>
    public override SpacePlan Measure(Size available)
    {
        if (_drawn)
        {
            return SpacePlan.Empty;
        }

        double height = Line(available.Width).Height;
        return height <= available.Height + 1e-6 || state.Relaxed ? SpacePlan.Full(available.Width, height) : SpacePlan.Wrap;
    }

    /// <inheritdoc/>
    public override void Draw(LayoutCanvas canvas, Size available)
    {
        _drawn = true;
        if (canvas.Content is not { } output)
        {
            return;
        }

        var (viewport, content, _, above) = Line(available.Width);
        double free = available.Width - viewport.Width;
        double x = canvas.Left + (block.Get("text-align") switch { "center" => free / 2, "end" or "right" => free, _ => 0 });
        graphic.Draw(output, x, canvas.Top - (above - viewport.Height), viewport, content);
    }

    /// <inheritdoc/>
    public override void Reset() => _drawn = false;

    // The viewport and content sizes, the line's height, and how far the line's baseline is below its top.
    private (Size Viewport, Size Content, double Height, double Above) Line(double available)
    {
        var (viewport, content) = graphic.Size(available);

        // The block's strut: a line of its line height, its baseline where text's would be. Above the baseline, the
        // graphic and the half-leading over it ((line-height - font-size) / 2, as over text), as Antenna House stacks
        // it; below, the strut's descent.
        Font font = state.Fonts.Select(block.Get("font-family"), block.FontStyle);
        double strut = FoStrut.Baseline(font, block.FontSize, block.LineHeight);
        double halfLeading = (block.LineHeight - block.FontSize) / 2;
        double above = Math.Max(strut, viewport.Height + halfLeading), below = Math.Max(block.LineHeight - strut, 0);
        return (viewport, content, above + below, above);
    }
}
