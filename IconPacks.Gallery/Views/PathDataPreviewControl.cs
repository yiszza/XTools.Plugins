using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using IconPacks.Gallery.Services;

namespace IconPacks.Gallery.Views;

/// <summary>
/// 按原始 SVG viewBox 绘制 PathData：保留原始用户坐标系与内边距，转换前后的位置可直接对照。
/// 不使用自定义 StyledProperty，避免插件类型注册到宿主默认属性表而阻碍 AssemblyLoadContext 卸载。
/// </summary>
internal sealed class PathDataPreviewControl : Control
{
    private Geometry? _pathGeometry;
    private SvgViewBox? _viewBox;

    public PathDataPreviewControl()
    {
        ClipToBounds = true;
    }

    internal Geometry? PathGeometry
    {
        get => _pathGeometry;
        set
        {
            _pathGeometry = value;
            InvalidateVisual();
        }
    }

    internal SvgViewBox? ViewBox
    {
        get => _viewBox;
        set
        {
            _viewBox = value;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        var geometry = _pathGeometry;
        if (geometry is null || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        var brush = this.TryFindResource("XToolsAccentTextBrush", ActualThemeVariant, out var value) && value is IBrush resourceBrush
            ? resourceBrush
            : Brushes.DodgerBlue;

        double minX, minY, width, height;
        if (ViewBox is { } viewBox && viewBox.Width > 0 && viewBox.Height > 0)
        {
            minX = viewBox.MinX;
            minY = viewBox.MinY;
            width = viewBox.Width;
            height = viewBox.Height;
        }
        else
        {
            var bounds = geometry.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            minX = bounds.X;
            minY = bounds.Y;
            width = bounds.Width;
            height = bounds.Height;
        }

        var scale = Math.Min(Bounds.Width / width, Bounds.Height / height);
        var offsetX = (Bounds.Width - (width * scale)) / 2 - (minX * scale);
        var offsetY = (Bounds.Height - (height * scale)) / 2 - (minY * scale);

        // Avalonia Matrix 采用行向量约定：S * T 先缩放、再平移，正好完成 SVG 用户坐标到控件的映射。
        var transform = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY);
        using (context.PushTransform(transform))
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }
}
