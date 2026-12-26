using System.Globalization;
using XTools.Contracts;
using PowerDisplay.Localization;

namespace PowerDisplay.Services;

/// <summary>
/// 插件核心服务：发现并持有显示器会话、持久化亮度记录与设置、处理快捷调节，以及显示 / 电源事件后的刷新与亮度恢复。
/// Core service: discovers and owns display sessions, persists brightness records and settings,
/// handles quick adjustments, and refreshes / restores brightness after display and power events.
/// </summary>
internal sealed class DisplayController : IAsyncDisposable
{
    private const int MinimumStep = 5;
    private const int MaximumStep = 50;
    private static readonly TimeSpan EmptyDiscoveryCooldown = TimeSpan.FromSeconds(20);

    private readonly IPluginContext _context;
    private readonly IPluginLogger _log;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _eventGate = new(1, 1);
    private readonly object _discoveryLock = new();
    private readonly CancellationTokenSource _lifetime = new();

    private IReadOnlyList<DisplayMonitor> _monitors = Array.Empty<DisplayMonitor>();
    private Task? _discovery;
    private DisplayEventWatcher? _watcher;
    private DateTime _lastDiscoveryUtc = DateTime.MinValue;
    private volatile bool _hasDiscovered;
    private volatile bool _disposed;
    private volatile bool _restoreEnabled;
    private bool _linked;
    private int _stepPercent;

    internal DisplayController(IPluginContext context)
    {
        _context = context;
        _log = context.Log;
        _linked = context.Storage.Get("linked") == "1";
        var restore = context.Storage.Get("restore");
        _restoreEnabled = restore is null || restore == "1";
        _stepPercent = int.TryParse(context.Storage.Get("step"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step)
            ? Math.Clamp(step, MinimumStep, MaximumStep)
            : 10;
    }

    internal event Action? MonitorsChanged;

    internal event Action<DisplayMonitor>? MonitorUpdated;

    internal event Action<DisplayMonitor, string>? MonitorError;

    internal IReadOnlyList<DisplayMonitor> Monitors => Volatile.Read(ref _monitors);

    internal bool HasDiscovered => _hasDiscovered;

    /// <summary>联动调节：在面板里拖动任一亮度滑块时同步所有显示器。</summary>
    internal bool Linked
    {
        get => _linked;
        set
        {
            if (_linked == value)
            {
                return;
            }

            _linked = value;
            _context.Storage.Set("linked", value ? "1" : "0");
        }
    }

    /// <summary>显示器唤醒 / 切换后是否恢复上次通过本插件写入的亮度。</summary>
    internal bool RestoreEnabled
    {
        get => _restoreEnabled;
        set
        {
            if (_restoreEnabled == value)
            {
                return;
            }

            _restoreEnabled = value;
            _context.Storage.Set("restore", value ? "1" : "0");
        }
    }

    /// <summary>「调亮 / 调暗」每次调整的百分比。</summary>
    internal int StepPercent
    {
        get => _stepPercent;
        set
        {
            var clamped = Math.Clamp(value, MinimumStep, MaximumStep);
            if (_stepPercent == clamped)
            {
                return;
            }

            _stepPercent = clamped;
            _context.Storage.Set("step", clamped.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>插件加载时在后台预热检测；不阻塞初始化。</summary>
    internal void StartWarmUp()
    {
        _ = EnsureDiscoveredAsync(CancellationToken.None);
    }

    /// <summary>启动显示事件监听；失败时只记日志，不影响面板手动刷新。</summary>
    internal void StartEventWatcher()
    {
        try
        {
            var watcher = new DisplayEventWatcher(_log, OnSystemDisplayEvent);
            watcher.Start();
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"启动显示事件监听失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 若尚未检测（或上次检测结果为空且已过冷却时间），触发一次后台完整检测并等待完成。
    /// Triggers one background discovery and waits for it when nothing has been detected yet
    /// (or the last discovery came back empty and the cooldown has passed).
    /// </summary>
    internal Task EnsureDiscoveredAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        if (Monitors.Count > 0 || (_hasDiscovered && DateTime.UtcNow - _lastDiscoveryUtc < EmptyDiscoveryCooldown))
        {
            return Task.CompletedTask;
        }

        Task discovery;
        lock (_discoveryLock)
        {
            if (_discovery is null || _discovery.IsCompleted)
            {
                var token = _lifetime.Token;
                _discovery = Task.Run(() => RefreshAsync(token));
            }

            discovery = _discovery;
        }

        return cancellationToken.CanBeCanceled ? discovery.WaitAsync(cancellationToken) : discovery;
    }

    /// <summary>完整检测：重新枚举显示器、探测亮度接口与当前亮度，成功后替换会话列表并释放旧句柄。</summary>
    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var token = linked.Token;
        try
        {
            await _refreshGate.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var created = new List<DisplayMonitor>();
        var published = false;
        try
        {
            token.ThrowIfCancellationRequested();
            List<DisplayTarget> targets;
            try
            {
                targets = await Task.Run(DisplayEnumerator.EnumerateTargets, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Error("枚举显示器失败。", ex);
                targets = [];
            }

            if (targets.Count > 0)
            {
                // 每台显示器独占一条总线，可以并行探测；同一显示器内部的读写由会话闸门串行。
                // Each display owns its bus, so probing runs in parallel; transactions within one display are serialized by its gate.
                var tasks = new Task<DisplayMonitor?>[targets.Count];
                for (var i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    tasks[i] = Task.Run(
                        () => DisplayMonitor.TryCreate(target, _log, OnMonitorUpdated, OnMonitorError, token),
                        token);
                }

                try
                {
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // 被取消或个别探测失败：成功完成的会话仍可发布，其余在下面统一处理。
                }

                foreach (var task in tasks)
                {
                    if (task.Status == TaskStatus.RanToCompletion && task.Result is { } monitor)
                    {
                        created.Add(monitor);
                    }
                }
            }

            token.ThrowIfCancellationRequested();

            var previous = Interlocked.Exchange(ref _monitors, created);
            published = true;
            _hasDiscovered = true;
            _lastDiscoveryUtc = DateTime.UtcNow;
            _log.Info($"显示器检测完成：发现 {created.Count} 台可调节亮度的显示器。");

            if (previous.Count > 0)
            {
                _ = Task.Run(() => DisposeAll(previous));
            }

            RaiseMonitorsChanged();
        }
        catch (OperationCanceledException)
        {
            // 插件正在卸载或调用方取消：未发布的会话在 finally 中释放。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error("刷新显示器列表失败。", ex);
        }
        finally
        {
            if (!published && created.Count > 0)
            {
                _ = Task.Run(() => DisposeAll(created));
            }

            _refreshGate.Release();
        }
    }

    /// <summary>重新读取所有显示器的当前亮度（同步通过显示器 OSD 做的外部改动）。</summary>
    internal async Task RefreshValuesAsync(CancellationToken cancellationToken)
    {
        var monitors = Monitors;
        if (monitors.Count == 0)
        {
            return;
        }

        try
        {
            var tasks = new Task<int?>[monitors.Count];
            for (var i = 0; i < monitors.Count; i++)
            {
                tasks[i] = monitors[i].RefreshValueAsync(cancellationToken);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Debug($"刷新亮度被中断：{ex.Message}");
        }
    }

    internal void QueueSet(DisplayMonitor monitor, int percent) => monitor.QueueSet(percent);

    internal Task<MonitorWriteResult> ApplyAsync(DisplayMonitor monitor, int percent, CancellationToken cancellationToken) =>
        monitor.SetAsync(percent, cancellationToken);

    /// <summary>
    /// 把所有可调节亮度的显示器调整一档（+delta 或 -delta 百分比）。先读硬件当前值再写，返回适合轻提示的摘要。
    /// Adjusts every brightness-capable display by one step, reading the current hardware value first and
    /// returning a summary suitable for a toast.
    /// </summary>
    internal async Task<string> AdjustBrightnessAsync(int delta, CancellationToken cancellationToken)
    {
        await EnsureDiscoveredAsync(cancellationToken).ConfigureAwait(false);
        var monitors = Monitors;
        if (monitors.Count == 0)
        {
            return Strings.no_ddcci_display.CurrentValue;
        }

        var results = await Task.WhenAll(
            monitors.Select(async monitor =>
            {
                var (ok, message) = await AdjustOneAsync(monitor, delta, cancellationToken).ConfigureAwait(false);
                return (Monitor: monitor, Ok: ok, Message: message);
            })).ConfigureAwait(false);

        if (results.Length == 1)
        {
            var single = results[0];
            return single.Ok
                ? string.Format(Strings.brightness_value.CurrentValue, single.Message)
                : $"{single.Monitor.Name} · {single.Message}";
        }

        return string.Join(
            " · ",
            results.Select(static result => result.Ok ? $"{result.Monitor.Name} {result.Message}" : $"{result.Monitor.Name} · {result.Message}"));
    }

    /// <summary>对每台显示器恢复上次通过本插件写入的亮度。</summary>
    internal async Task RestoreSavedBrightnessAsync(CancellationToken cancellationToken)
    {
        var monitors = Monitors;
        if (monitors.Count == 0)
        {
            return;
        }

        await Task.WhenAll(monitors.Select(async monitor =>
        {
            try
            {
                var savedText = _context.Storage.Get("brightness:" + monitor.Id);
                if (!int.TryParse(savedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var saved))
                {
                    return;
                }

                saved = Math.Clamp(saved, 0, 100);
                var current = await monitor.RefreshValueAsync(cancellationToken).ConfigureAwait(false);
                if (current is null || current.Value == saved)
                {
                    return;
                }

                var result = await monitor.SetAsync(saved, cancellationToken).ConfigureAwait(false);
                _log.Info($"{monitor.Name}: 恢复上次亮度 {current.Value}% → {saved}%：{(result.Success ? "成功" : result.Error)}");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Warn($"{monitor.Name}: 恢复亮度失败：{ex.Message}");
            }
        })).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();

        var watcher = Interlocked.Exchange(ref _watcher, null);
        watcher?.Dispose();

        // 等正在进行的一次检测自然结束（单次 DDC 调用无法中途打断）。
        // Wait for an in-flight discovery to finish on its own (a single DDC call cannot be interrupted).
        if (_discovery is { IsCompleted: false } discovery)
        {
            await WaitQuietlyAsync(discovery, 800).ConfigureAwait(false);
        }

        // 再拿一次刷新闸门：确保没有刷新正处于替换列表的临界区，避免漏掉新发布的会话。
        // Take the refresh gate once more so no refresh is between building and publishing a list we would miss.
        var gateTaken = false;
        try
        {
            gateTaken = await _refreshGate.WaitAsync(TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }

        var monitors = Interlocked.Exchange(ref _monitors, Array.Empty<DisplayMonitor>());
        if (gateTaken)
        {
            _refreshGate.Release();
        }

        if (monitors.Count == 0)
        {
            return;
        }

        var tasks = new Task[monitors.Count];
        for (var i = 0; i < monitors.Count; i++)
        {
            var monitor = monitors[i];
            tasks[i] = Task.Run(() =>
            {
                try
                {
                    monitor.Dispose();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _log.Warn($"释放显示器 {monitor.Name} 失败：{ex.Message}");
                }
            });
        }

        try
        {
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMilliseconds(900)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 仍在 DDC 事务中的会话会在后台自行释放句柄；宿主只等待有限时间。
        }
    }

    private static async Task WaitQuietlyAsync(Task task, int milliseconds)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromMilliseconds(milliseconds)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
    }

    private async Task<(bool Ok, string Message)> AdjustOneAsync(DisplayMonitor monitor, int delta, CancellationToken cancellationToken)
    {
        try
        {
            var current = await monitor.RefreshValueAsync(cancellationToken).ConfigureAwait(false);
            if (current is null)
            {
                return (false, Strings.read_brightness_failed.CurrentValue);
            }

            var target = Math.Clamp(current.Value + delta, 0, 100);
            if (target == current.Value)
            {
                return (true, $"{target}%");
            }

            var result = await monitor.SetAsync(target, cancellationToken).ConfigureAwait(false);
            return result.Success ? (true, $"{target}%") : (false, result.Error ?? Strings.write_failed.CurrentValue);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"{monitor.Name}: 调节亮度失败：{ex.Message}");
            return (false, ex.Message);
        }
    }

    private void OnMonitorUpdated(DisplayMonitor monitor, bool written)
    {
        if (written)
        {
            var percent = monitor.Percent;
            var key = "brightness:" + monitor.Id;
            var text = percent.ToString(CultureInfo.InvariantCulture);
            try
            {
                if (_context.Storage.Get(key) != text)
                {
                    _context.Storage.Set(key, text);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Warn($"保存亮度记录失败：{ex.Message}");
            }
        }

        try
        {
            MonitorUpdated?.Invoke(monitor);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"通知亮度更新失败：{ex.Message}");
        }
    }

    private void OnMonitorError(DisplayMonitor monitor, string message)
    {
        try
        {
            MonitorError?.Invoke(monitor, message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"通知写入失败时出错：{ex.Message}");
        }
    }

    private void RaiseMonitorsChanged()
    {
        try
        {
            MonitorsChanged?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn($"通知显示器列表变化失败：{ex.Message}");
        }
    }

    private void OnSystemDisplayEvent(DisplayEventKind kind)
    {
        if (_disposed)
        {
            return;
        }

        var token = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await _eventGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (_disposed)
                    {
                        return;
                    }

                    // 显示器刚点亮或拓扑刚变化时，硬件需要一点时间才会重新响应 DDC/CI 查询。
                    // Right after power-on or a topology change the hardware needs a moment before it answers DDC/CI again.
                    var delay = kind switch
                    {
                        DisplayEventKind.DisplayTurnedOn => TimeSpan.FromSeconds(6),
                        DisplayEventKind.Resume => TimeSpan.FromMilliseconds(800),
                        _ => TimeSpan.FromMilliseconds(1200),
                    };
                    await Task.Delay(delay, token).ConfigureAwait(false);
                    await RefreshAsync(token).ConfigureAwait(false);
                    if (_restoreEnabled)
                    {
                        await RestoreSavedBrightnessAsync(token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _eventGate.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Warn($"处理显示事件失败：{ex.Message}");
            }
        });
    }

    private void DisposeAll(IEnumerable<DisplayMonitor> monitors)
    {
        foreach (var monitor in monitors)
        {
            try
            {
                monitor.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Warn($"释放显示器 {monitor.Name} 失败：{ex.Message}");
            }
        }
    }
}
