using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Screenshot.Capture;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingColor = System.Drawing.Color;
using DrawingGraphics = System.Drawing.Graphics;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingPoint = System.Drawing.PointF;
using AvaloniaColor = Avalonia.Media.Color;

namespace Screenshot.Views;

/// <summary>
/// 标注画布：按比例显示截图，提供矩形、椭圆、箭头、画笔、马赛克与文字标注。
/// Annotation canvas: shows the screenshot fit to the view and supports rectangle, ellipse, arrow, pen, mosaic, and text annotations.
/// </summary>
internal sealed class AnnotationView : Control
{
    private static readonly Typeface TextTypeface = new("Microsoft YaHei UI", FontStyle.Normal, FontWeight.Bold, FontStretch.Normal);
    private readonly byte[] _basePng;
    private readonly System.Drawing.Bitmap _source;
    private readonly Avalonia.Media.Imaging.Bitmap _preview;
    private readonly List<Annotation> _annotations = [];
    private readonly Dictionary<Annotation, Avalonia.Media.Imaging.Bitmap> _mosaicCache = [];
    private AnnotationTool _tool = AnnotationTool.Rectangle;
    private DrawingColor _color = DrawingColor.FromArgb(255, 255, 59, 48);
    private double _thicknessDip = 4;
    private Annotation? _draft;
    private bool _dragging;
    private DrawingPoint _start;
    private bool _disposed;

    public AnnotationView(byte[] png, DrawingBitmap? source = null)
    {
        _basePng = png;
        _source = source ?? ImageCodec.DecodePng(png);
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            _preview = new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch
        {
            _source.Dispose();
            throw;
        }

        IsHitTestVisible = true;
        Focusable = true;
    }

    /// <summary>
    /// 请求输入文字时触发；参数为图像像素坐标，返回要添加的文字（取消时为 null）。
    /// Raised when text input is needed; receives the image pixel position and returns the text to add (null to cancel).
    /// </summary>
    public Func<DrawingPoint, Task<string?>>? TextRequested { get; set; }

    public event Action? AnnotationsChanged;

    public int ImageWidth => _source.Width;

    public int ImageHeight => _source.Height;

    public int AnnotationCount => _annotations.Count;

    public void SetTool(AnnotationTool tool, DrawingColor color, double thicknessDip)
    {
        _tool = tool;
        _color = color;
        _thicknessDip = Math.Clamp(thicknessDip, 1, 24);
    }

    public void Undo()
    {
        if (_annotations.Count == 0)
        {
            return;
        }

        var last = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);
        if (_mosaicCache.Remove(last, out var mosaic))
        {
            mosaic.Dispose();
        }

        AnnotationsChanged?.Invoke();
        InvalidateVisual();
    }

    public void Clear()
    {
        if (_annotations.Count == 0)
        {
            return;
        }

        _annotations.Clear();
        foreach (var mosaic in _mosaicCache.Values)
        {
            mosaic.Dispose();
        }

        _mosaicCache.Clear();
        AnnotationsChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>
    /// 把当前标注合成到截图上并返回 PNG 字节；没有标注时返回原始 PNG。
    /// Flattens the current annotations and returns PNG bytes; returns the original PNG when there are none.
    /// </summary>
    public byte[] RenderPng() => AnnotationRenderer.Flatten(_basePng, _source, _annotations);

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? _source.Width : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? _source.Height : availableSize.Height;
        return new Size(Math.Max(0, width), Math.Max(0, height));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var destination = GetDestinationRect();
        if (destination.Width <= 0 || destination.Height <= 0)
        {
            return;
        }

        using (context.PushClip(destination))
        {
            context.DrawImage(
                _preview,
                new Rect(0, 0, _preview.PixelSize.Width, _preview.PixelSize.Height),
                destination);

            foreach (var annotation in _annotations)
            {
                DrawAnnotation(context, annotation, destination);
            }

            if (_draft is not null)
            {
                DrawAnnotation(context, _draft, destination);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_disposed || _dragging)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var destination = GetDestinationRect();
        if (!destination.Contains(point.Position))
        {
            return;
        }

        var imagePosition = ToImagePoint(point.Position);
        if (_tool == AnnotationTool.Text)
        {
            e.Handled = true;
            _ = PromptTextAsync(imagePosition);
            return;
        }

        var scale = DisplayScale;
        if (scale <= 0)
        {
            return;
        }

        _dragging = true;
        _start = imagePosition;
        var strokeWidth = Math.Max(1, _thicknessDip / scale);
        _draft = new Annotation
        {
            Tool = _tool,
            Color = _color,
            StrokeWidth = strokeWidth,
            BlockSize = Math.Max(2, (int)Math.Round((_thicknessDip * 2) / scale)),
        };

        switch (_tool)
        {
            case AnnotationTool.Arrow:
                _draft.Points.Add(imagePosition);
                _draft.Points.Add(imagePosition);
                break;

            case AnnotationTool.Pen:
                _draft.Points.Add(imagePosition);
                break;

            default:
                _draft.X = imagePosition.X;
                _draft.Y = imagePosition.Y;
                break;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_disposed || !_dragging || _draft is null)
        {
            return;
        }

        var position = ClampToImage(ToImagePoint(e.GetPosition(this)));
        switch (_draft.Tool)
        {
            case AnnotationTool.Pen:
                if (_draft.Points.Count == 0 || Distance(_draft.Points[^1], position) >= Math.Max(1.2, _draft.StrokeWidth * 0.25))
                {
                    _draft.Points.Add(position);
                }

                break;

            case AnnotationTool.Arrow:
                _draft.Points[^1] = position;
                break;

            default:
            {
                var rect = Normalize(_start, position);
                _draft.X = rect.X;
                _draft.Y = rect.Y;
                _draft.Width = rect.Width;
                _draft.Height = rect.Height;
                break;
            }
        }

        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_disposed || !_dragging || _draft is null)
        {
            return;
        }

        _dragging = false;
        e.Pointer.Capture(null);

        var finalPosition = ClampToImage(ToImagePoint(e.GetPosition(this)));
        if (_draft.Tool == AnnotationTool.Arrow && _draft.Points.Count >= 2)
        {
            _draft.Points[^1] = finalPosition;
        }
        else if (_draft.Tool == AnnotationTool.Pen)
        {
            if (_draft.Points.Count == 0 || Distance(_draft.Points[^1], finalPosition) >= 0.5)
            {
                _draft.Points.Add(finalPosition);
            }
        }
        else if (_draft.Tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Mosaic)
        {
            var rect = Normalize(_start, finalPosition);
            _draft.X = rect.X;
            _draft.Y = rect.Y;
            _draft.Width = rect.Width;
            _draft.Height = rect.Height;
        }

        var draft = _draft;
        _draft = null;
        if (IsValid(draft))
        {
            AddAnnotation(draft);
        }
        else
        {
            InvalidateVisual();
        }

        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_dragging)
        {
            _dragging = false;
            _draft = null;
            InvalidateVisual();
        }
    }

    private async Task PromptTextAsync(DrawingPoint position)
    {
        var handler = TextRequested;
        if (handler is null)
        {
            return;
        }

        var color = _color;
        var thickness = _thicknessDip;
        string? text;
        try
        {
            text = await handler(position);
        }
        catch
        {
            return;
        }

        if (_disposed || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var scale = DisplayScale;
        if (scale <= 0)
        {
            return;
        }

        AddAnnotation(new Annotation
        {
            Tool = AnnotationTool.Text,
            Text = text.Trim(),
            X = position.X,
            Y = position.Y,
            Color = color,
            StrokeWidth = Math.Max(1, thickness / scale),
            FontSize = Math.Max(10, 22 / scale),
        });
    }

    private void AddAnnotation(Annotation annotation)
    {
        if (_disposed)
        {
            return;
        }

        _annotations.Add(annotation);
        if (annotation.Tool == AnnotationTool.Mosaic)
        {
            EnsureMosaicCache(annotation);
        }

        AnnotationsChanged?.Invoke();
        InvalidateVisual();
    }

    private void EnsureMosaicCache(Annotation annotation)
    {
        var bounds = DrawingRectangle.Intersect(
            DrawingRectangle.Round(annotation.Rect),
            new DrawingRectangle(0, 0, _source.Width, _source.Height));
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        using var region = new DrawingBitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var graphics = DrawingGraphics.FromImage(region))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(
                _source,
                new DrawingRectangle(0, 0, bounds.Width, bounds.Height),
                bounds,
                System.Drawing.GraphicsUnit.Pixel);
        }

        ImageEffects.Pixelate(region, new DrawingRectangle(0, 0, bounds.Width, bounds.Height), annotation.BlockSize);
        using var stream = new MemoryStream();
        region.Save(stream, ImageFormat.Png);
        stream.Position = 0;
        _mosaicCache[annotation] = new Avalonia.Media.Imaging.Bitmap(stream);
    }

    private bool IsValid(Annotation annotation)
    {
        switch (annotation.Tool)
        {
            case AnnotationTool.Rectangle:
            case AnnotationTool.Ellipse:
            case AnnotationTool.Mosaic:
                return annotation.Width >= 2 && annotation.Height >= 2;

            case AnnotationTool.Arrow:
                return annotation.Points.Count >= 2 && Distance(annotation.Points[0], annotation.Points[^1]) >= 3;

            case AnnotationTool.Pen:
                return annotation.Points.Count >= 1;

            default:
                return false;
        }
    }

    private void DrawAnnotation(DrawingContext context, Annotation annotation, Rect destination)
    {
        var scale = destination.Width / _source.Width;
        var color = AvaloniaColor.FromArgb(annotation.Color.A, annotation.Color.R, annotation.Color.G, annotation.Color.B);
        var brush = new SolidColorBrush(color);
        var pen = new Pen(brush, Math.Max(1, annotation.StrokeWidth * scale), null, PenLineCap.Round, PenLineJoin.Round);

        switch (annotation.Tool)
        {
            case AnnotationTool.Rectangle:
                context.DrawRectangle(null, pen, MapRect(annotation, destination, scale));
                break;

            case AnnotationTool.Ellipse:
                context.DrawEllipse(null, pen, MapRect(annotation, destination, scale));
                break;

            case AnnotationTool.Arrow:
                DrawArrow(context, annotation, destination, scale, brush, pen);
                break;

            case AnnotationTool.Pen:
                DrawFreehand(context, annotation, destination, scale, brush, pen);
                break;

            case AnnotationTool.Mosaic:
            {
                var rect = MapRect(annotation, destination, scale);
                if (_mosaicCache.TryGetValue(annotation, out var mosaic))
                {
                    context.DrawImage(
                        mosaic,
                        new Rect(0, 0, mosaic.PixelSize.Width, mosaic.PixelSize.Height),
                        rect);
                }
                else
                {
                    context.FillRectangle(new SolidColorBrush(AvaloniaColor.FromArgb(110, 128, 128, 128)), rect);
                    context.DrawRectangle(null, pen, rect);
                }

                break;
            }

            case AnnotationTool.Text:
                DrawText(context, annotation, destination, scale);
                break;
        }
    }

    private void DrawArrow(
        DrawingContext context,
        Annotation annotation,
        Rect destination,
        double scale,
        IBrush brush,
        Pen pen)
    {
        if (annotation.Points.Count < 2)
        {
            return;
        }

        var fromImage = annotation.Points[0];
        var tipImage = annotation.Points[^1];
        var shape = ArrowShape.Compute(fromImage, tipImage, (float)annotation.StrokeWidth);
        var from = MapPoint(fromImage, destination, scale);
        var lineEnd = MapPoint(shape.LineEnd, destination, scale);
        var tip = MapPoint(tipImage, destination, scale);
        var left = MapPoint(shape.Left, destination, scale);
        var right = MapPoint(shape.Right, destination, scale);

        context.DrawLine(pen, from, lineEnd);

        var head = new StreamGeometry();
        using (var geometry = head.Open())
        {
            geometry.BeginFigure(tip, true);
            geometry.LineTo(left);
            geometry.LineTo(right);
            geometry.EndFigure(true);
        }

        context.DrawGeometry(brush, null, head);
    }

    private static void DrawFreehand(
        DrawingContext context,
        Annotation annotation,
        Rect destination,
        double scale,
        IBrush brush,
        Pen pen)
    {
        if (annotation.Points.Count == 0)
        {
            return;
        }

        if (annotation.Points.Count == 1)
        {
            var center = MapPoint(annotation.Points[0], destination, scale);
            var radius = Math.Max(1.5, pen.Thickness / 2);
            context.DrawEllipse(brush, null, center, radius, radius);
            return;
        }

        for (var i = 1; i < annotation.Points.Count; i++)
        {
            context.DrawLine(
                pen,
                MapPoint(annotation.Points[i - 1], destination, scale),
                MapPoint(annotation.Points[i], destination, scale));
        }
    }

    private static void DrawText(DrawingContext context, Annotation annotation, Rect destination, double scale)
    {
        if (string.IsNullOrEmpty(annotation.Text))
        {
            return;
        }

        var origin = MapPoint(new DrawingPoint((float)annotation.X, (float)annotation.Y), destination, scale);
        var fontSize = Math.Max(3, annotation.FontSize * scale);
        var color = AvaloniaColor.FromArgb(annotation.Color.A, annotation.Color.R, annotation.Color.G, annotation.Color.B);
        var formatted = new FormattedText(
            annotation.Text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            TextTypeface,
            fontSize,
            new SolidColorBrush(color));
        var shadow = new FormattedText(
            annotation.Text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            TextTypeface,
            fontSize,
            new SolidColorBrush(AvaloniaColor.FromArgb(150, 0, 0, 0)));
        var offset = Math.Max(0.5, fontSize / 18);
        context.DrawText(shadow, new Point(origin.X + offset, origin.Y + offset));
        context.DrawText(formatted, origin);
    }

    private Rect MapRect(Annotation annotation, Rect destination, double scale) =>
        new(
            destination.X + (annotation.X * scale),
            destination.Y + (annotation.Y * scale),
            Math.Max(0, annotation.Width * scale),
            Math.Max(0, annotation.Height * scale));

    private static Point MapPoint(DrawingPoint point, Rect destination, double scale) =>
        new(destination.X + (point.X * scale), destination.Y + (point.Y * scale));

    private Rect GetDestinationRect()
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0 || _source.Width <= 0 || _source.Height <= 0)
        {
            return default;
        }

        var scale = Math.Min(width / _source.Width, height / _source.Height);
        if (scale <= 0 || double.IsInfinity(scale) || double.IsNaN(scale))
        {
            return default;
        }

        var destinationWidth = _source.Width * scale;
        var destinationHeight = _source.Height * scale;
        return new Rect((width - destinationWidth) / 2, (height - destinationHeight) / 2, destinationWidth, destinationHeight);
    }

    private double DisplayScale
    {
        get
        {
            var destination = GetDestinationRect();
            return destination.Width > 0 ? destination.Width / _source.Width : 0;
        }
    }

    private DrawingPoint ToImagePoint(Point point)
    {
        var destination = GetDestinationRect();
        if (destination.Width <= 0 || destination.Height <= 0)
        {
            return default;
        }

        var scale = destination.Width / _source.Width;
        return new DrawingPoint(
            (float)((point.X - destination.X) / scale),
            (float)((point.Y - destination.Y) / scale));
    }

    private DrawingPoint ClampToImage(DrawingPoint point) =>
        new(
            Math.Clamp(point.X, 0, _source.Width),
            Math.Clamp(point.Y, 0, _source.Height));

    private static DrawingRectangle Normalize(DrawingPoint from, DrawingPoint to)
    {
        var x = Math.Min(from.X, to.X);
        var y = Math.Min(from.Y, to.Y);
        return new DrawingRectangle(
            (int)Math.Floor(x),
            (int)Math.Floor(y),
            Math.Max(0, (int)Math.Ceiling(Math.Abs(to.X - from.X))),
            Math.Max(0, (int)Math.Ceiling(Math.Abs(to.Y - from.Y))));
    }

    private static double Distance(DrawingPoint a, DrawingPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _annotations.Clear();
        foreach (var mosaic in _mosaicCache.Values)
        {
            mosaic.Dispose();
        }

        _mosaicCache.Clear();
        _preview.Dispose();
        _source.Dispose();
    }
}
