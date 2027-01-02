using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace Screenshot.Capture;

/// <summary>预览和导出共用一份 BGRA 像素，撤销时从原图按顺序重绘。</summary>
internal sealed class AnnotationRenderer : IDisposable
{
    private const string FontFamilyName = "Microsoft YaHei UI";
    private readonly Bitmap _surface;

    public AnnotationRenderer(Bitmap source)
    {
        Canvas = new AwAUI.Graphics.Bitmap(new AwAUI.PixelSize(source.Width, source.Height), AwAUI.Graphics.PixelFormat.Bgra8888);
        // GDI+ borrows the canvas storage. Dispose its wrapper before freeing the pixels.
        try
        {
            _surface = new Bitmap(Canvas.Width, Canvas.Height, Canvas.RowBytes, PixelFormat.Format32bppArgb, Canvas.Address);
            Reset(source, []);
        }
        catch
        {
            _surface?.Dispose();
            Canvas.Dispose();
            throw;
        }
    }

    public AwAUI.Graphics.Bitmap Canvas { get; }

    public void Reset(Bitmap source, IReadOnlyList<Annotation> annotations)
    {
        using (var graphics = Graphics.FromImage(_surface))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(source, 0, 0);
        }
        foreach (var annotation in annotations) Draw(annotation);
        Canvas.Invalidate();
    }

    public void Draw(Annotation annotation)
    {
        if (annotation.Tool == AnnotationTool.Mosaic)
        {
            var brush = new MosaicBrush(Canvas, annotation.StrokeWidth, annotation.BlockSize);
            foreach (var point in annotation.Points) brush.PaintTo(point);
        }
        else
        {
            using var graphics = Graphics.FromImage(_surface);
            Configure(graphics);
            Draw(graphics, annotation);
        }
        Canvas.Invalidate();
    }

    public byte[] RenderPng() => ImageCodec.EncodePng(_surface);

    public void Dispose()
    {
        _surface.Dispose();
        Canvas.Dispose();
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
