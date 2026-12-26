using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Screenshot.Capture;

/// <summary>
/// 把截图写入 Windows 剪贴板，同时提供 CF_DIB 与 PNG 两种格式，兼容资源管理器、微信、Office 等应用。
/// Writes a screenshot to the Windows clipboard in both CF_DIB and PNG formats so Explorer, WeChat, Office, and similar apps can paste it.
/// </summary>
internal static class ClipboardImage
{
    private const uint CfDib = 8;
    private const uint GmemMoveable = 0x0002;
    private const uint GmemZeroInit = 0x0040;
    private const int BitmapInfoHeaderSize = 40;
    private const int MaxAttempts = 12;
    private const int RetryDelayMilliseconds = 25;

    /// <summary>
    /// 写入 CF_DIB 的最大字节数；超长截图跳过 DIB，仅写入 PNG 格式，避免巨幅内存分配和尺寸溢出。
    /// Maximum bytes for CF_DIB; very tall screenshots skip DIB and write only the PNG format, avoiding huge allocations and size overflow.
    /// </summary>
    private const long MaxDibBytes = 256L * 1024 * 1024;

    private static readonly uint PngFormat = RegisterClipboardFormat("PNG");

    /// <summary>
    /// 把 PNG 字节写入剪贴板。
    /// Writes PNG bytes to the clipboard.
    /// </summary>
    /// <param name="png">
    /// PNG 字节。
    /// The PNG bytes.
    /// </param>
    /// <returns>
    /// 至少写入了一种格式时为 <see langword="true"/>。
    /// <see langword="true"/> when at least one format was written.
    /// </returns>
    public static bool TrySetPng(byte[] png)
    {
        if (png.Length == 0)
        {
            return false;
        }

        var dib = TryBuildDib(png);
        return TrySet(dib, png);
    }

    private static IntPtr TryBuildDib(byte[] png)
    {
        if (TryReadPngSize(png, out var width, out var height)
            && (long)width * height * 4 > MaxDibBytes)
        {
            return IntPtr.Zero;
        }

        using var bitmap = ImageCodec.DecodePng(png);
        return BuildDib(bitmap);
    }

    private static bool TryReadPngSize(byte[] png, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (png.Length < 24
            || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47
            || png[12] != (byte)'I' || png[13] != (byte)'H' || png[14] != (byte)'D' || png[15] != (byte)'R')
        {
            return false;
        }

        width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        return width > 0 && height > 0;
    }

    private static bool TrySet(IntPtr dib, byte[] png)
    {
        var pngBlock = PngFormat != 0 ? AllocMoveable(png) : IntPtr.Zero;
        if (dib == IntPtr.Zero && pngBlock == IntPtr.Zero)
        {
            return false;
        }

        var dibOwned = false;
        var pngOwned = false;

        try
        {
            for (var attempt = 0; attempt < MaxAttempts; attempt++)
            {
                if (!OpenClipboard(IntPtr.Zero))
                {
                    Thread.Sleep(RetryDelayMilliseconds);
                    continue;
                }

                try
                {
                    if (!EmptyClipboard())
                    {
                        continue;
                    }

                    var wroteAny = false;
                    if (dib != IntPtr.Zero && SetClipboardData(CfDib, dib) != IntPtr.Zero)
                    {
                        dibOwned = true;
                        wroteAny = true;
                    }

                    if (pngBlock != IntPtr.Zero && SetClipboardData(PngFormat, pngBlock) != IntPtr.Zero)
                    {
                        pngOwned = true;
                        wroteAny = true;
                    }

                    if (wroteAny)
                    {
                        return true;
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }

            return false;
        }
        finally
        {
            if (!dibOwned && dib != IntPtr.Zero)
            {
                GlobalFree(dib);
            }

            if (!pngOwned && pngBlock != IntPtr.Zero)
            {
                GlobalFree(pngBlock);
            }
        }
    }

    private static IntPtr BuildDib(Bitmap bitmap)
    {
        var width = bitmap.Width;
        var height = bitmap.Height;
        var pixelSize = (long)width * height * 4;
        if (pixelSize > MaxDibBytes || pixelSize + BitmapInfoHeaderSize > int.MaxValue)
        {
            return IntPtr.Zero;
        }

        Bitmap? converted = null;
        try
        {
            var sourceBitmap = bitmap;
            if (bitmap.PixelFormat != PixelFormat.Format32bppArgb)
            {
                converted = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(converted))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImage(
                        bitmap,
                        new Rectangle(0, 0, width, height),
                        new Rectangle(0, 0, width, height),
                        GraphicsUnit.Pixel);
                }

                sourceBitmap = converted;
            }

            var size = (int)(BitmapInfoHeaderSize + pixelSize);
            var handle = GlobalAlloc(GmemMoveable | GmemZeroInit, (UIntPtr)(uint)size);
            if (handle == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var destination = GlobalLock(handle);
            if (destination == IntPtr.Zero)
            {
                GlobalFree(handle);
                return IntPtr.Zero;
            }

            var locked = false;
            try
            {
                // BITMAPINFOHEADER：正高度表示自下而上的像素顺序。
                // BITMAPINFOHEADER: a positive height means bottom-up pixel order.
                Marshal.WriteInt32(destination, 0, BitmapInfoHeaderSize);
                Marshal.WriteInt32(destination, 4, width);
                Marshal.WriteInt32(destination, 8, height);
                Marshal.WriteInt16(destination, 12, 1);
                Marshal.WriteInt16(destination, 14, 32);
                Marshal.WriteInt32(destination, 16, 0);
                Marshal.WriteInt32(destination, 20, (int)pixelSize);

                var source = sourceBitmap.LockBits(
                    new Rectangle(0, 0, width, height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);
                try
                {
                    var stride = source.Stride;
                    var row = new byte[stride];
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(source.Scan0 + (y * stride), row, 0, stride);
                        for (var alpha = 3; alpha < width * 4; alpha += 4)
                        {
                            row[alpha] = 255;
                        }

                        Marshal.Copy(
                            row,
                            0,
                            destination + BitmapInfoHeaderSize + ((height - 1 - y) * width * 4),
                            width * 4);
                    }
                }
                finally
                {
                    sourceBitmap.UnlockBits(source);
                }

                locked = true;
                return handle;
            }
            catch
            {
                return IntPtr.Zero;
            }
            finally
            {
                GlobalUnlock(handle);
                if (!locked)
                {
                    GlobalFree(handle);
                }
            }
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private static IntPtr AllocMoveable(byte[] data)
    {
        var handle = GlobalAlloc(GmemMoveable, (UIntPtr)(uint)data.Length);
        if (handle == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var destination = GlobalLock(handle);
        if (destination == IntPtr.Zero)
        {
            GlobalFree(handle);
            return IntPtr.Zero;
        }

        try
        {
            Marshal.Copy(data, 0, destination, data.Length);
            return handle;
        }
        catch
        {
            GlobalFree(handle);
            return IntPtr.Zero;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string format);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr memory);
}
