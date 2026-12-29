using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Capture;
using Screenshot.Localization;

namespace Screenshot.Views;

internal sealed class LongCaptureIndicator : ScreenshotWindowBase
{
    public const double WidthDip = 340;
    public const double HeightDip = 112;
    private readonly LongCaptureIndicatorView _view;
    private volatile bool _finishRequested;
    private volatile bool _closed;

    public LongCaptureIndicator(PixelPoint position, int initialHeight) : base(new WindowOptions
    {
        Title = Strings.view_annotation_toolbar_scrolling_screenshot.CurrentValue,
        Size = new AwAUI.Size((float)WidthDip, (float)HeightDip),
        Position = new AwAUI.Point(position.X, position.Y),
        StartupLocation = WindowStartupLocation.Manual,
        Decorations = WindowDecorations.None,
        Resizable = false,
        ShowInTaskbar = false,
        Topmost = true,
        ShowActivated = false,
        TransparentBackground = true,
    }, new LongCaptureIndicatorView())
    {
        _view = (LongCaptureIndicatorView)Window.Content!;
        _view.FinishRequested = () => { if (_view.FinishEnabled) _finishRequested = true; };
        _view.CancelRequested = Close;
        _view.UpdateStatus(initialHeight, needsOverlap: false, reachedLimit: false);
        Window.Position = new AwAUI.Point(position.X, position.Y);
    }

    public bool FinishRequested => _finishRequested;
    public bool WasClosed => _closed || IsClosed;

    public override void Show()
    {
        base.Show();
        try
        {
            const uint excludeFromCapture = 0x11;
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                && NativeWindow.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
                SetWindowDisplayAffinity(handle.Handle, excludeFromCapture);
        }
        catch { }
    }

    public override void Close()
    {
        _closed = true;
        base.Close();
    }

    public void UpdateStatus(int height, bool needsOverlap, bool reachedLimit)
    {
        if (!_closed) _view.UpdateStatus(height, needsOverlap, reachedLimit);
    }

    protected override void OnWindowClosed()
    {
        _closed = true;
        base.OnWindowClosed();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);
}
