using System.Drawing;
using System.Runtime.InteropServices;

namespace Screenshot.Capture;

/// <summary>
/// 显示器的物理边界与缩放比例。
/// Physical bounds and scaling of a monitor.
/// </summary>
internal readonly record struct MonitorInfo(Rectangle Bounds, Rectangle WorkArea, double Scale);

/// <summary>
/// 通过 Win32 读取光标所在显示器与屏幕尺寸，避免依赖宿主的窗口对象。
/// Reads the monitor under the cursor and the screen metrics through Win32, without depending on host window objects.
/// </summary>
internal static class ScreenGeometry
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    /// <summary>
    /// 虚拟屏幕（所有显示器）的物理边界。
    /// Physical bounds of the virtual screen (all monitors).
    /// </summary>
    public static Rectangle VirtualScreenBounds()
    {
        var x = GetSystemMetrics(SmXVirtualScreen);
        var y = GetSystemMetrics(SmYVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);

        return width <= 0 || height <= 0
            ? new Rectangle(0, 0, 1920, 1080)
            : new Rectangle(x, y, width, height);
    }

    /// <summary>
    /// 光标位置（物理像素）。
    /// Cursor position in physical pixels.
    /// </summary>
    public static Point CursorPosition() =>
        GetCursorPos(out var point) ? new Point(point.X, point.Y) : new Point(0, 0);

    /// <summary>
    /// 光标所在显示器。
    /// The monitor under the cursor.
    /// </summary>
    public static MonitorInfo MonitorUnderCursor()
    {
        var cursor = CursorPosition();
        var monitor = MonitorFromPoint(new Point32(cursor.X, cursor.Y), MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return new MonitorInfo(VirtualScreenBounds(), VirtualScreenBounds(), 1.0);
        }

        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return new MonitorInfo(VirtualScreenBounds(), VirtualScreenBounds(), 1.0);
        }

        var bounds = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        var work = Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);

        var scale = 1.0;
        if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
        {
            scale = dpiX / 96.0;
        }

        if (scale <= 0 || double.IsNaN(scale))
        {
            scale = 1.0;
        }

        return new MonitorInfo(bounds, work, scale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Point32(int x, int y)
    {
        public readonly int X = x;
        public readonly int Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out Point32 point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromPoint(Point32 point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
