using System.Drawing;
using System.Runtime.InteropServices;
using Avalonia;

namespace Screenshot.Capture;

/// <summary>按桌面 Z 序保存窗口，矩形均为冻结快照内的物理像素坐标。</summary>
internal sealed record WindowTarget(nint Handle, PixelRect Frame, PixelRect Client)
{
    private const uint WsExTransparent = 0x20;
    private const int DwmExtendedFrameBounds = 9;
    private const int DwmCloaked = 14;

    public static IReadOnlyList<WindowTarget> Snapshot(Rectangle monitor)
    {
        // 在蒙版显示前一次性取样，避免命中蒙版本身，或在移动鼠标时跟随已变化的桌面。
        var targets = new List<WindowTarget>();
        var shell = GetShellWindow();
        EnumWindows((handle, _) =>
        {
            if (handle == shell || !IsWindowVisible(handle) || IsIconic(handle))
                return true;

            var info = new WindowInfo { Size = Marshal.SizeOf<WindowInfo>() };
            if (!GetWindowInfo(handle, ref info) || (info.ExStyle & WsExTransparent) != 0
                || !info.Window.Bounds.IntersectsWith(monitor))
                return true;

            if (DwmGetWindowAttribute(handle, DwmCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            var name = new System.Text.StringBuilder(128);
            GetClassName(handle, name, name.Capacity);
            if (name.ToString() is "Progman" or "WorkerW" or "tooltips_class32")
                return true;

            // GetWindowInfo 同时返回屏幕坐标下的外框和客户区。优先用 DWM 排除不可见的缩放边框。
            var frame = DwmGetWindowAttribute(handle, DwmExtendedFrameBounds, out NativeRect visible, Marshal.SizeOf<NativeRect>()) == 0
                && visible.Right > visible.Left && visible.Bottom > visible.Top
                ? visible.Bounds : info.Window.Bounds;
            if (Create(handle, frame, info.Client.Bounds, monitor) is { } target)
                targets.Add(target);
            return true;
        }, 0);
        return targets;
    }

    internal static WindowTarget? Create(nint handle, Rectangle frame, Rectangle client, Rectangle monitor)
    {
        PixelRect Local(Rectangle rect) =>
            new(rect.X - monitor.X, rect.Y - monitor.Y, rect.Width, rect.Height);

        frame.Intersect(monitor);
        if (frame.Width <= 0 || frame.Height <= 0)
            return null;

        client.Intersect(frame);
        return new WindowTarget(handle, Local(frame),
            client.Width > 0 && client.Height > 0 ? Local(client) : Local(frame));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowInfo
    {
        public int Size;
        public NativeRect Window, Client;
        public uint Style, ExStyle, Status, BorderWidth, BorderHeight;
        public ushort Atom, Version;
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetWindowInfo(nint window, ref WindowInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, System.Text.StringBuilder name, int capacity);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out NativeRect value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
}
