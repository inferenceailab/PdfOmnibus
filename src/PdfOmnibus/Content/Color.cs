using System.Globalization;

namespace PdfOmnibus.Content;

/// <summary>The device color spaces (ISO 32000-1, 8.6.4). They map straight to the output device.</summary>
public enum DeviceColorSpace
{
    /// <summary>One component: 0 is black, 1 is white.</summary>
    DeviceGray,

    /// <summary>Red, green and blue light: 0 0 0 is black, 1 1 1 is white. Typical for screens.</summary>
    DeviceRgb,

    /// <summary>Cyan, magenta, yellow and black ink: 0 0 0 0 is white (no ink). Typical for print.</summary>
    DeviceCmyk,
}

/// <summary>
/// A color in one of the device color spaces. Every component runs from 0 to 1.
/// <c>default(Color)</c> is black, which is also the initial fill and stroke color (8.4.1, Table 52).
/// </summary>
/// <remarks>
/// There is deliberately no <c>Rgb(byte, byte, byte)</c> overload: C# would pick it for
/// <c>Rgb(1, 0, 0)</c> and give an almost black 1/255 red. Use <see cref="FromHex"/> for 0–255 values.
/// </remarks>
public readonly record struct Color
{
    private readonly double _c0;
    private readonly double _c1;
    private readonly double _c2;
    private readonly double _c3;

    private Color(DeviceColorSpace space, double c0, double c1 = 0, double c2 = 0, double c3 = 0)
    {
        Space = space;
        _c0 = c0;
        _c1 = c1;
        _c2 = c2;
        _c3 = c3;
    }

    /// <summary>Black, the gray value 0.</summary>
    public static Color Black => Gray(0);

    /// <summary>White, the gray value 1.</summary>
    public static Color White => Gray(1);

    /// <summary>The color space the components are in: gray, RGB or CMYK.</summary>
    public DeviceColorSpace Space { get; }

    /// <summary>The components in the order the operators take them: 1 for gray, 3 for RGB, 4 for CMYK.</summary>
    public IReadOnlyList<double> Components => Space switch
    {
        DeviceColorSpace.DeviceGray => [_c0],
        DeviceColorSpace.DeviceRgb => [_c0, _c1, _c2],
        _ => [_c0, _c1, _c2, _c3],
    };

    /// <summary>A gray level: 0 is black, 1 is white.</summary>
    public static Color Gray(double gray) => new(DeviceColorSpace.DeviceGray, Check(gray, nameof(gray)));

    /// <summary>An RGB color with components from 0 to 1.</summary>
    public static Color Rgb(double red, double green, double blue) =>
        new(DeviceColorSpace.DeviceRgb, Check(red, nameof(red)), Check(green, nameof(green)), Check(blue, nameof(blue)));

    /// <summary>A CMYK color with ink amounts from 0 to 1.</summary>
    public static Color Cmyk(double cyan, double magenta, double yellow, double black) =>
        new(DeviceColorSpace.DeviceCmyk, Check(cyan, nameof(cyan)), Check(magenta, nameof(magenta)),
            Check(yellow, nameof(yellow)), Check(black, nameof(black)));

    /// <summary>An RGB color from a web-style hex code: <c>"#FF8000"</c> or <c>"FF8000"</c>.</summary>
    public static Color FromHex(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        ReadOnlySpan<char> digits = hex.AsSpan().TrimStart('#');
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value))
        {
            throw new ArgumentException($"'{hex}' is not a color like #RRGGBB.", nameof(hex));
        }

        return Rgb(((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    /// <inheritdoc/>
    public override string ToString() => Space switch
    {
        DeviceColorSpace.DeviceGray => $"Gray({_c0})",
        DeviceColorSpace.DeviceRgb => $"Rgb({_c0}, {_c1}, {_c2})",
        _ => $"Cmyk({_c0}, {_c1}, {_c2}, {_c3})",
    };

    private static double Check(double value, string name) =>
        value is >= 0 and <= 1
            ? value
            : throw new ArgumentOutOfRangeException(name, value, "Color components must be between 0 and 1.");
}
