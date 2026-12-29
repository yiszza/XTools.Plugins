using Screenshot.Capture;

namespace Screenshot.Views;

internal static class LongCaptureMask
{
    public static IReadOnlyList<IScreenshotWindow> Create(MonitorInfo monitor, PixelRect area)
    {
        var scale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var windows = new List<IScreenshotWindow>(4);

        void Add(int screenX, int screenY, int width, int height, MaskEdge edge)
        {
            if (width <= 0 || height <= 0) return;
            windows.Add(new LongCaptureMaskWindow(screenX, screenY, width / scale, height / scale, edge));
        }

        var monitorLeft = monitor.Bounds.X;
        var monitorTop = monitor.Bounds.Y;
        var monitorWidth = monitor.Bounds.Width;
        var monitorHeight = monitor.Bounds.Height;
        Add(monitorLeft, monitorTop, monitorWidth, area.Y, MaskEdge.BottomLine);
        Add(monitorLeft, monitorTop + area.Y + area.Height, monitorWidth, monitorHeight - area.Y - area.Height, MaskEdge.TopLine);
        Add(monitorLeft, monitorTop + area.Y, area.X, area.Height, MaskEdge.RightLine);
        Add(monitorLeft + area.X + area.Width, monitorTop + area.Y, monitorWidth - area.X - area.Width, area.Height, MaskEdge.LeftLine);
        return windows;
    }
}
