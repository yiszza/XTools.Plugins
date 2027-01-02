using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;
using PowerDisplay.Services;
using PowerDisplay.Localization;

namespace PowerDisplay.Views;

/// <summary>显示器亮度面板的 AwAUI 视图与状态逻辑；界面标记在 DisplayPanelContentView.awaui。</summary>
public partial class DisplayPanelContentView : Component
{
    private readonly List<DisplayRow> _rows = new();
    private ILayoutContext? _context;
    private DisplayController? _controller;
    private IPluginLogger? _log;
    private bool _refreshing;
    private bool _disposed;
    private bool _linked;
    private bool _restore;
    private string _hintText = string.Empty;
    private string _statusText = string.Empty;
    private bool _statusError;

    internal DisplayPanelContentView(ILayoutContext context, DisplayController controller)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(controller);
        PluginStyles.EnsureRegistered();
        _context = context;
        _controller = controller;
        _log = context.Plugin.Log;
        _linked = controller.Linked;
        _restore = controller.RestoreEnabled;

        controller.MonitorsChanged += OnMonitorsChanged;
        controller.MonitorUpdated += OnMonitorUpdated;
        controller.MonitorError += OnMonitorError;
        RebuildRows();
        _ = EnsureDiscoveredAsync();
        if (controller.Monitors.Count > 0) _ = RefreshValuesAsync();
    }

    public Node RenderNodes() => Build();

    internal Action? RefreshRequested { get; set; }

    internal void DisposeView()
    {
        if (_disposed) return;
        _disposed = true;
        if (_controller is not null)
        {
            _controller.MonitorsChanged -= OnMonitorsChanged;
            _controller.MonitorUpdated -= OnMonitorUpdated;
            _controller.MonitorError -= OnMonitorError;
        }
        foreach (var row in _rows) CancelPending(row);
        _rows.Clear();
        _context = null;
        _controller = null;
        _log = null;
        RefreshRequested = null;
    }

    private string StatusClass => _statusError ? "pd-status is-error" : "pd-status";

    private void RequestRender()
    {
        if (!_disposed) RefreshRequested?.Invoke();
    }

    private async Task EnsureDiscoveredAsync()
    {
        var controller = _controller;
        var context = _context;
        if (controller is null || context is null) return;
        try { await controller.EnsureDiscoveredAsync(context.CancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log?.Warn($"检测显示器失败：{ex.Message}"); }
    }

    private async Task RefreshValuesAsync()
    {
        var controller = _controller;
        var context = _context;
        if (controller is null || context is null) return;
        try { await controller.RefreshValuesAsync(context.CancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _log?.Warn($"刷新亮度失败：{ex.Message}"); }
    }

    private void OnMonitorsChanged() => Post(RebuildRows);

    private void OnMonitorUpdated(DisplayMonitor monitor) => Post(() =>
    {
        var row = _rows.FirstOrDefault(r => ReferenceEquals(r.Monitor, monitor));
        if (row is null) return;
        SyncRow(row);
        RequestRender();
    });

    private void OnMonitorError(DisplayMonitor monitor, string message) => Post(() =>
    {
        var row = _rows.FirstOrDefault(r => ReferenceEquals(r.Monitor, monitor));
        if (row is not null)
        {
            CancelPending(row);
            row.Desired = null;
            row.Dirty = false;
            SyncRow(row);
        }
        ShowStatus(string.Format(Strings.monitor_error.CurrentValue, monitor.Name, message), error: true);
    });

    private void RebuildRows()
    {
        if (_disposed) return;
        foreach (var row in _rows) CancelPending(row);
        _rows.Clear();
        var controller = _controller;
        if (controller is null) return;
        var monitors = controller.Monitors;
        if (monitors.Count == 0)
        {
            _hintText = controller.HasDiscovered
                ? Strings.no_display_hint.CurrentValue
                : Strings.detecting_displays.CurrentValue;
        }
        else
        {
            foreach (var monitor in monitors)
            {
                var row = new DisplayRow(monitor);
                SyncRow(row);
                _rows.Add(row);
            }
            if (string.IsNullOrEmpty(_statusText) || _statusError)
                ShowStatus(Strings.slider_hint.CurrentValue, error: false);
        }
        RequestRender();
    }

    private static void SyncRow(DisplayRow row)
    {
        var actual = row.Monitor.Percent;
        if (row.Desired is int desired && desired != actual) return;
        row.Desired = null;
        row.SliderValue = actual;
        row.PercentText = $"{actual}%";
    }

    private void OnSliderValueChanged(DisplayRow row, double value)
    {
        if (_disposed) return;
        var percent = (int)Math.Round(value, MidpointRounding.AwayFromZero);
        percent = Math.Clamp(percent, 0, 100);
        if (Math.Abs(row.SliderValue - percent) < 0.001 && row.Desired == percent) return;
        row.SliderValue = percent;
        row.PercentText = $"{percent}%";
        row.Desired = percent;
        row.Dirty = true;
        CancelPending(row);
        var cts = new CancellationTokenSource();
        row.Pending = cts;
        _ = CommitAfterDelayAsync(row, percent, cts);
        RequestRender();
    }

    private async Task CommitAfterDelayAsync(DisplayRow row, int percent, CancellationTokenSource cts)
    {
        try { await Task.Delay(120, cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        Post(() =>
        {
            if (_disposed || !ReferenceEquals(row.Pending, cts)) return;
            row.Pending = null;
            cts.Dispose();
            CommitBrightness(row, percent);
        });
    }

    private void CommitBrightness(DisplayRow source, int percent)
    {
        var controller = _controller;
        if (controller is null) return;
        if (controller.Linked)
        {
            foreach (var row in _rows)
            {
                if (!ReferenceEquals(row, source))
                {
                    CancelPending(row);
                    row.Desired = percent;
                    row.Dirty = false;
                    row.SliderValue = percent;
                    row.PercentText = $"{percent}%";
                }
                controller.QueueSet(row.Monitor, percent);
            }
            RequestRender();
            return;
        }
        if (!source.Dirty) return;
        source.Dirty = false;
        if (source.Desired is int value) controller.QueueSet(source.Monitor, value);
    }

    private static void CancelPending(DisplayRow row)
    {
        var cts = row.Pending;
        row.Pending = null;
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void OnRefreshClick(PointerEvent e) { _ = RefreshFromButtonAsync(); }

    private async Task RefreshFromButtonAsync()
    {
        if (_refreshing || _disposed) return;
        _refreshing = true;
        ShowStatus(Strings.detecting_displays_again.CurrentValue, error: false);
        var controller = _controller;
        var context = _context;
        var failed = false;
        try
        {
            if (controller is not null && context is not null)
                await controller.RefreshAsync(context.CancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failed = true;
            _log?.Warn($"刷新显示器失败：{ex.Message}");
        }
        Post(() =>
        {
            _refreshing = false;
            var count = _controller?.Monitors.Count ?? 0;
            if (failed) ShowStatus(Strings.detection_failed.CurrentValue, error: true);
            else ShowStatus(string.Format(Strings.detection_finished.CurrentValue, count), error: false);
        });
    }

    private void OnLinkedChanged(bool value)
    {
        if (_disposed || _controller is null) return;
        _controller.Linked = value;
        _linked = value;
        ShowStatus(value ? Strings.linked_on.CurrentValue : Strings.linked_off.CurrentValue, error: false);
    }

    private void OnRestoreChanged(bool value)
    {
        if (_disposed || _controller is null) return;
        _controller.RestoreEnabled = value;
        _restore = value;
        ShowStatus(value ? Strings.restore_on.CurrentValue : Strings.restore_off.CurrentValue, error: false);
    }

    private void OnRootKeyDown(KeyEvent e)
    {
        if (e.Key == "Escape")
        {
            e.PreventDefault();
            _context?.Close(new CommandAction.Hide());
        }
    }

    private void ShowStatus(string message, bool error)
    {
        _statusText = message;
        _statusError = error;
        RequestRender();
    }

    private void Post(Action action)
    {
        var context = _context;
        if (context is null) return;
        context.Dispatcher.Post(() =>
        {
            if (!_disposed) action();
        });
    }

    internal sealed class DisplayRow(DisplayMonitor monitor)
    {
        public DisplayMonitor Monitor { get; } = monitor;
        public string Name => Monitor.Name;
        public string Detail => $"DDC/CI · {Monitor.GdiDeviceName}";
        public int SliderValue { get; set; }
        public string PercentText { get; set; } = string.Empty;
        public int? Desired { get; set; }
        public bool Dirty { get; set; }
        public CancellationTokenSource? Pending { get; set; }
    }
}
