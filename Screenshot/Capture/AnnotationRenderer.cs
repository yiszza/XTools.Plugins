using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Screenshot.Capture;

/// <summary>
/// 把标注合成到原始截图上并输出 PNG。
/// Flattens annotations onto the original screenshot and produces PNG bytes.
/// </summary>
internal static class AnnotationRenderer
{
    private const string FontFamilyName = "Microsoft YaHei UI";

    /// <summary>
    /// 合成所有标注并编码为 PNG；没有标注时直接返回原 PNG 字节。
    /// Flattens all annotations into a PNG; returns the original PNG bytes when there are no annotations.
    /// </summary>
    public static byte[] Flatten(byte[] originalPng, Bitmap sourceBitmap, IReadOnlyList<Annotation> annotations)
    {
        if (annotations.Count == 0)
        {
            return originalPng;
        }

        using var bitmap = new Bitmap(sourceBitmap.Width, sourceBitmap.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(
                sourceBitmap,
                new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                new Rectangle(0, 0, sourceBitmap.Width, sourceBitmap.Height),
                GraphicsUnit.Pixel);
        }

        Graphics? surface = null;
        try
        {
            foreach (var annotation in annotations)
            {
                if (annotation.Tool == AnnotationTool.Mosaic)
                {
                    // 马赛克需要直接锁定像素，先释放当前 Graphics。
                    // Mosaic locks pixels directly, so release the active Graphics first.
                    surface?.Dispose();
                    surface = null;

                    var area = Rectangle.Intersect(
                        Rectangle.Round(annotation.Rect),
                        new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    ImageEffects.Pixelate(bitmap, area, annotation.BlockSize);
                    continue;
                }

                if (surface is null)
                {
                    surface = Graphics.FromImage(bitmap);
                    Configure(surface);
                }

                Draw(surface, annotation);
            }
        }
        finally
        {
            surface?.Dispose();
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static void Configure(Graphics graphics)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    private static void Draw(Graphics graphics, Annotation annotation)
    {
        var strokeWidth = (float)Math.Max(1, annotation.StrokeWidth);
        using var pen = new Pen(annotation.Color, strokeWidth)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };

        switch (annotation.Tool)
        {
            case AnnotationTool.Rectangle:
                graphics.DrawRectangle(pen, (float)annotation.X, (float)annotation.Y, (float)annotation.Width, (float)annotation.Height);
                break;

            case AnnotationTool.Ellipse:
                graphics.DrawEllipse(pen, (float)annotation.X, (float)annotation.Y, (float)annotation.Width, (float)annotation.Height);
                break;

            case AnnotationTool.Arrow:
                if (annotation.Points.Count >= 2)
                {
                    var from = annotation.Points[0];
                    var tip = annotation.Points[^1];
                    var shape = ArrowShape.Compute(from, tip, strokeWidth);
                    graphics.DrawLine(pen, from, shape.LineEnd);
                    using var brush = new SolidBrush(annotation.Color);
                    graphics.FillPolygon(brush, [tip, shape.Left, shape.Right]);
                }

                break;

            case AnnotationTool.Pen:
                DrawFreehand(graphics, pen, annotation);
                break;

            case AnnotationTool.Text:
                DrawText(graphics, annotation);
                break;
        }
    }

    private static void DrawFreehand(Graphics graphics, Pen pen, Annotation annotation)
    {
        if (annotation.Points.Count >= 2)
        {
            graphics.DrawLines(pen, annotation.Points.ToArray());
            return;
        }

        if (annotation.Points.Count == 1)
        {
            var point = annotation.Points[0];
            var radius = (float)Math.Max(1.5, pen.Width / 2);
            using var brush = new SolidBrush(pen.Color);
            graphics.FillEllipse(brush, point.X - radius, point.Y - radius, radius * 2, radius * 2);
        }
    }

    private static void DrawText(Graphics graphics, Annotation annotation)
    {
        if (string.IsNullOrEmpty(annotation.Text))
        {
            return;
        }

        var size = (float)Math.Max(8, annotation.FontSize);
        using var font = CreateFont(size);
        using var brush = new SolidBrush(annotation.Color);
        using var shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0));
        var offset = Math.Max(1f, size / 18f);
        graphics.DrawString(annotation.Text, font, shadow, (float)annotation.X + offset, (float)annotation.Y + offset);
        graphics.DrawString(annotation.Text, font, brush, (float)annotation.X, (float)annotation.Y);
    }

    private static Font CreateFont(float size)
    {
        try
        {
            return new Font(FontFamilyName, size, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        catch (ArgumentException)
        {
            return new Font(FontFamily.GenericSansSerif, size, FontStyle.Bold, GraphicsUnit.Pixel);
        }
    }
}
