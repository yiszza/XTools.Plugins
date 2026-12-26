using Screenshot.Localization;
using System.Drawing;
using System.Drawing.Imaging;

namespace Screenshot.Capture;

/// <summary>
/// PNG 编解码与位图裁剪。
/// PNG encoding/decoding and bitmap cropping.
/// </summary>
internal static class ImageCodec
{
    /// <summary>
    /// 把位图编码为 PNG 字节。
    /// Encodes a bitmap into PNG bytes.
    /// </summary>
    public static byte[] EncodePng(Bitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    /// <summary>
    /// 解码 PNG 字节并脱离原流，返回可独立使用的位图。
    /// Decodes PNG bytes, detaching from the source stream so the bitmap can be used independently.
    /// </summary>
    public static Bitmap DecodePng(byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        using var decoder = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
        return new Bitmap(decoder);
    }

    /// <summary>
    /// 按矩形裁剪位图，矩形会被限制在位图范围内。
    /// Crops a bitmap to the given rectangle, clamped to the bitmap bounds.
    /// </summary>
    public static Bitmap Crop(Bitmap source, Rectangle bounds)
    {
        var safe = Rectangle.Intersect(bounds, new Rectangle(0, 0, source.Width, source.Height));
        if (safe.Width <= 0 || safe.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), Strings.capture_image_codec_capture_region_extends_beyond_screen_bounds.CurrentValue);
        }

        var cropped = source.Clone(safe, PixelFormat.Format32bppArgb);
        ScreenCapture.ForceOpaqueFor(cropped);
        return cropped;
    }
}
