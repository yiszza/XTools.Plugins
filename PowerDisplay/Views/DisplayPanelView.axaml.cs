using Avalonia.Controls;
using Avalonia.Interactivity;
using XTools.Contracts;
using PowerDisplay.Services;
using PowerDisplay.Localization;

namespace PowerDisplay.Views;

/// <summary>
/// 显示器亮度面板视图：FluentAvalonia 控件与宿主同一套 Fluent 皮肤（XAML 动态资源引用宿主令牌）。
/// Panel view for display brightness. It uses FluentAvalonia controls and the host's Fluent skin:
/// the XAML pulls the host's own dynamic resource tokens so the panel matches the launcher and settings pages.
/// </summary>
internal sealed partial class DisplayPanelView : UserControl, ILayout
{
    private readonly Dictionary<DisplayMonitor, DisplayCardView> _cards = new();
    private ILayoutContext? _context;
    private DisplayController? _controller;
    private IPluginLogger? _log;
    private bool _syncingOptions;
    private bool _refreshing;
    private bool _detached;

    public DisplayPanelView(ILayoutContext context, DisplayController controller)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(controller);
        InitializeComponent();
        Initialize(context, controller);
    }

    public Control Root => this;

    /// <summary>为空：搜索框在本面板里只读，避免与结果列表抢输入。</summary>
    public string? SearchBoxPlaceholder => null;

    public void OnSearchTextChanged(string text)
    {
    }

    public ValueTask DisposeAsync()
    {
        Detach();
        return ValueTask.CompletedTask;
    }

    /// <summary>绑定上下文与控制器；静态文案由 XAML 的 Echoes 绑定提供，这里只接线状态与事件。</summary>
    private void Initialize(ILayoutContext context, DisplayController controller)
    {
        _context = context;
        _controller = controller;
        _log = context.Plugin.Log;

        _syncingOptions = true;
        LinkedSwitch.IsChecked = controller.Linked;
        RestoreSwitch.IsChecked = controller.RestoreEnabled;
        _syncingOptions = false;

        RefreshButton.Click += OnRefreshClick;
        CloseButton.Click += OnCloseClick;
        LinkedSwitch.IsCheckedChanged += OnLinkedChanged;
        RestoreSwitch.IsCheckedChanged += OnRestoreChanged;

        controller.MonitorsChanged += OnMonitorsChanged;
        controller.MonitorUpdated += OnMonitorUpdated;
        controller.MonitorError += OnMonitorError;

        RebuildCards();

        // 若热启动时尚未检测完成，由面板兜底触发一次；已有列表时读取一次当前亮度，同步通过显示器 OSD 做的外部改动。
        // If discovery has not completed yet, the panel triggers it; otherwise read current brightness once so
        // changes made from the monitor OSD show up.
        _ = EnsureDiscoveredAsync();
        if (controller.Monitors.Count > 0)
        {
            _ = RefreshValuesAsync();
        }
    }

    /// <summary>布局结束时解绑全部事件与卡片。</summary>
    internal void Detach()
    {
        if (_detached)
        {
            return;
        }

        _detached = true;
        RefreshButton.Click -= OnRefreshClick;
        CloseButton.Click -= OnCloseClick;
        LinkedSwitch.IsCheckedChanged -= OnLinkedChanged;
        RestoreSwitch.IsCheckedChanged -= OnRestoreChanged;

        if (_controller is not null)
        {
            _controller.MonitorsChanged -= OnMonitorsChanged;
            _controller.MonitorUpdated -= OnMonitorUpdated;
            _controller.MonitorError -= OnMonitorError;
        }

        DetachCards();
        CardsHost.Children.Clear();
        _context = null;
        _controller = null;
        _log = null;
    }

    private async Task EnsureDiscoveredAsync()
    {
        var controller = _controller;
        var context = _context;
        if (controller is null || context is null)
        {
            return;
        }

        try
        {
            await controller.EnsureDiscoveredAsync(context.CancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"检测显示器失败：{ex.Message}");
        }
    }

    private async Task RefreshValuesAsync()
    {
        var controller = _controller;
        var context = _context;
        if (controller is null || context is null)
        {
            return;
        }

        try
        {
            await controller.RefreshValuesAsync(context.CancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"刷新亮度失败：{ex.Message}");
        }
    }

    private void OnMonitorsChanged() => Post(RebuildCards);

    private void OnMonitorUpdated(DisplayMonitor monitor) => Post(() =>
    {
        if (_cards.TryGetValue(monitor, out var card))
        {
            card.Sync();
        }
    });

    private void OnMonitorError(DisplayMonitor monitor, string message) => Post(() =>
    {
        if (_cards.TryGetValue(monitor, out var card))
        {
            card.RevertPending();
        }

        ShowStatus(string.Format(Strings.monitor_error.CurrentValue, monitor.Name, message), error: true);
    });

    private void RebuildCards()
    {
        if (_detached)
        {
            return;
        }

        DetachCards();
        CardsHost.Children.Clear();

        var controller = _controller;
        if (controller is null)
        {
            return;
        }

        var monitors = controller.Monitors;
        if (monitors.Count == 0)
        {
            HintText.IsVisible = true;
            HintText.Text = controller.HasDiscovered
                ? Strings.no_display_hint.CurrentValue
                : Strings.detecting_displays.CurrentValue;
            ShowStatus(string.Empty, error: false);
        }
        else
        {
            HintText.IsVisible = false;
            foreach (var monitor in monitors)
            {
                var card = new DisplayCardView();
                card.Initialize(monitor, CommitBrightness);
                _cards.Add(monitor, card);
                CardsHost.Children.Add(card);
            }

            if (string.IsNullOrEmpty(StatusText.Text) || StatusText.Classes.Contains("error"))
            {
                ShowStatus(Strings.slider_hint.CurrentValue, error: false);
            }
        }

    }

    private void CommitBrightness(DisplayCardView source, int percent)
    {
        var controller = _controller;
        var monitor = source.Monitor;
        if (controller is null || monitor is null)
        {
            return;
        }

        if (controller.Linked)
        {
            ApplyLinkedBrightness(source, percent);
            return;
        }

        controller.QueueSet(monitor, percent);
    }

    private void ApplyLinkedBrightness(DisplayCardView source, int percent)
    {
        var controller = _controller;
        if (controller is null)
        {
            return;
        }

        foreach (var (monitor, card) in _cards)
        {
            if (!ReferenceEquals(card, source))
            {
                card.SetDesired(percent);
            }

            controller.QueueSet(monitor, percent);
        }
    }

    private void DetachCards()
    {
        foreach (var card in _cards.Values)
        {
            card.Detach();
        }

        _cards.Clear();
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (_refreshing || _detached)
        {
            return;
        }

        _refreshing = true;
        RefreshButton.IsEnabled = false;
        ShowStatus(Strings.detecting_displays_again.CurrentValue, error: false);
        _ = RefreshFromButtonAsync();
    }

    private async Task RefreshFromButtonAsync()
    {
        var controller = _controller;
        var context = _context;
        try
        {
            if (controller is not null && context is not null)
            {
                await controller.RefreshAsync(context.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log?.Warn($"刷新显示器失败：{ex.Message}");
        }

        Post(() =>
        {
            _refreshing = false;
            RefreshButton.IsEnabled = true;
            var count = _controller?.Monitors.Count ?? 0;
            if (count > 0)
            {
                ShowStatus(
                    string.Format(Strings.detection_finished.CurrentValue, count),
                    error: false);
            }
        });
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        _context?.Close(new CommandAction.Hide());
    }

    private void OnLinkedChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncingOptions || _detached || _controller is null)
        {
            return;
        }

        _controller.Linked = LinkedSwitch.IsChecked == true;
        ShowStatus(
            _controller.Linked
                ? Strings.linked_on.CurrentValue
                : Strings.linked_off.CurrentValue,
            error: false);
    }

    private void OnRestoreChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncingOptions || _detached || _controller is null)
        {
            return;
        }

        _controller.RestoreEnabled = RestoreSwitch.IsChecked == true;
        ShowStatus(
            _controller.RestoreEnabled
                ? Strings.restore_on.CurrentValue
                : Strings.restore_off.CurrentValue,
            error: false);
    }

    private void ShowStatus(string message, bool error)
    {
        StatusText.Text = message;
        if (error)
        {
            if (!StatusText.Classes.Contains("error"))
            {
                StatusText.Classes.Add("error");
            }
        }
        else
        {
            StatusText.Classes.Remove("error");
        }
    }

    private void Post(Action action)
    {
        var context = _context;
        if (context is null)
        {
            return;
        }

        context.Dispatcher.Post(() =>
        {
            if (!_detached)
            {
                action();
            }
        });
    }
}
