using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaColor = Avalonia.Media.Color;

namespace Screenshot.Views;

/// <summary>编辑工具栏使用的矢量图标，采用自绘渲染，不创建控件树。</summary>
internal enum EditorIcon
{
    Square,
    Circle,
    Arrow,
    Pen,
    Text,
    Mosaic,
    Undo,
    Clear,
    Save,
    LongShot,
    Cancel,
    Check,
}

/// <summary>在 24×24 逻辑画布上绘制编辑工具栏图标。</summary>
internal sealed class ToolbarIcon : Control
{
    private static readonly IBrush WhiteBrush = Brushes.White;
    private static readonly IBrush CancelBrush = new SolidColorBrush(AvaloniaColor.FromRgb(235, 84, 64));
    private static readonly IBrush CheckBrush = new SolidColorBrush(AvaloniaColor.FromRgb(48, 205, 118));
    private static readonly Geometry UndoGeometry = Geometry.Parse(
        "M 9 14 L 5 10 L 9 6 M 5 10 L 15 10 C 18.5 10 20 12 20 14.5 C 20 17 18.5 19 15 19 L 11 19");
    private static readonly Geometry LongShotGeometry = Geometry.Parse(
        "M 4.5 5 L 4.5 19 M 19.5 5 L 19.5 19 M 12 4.2 L 12 19.8 M 8.8 7.5 L 12 4.2 L 15.2 7.5 M 8.8 16.5 L 12 19.8 L 15.2 16.5");
    private static readonly Geometry CheckGeometry = Geometry.Parse(
        "M 5 12.5 L 10 17.5 L 19 7");
    private static readonly Geometry ClearGeometry = Geometry.Parse(
        "M 5 7.5 L 19 7.5 M 9 7.5 L 9 5 L 15 5 L 15 7.5 M 7 7.5 L 8 18.5 L 16 18.5 L 17 7.5 M 10.5 11 L 10.5 15.5 M 13.5 11 L 13.5 15.5");
    private static readonly Geometry SaveGeometry = Geometry.Parse(
        "M 12 4 L 12 15 M 8 11 L 12 15 L 16 11 M 5 19 L 19 19");

    public ToolbarIcon()
    {
        Width = 24;
        Height = 24;
        IsHitTestVisible = false;
        Focusable = false;
    }

    public ToolbarIcon(EditorIcon icon) : this()
    {
        Icon = icon;
    }

    public EditorIcon Icon { get; set; }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var brush = Icon switch
        {
            EditorIcon.Cancel => CancelBrush,
            EditorIcon.Check => CheckBrush,
            _ => WhiteBrush,
        };
        var strokeWidth = Icon switch
        {
            EditorIcon.Cancel or EditorIcon.Check => 2.3,
            EditorIcon.Text => 2.1,
            _ => 1.9,
        };
        var pen = new Pen(brush, strokeWidth, null, PenLineCap.Round, PenLineJoin.Round);

        switch (Icon)
        {
            case EditorIcon.Square:
                context.DrawRectangle(null, pen, new Rect(4.5, 4.5, 15, 15), 2, 2);
                break;
            case EditorIcon.Circle:
                context.DrawEllipse(null, pen, new Point(12, 12), 7.6, 7.6);
                break;
            case EditorIcon.Arrow:
                context.DrawLine(pen, new Point(5.5, 18.5), new Point(18.5, 5.5));
                context.DrawLine(pen, new Point(10.5, 5.5), new Point(18.5, 5.5));
                context.DrawLine(pen, new Point(18.5, 5.5), new Point(18.5, 13.5));
                break;
            case EditorIcon.Pen:
                context.DrawLine(pen, new Point(5.2, 18.8), new Point(6.6, 14.4));
                context.DrawLine(pen, new Point(6.6, 14.4), new Point(16.2, 4.8));
                context.DrawLine(pen, new Point(16.2, 4.8), new Point(19.2, 7.8));
                context.DrawLine(pen, new Point(19.2, 7.8), new Point(9.6, 17.4));
                context.DrawLine(pen, new Point(9.6, 17.4), new Point(5.2, 18.8));
                context.DrawLine(pen, new Point(14, 7), new Point(17, 10));
                break;
            case EditorIcon.Text:
                context.DrawLine(pen, new Point(6, 6.5), new Point(18, 6.5));
                context.DrawLine(pen, new Point(12, 6.5), new Point(12, 18.5));
                break;
            case EditorIcon.Mosaic:
                context.DrawRectangle(brush, null, new Rect(4.5, 4.5, 7, 7), 1.4, 1.4);
                context.DrawRectangle(brush, null, new Rect(12.5, 4.5, 7, 7), 1.4, 1.4);
                context.DrawRectangle(brush, null, new Rect(4.5, 12.5, 7, 7), 1.4, 1.4);
                context.DrawRectangle(brush, null, new Rect(12.5, 12.5, 7, 7), 1.4, 1.4);
                break;
            case EditorIcon.Undo:
                context.DrawGeometry(null, pen, UndoGeometry);
                break;
            case EditorIcon.Clear:
                context.DrawGeometry(null, pen, ClearGeometry);
                break;
            case EditorIcon.Save:
                context.DrawGeometry(null, pen, SaveGeometry);
                break;
            case EditorIcon.LongShot:
                context.DrawGeometry(null, pen, LongShotGeometry);
                break;
            case EditorIcon.Cancel:
                context.DrawLine(pen, new Point(6.5, 6.5), new Point(17.5, 17.5));
                context.DrawLine(pen, new Point(17.5, 6.5), new Point(6.5, 17.5));
                break;
            case EditorIcon.Check:
                context.DrawGeometry(null, pen, CheckGeometry);
                break;
        }
    }
}
