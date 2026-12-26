using XTools.Contracts;
using Todo.Localization;

namespace Todo.Services;


/// <summary>展示给用户的提醒卡片。Revision 是展示时任务的修订号，用于拒绝过期窗口上的操作。</summary>
internal sealed record ReminderCard(Guid ItemId, string Title, DateTimeOffset RemindAtUtc, int Revision);

/// <summary>提醒展示替身接口：真实实现是独立 Avalonia 提醒窗口，探针用记录调用次数的替身。</summary>
internal interface IReminderNotifier : IAsyncDisposable
{
    /// <summary>展示或合并这些提醒卡片；失败时抛出异常，由调度器保持待提醒并在下一轮重试。</summary>
    Task ShowAsync(IReadOnlyList<ReminderCard> cards, CancellationToken cancellationToken);
}

/// <summary>
/// 插件级提醒调度器：后台加载数据后立即检查一次到期项，然后用单个 PeriodicTimer 每 15 秒串行检查。
/// 只依赖存储与通知替身，不持有命令、布局或初始化令牌；按当前 UTC 判断所有过期项，无需逐秒补跑。
/// </summary>
internal sealed class ReminderScheduler : IAsyncDisposable
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(15);

    private static string PersistenceWarningText =>
        Strings.scheduler_persist_warning.CurrentValue;

    private readonly TodoStore _store;
    private readonly IReminderNotifier _notifier;
    private readonly TimeProvider _timeProvider;
    private readonly IPluginLogger _log;
    private readonly CancellationTokenSource _cts;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly Dictionary<ReminderKey, DateTimeOffset> _pendingMarkers = new();

    private Task? _loopTask;
    private int _started;
    private int _disposed;
    private string? _persistenceWarning;

    public ReminderScheduler(
        TodoStore store,
        IReminderNotifier notifier,
        TimeProvider timeProvider,
        IPluginLogger log,
        CancellationToken lifetimeToken = default)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _cts = lifetimeToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken)
            : new CancellationTokenSource();
    }

    /// <summary>持久化提醒标记失败时更新为提示文字；恢复后变回 null。事件在调度线程触发，订阅者自行切回 UI 线程。</summary>
    public event Action? PersistenceWarningChanged;

    public string? PersistenceWarning => Volatile.Read(ref _persistenceWarning);

    internal int PendingMarkerCount
    {
        get
        {
            lock (_pendingMarkers)
            {
                return _pendingMarkers.Count;
            }
        }
    }

    internal Task? LoopTask => _loopTask;

    internal int CheckIntervalMs => (int)CheckInterval.TotalMilliseconds;

    /// <summary>启动后台循环：加载 → 立即检查 → 每 15 秒检查。立即返回，不阻塞初始化。</summary>
    public void Start()
    {
        ThrowIfDisposed();
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        _loopTask = Task.Run(RunLoopAsync);
    }

    /// <summary>直接执行一次检查。测试可主动推进假时钟后调用；真实循环每 15 秒调用一次，且在门内串行执行。</summary>
    public async Task CheckOnceAsync()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var token = _cts.Token;
        await _checkGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            await CheckCoreAsync(token).ConfigureAwait(false);
        }
        finally
        {
            _checkGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        var loop = _loopTask;
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.Warn($"提醒调度器停止时出现异常：{ex.GetType().Name}");
            }
        }

        _loopTask = null;
        _cts.Dispose();
        try
        {
            _checkGate.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunLoopAsync()
    {
        var token = _cts.Token;
        try
        {
            try
            {
                _store.Load(token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Warn($"待办数据后台加载失败：{ex.GetType().Name}");
            }

            // 加载完成立即检查到期项（启动、重载、休眠恢复后的补提醒都在这里统一处理）。
            try
            {
                await CheckOnceAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Warn($"加载后提醒检查失败：{ex.GetType().Name}");
            }

            using var timer = new PeriodicTimer(CheckInterval, _timeProvider);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await CheckOnceAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log.Warn($"定时提醒检查失败：{ex.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            _log.Error($"提醒调度循环异常终止：{ex.GetType().Name}");
        }
    }

    private async Task CheckCoreAsync(CancellationToken cancellationToken)
    {
        var snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow().ToUniversalTime();

        // 先清理已经不再对应原计划的去重键，再重试上次失败的标记落盘。
        PrunePendingMarkers(snapshot);
        RetryPendingMarkers(snapshot, cancellationToken);
        RecomputeWarning();

        snapshot = _store.Current;
        if (!snapshot.IsLoaded)
        {
            return;
        }

        // 只选择未完成、计划时间不晚于 now、尚未针对该计划时间通知过的项；
        // 按 (id, remindAtUtc) 去重合并，冷却恢复时的多条会合并成一次展示请求。
        var due = new List<TodoItem>();
        var seen = new HashSet<ReminderKey>();
        foreach (var item in snapshot.Items)
        {
            if (item.CompletedUtc is not null || item.RemindAtUtc is not { } remindAt || remindAt > now)
            {
                continue;
            }

            if (item.NotifiedForUtc is { } notified && notified.UtcTicks == remindAt.UtcTicks)
            {
                continue;
            }

            var key = ReminderKey.Create(item.Id, remindAt);
            if (!seen.Add(key) || IsPending(key))
            {
                continue;
            }

            due.Add(item);
        }

        if (due.Count == 0)
        {
            return;
        }

        due.Sort(static (left, right) =>
        {
            var compare = left.RemindAtUtc!.Value.UtcTicks.CompareTo(right.RemindAtUtc!.Value.UtcTicks);
            if (compare != 0)
            {
                return compare;
            }

            compare = left.CreatedUtc.UtcTicks.CompareTo(right.CreatedUtc.UtcTicks);
            if (compare != 0)
            {
                return compare;
            }

            return left.Id.CompareTo(right.Id);
        });

        // 展示前复查当前计划：期间被修改、完成或删除的直接丢弃。
        var latest = _store.Current;
        var cards = new List<ReminderCard>(due.Count);
        foreach (var item in due)
        {
            var current = latest.Find(item.Id);
            if (current is null ||
                current.CompletedUtc is not null ||
                current.RemindAtUtc is not { } currentRemind ||
                currentRemind.UtcTicks != item.RemindAtUtc!.Value.UtcTicks)
            {
                continue;
            }

            if (current.NotifiedForUtc is { } notified && notified.UtcTicks == currentRemind.UtcTicks)
            {
                continue;
            }

            if (IsPending(ReminderKey.Create(current.Id, currentRemind)))
            {
                continue;
            }

            cards.Add(new ReminderCard(current.Id, current.Title, currentRemind, current.Revision));
        }

        if (cards.Count == 0)
        {
            return;
        }

        try
        {
            await _notifier.ShowAsync(cards, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // 展示失败保持待提醒，下一轮（或下次检查）延迟重试。
            _log.Warn($"提醒展示失败：数量={cards.Count}，错误={ex.GetType().Name}");
            return;
        }

        _log.Info($"提醒已展示：数量={cards.Count}。");

        // 展示成功后按原计划条件写入 notifiedForUtc；先登记会话内去重键，写入失败时保持去重并稍后重试落盘。
        var failed = 0;
        foreach (var card in cards)
        {
            var key = ReminderKey.Create(card.ItemId, card.RemindAtUtc);
            AddPending(key, card.RemindAtUtc);
        }

        foreach (var card in cards)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = ReminderKey.Create(card.ItemId, card.RemindAtUtc);
            try
            {
                var result = _store.MarkNotified(card.ItemId, card.RemindAtUtc, cancellationToken);
                RemovePending(key);
                if (result == MarkNotifiedResult.Notified)
                {
                    _log.Info("提醒标记已保存：数量=1。");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (TodoStoreException ex)
            {
                failed++;
                _log.Warn($"提醒标记保存失败：错误={ex.Kind}/{ex.GetType().Name}。");
            }
            catch (Exception ex)
            {
                failed++;
                _log.Warn($"提醒标记保存失败：错误={ex.GetType().Name}。");
            }
        }

        if (failed > 0)
        {
            SetWarning(PersistenceWarningText);
        }
        else
        {
            RecomputeWarning();
        }
    }

    private void RetryPendingMarkers(TodoSnapshot snapshot, CancellationToken cancellationToken)
    {
        List<(ReminderKey Key, DateTimeOffset RemindAt)> pending;
        lock (_pendingMarkers)
        {
            if (_pendingMarkers.Count == 0)
            {
                return;
            }

            pending = _pendingMarkers.Select(static pair => (pair.Key, pair.Value)).ToList();
        }

        foreach (var (key, remindAt) in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = snapshot.Find(key.ItemId);
            if (item is null ||
                item.CompletedUtc is not null ||
                item.RemindAtUtc is not { } currentRemind ||
                currentRemind.UtcTicks != key.RemindTicks)
            {
                RemovePending(key);
                continue;
            }

            if (item.NotifiedForUtc is { } notified && notified.UtcTicks == currentRemind.UtcTicks)
            {
                RemovePending(key);
                continue;
            }

            try
            {
                _store.MarkNotified(key.ItemId, remindAt, cancellationToken);
                RemovePending(key);
                _log.Info("提醒状态重试保存成功：数量=1。");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (TodoStoreException ex)
            {
                _log.Warn($"提醒状态重试保存失败：错误={ex.Kind}/{ex.GetType().Name}。");
            }
            catch (Exception ex)
            {
                _log.Warn($"提醒状态重试保存失败：错误={ex.GetType().Name}。");
            }
        }
    }

    private void PrunePendingMarkers(TodoSnapshot snapshot)
    {
        List<ReminderKey> keys;
        lock (_pendingMarkers)
        {
            if (_pendingMarkers.Count == 0)
            {
                return;
            }

            keys = _pendingMarkers.Keys.ToList();
        }

        foreach (var key in keys)
        {
            var item = snapshot.Find(key.ItemId);
            if (item is null ||
                item.CompletedUtc is not null ||
                item.RemindAtUtc is not { } currentRemind ||
                currentRemind.UtcTicks != key.RemindTicks)
            {
                RemovePending(key);
                continue;
            }

            if (item.NotifiedForUtc is { } notified && notified.UtcTicks == currentRemind.UtcTicks)
            {
                RemovePending(key);
            }
        }
    }

    private void RecomputeWarning()
    {
        SetWarning(PendingMarkerCount > 0 ? PersistenceWarningText : null);
    }

    private void SetWarning(string? warning)
    {
        var previous = Interlocked.Exchange(ref _persistenceWarning, warning);
        if (!string.Equals(previous, warning, StringComparison.Ordinal))
        {
            try
            {
                PersistenceWarningChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.Warn($"提醒状态提示更新失败：{ex.GetType().Name}");
            }
        }
    }

    private bool IsPending(ReminderKey key)
    {
        lock (_pendingMarkers)
        {
            return _pendingMarkers.ContainsKey(key);
        }
    }

    private void AddPending(ReminderKey key, DateTimeOffset remindAt)
    {
        lock (_pendingMarkers)
        {
            _pendingMarkers[key] = remindAt;
        }
    }

    private void RemovePending(ReminderKey key)
    {
        lock (_pendingMarkers)
        {
            _pendingMarkers.Remove(key);
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ReminderScheduler));
        }
    }

    private readonly record struct ReminderKey(Guid ItemId, long RemindTicks)
    {
        public static ReminderKey Create(Guid id, DateTimeOffset remindAt) =>
            new(id, remindAt.UtcTicks);
    }
}
