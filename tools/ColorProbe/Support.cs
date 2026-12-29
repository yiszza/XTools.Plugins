using XTools.Contracts;
using Color.Capture;
using Color.Services;
using Color.Views;

namespace ColorProbe;

internal sealed class InlineDispatcher : IUiDispatcher
{
    public bool CheckAccess() => true;

    public void Post(Action action) => action();

    public Task InvokeAsync(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}

internal static class ColorUiQueue
{
    public static readonly int MainThreadId = Environment.CurrentManagedThreadId;
    public static readonly System.Collections.Concurrent.ConcurrentQueue<Action> Items = new();
}

internal sealed class ProbeDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Environment.CurrentManagedThreadId == ColorUiQueue.MainThreadId;
    public void Post(Action action) => ColorUiQueue.Items.Enqueue(action);
    public Task InvokeAsync(Action action)
    {
        if (CheckAccess()) { action(); return Task.CompletedTask; }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ColorUiQueue.Items.Enqueue(() => { try { action(); tcs.TrySetResult(); } catch (Exception ex) { tcs.TrySetException(ex); } });
        return tcs.Task;
    }
}

internal sealed class ProbePluginContext : IPluginContext
{
    private readonly ProbeStorage _storage;
    private readonly ProbeLogger _log = new();

    public ProbePluginContext(
        string pluginId,
        string pluginDirectory,
        IUiDispatcher? dispatcher = null,
        ProbeStorage? storage = null)
    {
        PluginId = pluginId;
        PluginDirectory = pluginDirectory;
        DataDirectory = Path.Combine(Path.GetTempPath(), "color-probe-data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
        _storage = storage ?? new ProbeStorage();
        Dispatcher = dispatcher ?? new InlineDispatcher();
    }

    public string PluginId { get; }

    public string PluginDirectory { get; }

    public string DataDirectory { get; }

    public IPluginStorage Storage => _storage;

    public IPluginLogger Log => _log;

    public IUiDispatcher Dispatcher { get; }

    public Version HostVersion => new(1, 0, 0);

    public IReadOnlyList<string> LogMessages => _log.Messages;

    public ProbeStorage RawStorage => _storage;
}

internal sealed class ProbeStorage : IPluginStorage
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

    public void Set(string key, string? value)
    {
        if (value is null)
        {
            _values.Remove(key);
        }
        else
        {
            _values[key] = value;
        }
    }

    public bool Remove(string key) => _values.Remove(key);

    public IReadOnlyDictionary<string, string> GetAll() => new Dictionary<string, string>(_values, StringComparer.Ordinal);
}

internal sealed class ProbeLogger : IPluginLogger
{
    private readonly object _gate = new();
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_gate)
            {
                return _messages.ToArray();
            }
        }
    }

    public void Debug(string message)
    {
        lock (_gate)
        {
            _messages.Add("[DBG] " + message);
        }
    }

    public void Info(string message)
    {
        lock (_gate)
        {
            _messages.Add("[INF] " + message);
        }
    }

    public void Warn(string message)
    {
        lock (_gate)
        {
            _messages.Add("[WRN] " + message);
        }
    }

    public void Error(string message, Exception? exception = null)
    {
        lock (_gate)
        {
            _messages.Add("[ERR] " + message);
        }
    }
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    private readonly CancellationTokenSource _cts = new();

    public ProbeLayoutContext(IPluginContext plugin, IUiDispatcher dispatcher, string commandId = "palette")
    {
        Plugin = plugin;
        Dispatcher = dispatcher;
        CommandId = commandId;
    }

    public IPluginContext Plugin { get; }

    public string CommandId { get; }

    public CancellationToken CancellationToken => _cts.Token;

    public IUiDispatcher Dispatcher { get; }

    public CommandAction? CloseAction { get; private set; }

    public int CloseCount { get; private set; }

    public void Close(CommandAction action)
    {
        CloseCount++;
        CloseAction = action;
    }

    public void Cancel()
    {
        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

/// <summary>
/// 可失败、可脚本化的剪贴板替身：用于验证取色会话确认、重试与取消路径。
/// Scriptable, fallible clipboard stand-in for verifying confirm, retry and cancel paths of the picker session.
/// </summary>
internal sealed class FakePickerInteraction : IPickerInteraction
{
    private readonly object _gate = new();
    private readonly Queue<PickerChoice> _choices = new();
    private readonly Queue<Func<string, CancellationToken, Task<bool>>> _writes = new();

    public List<string> AttemptedTexts { get; } = new();

    public List<string> WrittenTexts { get; } = new();

    public int CopyFailedNotifications { get; private set; }

    public int NextChoiceCalls { get; private set; }

    public bool Disposed { get; private set; }

    public int DisposeCount { get; private set; }

    public TaskCompletionSource? WaitingSignal { get; private set; }

    public void EnqueueChoice(PickerChoice choice)
    {
        lock (_gate)
        {
            _choices.Enqueue(choice);
        }
    }

    public void EnqueueWrite(Func<string, CancellationToken, Task<bool>> write)
    {
        lock (_gate)
        {
            _writes.Enqueue(write);
        }
    }

    public Task<PickerChoice> NextChoiceAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            NextChoiceCalls++;
            if (_choices.Count > 0)
            {
                return Task.FromResult(_choices.Dequeue());
            }

            WaitingSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return WaitForeverAsync(cancellationToken);
    }

    private static async Task<PickerChoice> WaitForeverAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException("不可达");
    }

    public async Task<bool> TryWriteClipboardAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Func<string, CancellationToken, Task<bool>>? write = null;
        lock (_gate)
        {
            AttemptedTexts.Add(text);
            if (_writes.Count > 0)
            {
                write = _writes.Dequeue();
            }
        }

        var success = write is null
            ? true
            : await write(text, cancellationToken).ConfigureAwait(false);
        if (success)
        {
            lock (_gate)
            {
                WrittenTexts.Add(text);
            }
        }

        return success;
    }

    public Task NotifyCopyFailedAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            CopyFailedNotifications++;
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            Disposed = true;
            DisposeCount++;
            WaitingSignal?.TrySetResult();
        }

        return ValueTask.CompletedTask;
    }
}

internal sealed class FakePickerPresenter : IPickerPresenter
{
    private readonly object _gate = new();
    private TaskCompletionSource? _shown;

    public FakePickerInteraction Interaction { get; set; } = new();

    public int ShowCount { get; private set; }

    public DesktopSnapshot? LastSnapshot { get; private set; }

    public PhysicalPoint LastCursor { get; private set; }

    public Exception? ShowException { get; set; }

    public Task ShownTask
    {
        get
        {
            lock (_gate)
            {
                _shown ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return _shown.Task;
            }
        }
    }

    public Task<IPickerInteraction> ShowAsync(
        DesktopSnapshot snapshot,
        PhysicalPoint cursor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ShowException is not null)
        {
            throw ShowException;
        }

        lock (_gate)
        {
            ShowCount++;
            LastSnapshot = snapshot;
            LastCursor = cursor;
            _shown ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _shown.TrySetResult();
        }

        return Task.FromResult<IPickerInteraction>(Interaction);
    }
}

internal static class TestWait
{
    public static async Task<bool> UntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return true;
            }

            await Task.Delay(10).ConfigureAwait(false);
        }

        return predicate();
    }
}

internal static class TestFrames
{
    public static DesktopFrame SolidFrame(int left, int top, int width, int height, byte r, byte g, byte b, int padding = 0, double scale = 1.0)
    {
        var stride = (width * 4) + padding;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * stride) + (x * 4);
                pixels[index] = b;
                pixels[index + 1] = g;
                pixels[index + 2] = r;
                pixels[index + 3] = 0xFF;
            }

            for (var p = width * 4; p < stride; p++)
            {
                pixels[(y * stride) + p] = 0xFF; // 填充字节，不应影响取样
            }
        }

        return new DesktopFrame(new System.Drawing.Rectangle(left, top, width, height), width, height, stride, pixels, scale);
    }

    public static DesktopFrame FrameWithPixel(int left, int top, int width, int height, int localX, int localY, RgbColor color, int padding = 0)
    {
        var stride = (width * 4) + padding;
        var pixels = new byte[stride * height];
        var index = (localY * stride) + (localX * 4);
        pixels[index] = color.B;
        pixels[index + 1] = color.G;
        pixels[index + 2] = color.R;
        pixels[index + 3] = 0x7F; // alpha 应被忽略
        return new DesktopFrame(new System.Drawing.Rectangle(left, top, width, height), width, height, stride, pixels);
    }
}
