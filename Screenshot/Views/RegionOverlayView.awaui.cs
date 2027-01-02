using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.UI;
using Screenshot.Capture;
using Screenshot.Localization;

namespace Screenshot.Views;

public partial class RegionOverlayView : Component
{
    private readonly byte[] _frozenPng;
    private readonly MonitorInfo _monitor;
    private readonly bool _annotateInline;
    private readonly IReadOnlyList<WindowTarget> _targets;
    private readonly Bitmap _imageBitmap;
    private readonly Ref<Element> _canvas = new();
    private readonly List<WindowTarget> _hoverList = new();
    private WindowTarget? _hovered;
    private PixelRect? _pixelSelection;
    private PixelRect _longShotPixels;
    private (int X, int Y)? _dragStart;
    private bool _dragging, _annotationMode, _finished, _disposed;
    private double _screenW = 1, _screenH = 1;
    private AnnotationEditorModel? _editor;
    private AnnotationToolbarModel? _toolbar;

    internal Action<OverlayResult>? CompleteRequested { get; set; }
    internal Func<byte[], Task<string?>>? SaveHandler { get; set; }

    internal RegionOverlayView(byte[] png, MonitorInfo monitor, bool annotateInline, IReadOnlyList<WindowTarget>? targets)
    {
        _frozenPng = png; _monitor = monitor; _annotateInline = annotateInline; _targets = targets ?? [];
        using var decoded = ImageCodec.DecodePng(png);
        _imageBitmap = ToAwaBitmap(decoded);
        PreviewAtLocal(_monitor.Bounds.Width / 2, _monitor.Bounds.Height / 2);
    }

    internal bool AnnotationMode => _annotationMode;
    internal PixelRect? CurrentSelection => _pixelSelection;
    internal AnnotationToolbarModel? ToolbarModel => _toolbar;
    private const int ToolbarGap = 8;
    private bool CompactToolbar => _screenW < AnnotationToolbarView.PanelSize(false, _toolbar!.IsLongShotVisible).Width + 2 * ToolbarGap;

    private string ToolbarPosition
    {
        get
        {
            const int gap = ToolbarGap;
            var size = AnnotationToolbarView.PanelSize(CompactToolbar, _toolbar!.IsLongShotVisible);
            var selection = _pixelSelection!.Value;
            var left = selection.X * _screenW / _monitor.Bounds.Width;
            var right = selection.Right * _screenW / _monitor.Bounds.Width;
            var top = selection.Y * _screenH / _monitor.Bounds.Height;
            var bottom = selection.Bottom * _screenH / _monitor.Bounds.Height;
            var maxX = Math.Max(gap, _screenW - size.Width - gap);
            var maxY = Math.Max(gap, _screenH - size.Height - gap);
            var x = Math.Clamp(right - size.Width, gap, maxX);
            var y = bottom + gap;
            if (y > maxY)
            {
                // Try above, then beside tall selections before covering any of the image.
                y = top - size.Height - gap;
                if (y < gap)
                {
                    y = Math.Clamp(bottom - size.Height, gap, maxY);
                    if (right + gap <= maxX) x = right + gap;
                    else if (left - size.Width - gap >= gap) x = left - size.Width - gap;
                    else y = top > _screenH - bottom ? gap : maxY;
                }
            }
            return FormattableString.Invariant($"left: {x}px; top: {y}px;");
        }
    }

    internal string HintText => _targets.Count == 0
        ? Strings.view_region_overlay_window_drag_select_region_release_mouse_finish.CurrentValue
        : _annotateInline ? Strings.view_region_overlay_window_select_window.CurrentValue : Strings.view_region_overlay_window_select_scrolling_window.CurrentValue;

    private void PreviewAtLocal(int x, int y)
    {
        if (_targets.Count == 0) { _hovered = null; _pixelSelection = null; return; }
        WindowTarget? hit = null;
        foreach (var target in _targets)
        {
            var f = target.Frame;
            if (x >= f.X && x < f.Right && y >= f.Y && y < f.Bottom) { hit = target; break; }
        }
        _hovered = hit;
        _pixelSelection = hit is null ? null : SelectionFor(hit);
        RefreshView();
    }

    private PixelRect SelectionFor(WindowTarget target) => _annotateInline ? target.Frame : target.Client;

    private void OnPointerDown(PointerEvent e)
    {
        if (_finished) return;
        if ((e.Button & PointerButtons.Right) != 0) { FinishCanceled(); return; }
        if ((e.Button & PointerButtons.Left) == 0) return;
        var (lx, ly) = ToLocalPixels(e.Position.X, e.Position.Y);
        if (_annotationMode && _pixelSelection is { } r && !r.Contains(lx, ly)) return;
        _canvas.Current?.SetPointerCapture(e.PointerId);
        e.PreventDefault();
        if (_annotationMode)
        {
            _editor?.OnPointerDown((float)e.Position.X, (float)e.Position.Y);
            return;
        }
        PreviewAtLocal(lx, ly);
        _dragStart = (lx, ly); _dragging = false;
    }

    private void OnPointerMove(PointerEvent e)
    {
        if (_finished) return;
        if (_annotationMode) { _editor?.OnPointerMove((float)e.Position.X, (float)e.Position.Y); return; }
        var (lx, ly) = ToLocalPixels(e.Position.X, e.Position.Y);
        if (_dragStart is not { } start) { PreviewAtLocal(lx, ly); return; }
        var rect = NormalizePixels(start.X, start.Y, lx, ly);
        if (_dragging || rect.Width >= 4 || rect.Height >= 4) { _dragging = true; _hovered = null; _pixelSelection = rect; RefreshView(); }
    }

    private void OnPointerUp(PointerEvent e)
    {
        _canvas.Current?.ReleasePointerCapture(e.PointerId);
        if (_finished || _annotationMode)
        {
            if (_annotationMode) _editor?.OnPointerUp((float)e.Position.X, (float)e.Position.Y);
            return;
        }
        if (_dragStart is not { } start) return;
        var (lx, ly) = ToLocalPixels(e.Position.X, e.Position.Y);
        var selection = NormalizePixels(start.X, start.Y, lx, ly);
        var target = _dragging ? null : _hovered;
        _dragStart = null; _dragging = false;

        PixelRect pixelRect;
        if (target is not null) { pixelRect = SelectionFor(target); _pixelSelection = pixelRect; }
        else if (selection.Width >= 6 && selection.Height >= 6) { pixelRect = ClampPixelRect(selection); _pixelSelection = pixelRect; }
        else { _pixelSelection = null; PreviewAtLocal(lx, ly); return; }

        if (_annotateInline) EnterAnnotationMode(pixelRect);
        else Finish(new OverlayResult(pixelRect, null, false, false));
    }

    private void OnPointerCancel(PointerEvent e)
    {
        _dragStart = null;
        _dragging = false;
        _editor?.CancelStroke();
    }

    private (int X, int Y) ToLocalPixels(double sx, double sy) =>
        ((int)Math.Floor(Math.Clamp(sx * _monitor.Bounds.Width / Math.Max(1, _screenW), 0, _monitor.Bounds.Width - 1)),
         (int)Math.Floor(Math.Clamp(sy * _monitor.Bounds.Height / Math.Max(1, _screenH), 0, _monitor.Bounds.Height - 1)));

    private static PixelRect NormalizePixels(int x0, int y0, int x1, int y1) =>
        new(Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0));

    private PixelRect ClampPixelRect(PixelRect r)
    {
        var x = Math.Clamp(r.X, 0, Math.Max(0, _monitor.Bounds.Width - 1));
        var y = Math.Clamp(r.Y, 0, Math.Max(0, _monitor.Bounds.Height - 1));
        return new PixelRect(x, y, Math.Clamp(r.Width, 1, _monitor.Bounds.Width - x), Math.Clamp(r.Height, 1, _monitor.Bounds.Height - y));
    }

    internal void EnterSelectionPixels(PixelRect pixelRect)
    {
        if (_finished || _annotationMode) return;
        var clamped = ClampPixelRect(pixelRect);
        _pixelSelection = clamped;
        if (_annotateInline) EnterAnnotationMode(clamped); else Finish(new OverlayResult(clamped, null, false, false));
    }

    private void EnterAnnotationMode(PixelRect pixelRect)
    {
        _annotationMode = true;
        _pixelSelection = pixelRect;
        _longShotPixels = _hovered?.Client ?? pixelRect;
        using var source = ImageCodec.DecodePng(_frozenPng);
        using var crop = ImageCodec.Crop(source, new System.Drawing.Rectangle(pixelRect.X, pixelRect.Y, pixelRect.Width, pixelRect.Height));
        var cropPng = ImageCodec.EncodePng(crop);
        _editor = new AnnotationEditorModel(cropPng, crop.Clone(new System.Drawing.Rectangle(0, 0, crop.Width, crop.Height), crop.PixelFormat));
        _editor.Changed += RepaintCanvas;
        _editor.TextRequested = _ => _promptTextHandler?.Invoke() ?? Task.FromResult<string?>(null);
        _toolbar = new AnnotationToolbarModel(_editor, showLongShot: true);
        _toolbar.SaveRequested += () => _ = SaveAnnotationAsync();
        _toolbar.LongShotRequested += StartLongShot;
        _toolbar.CancelRequested += FinishCanceled;
        _toolbar.ConfirmRequested += ConfirmAnnotation;
        RefreshView();
    }

    internal Func<Task<string?>>? _promptTextHandler;

    internal void SetPromptHandler(Func<Task<string?>> handler) => _promptTextHandler = handler;

    private async Task SaveAnnotationAsync()
    {
        if (_editor is null || SaveHandler is null) return;
        var saved = await SaveHandler(_editor.RenderPng());
        if (saved is not null) Finish(new OverlayResult(null, null, false, false));
    }

    internal void ConfirmAnnotation()
    {
        if (_finished || !_annotationMode || _editor is null) return;
        byte[] png;
        try { png = _editor.RenderPng(); } catch { return; }
        Finish(new OverlayResult(null, png, false, false));
    }

    internal void StartLongShot() => Finish(new OverlayResult(_longShotPixels, null, true, true));
    internal void FinishCanceled() => Finish(new OverlayResult(null, null, true, false));

    private void OnKeyDown(KeyEvent e)
    {
        if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); FinishCanceled(); }
        else if (_annotationMode && e.Key is "z" or "Z" && (e.Modifiers & KeyModifiers.Control) != 0)
        {
            e.PreventDefault();
            _editor?.Undo();
        }
        else if (e.Key == "Enter")
        {
            e.PreventDefault();
            if (_annotationMode) ConfirmAnnotation();
            else if (_pixelSelection is { } rect) { if (_annotateInline) EnterAnnotationMode(rect); else Finish(new OverlayResult(rect, null, false, false)); }
        }
    }

    private void Finish(OverlayResult result)
    {
        if (_finished || _disposed) return;
        _finished = true;
        CompleteRequested?.Invoke(result);
    }

    internal void HandleWindowClosed()
    {
        if (_finished) return;
        _finished = true;
        CompleteRequested?.Invoke(new OverlayResult(null, null, true, false));
    }

    private void OnDrawSelection(DrawingSurfacePaintContext context)
    {
        var b = context.ContentBox;
        _screenW = Math.Max(1, b.Width); _screenH = Math.Max(1, b.Height);
        var dc = context.DrawingContext;
        dc.DrawImage(_imageBitmap, new AwAUI.Rect(b.X, b.Y, b.Width, b.Height), ImageSampling.Linear, 1f);

        if (_pixelSelection is not { } selection)
        {
            dc.FillRect(new AwAUI.Rect(b.X, b.Y, b.Width, b.Height), AwAUI.Color.FromRgba(0, 0, 0, 110));
            return;
        }

        var sx = (float)(selection.X * b.Width / _monitor.Bounds.Width);
        var sy = (float)(selection.Y * b.Height / _monitor.Bounds.Height);
        var sw = (float)(selection.Width * b.Width / _monitor.Bounds.Width);
        var sh = (float)(selection.Height * b.Height / _monitor.Bounds.Height);
        var selRect = new AwAUI.Rect(b.X + sx, b.Y + sy, sw, sh);
        var dim = AwAUI.Color.FromRgba(0, 0, 0, 115);
        dc.FillRect(new AwAUI.Rect(b.X, b.Y, b.Width, Math.Max(0, selRect.Y - b.Y)), dim);
        dc.FillRect(new AwAUI.Rect(b.X, selRect.Bottom, b.Width, Math.Max(0, b.Bottom - selRect.Bottom)), dim);
        dc.FillRect(new AwAUI.Rect(b.X, selRect.Y, Math.Max(0, selRect.X - b.X), sh), dim);
        dc.FillRect(new AwAUI.Rect(selRect.Right, selRect.Y, Math.Max(0, b.Right - selRect.Right), sh), dim);

        if (_annotationMode && _editor is not null)
        {
            dc.Save();
            dc.ClipRect(selRect, false);
            _editor.Draw(context, selRect);
            dc.Restore();
        }
        dc.StrokeRect(selRect, AwAUI.Color.FromRgb(58, 160, 255), new Stroke(2));

        if (!_annotationMode)
        {
            var text = $"{selection.Width} × {selection.Height}";
            var style = new TextStyle { FontSize = 12, FontFamilies = ["Segoe UI", "Consolas"], Color = AwAUI.Color.FromRgb(255, 255, 255) };
            var layout = context.TextEngine.CreateLayout(text, new ParagraphStyle { TextStyle = style }, 200);
            var bx = selRect.X; var by = selRect.Y - 28 < 4 ? selRect.Bottom + 4 : selRect.Y - 28;
            dc.FillRoundRect(new AwAUI.RoundRect(new AwAUI.Rect(bx, by, layout.Width + 14, 24), 5), AwAUI.Color.FromRgba(24, 24, 28, 230));
            layout.Paint(dc, new AwAUI.Point(bx + 7, by + 4), null);
        }
    }

    private void RepaintCanvas()
    {
        if (!_disposed && _canvas.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }

    private void RefreshView() { if (!_disposed && IsMounted) Invalidate(); }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        if (_editor is not null)
        {
            _editor.Changed -= RepaintCanvas;
            _editor.Dispose();
        }
        _imageBitmap.Dispose();
    }

    private static Bitmap ToAwaBitmap(System.Drawing.Bitmap source)
    {
        var w = source.Width; var h = source.Height;
        var data = source.LockBits(new System.Drawing.Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var rgba = new byte[w * h * 4]; var row = new byte[w * 4];
            for (var y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (var x = 0; x < w; x++)
                {
                    var i = ((y * w) + x) * 4;
                    rgba[i] = row[x * 4 + 2]; rgba[i + 1] = row[x * 4 + 1]; rgba[i + 2] = row[x * 4]; rgba[i + 3] = 255;
                }
            }
            return Bitmap.FromRgbaUnpremultiplied(rgba, new AwAUI.PixelSize(w, h), PixelFormat.Rgba8888);
        }
        finally { source.UnlockBits(data); }
    }
}
