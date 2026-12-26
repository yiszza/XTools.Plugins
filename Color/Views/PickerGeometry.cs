using Color.Capture;

namespace Color.Views;

/// <summary>
/// 取色放大镜的纯几何计算：11 × 11 网格、方向键步进与浮层翻转定位，便于脱离窗口做断言。
/// Pure geometry for the picker magnifier: 11×11 grid, arrow-key stepping and overlay flip placement, testable without windows.
/// </summary>
internal static class PickerGeometry
{
    public const int GridSize = 11;
    public const int GridRadius = 5;
    public const double CellSize = 16;
    public const double Padding = 8;
    public const double InfoHeight = 34;
    public const double BorderThickness = 1;
    public const double MagnifierWidth = (BorderThickness * 2) + (Padding * 2) + (GridSize * CellSize);
    public const double MagnifierHeight = (BorderThickness * 2) + (Padding * 2) + (GridSize * CellSize) + 6 + InfoHeight;
    public const double PlacementGap = 18;
    public const double EdgeMargin = 8;

    /// <summary>
    /// 取网格单元对应的颜色：dx/dy 为相对采样点的像素偏移（-5..5），越出该显示器帧的格子返回 null（留空）。
    /// Returns the color for a grid cell: dx/dy are pixel offsets from the sample point (-5..5); cells outside the monitor frame return null (left blank).
    /// </summary>
    public static Services.RgbColor? SampleCell(DesktopFrame frame, int sampleX, int sampleY, int dx, int dy)
    {
        if (dx < -GridRadius || dx > GridRadius || dy < -GridRadius || dy > GridRadius)
        {
            return null;
        }

        return frame.TrySample(sampleX + dx, sampleY + dy, out var color) ? color : null;
    }

    /// <summary>
    /// 方向键移动采样点：每次移动一个物理像素，并限制在当前显示器边界内。
    /// Moves the sample point with arrow keys: one physical pixel per step, clamped to the current monitor bounds.
    /// </summary>
    public static PhysicalPoint MoveSample(DesktopFrame frame, int x, int y, int dx, int dy)
    {
        var nx = Math.Clamp(x + dx, frame.Left, frame.Right - 1);
        var ny = Math.Clamp(y + dy, frame.Top, frame.Bottom - 1);
        return new PhysicalPoint(nx, ny);
    }

    /// <summary>
    /// 计算放大镜在覆盖窗中的左上角（DIP）：默认位于采样点右下，靠近右 / 下边缘时翻转到另一侧，并保持在窗口内。
    /// Computes the magnifier's top-left corner (DIP): below-right by default, flipping to the other side near the right/bottom edges and staying inside the overlay.
    /// </summary>
    public static (double Left, double Top) ComputeMagnifierPlacement(
        double cursorX,
        double cursorY,
        double panelWidth,
        double panelHeight,
        double overlayWidth,
        double overlayHeight,
        double gap = PlacementGap,
        double margin = EdgeMargin)
    {
        var left = cursorX + gap;
        if (left + panelWidth > overlayWidth - margin)
        {
            left = cursorX - gap - panelWidth;
        }

        var top = cursorY + gap;
        if (top + panelHeight > overlayHeight - margin)
        {
            top = cursorY - gap - panelHeight;
        }

        var maxLeft = overlayWidth - panelWidth - margin;
        var maxTop = overlayHeight - panelHeight - margin;
        left = maxLeft < margin ? margin : Math.Clamp(left, margin, maxLeft);
        top = maxTop < margin ? margin : Math.Clamp(top, margin, maxTop);
        return (left, top);
    }
}
