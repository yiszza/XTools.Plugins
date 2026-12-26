using Avalonia.Threading;
using XTools.Contracts;
using Todo.Services;

namespace TodoProbe;

internal sealed class FakeTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private DateTimeOffset _utcNow;
    private readonly TimeZoneInfo _zone;

    public FakeTimeProvider(DateTimeOffset utcNow, TimeZoneInfo? zone = null)
    {
        _utcNow = utcNow.ToUniversalTime();
        _zone = zone ?? ProbeTimeZones.UtcPlus8;
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
        {
            return _utcNow;
        }
    }

    public override TimeZoneInfo LocalTimeZone => _zone;

    public void Advance(TimeSpan by)
    {
        lock (_sync)
        {
            _utcNow = _utcNow.Add(by);
        }
    }

    public void SetUtcNow(DateTimeOffset utc)
    {
        lock (_sync)
        {
            _utcNow = utc.ToUniversalTime();
        }
    }

    public static FakeTimeProvider FixedAtLocal(int year, int month, int day, int hour, int minute, int second = 0, TimeZoneInfo? zone = null)
    {
        var tz = zone ?? ProbeTimeZones.UtcPlus8;
        var local = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        var offset = tz.GetUtcOffset(local);
        return new FakeTimeProvider(new DateTimeOffset(local, offset).ToUniversalTime(), tz);
    }
}

internal static class ProbeTimeZones
{
    public static TimeZoneInfo UtcPlus8 { get; } = TimeZoneInfo.CreateCustomTimeZone(
        "Probe-UTC+08",
        TimeSpan.FromHours(8),
        "UTC+8",
        "UTC+8");

    /// <summary>带美式夏令时的测试时区：3 月第二个星期日 02:00 起 +1，11 月第一个星期日 02:00 止。</summary>
    public static TimeZoneInfo Dst { get; } = CreateDstZone();

    private static TimeZoneInfo CreateDstZone()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            start,
            end);
        return TimeZoneInfo.CreateCustomTimeZone(
            "Probe-DST",
            TimeSpan.FromHours(-8),
            "Probe DST",
            "Probe Standard",
            "Probe Daylight",
            [rule],
            disableDaylightSavingTime: false);
    }
}

internal sealed class RecordingNotifier : IReminderNotifier
{
    private readonly object _sync = new();
    private readonly List<IReadOnlyList<ReminderCard>> _calls = new();

    public Func<IReadOnlyList<ReminderCard>, CancellationToken, Task>? OnShow { get; set; }

    public Exception? ShowFailure { get; set; }

    public int CallCount
    {
        get
        {
            lock (_sync)
            {
                return _calls.Count;
            }
        }
    }

    public IReadOnlyList<IReadOnlyList<ReminderCard>> Calls
    {
        get
        {
            lock (_sync)
            {
                return _calls.Select(static c => (IReadOnlyList<ReminderCard>)c.ToArray()).ToArray();
            }
        }
    }

    public async Task ShowAsync(IReadOnlyList<ReminderCard> cards, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            _calls.Add(cards.Select(static c => c with { }).ToArray());
        }

        if (OnShow is not null)
        {
            await OnShow(cards, cancellationToken).ConfigureAwait(false);
        }

        if (ShowFailure is not null)
        {
            throw ShowFailure;
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class ProbeLogger : IPluginLogger
{
    private readonly object _sync = new();
    private readonly List<string> _messages = new();

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_sync)
            {
                return _messages.ToArray();
            }
        }
    }

    public void Debug(string message) => Add("DEBUG", message);

    public void Info(string message) => Add("INFO", message);

    public void Warn(string message) => Add("WARN", message);

    public void Error(string message, Exception? exception = null) =>
        Add("ERROR", exception is null ? message : message + " " + exception.GetType().Name);

    private void Add(string level, string message)
    {
        lock (_sync)
        {
            _messages.Add(level + " " + message);
        }
    }
}

internal sealed class ProbeStorage : IPluginStorage
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string? Get(string key)
    {
        lock (_values)
        {
            return _values.TryGetValue(key, out var value) ? value : null;
        }
    }

    public void Set(string key, string? value)
    {
        lock (_values)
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
    }

    public bool Remove(string key)
    {
        lock (_values)
        {
            return _values.Remove(key);
        }
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        lock (_values)
        {
            return new Dictionary<string, string>(_values, StringComparer.Ordinal);
        }
    }
}

internal sealed class ProbeDispatcher : IUiDispatcher
{
    public bool CheckAccess() => Dispatcher.UIThread.CheckAccess();

    public void Post(Action action) => Dispatcher.UIThread.Post(action);

    public Task InvokeAsync(Action action) => Dispatcher.UIThread.InvokeAsync(action).GetTask();
}

internal sealed class ProbePluginContext : IPluginContext
{
    public ProbePluginContext(string pluginId, string pluginDirectory, string? dataDirectory = null, IUiDispatcher? dispatcher = null)
    {
        PluginId = pluginId;
        PluginDirectory = pluginDirectory;
        DataDirectory = dataDirectory ?? pluginDirectory;
        Dispatcher = dispatcher ?? new ProbeDispatcher();
    }

    public string PluginId { get; }

    public string PluginDirectory { get; }

    public string DataDirectory { get; }

    public IPluginStorage Storage { get; } = new ProbeStorage();

    public IPluginLogger Log { get; } = new ProbeLogger();

    public Version HostVersion { get; } = new(1, 0, 0);

    public IUiDispatcher Dispatcher { get; }
}

internal sealed class ProbeLayoutContext : ILayoutContext
{
    private readonly CancellationTokenSource _cts = new();

    public ProbeLayoutContext(IPluginContext plugin, IUiDispatcher dispatcher, string commandId = "tasks")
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

    public void Close(CommandAction action) => CloseAction = action;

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

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory(string prefix = "todo-probe-")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string FilePath => System.IO.Path.Combine(Path, TodoStore.FileName);

    public string BackupPath => System.IO.Path.Combine(Path, TodoStore.BackupFileName);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                foreach (var file in Directory.GetFiles(Path))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    catch (Exception)
                    {
                    }
                }

                Directory.Delete(Path, recursive: true);
            }
        }
        catch (Exception)
        {
        }
    }
}
