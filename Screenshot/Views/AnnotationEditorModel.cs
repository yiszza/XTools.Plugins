using AwAUI.Graphics;
using AwAUI.UI;
using Screenshot.Capture;
using DrawingColor = System.Drawing.Color;
using PointF = System.Drawing.PointF;

namespace Screenshot.Views;

/// <summary>区域截图与独立标注窗口共用的编辑状态和画布。</summary>
internal sealed class AnnotationEditorModel : IDisposable
{
    private readonly byte[] _basePng;
    private readonly System.Drawing.Bitmap _source;
    private readonly AnnotationRenderer _renderer;
    private readonly List<Annotation> _annotations = [];
    private Annotation? _draft;
    private MosaicBrush? _mosaic;
    private PointF? _brushCursor;
    private float _startX, _startY;
    private float _mapX, _mapY, _mapW = 1, _mapH = 1;
    private bool _disposed;

    public AnnotationEditorModel(byte[] png, System.Drawing.Bitmap? source = null)
    {
        _basePng = png;
        _source = source ?? ImageCodec.DecodePng(png);
        ImageWidth = _source.Width;
        ImageHeight = _source.Height;
        _renderer = new AnnotationRenderer(_source);
    }

    public event Action? Changed;
    public Func<System.Drawing.PointF, Task<string?>>? TextRequested { get; set; }
    public int ImageWidth { get; }
    public int ImageHeight { get; }
    public int AnnotationCount => _annotations.Count;
    public AnnotationTool Tool { get; set; } = AnnotationTool.Rectangle;
    public DrawingColor Color { get; set; } = DrawingColor.FromArgb(255, 59, 48);
    public int ThicknessDip { get; set; } = 4;
    public int FontSize { get; set; } = 24;
    public int BlockSize { get; set; } = 8;
    public int MosaicWidthDip { get; set; } = 36;

    public void Undo()
    {
        if (_draft is not null) { CancelStroke(); return; }
        if (_annotations.Count == 0) return;
        _annotations.RemoveAt(_annotations.Count - 1);
        _renderer.Reset(_source, _annotations);
        Changed?.Invoke();
    }

    public void Clear()
    {
        _draft = null;
        _mosaic = null;
        _brushCursor = null;
        _annotations.Clear();
        _renderer.Reset(_source, _annotations);
        Changed?.Invoke();
    }

    public byte[] RenderPng() => _annotations.Count == 0 && _mosaic is null ? _basePng : _renderer.RenderPng();

    private void Commit(Annotation annotation)
    {
        // The mosaic is already on the canvas, including its first dab.
        if (annotation.Tool != AnnotationTool.Mosaic) _renderer.Draw(annotation);
        _annotations.Add(annotation);
    }

    public void AddText(string? text, double imageX, double imageY)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Commit(new Annotation
        {
            Tool = AnnotationTool.Text, Color = Color, StrokeWidth = ThicknessDip,
            FontSize = FontSize, X = imageX, Y = imageY, Text = text.Trim(),
        });
        Changed?.Invoke();
    }

    public void OnPointerDown(float surfaceX, float surfaceY)
    {
        if (_draft is not null) CancelStroke();
        if (Tool == AnnotationTool.Mosaic)
        {
            if (!InsideImage(surfaceX, surfaceY)) { HideBrushCursor(); return; }
            _brushCursor = new PointF(surfaceX, surfaceY);
        }
        var (x, y) = ToImage(surfaceX, surfaceY);
        if (Tool == AnnotationTool.Text)
        {
            var textTask = TextRequested?.Invoke(new System.Drawing.PointF((float)x, (float)y));
            if (textTask is not null) _ = AddTextWhenReadyAsync(textTask, (float)x, (float)y);
            return;
        }

        var width = Tool == AnnotationTool.Mosaic ? MosaicWidthDip : ThicknessDip;
        var thickness = width * (ImageWidth / Math.Max(1, _mapW));
        _draft = new Annotation { Tool = Tool, Color = Color, StrokeWidth = Math.Max(1, thickness), BlockSize = BlockSize };
        _startX = (float)x; _startY = (float)y;
        switch (Tool)
        {
            case AnnotationTool.Arrow: _draft.Points.Add(new System.Drawing.PointF(_startX, _startY)); _draft.Points.Add(new System.Drawing.PointF(_startX, _startY)); break;
            case AnnotationTool.Mosaic:
            case AnnotationTool.Pen:
                if (Tool == AnnotationTool.Mosaic) _mosaic = new MosaicBrush(_renderer.Canvas, _draft.StrokeWidth, _draft.BlockSize);
                AddBrushPoint(new PointF(_startX, _startY));
                break;
            default: _draft.X = x; _draft.Y = y; _draft.Width = 0; _draft.Height = 0; break;
        }
        Changed?.Invoke();
    }

    private void AddBrushPoint(PointF point)
    {
        _draft!.Points.Add(point);
        if (_mosaic is null) return;
        _mosaic.PaintTo(point);
        _renderer.Canvas.Invalidate();
    }

    public void OnPointerMove(float surfaceX, float surfaceY)
    {
        if (_draft is null)
        {
            if (Tool == AnnotationTool.Mosaic && InsideImage(surfaceX, surfaceY))
            {
                _brushCursor = new PointF(surfaceX, surfaceY);
                Changed?.Invoke();
            }
            else HideBrushCursor();
            return;
        }
        // Clip the brush footprint at the edge, not the pointer path.
        if (_mosaic is not null)
            _brushCursor = InsideImage(surfaceX, surfaceY) ? new PointF(surfaceX, surfaceY) : null;
        var (x, y) = ToImage(surfaceX, surfaceY, clamp: _mosaic is null);
        switch (_draft.Tool)
        {
            case AnnotationTool.Rectangle: case AnnotationTool.Ellipse:
                _draft.Width = (float)x - _startX; _draft.Height = (float)y - _startY; break;
            case AnnotationTool.Arrow:
                _draft.Points[1] = new System.Drawing.PointF((float)x, (float)y); break;
            case AnnotationTool.Pen:
            case AnnotationTool.Mosaic:
                var last = _draft.Points[^1];
                if (Math.Abs(last.X - x) + Math.Abs(last.Y - y) < 0.5) return;
                AddBrushPoint(new PointF((float)x, (float)y));
                break;
        }
        Changed?.Invoke();
    }

    public void OnPointerUp(float surfaceX, float surfaceY)
    {
        if (_draft is null) return;
        OnPointerMove(surfaceX, surfaceY);
        _mosaic = null;
        _brushCursor = null;
        var draft = _draft; _draft = null;
        if (draft.Tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse)
        {
            var left = Math.Min(draft.X, draft.X + draft.Width);
            var top = Math.Min(draft.Y, draft.Y + draft.Height);
            var width = Math.Abs(draft.Width); var height = Math.Abs(draft.Height);
            draft.X = left; draft.Y = top; draft.Width = width; draft.Height = height;
            if (width >= 3 && height >= 3) Commit(draft);
        }
        else Commit(draft);
        Changed?.Invoke();
    }

    public void CancelStroke()
    {
        if (_mosaic is not null) _renderer.Reset(_source, _annotations);
        _mosaic = null;
        _brushCursor = null;
        _draft = null;
        Changed?.Invoke();
    }

    public void HideBrushCursor()
    {
        if (_brushCursor is null) return;
        _brushCursor = null;
        Changed?.Invoke();
    }

    private async Task AddTextWhenReadyAsync(Task<string?> task, float x, float y)
    {
        var text = await task;
        if (!_disposed) AddText(text, x, y);
    }

    private bool InsideImage(float x, float y) => x >= _mapX && x < _mapX + _mapW && y >= _mapY && y < _mapY + _mapH;

    private (double X, double Y) ToImage(float sx, float sy, bool clamp = true)
    {
        var x = (sx - _mapX) * ImageWidth / Math.Max(1, _mapW);
        var y = (sy - _mapY) * ImageHeight / Math.Max(1, _mapH);
        return clamp ? (Math.Clamp(x, 0, ImageWidth), Math.Clamp(y, 0, ImageHeight)) : (x, y);
    }

    public void Draw(DrawingSurfacePaintContext context, AwAUI.Rect? targetRect = null)
    {
        var box = context.ContentBox;
        if (targetRect is { } tr)
        {
            _mapX = (float)tr.X; _mapY = (float)tr.Y; _mapW = (float)tr.Width; _mapH = (float)tr.Height;
        }
        else
        {
            var scale = Math.Min(box.Width / ImageWidth, box.Height / ImageHeight);
            _mapW = (float)(ImageWidth * scale); _mapH = (float)(ImageHeight * scale);
            _mapX = (float)(box.X + (box.Width - _mapW) / 2); _mapY = (float)(box.Y + (box.Height - _mapH) / 2);
        }
        var dc = context.DrawingContext;
        dc.DrawImage(_renderer.Canvas, new AwAUI.Rect(_mapX, _mapY, _mapW, _mapH), ImageSampling.Linear, 1f);
        if (_draft is not null && _mosaic is null) DrawDraft(dc, _draft);
        if (Tool == AnnotationTool.Mosaic && _brushCursor is { } cursor)
        {
            var radius = MosaicWidthDip / 2f;
            var ring = VectorPath.FromEllipse(new AwAUI.Rect(cursor.X - radius, cursor.Y - radius, MosaicWidthDip, MosaicWidthDip));
            dc.StrokePath(ring, new Paint(AwAUI.Color.FromRgba(0, 0, 0, 155)), new Stroke(3));
            dc.StrokePath(ring, new Paint(AwAUI.Color.White), new Stroke(1));
        }
    }

    private void DrawDraft(DrawingContext dc, Annotation a)
    {
        var sx = _mapW / ImageWidth;
        var sy = _mapH / ImageHeight;
        var col = AwAUI.Color.FromRgba(a.Color.R, a.Color.G, a.Color.B, 255);
        var stroke = new Stroke((float)Math.Max(1, a.StrokeWidth * sx));
        var paint = new AwAUI.Graphics.Paint(col);

        if (a.Tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse)
        {
            var x = (float)(a.X * sx) + _mapX; var y = (float)(a.Y * sy) + _mapY;
            var w = (float)(Math.Abs(a.Width) * sx); var h = (float)(Math.Abs(a.Height) * sy);
            if (a.Width < 0) x -= w; if (a.Height < 0) y -= h;
            var rect = new AwAUI.Rect(x, y, w, h);
            if (a.Tool == AnnotationTool.Rectangle) dc.StrokeRect(rect, paint, stroke);
            else dc.StrokePath(VectorPath.FromEllipse(rect), paint, stroke);
        }
        else if (a.Tool is AnnotationTool.Pen or AnnotationTool.Arrow && a.Points.Count >= 1)
        {
            if (a.Tool == AnnotationTool.Arrow && a.Points.Count >= 2)
            {
                var sp0 = ToScreen(a.Points[0]); var sp1 = ToScreen(a.Points[^1]);
                var p0 = new System.Drawing.PointF((float)sp0.X, (float)sp0.Y);
                var p1 = new System.Drawing.PointF((float)sp1.X, (float)sp1.Y);
                dc.DrawLine(sp0, sp1, paint, stroke);
                var shape = ArrowShape.Compute(p0, p1, (float)(a.StrokeWidth * sx));
                dc.DrawLine(sp1, new AwAUI.Point(shape.Left.X, shape.Left.Y), paint, stroke);
                dc.DrawLine(sp1, new AwAUI.Point(shape.Right.X, shape.Right.Y), paint, stroke);
            }
            else
            {
                for (var i = 1; i < a.Points.Count; i++) dc.DrawLine(ToScreen(a.Points[i - 1]), ToScreen(a.Points[i]), paint, stroke);
                if (a.Points.Count == 1) dc.FillCircle(ToScreen(a.Points[0]), (float)(a.StrokeWidth * sx / 2), col);
            }
        }
    }

    private AwAUI.Point ToScreen(System.Drawing.PointF p) => new(_mapX + (p.X * _mapW / ImageWidth), _mapY + (p.Y * _mapH / ImageHeight));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _renderer.Dispose();
        _source.Dispose();
    }
}
