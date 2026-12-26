using Screenshot.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Screenshot.Capture;
using DrawingPoint = System.Drawing.PointF;

namespace Screenshot.Views;

/// <summary>
/// 蒙版窗口的一次结果：仅在选区阶段确认时带 Region；在蒙版内直接标注时确认带 AnnotatedPng。
/// One mask window result: Region when confirmed in selection phase, or AnnotatedPng when confirmed after in-mask annotation.
/// </summary>
internal sealed record OverlayResult(PixelRect? Region, byte[]? AnnotatedPng, bool Canceled, bool StartLongShot);

/// <summary>
/// 冻结桌面上的窗口点选与手动框选。区域截图在原位标注，长截图松开后切换到滚动蒙版。
/// Select a window or draw a region on the frozen desktop, then annotate in place or start scrolling.
/// </summary>
internal sealed partial class RegionOverlayWindow : Window
{
    private byte[]? _frozenPng;
    private readonly Bitmap _image;
    private readonly MonitorInfo _monitor;
    private readonly IReadOnlyList<WindowTarget> _targets;
    private WindowTarget? _hovered;
    private readonly bool _annotateInline;
    private readonly Action<OverlayResult> _complete;
    private readonly Canvas _canvas;
    private readonly Cursor _cursor;
    private readonly Rectangle _dimTop;
    private readonly Rectangle _dimBottom;
    private readonly Rectangle _dimLeft;
    private readonly Rectangle _dimRight;
    private readonly Border _selection;
    private readonly TextBlock _size;
    private readonly Border _sizeBadge;
    private readonly Border _hint;
    private AnnotationView? _annotationView;
    private AnnotationToolbar? _toolbar;
    private bool _annotationMode;
    private bool _dragging;
    private bool _finished;
    private bool _saving;
    private PixelRect _longShotPixels;
    private Rect _selectionRect;
    private Point? _start;

    public RegionOverlayWindow(
        byte[] png,
        MonitorInfo monitor,
        bool annotateInline,
        Action<OverlayResult> complete,
        IReadOnlyList<WindowTarget>? targets = null)
    {
        _frozenPng = png;
        _monitor = monitor;
        _targets = targets ?? [];
        _annotateInline = annotateInline;
        _complete = complete;
        using (var stream = new MemoryStream(png, writable: false))
        {
            _image = new Bitmap(stream);
        }

        InitializeComponent();
        _canvas = OverlayCanvas;
        _dimTop = DimTop;
        _dimBottom = DimBottom;
        _dimLeft = DimLeft;
        _dimRight = DimRight;
        _selection = SelectionBorder;
        _sizeBadge = SizeBadge;
        _size = SizeText;
        _hint = HintBadge;
        _toolbar = InlineToolbar;
        SnapshotImage.Source = _image;

        Title = annotateInline
            ? Strings.view_mask_annotation_window_screenshot_annotation.CurrentValue
            : Strings.view_region_overlay_window_select_screenshot_region.CurrentValue;
        Width = Math.Max(240, monitor.Bounds.Width / monitor.Scale);
        Height = Math.Max(240, monitor.Bounds.Height / monitor.Scale);
        Position = new PixelPoint(monitor.Bounds.X, monitor.Bounds.Y);
        _cursor = new Cursor(StandardCursorType.Cross);
        Cursor = _cursor;
        HintText.Text = _targets.Count == 0
            ? Strings.view_region_overlay_window_drag_select_region_release_mouse_finish.CurrentValue
            : annotateInline
                ? Strings.view_region_overlay_window_select_window.CurrentValue
                : Strings.view_region_overlay_window_select_scrolling_window.CurrentValue;
        _canvas.PointerPressed += OnPointerPressed;
        _canvas.PointerMoved += OnPointerMoved;
        _canvas.PointerExited += OnPointerExited;
        _canvas.PointerReleased += OnPointerReleased;
        _canvas.PointerCaptureLost += OnPointerCaptureLost;
        _canvas.SizeChanged += OnCanvasSizeChanged;
        KeyDown += OnKeyDown;
        Closed += OnClosed;
        Opened += OnOpened;
    }

    private void OnOpened(object? sender, EventArgs e) => RefreshPreview();

    private void OnCanvasSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // 仅在选区确定前重铺遮罩，避免标注阶段改动选区。
        // Only repaint masks before a selection is fixed, so annotation does not move the selection.
        if (!_annotationMode && _start is null)
        {
            RefreshPreview();
        }
        else if (_annotationMode && _toolbar is not null)
        {
            PositionToolbar(_selectionRect);
        }
    }

    private void RefreshPreview()
    {
        _hovered = null;
        UpdateSelection(default);
        if (_targets.Count == 0)
            return;

        var cursor = ScreenGeometry.CursorPosition();
        PreviewAt(cursor.X - _monitor.Bounds.X, cursor.Y - _monitor.Bounds.Y);
    }

    private void PreviewAt(Point position)
    {
        var area = _canvas.Bounds;
        if (_targets.Count == 0 || area.Width <= 0 || area.Height <= 0)
            return;

        PreviewAt((int)Math.Floor(position.X * _monitor.Bounds.Width / area.Width),
                  (int)Math.Floor(position.Y * _monitor.Bounds.Height / area.Height));
    }

    private void PreviewAt(int x, int y)
    {
        WindowTarget? hovered = null;
        for (var i = 0; i < _targets.Count; i++)
        {
            var target = _targets[i];
            var frame = target.Frame;
            if (x >= frame.X && x < frame.Right && y >= frame.Y && y < frame.Bottom)
            {
                hovered = target;
                break;
            }
        }

        if (_hovered == hovered)
            return;

        _hovered = hovered;
        UpdateSelection(hovered is null ? default : ToCanvasRect(SelectionFor(hovered)));
    }

    private PixelRect SelectionFor(WindowTarget target) => _annotateInline ? target.Frame : target.Client;

    private Rect ToCanvasRect(PixelRect pixels)
    {
        var area = _canvas.Bounds;
        var scaleX = area.Width / _monitor.Bounds.Width;
        var scaleY = area.Height / _monitor.Bounds.Height;
        return new Rect(pixels.X * scaleX, pixels.Y * scaleY, pixels.Width * scaleX, pixels.Height * scaleY);
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        if (_start is null && !_annotationMode && !_finished && _hovered is not null)
        {
            _hovered = null;
            UpdateSelection(default);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_annotationMode || _finished)
        {
            return;
        }

        var point = e.GetCurrentPoint(_canvas);
        if (point.Properties.IsRightButtonPressed)
        {
            FinishCanceled();
            return;
        }

        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        PreviewAt(point.Position);
        _dragging = false;
        _start = Clamp(point.Position);
        e.Pointer.Capture(_canvas);
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_annotationMode || _finished)
        {
            return;
        }

        var position = e.GetPosition(_canvas);
        if (_start is not { } start)
        {
            PreviewAt(position);
            return;
        }

        var rect = Normalize(start, Clamp(position));
        if (IsDrag(rect))
        {
            _dragging = true;
            _hovered = null;
            UpdateSelection(rect);
        }
    }

    // 越过阈值后即使拖回起点也不再视为单击。
    private bool IsDrag(Rect rect) => _dragging || rect.Width >= 4 || rect.Height >= 4;

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_annotationMode || _finished || _start is not { } start)
        {
            return;
        }

        var position = e.GetPosition(_canvas);
        var selection = Normalize(start, Clamp(position));
        var target = IsDrag(selection) ? null : _hovered;
        _start = null;
        _dragging = false;
        e.Pointer.Capture(null);

        PixelRect pixelRect;
        if (target is not null)
        {
            pixelRect = SelectionFor(target);
            selection = ToCanvasRect(pixelRect);
        }
        else if (selection.Width >= 6 && selection.Height >= 6 && ToPixelRect(selection) is { } manual)
        {
            pixelRect = manual;
        }
        else
        {
            _hovered = null;
            UpdateSelection(default);
            PreviewAt(position);
            return;
        }

        if (_annotateInline)
        {
            _longShotPixels = target?.Client ?? pixelRect;
            EnterAnnotationMode(selection, pixelRect);
        }
        else
        {
            Finish(new OverlayResult(pixelRect, null, false, false));
        }
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_start is not null)
        {
            _start = null;
            _dragging = false;
            RefreshPreview();
        }
    }

    private void EnterAnnotationMode(Rect selection, PixelRect pixelRect)
    {
        _annotationMode = true;
        _selectionRect = selection;
        UpdateSelection(selection);
        _sizeBadge.IsVisible = false;
        _hint.IsVisible = false;
        Cursor = null;

        byte[] cropPng;
        System.Drawing.Bitmap cropped;
        var frozenPng = _frozenPng ?? [];
        using (var source = ImageCodec.DecodePng(frozenPng))
        {
            cropped = ImageCodec.Crop(
                source,
                new System.Drawing.Rectangle(pixelRect.X, pixelRect.Y, pixelRect.Width, pixelRect.Height));
            cropPng = ImageCodec.EncodePng(cropped);
        }

        // 裁剪完成后不再需要完整的冻结桌面 PNG。
        // The full frozen desktop PNG is no longer needed after cropping.
        _frozenPng = null;

        var view = new AnnotationView(cropPng, cropped)
        {
            TextRequested = PromptForTextAsync,
        };
        _annotationView = view;
        Canvas.SetLeft(view, selection.X);
        Canvas.SetTop(view, selection.Y);
        view.Width = selection.Width;
        view.Height = selection.Height;
        _canvas.Children.Insert(4, view);

        var toolbar = _toolbar!;
        InlineToolbar.IsVisible = true;
        toolbar.SettingsChanged += ApplyToolbarSettings;
        toolbar.UndoRequested += () => _annotationView?.Undo();
        toolbar.ClearRequested += () => _annotationView?.Clear();
        toolbar.SaveRequested += SaveAnnotation;
        toolbar.LongShotRequested += StartLongShot;
        toolbar.CancelRequested += CancelAnnotation;
        toolbar.ConfirmRequested += ConfirmAnnotation;
        ApplyToolbarSettings();
        PositionToolbar(selection);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_finished && _annotationMode)
            {
                PositionToolbar(selection);
            }
        });
    }

    private void PositionToolbar(Rect selection)
    {
        if (_toolbar is null)
        {
            return;
        }

        var area = _canvas.Bounds;
        var width = area.Width > 0 ? area.Width : Width;
        var height = area.Height > 0 ? area.Height : Height;
        _toolbar.Measure(new Size(width, double.PositiveInfinity));
        var desired = _toolbar.DesiredSize;
        const double edge = 8;
        const double gap = 8;

        var x = selection.X + ((selection.Width - desired.Width) / 2);
        x = Math.Clamp(x, edge, Math.Max(edge, width - desired.Width - edge));

        double y;
        if (selection.Bottom + gap + desired.Height <= height - edge)
        {
            // 与选区下边缘保留 8 间隔。
            y = selection.Bottom + gap;
        }
        else if (selection.Top - gap - desired.Height >= edge)
        {
            y = selection.Top - gap - desired.Height;
        }
        else
        {
            y = Math.Clamp(height - desired.Height - edge, edge, Math.Max(edge, height - desired.Height - edge));
        }

        Canvas.SetLeft(_toolbar, x);
        Canvas.SetTop(_toolbar, y);
    }

    private void ApplyToolbarSettings()
    {
        if (_annotationView is null || _toolbar is null)
        {
            return;
        }

        _annotationView.SetTool(_toolbar.CurrentTool, _toolbar.CurrentColor, _toolbar.CurrentThickness);
    }

    private async Task<string?> PromptForTextAsync(DrawingPoint position)
    {
        _ = position;
        var dialog = new TextInputWindow();
        return await dialog.ShowDialog<string?>(this);
    }

    private void ConfirmAnnotation()
    {
        if (_finished || _annotationView is null)
        {
            return;
        }

        byte[] png;
        try
        {
            png = _annotationView.RenderPng();
        }
        catch
        {
            return;
        }

        Finish(new OverlayResult(null, png, false, false));
    }

    private async void SaveAnnotation()
    {
        if (_finished || _saving || _annotationView is null)
        {
            return;
        }

        _saving = true;
        try
        {
            var png = _annotationView.RenderPng();
            var path = await ImageSavePicker.PickAndSaveAsync(this, png);
            if (path is null || _finished)
            {
                return;
            }

            // Already saved to the chosen path. Skip the default clipboard and file commit.
            Finish(new OverlayResult(null, null, false, false));
        }
        catch (Exception exception)
        {
            if (!_finished)
            {
                _toolbar?.ShowMessage(string.Format(Strings.view_mask_annotation_window_save_failed.CurrentValue, exception.Message));
            }
        }
        finally
        {
            _saving = false;
        }
    }

    private void CancelAnnotation() => Finish(new OverlayResult(null, null, true, false));

    private void StartLongShot() => Finish(new OverlayResult(_longShotPixels, null, true, true));

    private void FinishCanceled() => Finish(new OverlayResult(null, null, true, false));

    private void Finish(OverlayResult result)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        _complete(result);
        Close();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_annotationMode)
            {
                CancelAnnotation();
            }
            else
            {
                FinishCanceled();
            }
        }
        else if (_annotationMode && e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmAnnotation();
        }
        else if (_annotationMode && e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _annotationView?.Undo();
        }
    }

    private void UpdateSelection(Rect selection)
    {
        var area = _canvas.Bounds;
        var width = area.Width;
        var height = area.Height;
        if (width <= 0 || height <= 0)
        {
            width = Width;
            height = Height;
        }

        if (selection.Width <= 0 || selection.Height <= 0)
        {
            Place(_dimTop, 0, 0, width, height);
            Place(_dimBottom, 0, height, 0, 0);
            Place(_dimLeft, 0, 0, 0, 0);
            Place(_dimRight, 0, 0, 0, 0);
            Place(_selection, 0, 0, 0, 0);
            Place(_sizeBadge, 0, 0, double.NaN, double.NaN);
            _sizeBadge.IsVisible = false;
            return;
        }

        var left = selection.X;
        var top = selection.Y;
        var right = selection.Right;
        var bottom = selection.Bottom;

        Place(_dimTop, 0, 0, width, top);
        Place(_dimBottom, 0, bottom, width, height - bottom);

        // 左右两块遮罩只覆盖选区高度，避免与上下遮罩重叠。
        // The left and right masks only cover the selection height so they do not overlap the top and bottom masks.
        Place(_dimLeft, 0, top, left, bottom - top);
        Place(_dimRight, right, top, width - right, bottom - top);

        Place(_selection, left, top, selection.Width, selection.Height);
        _sizeBadge.IsVisible = !_annotationMode;

        var imageSize = _monitor.Bounds.Size;
        var scaleX = imageSize.Width / Math.Max(1, width);
        var scaleY = imageSize.Height / Math.Max(1, height);
        _size.Text = $"{Math.Max(1, (int)Math.Round(selection.Width * scaleX))} × {Math.Max(1, (int)Math.Round(selection.Height * scaleY))}";

        var badgeLeft = Math.Clamp(right + 8, 8, Math.Max(8, width - 92));
        var badgeTop = Math.Clamp(bottom + 8, 8, Math.Max(8, height - 36));
        Place(_sizeBadge, badgeLeft, badgeTop, double.NaN, double.NaN);
    }

    private PixelRect? ToPixelRect(Rect selection)
    {
        var area = _canvas.Bounds;
        if (area.Width <= 0 || area.Height <= 0)
        {
            return null;
        }

        var imageSize = _monitor.Bounds.Size;
        var scaleX = imageSize.Width / area.Width;
        var scaleY = imageSize.Height / area.Height;

        var x = (int)Math.Round(selection.X * scaleX);
        var y = (int)Math.Round(selection.Y * scaleY);
        var width = (int)Math.Round(selection.Width * scaleX);
        var height = (int)Math.Round(selection.Height * scaleY);

        x = Math.Clamp(x, 0, Math.Max(0, imageSize.Width - 1));
        y = Math.Clamp(y, 0, Math.Max(0, imageSize.Height - 1));
        width = Math.Clamp(width, 1, imageSize.Width - x);
        height = Math.Clamp(height, 1, imageSize.Height - y);

        return width < 1 || height < 1 ? null : new PixelRect(x, y, width, height);
    }

    private Point Clamp(Point point)
    {
        var area = _canvas.Bounds;
        var width = area.Width > 0 ? area.Width : Width;
        var height = area.Height > 0 ? area.Height : Height;
        return new Point(
            Math.Clamp(point.X, 0, Math.Max(0, width)),
            Math.Clamp(point.Y, 0, Math.Max(0, height)));
    }

    private static Rect Normalize(Point from, Point to) =>
        new(new Point(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y)), new Point(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y)));

    private static void Place(Control control, double left, double top, double width, double height)
    {
        Canvas.SetLeft(control, left);
        Canvas.SetTop(control, top);
        if (!double.IsNaN(width))
        {
            control.Width = Math.Max(0, width);
        }

        if (!double.IsNaN(height))
        {
            control.Height = Math.Max(0, height);
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _canvas.PointerPressed -= OnPointerPressed;
        _canvas.PointerMoved -= OnPointerMoved;
        _canvas.PointerExited -= OnPointerExited;
        _canvas.PointerReleased -= OnPointerReleased;
        _canvas.PointerCaptureLost -= OnPointerCaptureLost;
        _canvas.SizeChanged -= OnCanvasSizeChanged;
        KeyDown -= OnKeyDown;
        Closed -= OnClosed;
        Opened -= OnOpened;

        if (_toolbar is not null)
        {
            _toolbar.SettingsChanged -= ApplyToolbarSettings;
        }

        SnapshotImage.Source = null;
        Cursor = null;
        _frozenPng = null;
        _cursor.Dispose();
        _annotationView?.Dispose();
        _annotationView = null;

        if (!_finished)
        {
            _finished = true;
            _complete(new OverlayResult(null, null, true, false));
        }

        _image.Dispose();
    }
}
