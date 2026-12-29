using Screenshot.Capture;
using Screenshot.Localization;
using DrawingColor = System.Drawing.Color;

namespace Screenshot.Views;

internal sealed record ToolButtonItem(AnnotationTool Tool, string IconName, string Label, string ButtonClass);
internal sealed record ColorSwatchItem(DrawingColor Color, bool Selected);

internal sealed class AnnotationToolbarModel
{
    public static readonly DrawingColor[] Palette =
    [
        DrawingColor.FromArgb(255, 255, 59, 48), DrawingColor.FromArgb(255, 255, 204, 0),
        DrawingColor.FromArgb(255, 10, 132, 255), DrawingColor.FromArgb(255, 52, 199, 89),
        DrawingColor.FromArgb(255, 255, 255, 255), DrawingColor.FromArgb(255, 0, 0, 0),
    ];

    private AnnotationTool _tool = AnnotationTool.Rectangle;
    private DrawingColor _color = Palette[0];
    private double _thickness = 4;
    private bool _showLongShot;

    public AnnotationToolbarModel(bool showLongShot = true) => _showLongShot = showLongShot;

    public AnnotationTool CurrentTool => _tool;
    public DrawingColor CurrentColor => _color;
    public double CurrentThickness => _thickness;
    public bool ShowLongShot { get; private set; } = true;
    public string Message { get; private set; } = string.Empty;
    public Action? RefreshRequested { get; set; }

    public event Action? SettingsChanged, UndoRequested, ClearRequested, SaveRequested, LongShotRequested, CancelRequested, ConfirmRequested;

    public IReadOnlyList<ToolButtonItem> ToolItems =>
    [
        new(AnnotationTool.Rectangle, "Square", Strings.view_annotation_toolbar_rectangle.CurrentValue, ToolClass(AnnotationTool.Rectangle)),
        new(AnnotationTool.Ellipse, "Circle", Strings.view_annotation_toolbar_ellipse.CurrentValue, ToolClass(AnnotationTool.Ellipse)),
        new(AnnotationTool.Arrow, "Arrow", Strings.view_annotation_toolbar_arrow.CurrentValue, ToolClass(AnnotationTool.Arrow)),
        new(AnnotationTool.Pen, "Pen", Strings.view_annotation_toolbar_pen.CurrentValue, ToolClass(AnnotationTool.Pen)),
        new(AnnotationTool.Text, "Text", Strings.view_annotation_toolbar_text.CurrentValue, ToolClass(AnnotationTool.Text)),
        new(AnnotationTool.Mosaic, "Mosaic", Strings.view_annotation_toolbar_mosaic.CurrentValue, ToolClass(AnnotationTool.Mosaic)),
    ];

    public IReadOnlyList<ColorSwatchItem> ColorItems => Palette.Select(c => new ColorSwatchItem(c, c == _color)).ToArray();

    public void SetLongShotVisible(bool visible) { _showLongShot = visible; RefreshRequested?.Invoke(); }

    private string ToolClass(AnnotationTool tool) => tool == _tool ? "at-tool-btn is-selected" : "at-tool-btn";

    public void SelectTool(AnnotationTool tool) { _tool = tool; SettingsChanged?.Invoke(); RefreshRequested?.Invoke(); }
    public void SelectColor(DrawingColor color) { _color = color; SettingsChanged?.Invoke(); RefreshRequested?.Invoke(); }
    public void SetThickness(double value) { _thickness = Math.Clamp(Math.Round(value), 1, 10); SettingsChanged?.Invoke(); RefreshRequested?.Invoke(); }
    public void RequestUndo() => UndoRequested?.Invoke();
    public void RequestClear() => ClearRequested?.Invoke();
    public void RequestSave() => SaveRequested?.Invoke();
    public void RequestLongShot() => LongShotRequested?.Invoke();
    public void RequestCancel() => CancelRequested?.Invoke();
    public void RequestConfirm() => ConfirmRequested?.Invoke();

    public void ShowMessage(string message)
    {
        Message = message;
        RefreshRequested?.Invoke();
        _ = Task.Run(async () => { await Task.Delay(3000).ConfigureAwait(false); Message = string.Empty; RefreshRequested?.Invoke(); });
    }

    // Exposed for markup's ShowLongShot binding without depending on the private field.
    public bool IsLongShotVisible => _showLongShot;
}
