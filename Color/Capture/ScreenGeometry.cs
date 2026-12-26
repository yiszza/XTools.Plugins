using System.Drawing;
using System.Runtime.InteropServices;

namespace Color.Capture;

/// <summary>
/// 通过 Win32 读取显示器物理边界、缩放比例、光标位置与显示拓扑签名。
/// Reads monitor physical bounds, scale, cursor position and display topology signature through Win32.
/// </summary>
internal static class ScreenGeometry
{
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;
    private const int MdtEffectiveDpi = 0;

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

    /// <summary>光标位置（物理像素）。</summary>
    public static PhysicalPoint CursorPosition() =>
        GetCursorPos(out var point) ? new PhysicalPoint(point.X, point.Y) : new PhysicalPoint(0, 0);

    /// <summary>
    /// 枚举所有显示器（物理像素）。DPI 感知上下文由调用方在抓取前设置。
    /// Enumerates all monitors in physical pixels; the caller sets the DPI awareness context before capture.
    /// </summary>
    public static IReadOnlyList<MonitorInfo> EnumerateMonitors()
    {
        var monitors = new List<MonitorInfo>();
        MonitorEnumProc callback = (IntPtr monitor, IntPtr hdc, ref NativeRect clip, IntPtr data) =>
        {
            _ = hdc;
            _ = clip;
            _ = data;
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var bounds = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
                var work = Rectangle.FromLTRB(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
                var scale = 1.0;
                if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
                {
                    scale = dpiX / 96.0;
                }

                if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale))
                {
                    scale = 1.0;
                }

                monitors.Add(new MonitorInfo(bounds, work, scale, info.DeviceName ?? string.Empty));
            }

            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        if (monitors.Count == 0)
        {
            var bounds = VirtualScreenBounds();
            monitors.Add(new MonitorInfo(bounds, bounds, 1.0, string.Empty));
        }

        return monitors;
    }

    /// <summary>
    /// 显示拓扑签名：显示器数量与各自物理矩形、设备名；变化时说明拓扑已改变。
    /// Display topology signature: monitor count, physical rectangles and device names; a change means the topology changed.
    /// </summary>
    public static string TopologySignature()
    {
        var monitors = EnumerateMonitors();
        var parts = new string[monitors.Count];
        for (var i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            parts[i] = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{m.Bounds.X},{m.Bounds.Y},{m.Bounds.Width},{m.Bounds.Height},{m.DeviceName}");
        }

        Array.Sort(parts, StringComparer.Ordinal);
        return string.Join('|', parts);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point32
    {
        public int X;
        public int Y;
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

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect clip, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out Point32 point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
}
