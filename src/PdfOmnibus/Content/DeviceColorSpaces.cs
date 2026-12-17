using PdfOmnibus.Objects;

namespace PdfOmnibus.Content;

/// <summary>Facts about the device color spaces that colors and images share (ISO 32000-1, 8.6.4).</summary>
internal static class DeviceColorSpaces
{
    /// <summary>Components per color: 1 for gray, 3 for RGB, 4 for CMYK.</summary>
    public static int ComponentCount(DeviceColorSpace space) => space switch
    {
        DeviceColorSpace.DeviceGray => 1,
        DeviceColorSpace.DeviceRgb => 3,
        DeviceColorSpace.DeviceCmyk => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(space), space, "Unknown device color space."),
    };

    /// <summary>The name PDF uses: /DeviceGray, /DeviceRGB or /DeviceCMYK.</summary>
    public static PdfName Name(DeviceColorSpace space) => space switch
    {
        DeviceColorSpace.DeviceGray => new PdfName("DeviceGray"),
        DeviceColorSpace.DeviceRgb => new PdfName("DeviceRGB"),
        DeviceColorSpace.DeviceCmyk => new PdfName("DeviceCMYK"),
        _ => throw new ArgumentOutOfRangeException(nameof(space), space, "Unknown device color space."),
    };
}
