using Screenshot.Capture;
using Screenshot.Localization;
using DrawingColor = System.Drawing.Color;

namespace Screenshot.Views;

internal sealed record ToolButtonItem(string IconName, string Label, Action Click,
    string Class = "at-tool-btn", bool SeparatorBefore = false, bool Disabled = false,
    string? Shortcut = null, bool? Selected = null)
{
    public string Tip => Shortcut is null ? Label : $"{Label} ({Shortcut})";
    public string ButtonClass => Selected == true ? Class + " is-selected" : Class;
}

internal readonly record struct AnnotationSize(string Label, int Minimum, int Maximum, int Value);

internal sealed record ColorSwatchItem(DrawingColor Color, string Label, bool Selected)
{
    public string Style => $"background-color: #{Color.R:X2}{Color.G:X2}{Color.B:X2};";
}

internal sealed class AnnotationToolbarModel
{
    private readonly AnnotationEditorModel _editor;
    private bool _hasAnnotations;

    public AnnotationToolbarModel(AnnotationEditorModel editor, bool showLongShot = true)
    {
        _editor = editor;
        IsLongShotVisible = showLongShot;
        _hasAnnotations = editor.AnnotationCount > 0;
        editor.Changed += UpdateHistory;
    }

    public AnnotationTool CurrentTool => _editor.Tool;
    public DrawingColor CurrentColor => _editor.Color;
    public AnnotationSize MosaicWidth => new(Strings.view_annotation_toolbar_brush_size.CurrentValue, 8, 96, _editor.MosaicWidthDip);
    public AnnotationSize Size => CurrentTool switch
    {
        AnnotationTool.Text => new(Strings.view_annotation_toolbar_font_size.CurrentValue, 12, 60, _editor.FontSize),
        AnnotationTool.Mosaic => new(Strings.view_annotation_toolbar_block_size.CurrentValue, 4, 32, _editor.BlockSize),
        _ => new(Strings.view_annotation_toolbar_thickness.CurrentValue, 1, 10, _editor.ThicknessDip),
    };
    public bool IsLongShotVisible { get; private set; }
    public string Message { get; private set; } = string.Empty;
    public Action? RefreshRequested { get; set; }

    public event Action? SaveRequested, LongShotRequested, CancelRequested, ConfirmRequested;

    private void UpdateHistory()
    {
        // Pointer moves also raise Changed. Only rebuild the toolbar when availability changes.
        var hasAnnotations = _editor.AnnotationCount > 0;
        if (hasAnnotations == _hasAnnotations) return;
        _hasAnnotations = hasAnnotations;
        RefreshRequested?.Invoke();
    }

    public IEnumerable<ToolButtonItem> ToolItems
    {
        get
        {
            yield return Tool(AnnotationTool.Rectangle, "Square", Strings.view_annotation_toolbar_rectangle.CurrentValue);
            yield return Tool(AnnotationTool.Ellipse, "Circle", Strings.view_annotation_toolbar_ellipse.CurrentValue);
            yield return Tool(AnnotationTool.Arrow, "Arrow", Strings.view_annotation_toolbar_arrow.CurrentValue);
            yield return Tool(AnnotationTool.Pen, "Pen", Strings.view_annotation_toolbar_pen.CurrentValue);
            yield return Tool(AnnotationTool.Text, "Text", Strings.view_annotation_toolbar_text.CurrentValue);
            yield return Tool(AnnotationTool.Mosaic, "Mosaic", Strings.view_annotation_toolbar_mosaic.CurrentValue);
            yield return new("Undo", Strings.view_annotation_toolbar_undo.CurrentValue, _editor.Undo,
                "at-tool-btn at-undo-btn", SeparatorBefore: true, Disabled: !_hasAnnotations, Shortcut: "Ctrl+Z");
            yield return new("Clear", Strings.view_annotation_toolbar_clear_annotations.CurrentValue, _editor.Clear,
                "at-tool-btn at-clear-btn", Disabled: !_hasAnnotations);
            if (IsLongShotVisible)
                yield return new("LongShot", Strings.view_annotation_toolbar_scrolling_screenshot.CurrentValue, RequestLongShot, "at-tool-btn at-longshot-btn", SeparatorBefore: true);
            yield return new("Save", Strings.view_annotation_toolbar_save.CurrentValue, RequestSave, "at-tool-btn at-save-btn", SeparatorBefore: !IsLongShotVisible);
            yield return new("Cancel", Strings.view_annotation_toolbar_cancel.CurrentValue, RequestCancel,
                "at-tool-btn at-cancel-btn", SeparatorBefore: true, Shortcut: "Esc");
            yield return new("Check", Strings.view_annotation_toolbar_confirm.CurrentValue, RequestConfirm,
                "at-tool-btn at-confirm-btn", Shortcut: "Enter");
        }
    }

    private ToolButtonItem Tool(AnnotationTool tool, string icon, string label) =>
        new(icon, label, () => SelectTool(tool), Selected: tool == CurrentTool);

    public IReadOnlyList<ColorSwatchItem> ColorItems =>
    [
        Swatch(255, 59, 48, Strings.view_annotation_toolbar_red.CurrentValue),
        Swatch(255, 204, 0, Strings.view_annotation_toolbar_yellow.CurrentValue),
        Swatch(10, 132, 255, Strings.view_annotation_toolbar_blue.CurrentValue),
        Swatch(52, 199, 89, Strings.view_annotation_toolbar_green.CurrentValue),
        Swatch(255, 255, 255, Strings.view_annotation_toolbar_white.CurrentValue),
        Swatch(0, 0, 0, Strings.view_annotation_toolbar_black.CurrentValue),
    ];

    private ColorSwatchItem Swatch(int r, int g, int b, string label)
    {
        var color = DrawingColor.FromArgb(r, g, b);
        return new(color, label, color == CurrentColor);
    }

    public void SetLongShotVisible(bool visible) { IsLongShotVisible = visible; RefreshRequested?.Invoke(); }
    public void SelectTool(AnnotationTool tool) { _editor.HideBrushCursor(); _editor.Tool = tool; RefreshRequested?.Invoke(); }
    public void SelectColor(DrawingColor color) { _editor.Color = color; RefreshRequested?.Invoke(); }

    public void SetMosaicWidth(double value)
    {
        var size = MosaicWidth;
        var next = (int)Math.Clamp(Math.Round(value), size.Minimum, size.Maximum);
        if (next == size.Value) return;
        _editor.MosaicWidthDip = next;
        RefreshRequested?.Invoke();
    }

    public void SetSize(double value)
    {
        var size = Size;
        var next = (int)Math.Clamp(Math.Round(value), size.Minimum, size.Maximum);
        if (next == size.Value) return;
        switch (CurrentTool)
        {
            case AnnotationTool.Text: _editor.FontSize = next; break;
            case AnnotationTool.Mosaic: _editor.BlockSize = next; break;
            default: _editor.ThicknessDip = next; break;
        }
        RefreshRequested?.Invoke();
    }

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
}
