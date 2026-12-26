using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Screenshot.Capture;
using DrawingColor = System.Drawing.Color;

namespace Screenshot.Views;

/// <summary>
/// 标注工具栏：工具、颜色和粗细控件全部由 XAML 定义，代码后置只维护选中状态与事件。
/// Annotation toolbar whose tools, colors and thickness controls are all defined in XAML.
/// </summary>
internal sealed partial class AnnotationToolbar : UserControl
{
    private static readonly DrawingColor[] Palette =
    [
        DrawingColor.FromArgb(255, 255, 59, 48),
        DrawingColor.FromArgb(255, 255, 204, 0),
        DrawingColor.FromArgb(255, 10, 132, 255),
        DrawingColor.FromArgb(255, 52, 199, 89),
        DrawingColor.FromArgb(255, 255, 255, 255),
        DrawingColor.FromArgb(255, 0, 0, 0),
    ];

    private readonly Dictionary<AnnotationTool, Button> _toolButtons;
    private readonly List<(DrawingColor Color, Button Button)> _colorButtons;
    private AnnotationTool _currentTool = AnnotationTool.Rectangle;
    private DrawingColor _currentColor = Palette[0];
    private double _currentThickness = 4;
    private int _messageVersion;

    public AnnotationToolbar() : this(showLongShot: true)
    {
    }

    public AnnotationToolbar(bool showLongShot)
    {
        InitializeComponent();
        _toolButtons = new Dictionary<AnnotationTool, Button>
        {
            [AnnotationTool.Rectangle] = RectangleButton,
            [AnnotationTool.Ellipse] = EllipseButton,
            [AnnotationTool.Arrow] = ArrowButton,
            [AnnotationTool.Pen] = PenButton,
            [AnnotationTool.Text] = TextButton,
            [AnnotationTool.Mosaic] = MosaicButton,
        };
        _colorButtons =
        [
            (Palette[0], RedButton),
            (Palette[1], YellowButton),
            (Palette[2], BlueButton),
            (Palette[3], GreenButton),
            (Palette[4], WhiteButton),
            (Palette[5], BlackButton),
        ];
        SetLongShotVisible(showLongShot);
        _currentThickness = ThicknessSlider.Value;
    }

    public void SetLongShotVisible(bool visible)
    {
        LongShotButton.IsVisible = visible;
        LongShotSeparator.IsVisible = visible;
    }

    public AnnotationTool CurrentTool => _currentTool;

    public DrawingColor CurrentColor => _currentColor;

    public double CurrentThickness => _currentThickness;

    public event Action? SettingsChanged;

    public event Action? UndoRequested;

    public event Action? ClearRequested;

    public event Action? SaveRequested;

    public event Action? LongShotRequested;

    public event Action? CancelRequested;

    public event Action? ConfirmRequested;

    public void ShowMessage(string message)
    {
        var version = ++_messageVersion;
        MessageText.Text = message;
        DispatcherTimer.RunOnce(
            () =>
            {
                if (version == _messageVersion)
                {
                    MessageText.Text = string.Empty;
                }
            },
            TimeSpan.FromSeconds(3));
    }

    private void OnToolClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<AnnotationTool>(tag, out var tool))
        {
            SelectTool(tool);
        }
    }

    private void OnColorClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        foreach (var (color, candidate) in _colorButtons)
        {
            if (ReferenceEquals(candidate, button))
            {
                SelectColor(color);
                return;
            }
        }
    }

    private void OnUndoClick(object? sender, RoutedEventArgs e) => UndoRequested?.Invoke();

    private void OnClearClick(object? sender, RoutedEventArgs e) => ClearRequested?.Invoke();

    private void OnLongShotClick(object? sender, RoutedEventArgs e) => LongShotRequested?.Invoke();

    private void OnSaveClick(object? sender, RoutedEventArgs e) => SaveRequested?.Invoke();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => CancelRequested?.Invoke();

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => ConfirmRequested?.Invoke();

    private void OnThicknessChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        _currentThickness = Math.Clamp(Math.Round(e.NewValue), 1, 10);
        SettingsChanged?.Invoke();
    }

    private void SelectTool(AnnotationTool tool)
    {
        _currentTool = tool;
        foreach (var (candidate, button) in _toolButtons)
        {
            button.Classes.Set("selected", candidate == _currentTool);
        }

        SettingsChanged?.Invoke();
    }

    private void SelectColor(DrawingColor color)
    {
        _currentColor = color;
        foreach (var (candidate, button) in _colorButtons)
        {
            button.Classes.Set("selected", candidate == _currentColor);
        }

        SettingsChanged?.Invoke();
    }
}
