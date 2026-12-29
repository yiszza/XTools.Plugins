using AwAUI.UI;
using Screenshot.Localization;

namespace Screenshot.Views;

public partial class LongCaptureIndicatorView : Component
{
    internal string StatusText { get; private set; } = string.Empty;
    internal bool FinishEnabled { get; private set; } = true;
    internal bool StatusWarning { get; private set; }
    internal Action? FinishRequested { get; set; }
    internal Action? CancelRequested { get; set; }

    private string StatusClass => StatusWarning ? "lc-status is-warning" : "lc-status";

    internal void UpdateStatus(int height, bool needsOverlap, bool reachedLimit)
    {
        FinishEnabled = !needsOverlap;
        StatusWarning = needsOverlap;
        if (needsOverlap)
        {
            StatusText = string.Format(Strings.view_long_capture_indicator_stitching_paused_px_kept_scroll_back.CurrentValue, height);
        }
        else
        {
            StatusText = reachedLimit
                ? string.Format(Strings.view_long_capture_indicator_maximum_scrolling_screenshot_height_reached_px.CurrentValue, height)
                : string.Format(Strings.view_long_capture_indicator_stitching_scrolling_screenshot_px_captured_scroll.CurrentValue, height);
        }
        if (IsMounted) Invalidate();
    }

    private void OnFinishClick(PointerEvent e) { if (FinishEnabled) FinishRequested?.Invoke(); }
    private void OnCancelClick(PointerEvent e) => CancelRequested?.Invoke();

    private void OnKeyDown(KeyEvent e)
    {
        if (e.Key == "Enter" && FinishEnabled) { e.PreventDefault(); e.StopPropagation(); FinishRequested?.Invoke(); }
        else if (e.Key == "Escape") { e.PreventDefault(); e.StopPropagation(); CancelRequested?.Invoke(); }
    }
}
