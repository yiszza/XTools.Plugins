using AwAUI.UI;

namespace Screenshot.Views;

public partial class AnnotationCanvasView : Component
{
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

    private void OnEditorChanged() { if (IsMounted) Invalidate(); }
    private void OnDraw(DrawingSurfacePaintContext context) => Editor.Draw(context);
    private void OnPointerDown(PointerEvent e) { Editor.OnPointerDown((float)e.Position.X, (float)e.Position.Y); e.PreventDefault(); }
    private void OnPointerMove(PointerEvent e) => Editor.OnPointerMove((float)e.Position.X, (float)e.Position.Y);
    private void OnPointerUp(PointerEvent e) => Editor.OnPointerUp((float)e.Position.X, (float)e.Position.Y);
}
