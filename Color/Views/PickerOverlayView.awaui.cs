using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.UI;
using Color.Capture;
using Color.Localization;
using Color.Services;

namespace Color.Views;

public partial class PickerOverlayView : Component
{
    private readonly DesktopFrame _frame;
    private readonly PickerOverlayInteraction _interaction;
    private readonly Ref<Element> _rootRef = new();
    private Bitmap? _bitmap;
    private bool _magnifierVisible;
    private DesktopFrame? _sampleFrame;
    private int _sampleX, _sampleY;
    private bool _failureVisible;
    private bool _disposed;

    internal PickerOverlayView(DesktopFrame frame, PickerOverlayInteraction interaction)
    {
        PluginStyles.EnsureRegistered();
        _frame = frame;
        _interaction = interaction;
    }

    protected override void OnMount()
    {
        base.OnMount();
        EnsureBitmap();
        FocusRoot();
        if (IsMounted) Invalidate();
    }

    protected override void OnUnmount()
    {
        ReleaseBitmap();
        base.OnUnmount();
    }

    internal void FocusRoot()
    {
        try { _rootRef.Current?.Focus(); } catch { }
    }

    internal void UpdateMagnifier(bool visible, DesktopFrame frame, int sampleX, int sampleY)
    {
        _magnifierVisible = visible;
        _sampleFrame = visible ? frame : null;
        _sampleX = sampleX;
        _sampleY = sampleY;
        if (!_disposed && IsMounted) Invalidate();
    }

    internal void SetFailureVisible(bool visible)
    {
        _failureVisible = visible;
        if (!_disposed && IsMounted) Invalidate();
    }

    internal void DisposeView() => ReleaseBitmap();

    private void ReleaseBitmap()
    {
        _disposed = true;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private void EnsureBitmap()
    {
        if (_bitmap is { IsDisposed: false }) return;
        var tight = _frame.CopyTightBgra();
        var rowBytes = _frame.Width * 4;
        var bmp = new Bitmap(new AwAUI.PixelSize(_frame.Width, _frame.Height), PixelFormat.Bgra8888);
        try
        {
            for (var y = 0; y < _frame.Height; y++)
            {
                tight.AsSpan(y * rowBytes, rowBytes).CopyTo(bmp.GetRow(y));
            }
            bmp.Invalidate();
            _bitmap = bmp;
        }
        catch
        {
            bmp.Dispose();
            throw;
        }
    }

    private void OnPointerMove(PointerEvent e)
    {
        _interaction.HandlePointerMoved(_frame, e.Position.X, e.Position.Y);
    }

    private void OnPointerDown(PointerEvent e)
    {
        var right = (e.Button & PointerButtons.Right) != 0;
        var left = (e.Button & PointerButtons.Left) != 0;
        if (!right && !left) return;
        _interaction.HandlePointerPressed(_frame, e.Position.X, e.Position.Y, right, left);
        e.PreventDefault();
        e.StopPropagation();
    }

    private void OnKeyDown(KeyEvent e)
    {
        switch (e.Key)
        {
            case "Escape": case "Enter": case "ArrowLeft": case "ArrowRight": case "ArrowUp": case "ArrowDown":
                _interaction.HandleKey(e.Key);
                e.PreventDefault();
                e.StopPropagation();
                break;
        }
    }

    private void OnPaintOverlay(DrawingSurfacePaintContext context)
    {
        EnsureBitmap();
        var dc = context.DrawingContext;
        var box = context.ContentBox;
        if (_bitmap is not null)
        {
            dc.DrawImage(_bitmap, new AwAUI.Rect(box.X, box.Y, box.Width, box.Height), ImageSampling.Nearest, 1f);
        }

        var frame = _sampleFrame;
        if (!_magnifierVisible || frame is null) return;

        var scale = frame.Scale;
        var cursorX = (_sampleX - frame.Left) / scale;
        var cursorY = (_sampleY - frame.Top) / scale;
        var placement = PickerGeometry.ComputeMagnifierPlacement(
            cursorX, cursorY, PickerGeometry.MagnifierWidth, PickerGeometry.MagnifierHeight,
            Math.Max(1, frame.Width / scale), Math.Max(1, frame.Height / scale));

        DrawMagnifier(dc, context.TextEngine, box.X + (float)placement.Left, box.Y + (float)placement.Top);
    }

    private void DrawMagnifier(DrawingContext dc, TextEngine textEngine, float left, float top)
    {
        var w = (float)PickerGeometry.MagnifierWidth;
        var h = (float)PickerGeometry.MagnifierHeight;
        var outer = new AwAUI.RoundRect(new AwAUI.Rect(left + 0.5f, top + 0.5f, w - 1, h - 1), 8);
        var bg = new Paint(AwAUI.Color.FromRgba(24, 24, 24, 244));
        var border = AwAUI.Color.FromRgba(255, 255, 255, 220);
        dc.FillRoundRect(outer, bg);
        dc.StrokeRoundRect(outer, new Paint(border), new Stroke(1));

        var gridX = left + (float)(PickerGeometry.BorderThickness + PickerGeometry.Padding);
        var gridY = top + (float)(PickerGeometry.BorderThickness + PickerGeometry.Padding);
        var cell = (float)PickerGeometry.CellSize;
        var frame = _sampleFrame!;
        var gridPaint = new Paint(AwAUI.Color.FromRgba(255, 255, 255, 70));
        var gridStroke = new Stroke(0.5f);
        for (var dy = -PickerGeometry.GridRadius; dy <= PickerGeometry.GridRadius; dy++)
        {
            for (var dx = -PickerGeometry.GridRadius; dx <= PickerGeometry.GridRadius; dx++)
            {
                if (PickerGeometry.SampleCell(frame, _sampleX, _sampleY, dx, dy) is not { } sample) continue;
                var rect = new AwAUI.Rect(gridX + ((dx + PickerGeometry.GridRadius) * cell), gridY + ((dy + PickerGeometry.GridRadius) * cell), cell, cell);
                dc.FillRect(rect, AwAUI.Color.FromRgb(sample.R, sample.G, sample.B));
                dc.StrokeRect(rect, gridPaint, gridStroke);
            }
        }

        var center = new AwAUI.Rect(
            gridX + (PickerGeometry.GridRadius * cell) + 1,
            gridY + (PickerGeometry.GridRadius * cell) + 1,
            cell - 2, cell - 2);
        dc.StrokeRect(center, AwAUI.Color.FromRgb(0, 0, 0), new Stroke(3));
        dc.StrokeRect(center, AwAUI.Color.FromRgb(255, 255, 255), new Stroke(1.5f));

        if (!frame.TrySample(_sampleX, _sampleY, out var centerColor)) return;
        var infoTop = gridY + (PickerGeometry.GridSize * cell) + 6;
        var swatch = new AwAUI.RoundRect(new AwAUI.Rect(gridX, infoTop, 28, 28), 4);
        dc.FillRoundRect(swatch, new Paint(AwAUI.Color.FromRgb(centerColor.R, centerColor.G, centerColor.B)));
        dc.StrokeRoundRect(swatch, new Paint(border), new Stroke(1));

        var hexText = centerColor.Hex;
        var style = new TextStyle
        {
            FontSize = 15,
            FontFamilies = ["Cascadia Mono", "Consolas"],
            Color = AwAUI.Color.FromRgb(255, 255, 255),
        };
        var layout = textEngine.CreateLayout(hexText, new ParagraphStyle { TextStyle = style }, 130);
        var textX = gridX + 28 + 10;
        var textY = infoTop + ((28 - layout.Height) / 2);
        layout.Paint(dc, new AwAUI.Point(textX, textY), null);
    }
}
