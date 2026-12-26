using System.ComponentModel;
using System.Runtime.InteropServices;
using Color.Localization;

namespace Color.Capture;

/// <summary>
/// 基于 GDI BitBlt 到顶向下 32 位 DIB 的桌面抓取；不依赖额外图像库，不把屏幕图像写盘。
/// Desktop capture via GDI BitBlt into a top-down 32-bit DIB; no extra imaging library and no disk writes.
/// </summary>
internal static class ScreenCapture
{
    private const int DibRgbColors = 0;
    private const int BiRgb = 0;
    private const uint Srccopy = 0x00CC0020;

    // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2，保证枚举与抓取使用物理像素坐标。
    private static readonly IntPtr PerMonitorAwareV2 = new(-4);

    /// <summary>抓取全部显示器，返回一次桌面快照。</summary>
    public static DesktopSnapshot CaptureDesktop()
    {
        var previous = SetThreadDpiAwarenessContext(PerMonitorAwareV2);
        try
        {
            var monitors = ScreenGeometry.EnumerateMonitors();
            var frames = new List<DesktopFrame>(monitors.Count);
            try
            {
                foreach (var monitor in monitors)
                {
                    frames.Add(CaptureMonitor(monitor.Bounds, monitor.Scale));
                }

                return new DesktopSnapshot(frames);
            }
            catch
            {
                frames.Clear();
                throw;
            }
        }
        finally
        {
            if (previous != IntPtr.Zero)
            {
                SetThreadDpiAwarenessContext(previous);
            }
        }
    }

    /// <summary>
    /// 抓取指定物理矩形到顶向下 BGRA 帧。
    /// Captures the given physical rectangle into a top-down BGRA frame.
    /// </summary>
    public static DesktopFrame CaptureMonitor(System.Drawing.Rectangle bounds, double scale = 1.0)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bounds), Strings.color_screen_capture_010.CurrentValue);
        }

        var width = bounds.Width;
        var height = bounds.Height;
        var stride = ((width * 32) + 31) / 32 * 4;

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), Strings.color_screen_capture_009.CurrentValue);
        }

        IntPtr memoryDc = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr oldObject = IntPtr.Zero;
        try
        {
            memoryDc = CreateCompatibleDC(screenDc);
            if (memoryDc == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), Strings.color_screen_capture_008.CurrentValue);
            }

            var header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height, // 负高度 = 顶向下 DIB
                Planes = 1,
                BitCount = 32,
                Compression = BiRgb,
            };
            var info = new BitmapInfo { Header = header };
            bitmap = CreateDIBSection(memoryDc, ref info, DibRgbColors, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), Strings.color_screen_capture_007.CurrentValue);
            }

            oldObject = SelectObject(memoryDc, bitmap);
            if (oldObject == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), Strings.color_screen_capture_006.CurrentValue);
            }

            if (!BitBlt(memoryDc, 0, 0, width, height, screenDc, bounds.X, bounds.Y, Srccopy))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), Strings.color_screen_capture_005.CurrentValue);
            }

            var pixels = new byte[stride * height];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new DesktopFrame(bounds, width, height, stride, pixels, scale);
        }
        finally
        {
            if (memoryDc != IntPtr.Zero && oldObject != IntPtr.Zero)
            {
                SelectObject(memoryDc, oldObject);
            }

            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }

            if (memoryDc != IntPtr.Zero)
            {
                DeleteDC(memoryDc);
            }

            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public uint Colors;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteDC(IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr dc,
        ref BitmapInfo info,
        uint usage,
        out IntPtr bits,
        IntPtr section,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(
        IntPtr destDc,
        int x,
        int y,
        int width,
        int height,
        IntPtr sourceDc,
        int sourceX,
        int sourceY,
        uint rop);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
