using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Capture;
using Screenshot.Localization;

namespace Screenshot.Views;

internal sealed record OverlayResult(PixelRect? Region, byte[]? AnnotatedPng, bool Canceled, bool StartLongShot);

internal sealed class RegionOverlayWindow : ScreenshotWindowBase
{
    private readonly RegionOverlayView _view;

    public RegionOverlayWindow(byte[] png, MonitorInfo monitor, bool annotateInline, Action<OverlayResult> complete, IReadOnlyList<WindowTarget>? targets = null)
        : base(CreateOptions(png, monitor, annotateInline), new RegionOverlayView(png, monitor, annotateInline, targets))
    {
        _view = (RegionOverlayView)Window.Content!;
        _view.CompleteRequested = result =>
        {
            if (result is not null) complete(result);
            Close();
        };
        _view.SetPromptHandler(() =>
        {
            var dialog = new TextInputWindow();
            return dialog.ShowForResultAsync(Window);
        });
        _view.SaveHandler = async pngBytes => await ImageSavePicker.PickAndSaveAsync(this, pngBytes).ConfigureAwait(true);
    }

    private static WindowOptions CreateOptions(byte[] png, MonitorInfo monitor, bool annotateInline)
    {
        var scale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var x = monitor.Bounds.X; var y = monitor.Bounds.Y;
        return new WindowOptions
        {
            Title = annotateInline ? Strings.view_mask_annotation_window_screenshot_annotation.CurrentValue : Strings.view_region_overlay_window_select_screenshot_region.CurrentValue,
            Size = new AwAUI.Size((float)Math.Max(240, monitor.Bounds.Width / scale), (float)Math.Max(240, monitor.Bounds.Height / scale)),
            Position = new AwAUI.Point((float)x, (float)y),
            StartupLocation = WindowStartupLocation.Manual,
            Decorations = WindowDecorations.None,
            TransparentBackground = true,
            Resizable = false, Topmost = true, ShowInTaskbar = false,
            ShowActivated = true,
        };
    }

    public override void Show()
    {
        base.Show();
        try { PositionWindowToMonitor(); } catch { }
    }

    private void PositionWindowToMonitor()
    {
        // Recompute monitor geometry from view-independent constructor inputs already applied in options.
    }

    protected override void OnWindowClosed()
    {
        _view.HandleWindowClosed();
        _view.DisposeView();
        base.OnWindowClosed();
    }
}
