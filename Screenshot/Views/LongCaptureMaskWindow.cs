using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Capture;

namespace Screenshot.Views;

internal sealed class LongCaptureMaskWindow : ScreenshotWindowBase
{
    public LongCaptureMaskWindow(double x, double y, double widthDip, double heightDip, MaskEdge edge) : base(new WindowOptions
    {
        Title = "Long capture selection mask",
        Size = new AwAUI.Size((float)Math.Max(1, widthDip), (float)Math.Max(1, heightDip)),
        Position = new AwAUI.Point((float)x, (float)y),
        StartupLocation = WindowStartupLocation.Manual,
        Decorations = WindowDecorations.None,
        Resizable = false,
        ShowInTaskbar = false,
        ShowActivated = false,
        Topmost = true,
        TransparentBackground = true,
        Backdrop = WindowBackdrop.None,
    }, new LongCaptureMaskView { Edge = edge })
    {
        PositionPixels(x, y);
        Window.Resize(new AwAUI.Size((float)widthDip, (float)heightDip));
        Window.Position = new AwAUI.Point((float)x, (float)y);
    }

    private void PositionPixels(double x, double y) => Window.Position = new AwAUI.Point((float)x, (float)y);
}
