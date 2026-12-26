using System.Runtime.InteropServices;
using XTools.Contracts;
using static PowerDisplay.Services.NativeDisplay;
using PowerDisplay.Localization;

namespace PowerDisplay.Services;

/// <summary>
/// 一台支持亮度控制的物理显示器会话。
/// 参照 Rusty Twinkle Tray：优先使用 Dxva2 高层接口 GetMonitorBrightness / SetMonitorBrightness，不依赖能力串；
/// 同时探测 PowerDisplay 式的 VCP 0x10 底层接口，任一方失败时自动切换到另一方并记住可用的那个。
/// 同一显示器的所有 DDC 事务经 <see cref="_ioGate"/> 串行化，滑块写入由单一后台泵合并为最后一次请求。
/// A brightness session for one physical display. Following Rusty Twinkle Tray, the high-level Dxva2
/// API (GetMonitorBrightness / SetMonitorBrightness) is preferred and does not depend on the capability
/// string; the PowerDisplay-style raw VCP 0x10 path is probed as well, and failures switch to the other
/// path and remember the working one. DDC transactions are serialized by <see cref="_ioGate"/>, and
/// slider writes are coalesced to the latest request by one background pump.
/// </summary>
internal sealed class DisplayMonitor : IDisposable
{
    private readonly object _pendingLock = new();
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly IPluginLogger _log;
    private readonly Action<DisplayMonitor, bool> _onUpdated;
    private readonly Action<DisplayMonitor, string> _onError;

    private IntPtr _handle;
    private bool _highLevelAvailable;
    private uint _highLevelMinimum;
    private uint _highLevelMaximum;
    private bool _vcpAvailable;
    private uint _vcpMaximum;
    private bool _preferHighLevel;
    private Task? _writer;
    private int? _pendingPercent;
    private volatile bool _disposed;
    private int _percent;

    private DisplayMonitor(
        DisplayTarget target,
        bool highLevelAvailable,
        uint highLevelMinimum,
        uint highLevelMaximum,
        bool vcpAvailable,
        uint vcpMaximum,
        bool preferHighLevel,
        int percent,
        IPluginLogger log,
        Action<DisplayMonitor, bool> onUpdated,
        Action<DisplayMonitor, string> onError)
    {
        Id = target.Id;
        Name = target.Name;
        DevicePath = target.DevicePath;
        GdiDeviceName = target.GdiDeviceName;
        Number = target.Number;
        _handle = target.PhysicalHandle;
        _highLevelAvailable = highLevelAvailable;
        _highLevelMinimum = highLevelMinimum;
        _highLevelMaximum = highLevelMaximum;
        _vcpAvailable = vcpAvailable;
        _vcpMaximum = vcpMaximum;
        _preferHighLevel = preferHighLevel;
        _percent = percent;
        _log = log;
        _onUpdated = onUpdated;
        _onError = onError;
    }

    public string Id { get; }

    public string Name { get; }

    public string DevicePath { get; }

    public string GdiDeviceName { get; }

    public int Number { get; }

    /// <summary>当前亮度百分比（0-100）。</summary>
    public int Percent => Volatile.Read(ref _percent);

    /// <summary>当前优先使用的接口名，仅用于诊断与日志。</summary>
    public string Backend => _preferHighLevel ? "GetMonitorBrightness" : "VCP 0x10";

    private static string DisconnectedText => Strings.display_disconnected.CurrentValue;

    /// <summary>
    /// 探测一台物理显示器：分别尝试高层亮度接口与 VCP 0x10，至少一方可用才创建会话；失败时销毁句柄。
    /// Probes one physical display through both the high-level brightness API and VCP 0x10; a session is
    /// created only when at least one answers, and the handle is destroyed on failure.
    /// </summary>
    internal static DisplayMonitor? TryCreate(
        DisplayTarget target,
        IPluginLogger log,
        Action<DisplayMonitor, bool> onUpdated,
        Action<DisplayMonitor, string> onError,
        CancellationToken cancellationToken)
    {
        var handle = target.PhysicalHandle;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var highLevelAvailable = false;
            uint highLevelMinimum = 0;
            uint highLevelMaximum = 0;
            var highLevelPercent = -1;
            if (GetMonitorBrightness(handle, out var minimum, out var current, out var maximum) && maximum > minimum)
            {
                highLevelAvailable = true;
                highLevelMinimum = minimum;
                highLevelMaximum = maximum;
                highLevelPercent = ToPercent(current, minimum, maximum);
            }

            cancellationToken.ThrowIfCancellationRequested();

            var vcpAvailable = false;
            uint vcpMaximum = 0;
            var vcpPercent = -1;
            if (GetVCPFeatureAndVCPFeatureReply(handle, VcpBrightness, IntPtr.Zero, out var vcpCurrent, out var vcpMax) && vcpMax > 0)
            {
                vcpAvailable = true;
                vcpMaximum = vcpMax;
                vcpPercent = ToPercent(vcpCurrent, 0, vcpMax);
            }

            if (!highLevelAvailable && !vcpAvailable)
            {
                log.Debug($"{target.Name}: 没有可用的 DDC/CI 亮度接口，已忽略。");
                DestroyPhysicalMonitor(handle);
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var preferHighLevel = highLevelAvailable;
            var percent = preferHighLevel ? highLevelPercent : vcpPercent;
            var monitor = new DisplayMonitor(
                target,
                highLevelAvailable,
                highLevelMinimum,
                highLevelMaximum,
                vcpAvailable,
                vcpMaximum,
                preferHighLevel,
                percent,
                log,
                onUpdated,
                onError);
            log.Info($"{target.Name}: 已就绪（{monitor.Backend}，亮度 {percent}%，VCP 可用 {vcpAvailable}）。");
            return monitor;
        }
        catch (OperationCanceledException)
        {
            DestroyPhysicalMonitor(handle);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            log.Warn($"{target.Name}: 初始化 DDC/CI 失败：{ex.Message}");
            DestroyPhysicalMonitor(handle);
            return null;
        }
    }

    /// <summary>
    /// 从硬件重新读取亮度并把最新百分比返回给调用方（同时更新缓存并通知面板）；读取失败返回 null。
    /// Re-reads brightness from the hardware and returns the fresh percentage (updating the cache and
    /// notifying the panel); returns null when the read fails.
    /// </summary>
    public async Task<int?> RefreshValueAsync(CancellationToken cancellationToken)
    {
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        int? value;
        var changed = false;
        try
        {
            if (_disposed)
            {
                return null;
            }

            value = await Task.Run(() => TryRead(out var percent) ? (int?)percent : null, cancellationToken).ConfigureAwait(false);
            if (value is null)
            {
                return null;
            }

            if (Volatile.Read(ref _percent) != value.Value)
            {
                Volatile.Write(ref _percent, value.Value);
                changed = true;
            }
        }
        finally
        {
            _ioGate.Release();
        }

        if (changed && !_disposed)
        {
            _onUpdated(this, false);
        }

        return value;
    }

    /// <summary>写入亮度百分比并等待完成。优先使用当前接口，失败时用另一个接口重试。</summary>
    public async Task<MonitorWriteResult> SetAsync(int percent, CancellationToken cancellationToken)
    {
        percent = Math.Clamp(percent, 0, 100);
        await _ioGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        MonitorWriteResult result;
        try
        {
            if (_disposed)
            {
                return MonitorWriteResult.Fail(DisconnectedText);
            }

            result = await Task.Run(() => WriteCore(percent), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }

        if (result.Success && !_disposed)
        {
            _onUpdated(this, true);
        }

        return result;
    }

    /// <summary>
    /// 把亮度写入排入合并队列：后台泵总是写最后一次请求的值，拖动滑块不会把 DDC 总线塞满。
    /// Queues a brightness write into the coalescing pump so dragging a slider never floods the DDC bus.
    /// </summary>
    public void QueueSet(int percent)
    {
        if (_disposed)
        {
            return;
        }

        percent = Math.Clamp(percent, 0, 100);
        lock (_pendingLock)
        {
            if (_disposed)
            {
                return;
            }

            _pendingPercent = percent;
            if (_writer is null)
            {
                _writer = Task.Run(WriterLoopAsync);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_pendingLock)
        {
            _disposed = true;
            _pendingPercent = null;
        }

        // 等待正在进行的 DDC 事务结束再销毁句柄，避免把句柄从别的调用脚下抽走。
        // Wait for the in-flight DDC transaction before destroying the handle so it is never pulled from under a call.
        _ioGate.Wait();
        try
        {
            var handle = _handle;
            _handle = IntPtr.Zero;
            DestroyPhysicalMonitor(handle);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task WriterLoopAsync()
    {
        while (true)
        {
            int percent;
            lock (_pendingLock)
            {
                if (_disposed || _pendingPercent is null)
                {
                    _writer = null;
                    return;
                }

                percent = _pendingPercent.Value;
                _pendingPercent = null;
            }

            MonitorWriteResult result;
            try
            {
                result = await SetAsync(percent, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = MonitorWriteResult.Fail(ex.Message);
            }

            if (!result.Success && !_disposed)
            {
                _log.Warn($"{Name}: 亮度写入失败：{result.Error}");
                _onError(this, result.Error ?? string.Empty);
            }
        }
    }

    /// <summary>
    /// 在 <see cref="_ioGate"/> 内执行的写入：先试当前优先接口，失败后试另一个并切换偏好。
    /// Write executed under <see cref="_ioGate"/>: tries the preferred backend first, then the other one,
    /// switching the preference when the fallback succeeds.
    /// </summary>
    private MonitorWriteResult WriteCore(int percent)
    {
        var handle = _handle;
        var preferred = _preferHighLevel ? BrightnessBackend.HighLevel : BrightnessBackend.Vcp;
        if (TryWriteVia(preferred, percent))
        {
            CommitWrite(handle, percent);
            return MonitorWriteResult.Ok();
        }

        var firstError = Marshal.GetLastWin32Error();
        var alternate = preferred == BrightnessBackend.HighLevel ? BrightnessBackend.Vcp : BrightnessBackend.HighLevel;
        if (TryWriteVia(alternate, percent))
        {
            _log.Debug($"{Name}: {BackendName(preferred)} 写入失败，改用 {BackendName(alternate)}。");
            _preferHighLevel = alternate == BrightnessBackend.HighLevel;
            CommitWrite(handle, percent);
            return MonitorWriteResult.Ok();
        }

        var error = Marshal.GetLastWin32Error();
        if (error == 0)
        {
            error = firstError;
        }

        _log.Warn($"{Name}: 亮度写入失败（{BackendName(preferred)} 错误 {firstError}，{BackendName(alternate)} 错误 {error}）。");
        return MonitorWriteResult.Fail(string.Format(Strings.write_failed_error.CurrentValue, error));
    }

    private void CommitWrite(IntPtr handle, int percent)
    {
        // Rusty Twinkle Tray 在写入后调用 SaveCurrentMonitorSettings，让显示器把当前亮度落进非易失存储。
        // Rusty Twinkle Tray calls SaveCurrentMonitorSettings after a write so the display stores the level in NVRAM.
        SaveCurrentMonitorSettings(handle);
        Volatile.Write(ref _percent, percent);
    }

    /// <summary>在 <see cref="_ioGate"/> 内执行读取；优先接口失败时用另一个接口并切换偏好。</summary>
    private bool TryRead(out int percent)
    {
        var preferred = _preferHighLevel ? BrightnessBackend.HighLevel : BrightnessBackend.Vcp;
        if (TryReadVia(preferred, out percent))
        {
            return true;
        }

        var alternate = preferred == BrightnessBackend.HighLevel ? BrightnessBackend.Vcp : BrightnessBackend.HighLevel;
        if (TryReadVia(alternate, out percent))
        {
            _log.Debug($"{Name}: {BackendName(preferred)} 读取失败，改用 {BackendName(alternate)}。");
            _preferHighLevel = alternate == BrightnessBackend.HighLevel;
            return true;
        }

        return false;
    }

    private bool TryReadVia(BrightnessBackend backend, out int percent)
    {
        if (backend == BrightnessBackend.HighLevel)
        {
            if (_highLevelAvailable
                && GetMonitorBrightness(_handle, out var minimum, out var current, out var maximum)
                && maximum > minimum)
            {
                _highLevelMinimum = minimum;
                _highLevelMaximum = maximum;
                percent = ToPercent(current, minimum, maximum);
                return true;
            }

            percent = -1;
            return false;
        }

        if (_vcpAvailable
            && GetVCPFeatureAndVCPFeatureReply(_handle, VcpBrightness, IntPtr.Zero, out var vcpCurrent, out var vcpMax)
            && vcpMax > 0)
        {
            _vcpMaximum = vcpMax;
            percent = ToPercent(vcpCurrent, 0, vcpMax);
            return true;
        }

        percent = -1;
        return false;
    }

    private bool TryWriteVia(BrightnessBackend backend, int percent)
    {
        if (backend == BrightnessBackend.HighLevel)
        {
            return _highLevelAvailable && SetMonitorBrightness(_handle, FromPercent(percent, _highLevelMinimum, _highLevelMaximum));
        }

        return _vcpAvailable && SetVCPFeature(_handle, VcpBrightness, FromPercent(percent, 0, _vcpMaximum));
    }

    private static string BackendName(BrightnessBackend backend) =>
        backend == BrightnessBackend.HighLevel ? "GetMonitorBrightness" : "VCP 0x10";

    private static int ToPercent(uint current, uint minimum, uint maximum)
    {
        if (maximum <= minimum)
        {
            return 0;
        }

        var clamped = Math.Clamp(current, minimum, maximum);
        var percent = (int)Math.Round((clamped - minimum) * 100.0 / (maximum - minimum), MidpointRounding.AwayFromZero);
        return Math.Clamp(percent, 0, 100);
    }

    private static uint FromPercent(int percent, uint minimum, uint maximum)
    {
        if (maximum <= minimum)
        {
            return minimum;
        }

        var raw = minimum + Math.Round(Math.Clamp(percent, 0, 100) * (maximum - minimum) / 100.0, MidpointRounding.AwayFromZero);
        return (uint)Math.Clamp(raw, minimum, maximum);
    }
}
