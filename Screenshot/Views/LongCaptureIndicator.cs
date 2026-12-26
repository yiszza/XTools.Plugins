using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Screenshot.Localization;

namespace Screenshot.Views;

/// <summary>
/// 长截图期间悬浮的小提示条：不抢焦点，滚动页面时持续更新已拼接高度，并提供完成/取消按钮。
/// 控件结构由 XAML 定义，代码后置只负责状态更新与按键交互。
/// </summary>
internal sealed partial class LongCaptureIndicator : Window
{
    public const double WidthDip = 340;
    public const double HeightDip = 112;

    private volatile bool _finishRequested;
    private volatile bool _closed;

    public LongCaptureIndicator(PixelPoint position, int initialHeight)
    {
        InitializeComponent();
        Position = position;
        Opened += OnOpened;
        UpdateStatus(initialHeight, needsOverlap: false, reachedLimit: false);
        KeyDown += OnKeyDown;
        Closed += OnClosed;
    }

    public bool FinishRequested => _finishRequested;

    public bool WasClosed => _closed;

    private void OnOpened(object? sender, EventArgs e)
    {
        // 最大化窗口的客户区可能占满工作区，此时提示条只能放在选区内。
        const uint excludeFromCapture = 0x11;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
            && TryGetPlatformHandle() is { HandleDescriptor: "HWND" } window)
        {
            SetWindowDisplayAffinity(window.Handle, excludeFromCapture);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    public void UpdateStatus(int height, bool needsOverlap, bool reachedLimit)
    {
        if (_closed)
        {
            return;
        }

        FinishButton.IsEnabled = !needsOverlap;
        if (needsOverlap)
        {
            _finishRequested = false;
            StatusText.Foreground = Brushes.Gold;
            StatusText.Text = string.Format(
                Strings.view_long_capture_indicator_stitching_paused_px_kept_scroll_back.CurrentValue,
                height);
            return;
        }

        StatusText.Foreground = Brushes.White;
        StatusText.Text = reachedLimit
            ? string.Format(
                Strings.view_long_capture_indicator_maximum_scrolling_screenshot_height_reached_px.CurrentValue,
                height)
            : string.Format(
                Strings.view_long_capture_indicator_stitching_scrolling_screenshot_px_captured_scroll.CurrentValue,
                height);
    }

    private void OnFinishClick(object? sender, RoutedEventArgs e) => RequestFinish();

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void RequestFinish()
    {
        // 最后一帧也必须能接上。抓帧循环确认后再关窗。
        if (FinishButton.IsEnabled)
        {
            _finishRequested = true;
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            RequestFinish();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        KeyDown -= OnKeyDown;
        Closed -= OnClosed;
        _closed = true;
    }
}
