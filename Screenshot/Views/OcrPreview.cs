using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Screenshot.Ocr;

namespace Screenshot.Views;

/// <summary>用同一组像素坐标绘制原图、命中识别行和定位缩放中心。</summary>
internal sealed partial class OcrPreview : UserControl, IDisposable
{
    private readonly Cursor _hand = new(StandardCursorType.Hand);
    private readonly Image _picture;
    private readonly Border _frame;
    private readonly Border _highlight;
    private readonly Border _highlightOverlay;
    public Canvas Root { get; }
    private Rect ViewportBounds => Root.Bounds;
    private Bitmap? _image;
    private IReadOnlyList<OcrLine> _lines = [];
    private double _scale = 1;
    private bool _fit = true;
    private Vector _offset;
    private Point? _pressed;
    private Vector _startOffset;
    private bool _dragged;
    private int _hover = -1;

    public OcrPreview(OcrPalette palette)
    {
        InitializeComponent();
        Root = PreviewCanvas;
        _picture = PreviewPicture;
        _frame = PreviewFrame;
        _highlight = PreviewHighlight;
        _highlightOverlay = HighlightOverlay;
        _frame.BorderBrush = palette.CardBorder;
        _highlight.BorderBrush = palette.Accent;
        _highlightOverlay.Background = palette.Accent;
        var tile = new DrawingGroup();
        tile.Children.Add(new GeometryDrawing
        {
            Brush = palette.Well,
            Geometry = new RectangleGeometry(new Rect(0, 0, 16, 16)),
        });
        tile.Children.Add(new GeometryDrawing
        {
            Brush = palette.SubtleFill,
            Geometry = new EllipseGeometry(new Rect(7, 7, 2, 2)),
        });
        Root.Background = new DrawingBrush
        {
            Drawing = tile,
            TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(0, 0, 16, 16, RelativeUnit.Absolute),
        };
        Root.SizeChanged += OnSizeChanged;
        Root.PointerWheelChanged += OnPointerWheelChanged;
        Root.PointerPressed += OnPointerPressed;
        Root.PointerMoved += OnPointerMoved;
        Root.PointerReleased += OnPointerReleased;
        Root.PointerExited += OnPointerExited;
        Root.PointerCaptureLost += OnPointerCaptureLost;
    }

    public event Action<double>? ScaleChanged;
    public event Action<int>? LineClicked;

    public void SetImage(Bitmap? image)
    {
        _image = image;
        _picture.Source = image;
        _frame.IsVisible = image is not null;
        SetLines([]);
        Fit();
    }

    public void SetLines(IReadOnlyList<OcrLine> lines)
    {
        _lines = lines;
        SetHover(-1);
    }

    public void Fit()
    {
        _fit = true;
        _offset = default;
        UpdateViewport();
    }

    private Point Center => new(ViewportBounds.Width / 2, ViewportBounds.Height / 2);
    public void Zoom(double factor) => ZoomAt(_scale * factor, Center);
    public void ActualSize() => ZoomAt(1, Center);

    private double FitScale => _image is null ? 1 : Math.Min(1,
        Math.Min(Math.Max(1, ViewportBounds.Width - 36) / _image.PixelSize.Width,
                 Math.Max(1, ViewportBounds.Height - 32) / _image.PixelSize.Height));

    public bool CanZoomOut => _scale > Math.Min(0.1, FitScale);
    public bool CanZoomIn => _scale < 8;

    private Rect ImageRect
    {
        get
        {
            if (_image is null) return default;
            var width = _image.PixelSize.Width * _scale;
            var height = _image.PixelSize.Height * _scale;
            return new Rect((ViewportBounds.Width - width) / 2 + _offset.X,
                (ViewportBounds.Height - height) / 2 + _offset.Y, width, height);
        }
    }

    private void ZoomAt(double scale, Point point)
    {
        if (_image is null) return;
        var next = Math.Clamp(scale, Math.Min(0.1, FitScale), 8);
        Vector delta = point - Center;
        _offset = delta - (delta - _offset) * (next / _scale);
        _scale = next;
        _fit = false;
        SetHover(-1);
        UpdateViewport();
    }

    private void UpdateViewport()
    {
        if (_fit) _scale = FitScale;
        ClampOffset();
        ScaleChanged?.Invoke(_scale);
        ArrangePreview();
    }

    private void ClampOffset()
    {
        var rect = ImageRect;
        var x = Math.Max(0, (rect.Width - ViewportBounds.Width) / 2);
        var y = Math.Max(0, (rect.Height - ViewportBounds.Height) / 2);
        _offset = new Vector(Math.Clamp(_offset.X, -x, x), Math.Clamp(_offset.Y, -y, y));
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateViewport();

    private void ArrangePreview()
    {
        if (_image is null) return;
        var rect = ImageRect;
        Place(_frame, rect.Inflate(1));
        _highlight.IsVisible = _hover >= 0;
        if (_hover >= 0) Place(_highlight, LineRect(_lines[_hover], rect).Inflate(2));
    }

    private static void Place(Control control, Rect rect)
    {
        Canvas.SetLeft(control, rect.X);
        Canvas.SetTop(control, rect.Y);
        control.Width = rect.Width;
        control.Height = rect.Height;
    }

    private Rect LineRect(OcrLine line, Rect rect) => new(rect.X + line.Left * _scale,
        rect.Y + line.Top * _scale, line.Width * _scale, line.Height * _scale);

    private int HitLine(Point point)
    {
        var rect = ImageRect;
        for (var i = 0; i < _lines.Count; i++)
            if (LineRect(_lines[i], rect).Contains(point)) return i;
        return -1;
    }

    private void SetHover(int index)
    {
        if (_hover == index) return;
        _hover = index;
        Root.Cursor = index < 0 ? null : _hand;
        ArrangePreview();
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_image is null || e.Delta.Y == 0) return;
        ZoomAt(_scale * Math.Pow(1.2, e.Delta.Y), e.GetPosition(Root));
        e.Handled = true;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_image is null || !e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed) return;
        _pressed = e.GetPosition(Root);
        _startOffset = _offset;
        _dragged = false;
        e.Pointer.Capture(Root);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(Root);
        if (_pressed is not { } origin)
        {
            SetHover(HitLine(point));
            return;
        }

        Vector delta = point - origin;
        if (!_dragged && delta.Length < 3) return;
        _dragged = true;
        SetHover(-1);
        _offset = _startOffset + delta;
        ClampOffset();
        ArrangePreview();
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressed is null) return;
        _pressed = null;
        e.Pointer.Capture(null);
        var index = HitLine(e.GetPosition(Root));
        if (!_dragged && index >= 0) LineClicked?.Invoke(index);
        e.Handled = true;
    }

    private void OnPointerExited(object? sender, PointerEventArgs e) => SetHover(-1);

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _pressed = null;
    }

    public void Dispose()
    {
        _image = null;
        _lines = [];
        Root.SizeChanged -= OnSizeChanged;
        Root.PointerWheelChanged -= OnPointerWheelChanged;
        Root.PointerPressed -= OnPointerPressed;
        Root.PointerMoved -= OnPointerMoved;
        Root.PointerReleased -= OnPointerReleased;
        Root.PointerExited -= OnPointerExited;
        Root.PointerCaptureLost -= OnPointerCaptureLost;
        Root.Cursor = null;
        _picture.Source = null;
        _hand.Dispose();
    }
}
