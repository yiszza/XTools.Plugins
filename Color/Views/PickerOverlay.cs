using XTools.Contracts;
using Color.Capture;
using Color.Services;

namespace Color.Views;

internal interface IPickerOverlayWindowHandle
{
    DesktopFrame Frame { get; }
    bool IsOpen { get; }
    void Show();
    void Activate();
    void FocusForInput();
    void UpdateMagnifier(bool visible, DesktopFrame frame, int sampleX, int sampleY);
    void SetFailureVisible(bool visible);
    Task<bool> WriteTextAsync(string text, CancellationToken cancellationToken);
    void DetachAndDispose();
}


/// <summary>取色会话的一次用户选择：确认（带颜色）或取消。</summary>
internal readonly record struct PickerChoice(bool Confirmed, RgbColor Color);

/// <summary>
/// 一次取色覆盖层交互：等待确认 / 取消、用覆盖窗的 Avalonia Clipboard 写纯文本、失败后显示可重试提示并等待下一次选择。
/// One picker overlay interaction: waits for confirm/cancel, writes plain text through the overlay's Avalonia clipboard,
/// shows a retryable prompt on failure, and waits for the next choice.
/// </summary>
internal interface IPickerInteraction : IAsyncDisposable
{
    Task<PickerChoice> NextChoiceAsync(CancellationToken cancellationToken);

    Task<bool> TryWriteClipboardAsync(string text, CancellationToken cancellationToken);

    Task NotifyCopyFailedAsync(CancellationToken cancellationToken);
}

/// <summary>为一次抓取快照创建每屏覆盖窗的展示器；测试可替换为替身。</summary>
internal interface IPickerPresenter
{
    Task<IPickerInteraction> ShowAsync(DesktopSnapshot snapshot, PhysicalPoint cursor, CancellationToken cancellationToken);
}

/// <summary>
/// 真实覆盖层展示器：经宿主 Dispatcher 在 UI 线程为每台显示器创建无边框置顶窗口。
/// Real overlay presenter: creates a borderless topmost window per monitor on the UI thread through the host dispatcher.
/// </summary>
internal sealed class PickerOverlayPresenter : IPickerPresenter
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IPluginLogger _log;

    public PickerOverlayPresenter(IUiDispatcher dispatcher, IPluginLogger log)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<IPickerInteraction> ShowAsync(
        DesktopSnapshot snapshot,
        PhysicalPoint cursor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var interaction = new PickerOverlayInteraction(snapshot, cursor, _dispatcher, _log);
        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                interaction.CreateWindows();
            }).ConfigureAwait(false);
            return interaction;
        }
        catch
        {
            await interaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>
/// 多屏覆盖窗控制器：共享采样点、确认 / 取消互斥、剪贴板写入与失败提示。
/// Multi-monitor overlay controller: shared sample point, mutually exclusive confirm/cancel, clipboard writes and failure prompt.
/// </summary>
internal sealed class PickerOverlayInteraction : IPickerInteraction
{
    private const int StateIdle = 0;
    private const int StateConfirming = 1;
    private const int StateFinished = 2;

    private readonly DesktopSnapshot _snapshot;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPluginLogger _log;
    private readonly List<IPickerOverlayWindowHandle> _windows = [];
    private readonly object _gate = new();

    private TaskCompletionSource<PickerChoice>? _pending;
    private int _state = StateIdle;
    private DesktopFrame _sampleFrame;
    private int _sampleX;
    private int _sampleY;
    private bool _disposed;

    public PickerOverlayInteraction(
        DesktopSnapshot snapshot,
        PhysicalPoint cursor,
        IUiDispatcher dispatcher,
        IPluginLogger log)
    {
        _snapshot = snapshot;
        _dispatcher = dispatcher;
        _log = log;
        if (snapshot.TryFindFrame(cursor.X, cursor.Y, out var frame) && frame is not null)
        {
            _sampleFrame = frame;
            _sampleX = cursor.X;
            _sampleY = cursor.Y;
        }
        else
        {
            // 光标落在显示器空隙或屏外时退回第一台显示器的可见位置。
            _sampleFrame = snapshot.Frames[0];
            _sampleX = Math.Clamp(cursor.X, _sampleFrame.Left, _sampleFrame.Right - 1);
            _sampleY = Math.Clamp(cursor.Y, _sampleFrame.Top, _sampleFrame.Bottom - 1);
        }
    }

    public int WindowCount => _windows.Count;
    internal Func<DesktopFrame, PickerOverlayInteraction, IPickerOverlayWindowHandle>? WindowFactory { get; set; }
    public int OpenWindowCount => _windows.Count(w => w.IsOpen);

    /// <summary>在 UI 线程创建并显示所有覆盖窗。</summary>
    public void CreateWindows()
    {
        try
        {
            foreach (var frame in _snapshot.Frames)
            {
                var window = WindowFactory?.Invoke(frame, this) ?? new PickerOverlayWindow(frame, this);
                _windows.Add(window);
            }

            foreach (var window in _windows)
            {
                window.Show();
            }

            ApplySampleToWindows();
            var active = FindWindowFor(_sampleFrame);
            active?.Activate();
            active?.FocusForInput();
        }
        catch
        {
            CloseWindowsOnUiThread();
            throw;
        }
    }

    public Task<PickerChoice> NextChoiceAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<PickerChoice> tcs;
        lock (_gate)
        {
            if (_disposed || _state == StateFinished)
            {
                return Task.FromCanceled<PickerChoice>(
                    cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true));
            }

            tcs = new TaskCompletionSource<PickerChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = tcs;
        }

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        }

        return tcs.Task;
    }

    public async Task<bool> TryWriteClipboardAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? writeTask = null;
        await _dispatcher.InvokeAsync(() =>
        {
            var window = FindWindowFor(_sampleFrame);
            writeTask = window is null ? null : window.WriteTextAsync(text, cancellationToken);
            tcs.TrySetResult(true);
        }).ConfigureAwait(false);
        _ = tcs.Task;
        if (writeTask is null) return false;
        using var registration = cancellationToken.Register(() => { });
        try { return await writeTask.ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { _log.Warn($"写入剪贴板失败：{ex.GetType().Name}"); return false; }
    }

    public async Task NotifyCopyFailedAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            lock (_gate)
            {
                if (_state == StateConfirming)
                {
                    _state = StateIdle;
                }
            }

            foreach (var window in _windows)
            {
                window.SetFailureVisible(true);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>由覆盖窗指针移动调用（UI 线程）。</summary>
    public void HandlePointerMoved(DesktopFrame frame, double dipX, double dipY)
    {
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }
        }

        var global = ToGlobal(frame, dipX, dipY);
        UpdateSample(global.X, global.Y);
    }

    /// <summary>由覆盖窗指针按下调用（UI 线程）。</summary>
    public void HandlePointerPressed(DesktopFrame frame, double dipX, double dipY, bool rightButton, bool leftButton)
    {
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }
        }

        var global = ToGlobal(frame, dipX, dipY);
        UpdateSample(global.X, global.Y);
        if (rightButton)
        {
            Cancel();
        }
        else if (leftButton)
        {
            Confirm();
        }
    }

    /// <summary>由覆盖窗键盘事件调用（UI 线程）。</summary>
    public void HandleKey(string key)
    {
        lock (_gate)
        {
            if (_state != StateIdle || _disposed) return;
        }

        switch (key)
        {
            case "Escape": Cancel(); break;
            case "Enter": Confirm(); break;
            case "Left" or "ArrowLeft": StepSample(-1, 0); break;
            case "Right" or "ArrowRight": StepSample(1, 0); break;
            case "Up" or "ArrowUp": StepSample(0, -1); break;
            case "Down" or "ArrowDown": StepSample(0, 1); break;
        }
    }

    private void StepSample(int dx, int dy)
    {
        var next = PickerGeometry.MoveSample(_sampleFrame, _sampleX, _sampleY, dx, dy);
        UpdateSample(next.X, next.Y);
    }

    private void UpdateSample(int globalX, int globalY)
    {
        if (!_snapshot.TryFindFrame(globalX, globalY, out var frame) || frame is null)
        {
            return;
        }

        _sampleFrame = frame;
        _sampleX = globalX;
        _sampleY = globalY;
        ApplySampleToWindows();
    }

    private void ApplySampleToWindows()
    {
        foreach (var window in _windows)
        {
            var active = ReferenceEquals(window.Frame, _sampleFrame);
            window.UpdateMagnifier(active, _sampleFrame, _sampleX, _sampleY);
        }
    }

    private void Confirm()
    {
        TaskCompletionSource<PickerChoice>? pending;
        PickerChoice choice;
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }

            if (!_snapshot.TrySample(_sampleX, _sampleY, out var color))
            {
                return;
            }

            _state = StateConfirming;
            pending = _pending;
            _pending = null;
            choice = new PickerChoice(true, color);
        }

        foreach (var window in _windows)
        {
            window.SetFailureVisible(false);
        }

        pending?.TrySetResult(choice);
    }

    private void Cancel()
    {
        TaskCompletionSource<PickerChoice>? pending;
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }

            _state = StateFinished;
            pending = _pending;
            _pending = null;
        }

        pending?.TrySetResult(new PickerChoice(false, default));
    }

    private static PhysicalPoint ToGlobal(DesktopFrame frame, double dipX, double dipY)
    {
        var scale = frame.Scale;
        var x = frame.Left + (int)Math.Floor(dipX * scale);
        var y = frame.Top + (int)Math.Floor(dipY * scale);
        return new PhysicalPoint(
            Math.Clamp(x, frame.Left, frame.Right - 1),
            Math.Clamp(y, frame.Top, frame.Bottom - 1));
    }

    private IPickerOverlayWindowHandle? FindWindowFor(DesktopFrame frame)
    {
        foreach (var window in _windows)
        {
            if (ReferenceEquals(window.Frame, frame))
            {
                return window;
            }
        }

        return _windows.Count > 0 ? _windows[0] : null;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        TaskCompletionSource<PickerChoice>? pending;
        lock (_gate)
        {
            _state = StateFinished;
            pending = _pending;
            _pending = null;
        }

        pending?.TrySetCanceled();

        if (_dispatcher.CheckAccess())
        {
            CloseWindowsOnUiThread();
        }
        else
        {
            try
            {
                _dispatcher.InvokeAsync(CloseWindowsOnUiThread).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _log.Warn($"关闭取色覆盖窗失败：{ex.GetType().Name}");
            }
        }

        return ValueTask.CompletedTask;
    }

    private void CloseWindowsOnUiThread()
    {
        var windows = _windows.ToArray();
        _windows.Clear();
        foreach (var window in windows)
        {
            try
            {
                window.DetachAndDispose();
            }
            catch (Exception ex)
            {
                _log.Debug($"释放取色覆盖窗失败：{ex.GetType().Name}");
            }
        }
    }
}
