using Avalonia;
using Avalonia.Controls;
using Screenshot.Capture;

namespace Screenshot.Views;

/// <summary>
/// 长截图期间保留在选区外的四条半透明蒙版：选区内部没有任何窗口遮挡，页面可见且可直接滚动。
/// Four translucent masks around the selection during a long capture: nothing covers the selection itself,
/// so the page stays visible and scrollable.
/// </summary>
internal static class LongCaptureMask
{
    public static IReadOnlyList<Window> Create(MonitorInfo monitor, PixelRect area)
    {
        var scale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var windows = new List<Window>(4);

        void Add(int screenX, int screenY, int width, int height, Thickness highlight, Thickness margin)
        {
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var window = new LongCaptureMaskWindow
            {
                Width = width / scale,
                Height = height / scale,
                Position = new PixelPoint(screenX, screenY),
            };
            window.Frame.BorderThickness = highlight;
            window.Frame.Margin = margin;
            windows.Add(window);
        }

        var monitorLeft = monitor.Bounds.X;
        var monitorTop = monitor.Bounds.Y;
        var monitorWidth = monitor.Bounds.Width;
        var monitorHeight = monitor.Bounds.Height;

        var areaLeft = area.X;
        var areaTop = area.Y;
        var areaWidth = area.Width;
        var areaHeight = area.Height;

        // 上下两条覆盖整屏宽度，左右两条只覆盖选区高度，四条正好围住选区而不遮挡内部；高亮边框只沿选区四边绘制。
        var leftMargin = areaLeft / scale;
        var rightMargin = (monitorWidth - areaLeft - areaWidth) / scale;
        var horizontalMargin = new Thickness(leftMargin, 0, rightMargin, 0);
        Add(monitorLeft, monitorTop, monitorWidth, areaTop, new Thickness(0, 0, 0, 2), horizontalMargin);
        Add(monitorLeft, monitorTop + areaTop + areaHeight, monitorWidth, monitorHeight - areaTop - areaHeight, new Thickness(0, 2, 0, 0), horizontalMargin);
        Add(monitorLeft, monitorTop + areaTop, areaLeft, areaHeight, new Thickness(0, 0, 2, 0), default);
        Add(monitorLeft + areaLeft + areaWidth, monitorTop + areaTop, monitorWidth - areaLeft - areaWidth, areaHeight, new Thickness(2, 0, 0, 0), default);
        return windows;
    }
}
