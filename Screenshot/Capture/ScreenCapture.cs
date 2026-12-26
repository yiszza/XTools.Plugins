using Screenshot.Localization;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Screenshot.Capture;

/// <summary>
/// 基于 GDI 的屏幕捕获：整屏或指定显示器区域。
/// GDI-based screen capture: the whole desktop or a specific monitor area.
/// </summary>
internal static class ScreenCapture
{
    /// <summary>
    /// 截取所有显示器拼接而成的虚拟屏幕。
    /// Captures the virtual screen made up of all monitors.
    /// </summary>
    public static Bitmap CaptureVirtualScreen() => Capture(ScreenGeometry.VirtualScreenBounds());

    /// <summary>
    /// 截取指定物理矩形。
    /// Captures the given physical rectangle.
    /// </summary>
    /// <param name="bounds">
    /// 物理像素坐标下的区域。
    /// The area in physical pixel coordinates.
    /// </param>
    /// <returns>
    /// 截取到的位图，调用方负责释放。
    /// The captured bitmap, to be disposed by the caller.
    /// </returns>
    public static Bitmap Capture(Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), Strings.capture_screen_capture_region_cannot_empty.CurrentValue);
        }

        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        try
        {
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
            }

            // Graphics.CopyFromScreen 不写 alpha 通道，统一设为不透明，避免复制到剪贴板后出现透明区域。
            // Graphics.CopyFromScreen does not write the alpha channel; force it opaque so pasted images stay visible.
            ForceOpaqueFor(bitmap);
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// 把 32 位位图的 alpha 通道全部设为不透明。
    /// Sets every alpha byte of a 32-bit bitmap to opaque.
    /// </summary>
    internal static void ForceOpaqueFor(Bitmap bitmap)
    {
        if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
        {
            return;
        }

        var rectangle = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rectangle, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var row = new byte[stride];
            for (var y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(data.Scan0 + (y * stride), row, 0, stride);
                for (var x = 3; x < stride; x += 4)
                {
                    row[x] = 255;
                }

                Marshal.Copy(row, 0, data.Scan0 + (y * stride), stride);
            }
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
