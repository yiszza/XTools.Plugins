using AwAUI.Graphics;
using AwAUI.UI;

namespace Screenshot.Views;

internal enum MaskEdge
{
    BottomLine,
    TopLine,
    RightLine,
    LeftLine,
}

public partial class LongCaptureMaskView : Component
{
    internal MaskEdge Edge { get; init; } = MaskEdge.BottomLine;

    private void OnDraw(DrawingSurfacePaintContext context)
    {
        var dc = context.DrawingContext;
        var b = context.ContentBox;
        dc.FillRect(new AwAUI.Rect(b.X, b.Y, b.Width, b.Height), AwAUI.Color.FromRgba(0, 0, 0, 120));
        var highlight = AwAUI.Color.FromRgba(58, 160, 255, 255);
        switch (Edge)
        {
            case MaskEdge.BottomLine: dc.FillRect(new AwAUI.Rect(b.X, b.Bottom - 2, b.Width, 2), highlight); break;
            case MaskEdge.TopLine: dc.FillRect(new AwAUI.Rect(b.X, b.Y, b.Width, 2), highlight); break;
            case MaskEdge.RightLine: dc.FillRect(new AwAUI.Rect(b.Right - 2, b.Y, 2, b.Height), highlight); break;
            case MaskEdge.LeftLine: dc.FillRect(new AwAUI.Rect(b.X, b.Y, 2, b.Height), highlight); break;
        }
    }
}
