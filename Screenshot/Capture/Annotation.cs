using System.Drawing;

namespace Screenshot.Capture;

/// <summary>
/// 标注工具类型。
/// The kind of annotation tool.
/// </summary>
internal enum AnnotationTool
{
    /// <summary>矩形框选。</summary>
    Rectangle,

    /// <summary>椭圆/圆圈。</summary>
    Ellipse,

    /// <summary>箭头。</summary>
    Arrow,

    /// <summary>自由画笔。</summary>
    Pen,

    /// <summary>马赛克画笔。</summary>
    Mosaic,

    /// <summary>文字。</summary>
    Text,
}

/// <summary>
/// 箭头几何：统一预览与导出使用的线段终点和实心三角形箭帽，保证所见即所得。
/// Arrow geometry: shares the line end and filled triangle head between preview and export so both look identical.
/// </summary>
internal readonly record struct ArrowShape(PointF LineEnd, PointF Left, PointF Right)
{
    public const float HeadLengthFactor = 4.2f;
    public const float HeadWidthFactor = 3.5f;

    public static ArrowShape Compute(PointF from, PointF to, float strokeWidth)
    {
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;
        var length = MathF.Sqrt((dx * dx) + (dy * dy));
        if (length < 0.5f)
        {
            return new ArrowShape(to, to, to);
        }

        var ux = dx / length;
        var uy = dy / length;
        var safeWidth = MathF.Max(0.5f, strokeWidth);
        var headLength = MathF.Min(safeWidth * HeadLengthFactor, length * 0.9f);
        var halfWidth = safeWidth * HeadWidthFactor * 0.5f;

        var baseX = to.X - (ux * headLength);
        var baseY = to.Y - (uy * headLength);
        var normalX = -uy;
        var normalY = ux;
        return new ArrowShape(
            new PointF(baseX, baseY),
            new PointF(baseX + (normalX * halfWidth), baseY + (normalY * halfWidth)),
            new PointF(baseX - (normalX * halfWidth), baseY - (normalY * halfWidth)));
    }
}

/// <summary>
/// 一条标注。所有坐标与尺寸均为原始截图像素坐标。
/// One annotation. Every coordinate and size is in source image pixels.
/// </summary>
internal sealed class Annotation
{
    public AnnotationTool Tool { get; init; }

    public Color Color { get; init; } = Color.Red;

    /// <summary>
    /// 线宽（图像像素）。
    /// Stroke width in image pixels.
    /// </summary>
    public double StrokeWidth { get; init; } = 4;

    public double X { get; set; }

    public double Y { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    /// <summary>
    /// 箭头使用前两个点，画笔与马赛克使用全部点。
    /// Both freehand tools use the entire path.
    /// </summary>
    public List<PointF> Points { get; } = [];

    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// 文字字号（图像像素）。
    /// Text font size in image pixels.
    /// </summary>
    public double FontSize { get; init; } = 24;

    /// <summary>
    /// 马赛克色块边长（图像像素）。
    /// Mosaic block size in image pixels.
    /// </summary>
    public int BlockSize { get; init; } = 8;

    public RectangleF Rect => new((float)X, (float)Y, (float)Width, (float)Height);

    public Rectangle Bounds
    {
        get
        {
            if (Tool is AnnotationTool.Pen or AnnotationTool.Arrow or AnnotationTool.Mosaic)
            {
                if (Points.Count == 0)
                {
                    return Rectangle.Empty;
                }

                var minX = Points.Min(p => p.X);
                var minY = Points.Min(p => p.Y);
                var maxX = Points.Max(p => p.X);
                var maxY = Points.Max(p => p.Y);
                if (Tool != AnnotationTool.Mosaic)
                    return Rectangle.Round(new RectangleF(minX, minY, maxX - minX, maxY - minY));
                var radius = (float)StrokeWidth / 2;
                return Rectangle.FromLTRB((int)Math.Floor(minX - radius), (int)Math.Floor(minY - radius),
                    (int)Math.Ceiling(maxX + radius), (int)Math.Ceiling(maxY + radius));
            }

            return Rectangle.Round(Rect);
        }
    }
}
