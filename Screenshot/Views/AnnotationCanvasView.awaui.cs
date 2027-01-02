using AwAUI.UI;

namespace Screenshot.Views;

public partial class AnnotationCanvasView : Component
{
    private readonly Ref<Element> _canvas = new();
    internal AnnotationEditorModel Editor { get; set; } = null!;

    protected override void OnMount()
    {
        base.OnMount();
        Editor.Changed += OnEditorChanged;
    }

    protected override void OnUnmount()
    {
        Editor.Changed -= OnEditorChanged;
        base.OnUnmount();
    }

    private void OnEditorChanged()
    {
        if (_canvas.Current is DrawingSurfaceElement surface) surface.InvalidatePaint();
    }
    private void OnDraw(DrawingSurfacePaintContext context) => Editor.Draw(context);
    private void OnPointerDown(PointerEvent e)
    {
        if ((e.Button & AwAUI.Platform.PointerButtons.Left) == 0) return;
        _canvas.Current?.SetPointerCapture(e.PointerId);
        Editor.OnPointerDown((float)e.Position.X, (float)e.Position.Y);
        e.PreventDefault();
    }
    private void OnPointerMove(PointerEvent e) => Editor.OnPointerMove((float)e.Position.X, (float)e.Position.Y);
    private void OnPointerUp(PointerEvent e)
    {
        _canvas.Current?.ReleasePointerCapture(e.PointerId);
        Editor.OnPointerUp((float)e.Position.X, (float)e.Position.Y);
    }
}
