using AwAUI.Graphics;
using AwAUI.UI;
using DrawingColor = System.Drawing.Color;

namespace Screenshot.Views;

public partial class AnnotationToolbarView : Component
{
    internal AnnotationToolbarModel Model { get; set; } = null!;

    protected override void OnMount()
    {
        base.OnMount();
        Model.RefreshRequested = RefreshView;
    }

    protected override void OnUnmount()
    {
        if (Model is not null && ReferenceEquals(Model.RefreshRequested, (Action)RefreshView)) Model.RefreshRequested = null;
        base.OnUnmount();
    }

    private void RefreshView() { if (IsMounted) Invalidate(); }
    private void OnThicknessChanged(double value) => Model.SetThickness(value);

    private static void DrawSwatch(DrawingSurfacePaintContext context, DrawingColor color)
    {
        var b = context.ContentBox;
        var size = Math.Min(b.Width, b.Height);
        var rect = new AwAUI.Rect(b.X + (b.Width - size) / 2, b.Y + (b.Height - size) / 2, size - 4, size - 4);
        context.DrawingContext.FillRoundRect(new AwAUI.RoundRect(rect, (float)(size / 2)), AwAUI.Color.FromRgba(color.R, color.G, color.B, 255));
    }
}
