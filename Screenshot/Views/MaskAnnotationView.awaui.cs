using AwAUI.Platform;
using AwAUI.UI;

namespace Screenshot.Views;

public partial class MaskAnnotationView : Component
{
    internal AnnotationEditorModel Editor { get; set; } = null!;
    internal AnnotationToolbarModel Toolbar { get; set; } = null!;
    internal Action? CancelRequested { get; set; }
    internal Action? ConfirmRequested { get; set; }

    private void OnKeyDown(KeyEvent e)
    {
        if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); CancelRequested?.Invoke(); }
        else if (e.Key == "Enter") { e.PreventDefault(); e.StopPropagation(); ConfirmRequested?.Invoke(); }
        else if (e.Key is "z" or "Z" && (e.Modifiers & KeyModifiers.Control) != 0) { e.PreventDefault(); Editor.Undo(); }
    }
}
