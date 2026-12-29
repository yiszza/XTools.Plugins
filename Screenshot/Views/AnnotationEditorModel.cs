using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.UI;
using AwAUI.Text;
using Screenshot.Capture;
using DrawingColor = System.Drawing.Color;

namespace Screenshot.Views;

/// <summary>纯状态标注编辑器模型；图像绘制由 AnnotationCanvasView.awaui 的 DrawingSurface 调用。</summary>
internal sealed class AnnotationEditorModel : IDisposable
{
    private readonly byte[] _basePng;
    private readonly System.Drawing.Bitmap _source;
    private readonly Bitmap _previewBitmap;
    private readonly List<Annotation> _annotations = [];
    private Annotation? _draft;
    private bool _dragging;
    private float _startX, _startY;
    private float _mapX, _mapY, _mapW = 1, _mapH = 1;
    private bool _disposed;

    public AnnotationEditorModel(byte[] png, System.Drawing.Bitmap? source = null)
    {
        _basePng = png;
        _source = source ?? ImageCodec.DecodePng(png);
        ImageWidth = _source.Width;
        ImageHeight = _source.Height;
        _previewBitmap = ToBitmap(_source);
    }

    public event Action? Changed;
    public Func<System.Drawing.PointF, Task<string?>>? TextRequested { get; set; }
    public int ImageWidth { get; }
    public int ImageHeight { get; }
    public int AnnotationCount => _annotations.Count;
    public AnnotationTool Tool { get; private set; } = AnnotationTool.Rectangle;
    public DrawingColor Color { get; private set; } = DrawingColor.FromArgb(255, 255, 59, 48);
    public double ThicknessDip { get; private set; } = 4;

    public void SetTool(AnnotationTool tool, DrawingColor color, double thicknessDip)
    {
        Tool = tool; Color = color; ThicknessDip = Math.Clamp(thicknessDip, 1, 24);
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_annotations.Count == 0) return;
        _annotations.RemoveAt(_annotations.Count - 1);
        Changed?.Invoke();
    }

    public void Clear() { _annotations.Clear(); Changed?.Invoke(); }

    public byte[] RenderPng() => AnnotationRenderer.Flatten(_basePng, _source, _annotations);

    public void AddText(string? text, double imageX, double imageY)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        _annotations.Add(new Annotation
        {
            Tool = AnnotationTool.Text, Color = Color, StrokeWidth = ThicknessDip,
            FontSize = Math.Max(12, ThicknessDip * 6), X = imageX, Y = imageY, Text = text.Trim(),
        });
        Changed?.Invoke();
    }

    public void OnPointerDown(float surfaceX, float surfaceY)
    {
        var (x, y) = ToImage(surfaceX, surfaceY);
        if (Tool == AnnotationTool.Text)
        {
            var textTask = TextRequested?.Invoke(new System.Drawing.PointF((float)x, (float)y));
            if (textTask is not null) _ = AddTextWhenReadyAsync(textTask, (float)x, (float)y);
            return;
        }

        var thickness = ThicknessDip * (ImageWidth / Math.Max(1, _mapW));
        _draft = new Annotation { Tool = Tool, Color = Color, StrokeWidth = Math.Max(1, thickness) };
        _startX = (float)x; _startY = (float)y;
        switch (Tool)
        {
            case AnnotationTool.Arrow: _draft.Points.Add(new System.Drawing.PointF(_startX, _startY)); _draft.Points.Add(new System.Drawing.PointF(_startX, _startY)); break;
            case AnnotationTool.Pen: _draft.Points.Add(new System.Drawing.PointF(_startX, _startY)); break;
            default: _draft.X = x; _draft.Y = y; _draft.Width = 0; _draft.Height = 0; break;
        }
        _dragging = true;
        Changed?.Invoke();
    }

    public void OnPointerMove(float surfaceX, float surfaceY)
    {
        if (!_dragging || _draft is null) return;
        var (x, y) = ToImage(surfaceX, surfaceY);
        switch (Tool)
        {
            case AnnotationTool.Rectangle: case AnnotationTool.Ellipse: case AnnotationTool.Mosaic:
                _draft.Width = (float)x - _startX; _draft.Height = (float)y - _startY; break;
            case AnnotationTool.Arrow:
                _draft.Points[1] = new System.Drawing.PointF((float)x, (float)y); break;
            case AnnotationTool.Pen:
                var last = _draft.Points[^1];
                if (Math.Abs(last.X - x) + Math.Abs(last.Y - y) > 1) _draft.Points.Add(new System.Drawing.PointF((float)x, (float)y));
                break;
        }
        Changed?.Invoke();
    }

    public void OnPointerUp(float surfaceX, float surfaceY)
    {
        if (!_dragging || _draft is null) return;
        OnPointerMove(surfaceX, surfaceY);
        _dragging = false;
        var draft = _draft; _draft = null;
        if (draft.Tool is AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Mosaic)
        {
            var left = Math.Min(draft.X, draft.X + draft.Width);
            var top = Math.Min(draft.Y, draft.Y + draft.Height);
            var width = Math.Abs(draft.Width); var height = Math.Abs(draft.Height);
            draft.X = left; draft.Y = top; draft.Width = width; draft.Height = height;
            if (width >= 3 && height >= 3) _annotations.Add(draft);
        }
        else _annotations.Add(draft);
        Changed?.Invoke();
    }

    private async Task AddTextWhenReadyAsync(Task<string?> task, float x, float y)
    {
        var text = await task.ConfigureAwait(false);
        AddText(text, x, y);
    }

    private (double X, double Y) ToImage(float sx, float sy) =>
        (Math.Clamp((sx - _mapX) * ImageWidth / Math.Max(1, _mapW), 0, ImageWidth), Math.Clamp((sy - _mapY) * ImageHeight / Math.Max(1, _mapH), 0, ImageHeight));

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
        dc.DrawImage(_previewBitmap, new AwAUI.Rect(_mapX, _mapY, _mapW, _mapH), ImageSampling.Linear, 1f);

        foreach (var annotation in _annotations) DrawAnnotation(dc, annotation, context.TextEngine);
        if (_draft is not null) DrawAnnotation(dc, _draft, context.TextEngine);
    }

    private void DrawAnnotation(DrawingContext dc, Annotation a, TextEngine textEngine)
    {
        var sx = _mapW / ImageWidth;
        var sy = _mapH / ImageHeight;
        var col = AwAUI.Color.FromRgba(a.Color.R, a.Color.G, a.Color.B, 255);
        var stroke = new Stroke((float)Math.Max(1, a.StrokeWidth * sx));
        var paint = new AwAUI.Graphics.Paint(col);

        if (a.Tool is AnnotationTool.Rectangle or AnnotationTool.Mosaic)
        {
            var x = (float)(a.X * sx) + _mapX; var y = (float)(a.Y * sy) + _mapY;
            var w = (float)(Math.Abs(a.Width) * sx); var h = (float)(Math.Abs(a.Height) * sy);
            if (a.Width < 0) x -= w; if (a.Height < 0) y -= h;
            var rect = new AwAUI.Rect(x, y, w, h);
            if (a.Tool == AnnotationTool.Mosaic)
            {
                dc.FillRect(rect, AwAUI.Color.FromRgba(128, 128, 128, 150));
                dc.StrokeRect(rect, new AwAUI.Graphics.Paint(AwAUI.Color.FromRgba(255,255,255,120)), new Stroke(1));
            }
            else dc.StrokeRect(rect, paint, stroke);
        }
        else if (a.Tool == AnnotationTool.Ellipse)
        {
            var x = (float)(a.X * sx) + _mapX; var y = (float)(a.Y * sy) + _mapY;
            var w = (float)(Math.Abs(a.Width) * sx); var h = (float)(Math.Abs(a.Height) * sy);
            if (a.Width < 0) x -= w; if (a.Height < 0) y -= h;
            dc.StrokePath(VectorPath.FromEllipse(new AwAUI.Rect(x, y, w, h)), paint, stroke);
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
        else if (a.Tool == AnnotationTool.Text && !string.IsNullOrEmpty(a.Text))
        {
            var fontSize = (float)Math.Max(8, a.FontSize * sx);
            var style = new TextStyle { FontSize = fontSize, FontFamilies = ["Microsoft YaHei UI", "Segoe UI"], Color = col };
            var layout = textEngine.CreateLayout(a.Text, new ParagraphStyle { TextStyle = style }, 2000);
            layout.Paint(dc, ToScreen(new System.Drawing.PointF((float)a.X, (float)a.Y)), null);
        }
    }

    private AwAUI.Point ToScreen(System.Drawing.PointF p) => new(_mapX + (p.X * _mapW / ImageWidth), _mapY + (p.Y * _mapH / ImageHeight));

    private static Bitmap ToBitmap(System.Drawing.Bitmap source)
    {
        var w = source.Width; var h = source.Height;
        var data = source.LockBits(new System.Drawing.Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var rgba = new byte[w * h * 4]; var row = new byte[w * 4];
            for (var y = 0; y < h; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (var x = 0; x < w; x++)
                {
                    var i = ((y * w) + x) * 4;
                    rgba[i] = row[x * 4 + 2]; rgba[i + 1] = row[x * 4 + 1]; rgba[i + 2] = row[x * 4]; rgba[i + 3] = 255;
                }
            }
            return Bitmap.FromRgbaUnpremultiplied(rgba, new AwAUI.PixelSize(w, h), AwAUI.Graphics.PixelFormat.Rgba8888);
        }
        finally { source.UnlockBits(data); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _previewBitmap.Dispose();
        _source.Dispose();
    }
}
