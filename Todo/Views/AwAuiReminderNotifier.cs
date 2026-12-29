using XTools.Contracts;
using Todo.Services;
using Todo.Localization;

namespace Todo.Views;

/// <summary>
/// 基于 AwAUI 独立提醒窗口的真实通知实现。始终通过宿主 Dispatcher 在 UI 线程创建与更新窗口；
/// 订阅存储变更以撤下已完成、已删除或改了提醒时间的旧卡片，并在释放时关闭窗口、解绑全部订阅。
/// </summary>
internal sealed class AwAuiReminderNotifier : IReminderNotifier
{
    private readonly TodoStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly IPluginLogger _log;
    private readonly IUiDispatcher _dispatcher;
    private readonly CancellationToken _lifetimeToken;
    private readonly Dictionary<ReminderCardKey, Entry> _entries = new();
    private IReminderWindowHandle? _window;
    private int _disposed;

    public AwAuiReminderNotifier(
        IPluginContext context,
        TodoStore store,
        TimeProvider timeProvider,
        CancellationToken lifetimeToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _log = context.Log;
        _dispatcher = context.Dispatcher;
        _lifetimeToken = lifetimeToken;
        _store.Changed += OnStoreChanged;
    }

    /// <summary>当前提醒窗口；探针通过它断言窗口数量、卡片与按钮结果。</summary>
    internal IReminderWindowHandle? ActiveWindow => Volatile.Read(ref _window);
    internal Func<ReminderWindowCallbacks, IReminderWindowHandle>? WindowFactory { get; set; }

    internal int EntryCount => _entries.Count;

    public async Task ShowAsync(IReadOnlyList<ReminderCard> cards, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cards);
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new OperationCanceledException(Strings.reminder_component_disposed.CurrentValue);
        }

        if (cards.Count == 0)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (_dispatcher.CheckAccess())
        {
            ShowOnUi(cards, cancellationToken);
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new OperationCanceledException(Strings.reminder_component_disposed.CurrentValue);
            }

            ShowOnUi(cards, cancellationToken);
        }).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _store.Changed -= OnStoreChanged;
        if (Volatile.Read(ref _window) is null)
        {
            _entries.Clear();
            return;
        }

        try
        {
            if (_dispatcher.CheckAccess())
            {
                CloseAllOnUi();
            }
            else
            {
                await _dispatcher.InvokeAsync(CloseAllOnUi).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"关闭提醒窗口失败：{ex.GetType().Name}");
        }
    }

    private void ShowOnUi(IReadOnlyList<ReminderCard> cards, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new OperationCanceledException(Strings.reminder_component_disposed.CurrentValue);
        }

        try
        {
            if (_window is null || _window.IsClosed)
            {
                CreateWindowOnUi();
            }

            var window = _window!;
            foreach (var card in cards)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
                if (_entries.TryGetValue(key, out var existing))
                {
                    if (existing.Revision != card.Revision || !string.Equals(existing.Title, card.Title, StringComparison.Ordinal))
                    {
                        existing.Revision = card.Revision;
                        existing.Title = card.Title;
                        window.UpdateCard(card);
                    }

                    continue;
                }

                window.AddCard(card);
                _entries[key] = new Entry
                {
                    ItemId = card.ItemId,
                    RemindAtUtc = card.RemindAtUtc,
                    Revision = card.Revision,
                    Title = card.Title,
                };
            }

            window.RefreshNow();
            if (!window.IsVisible)
            {
                window.Show();
            }

            window.PositionBottomRight();
        }
        catch
        {
            // 展示失败时撤下本轮已创建的窗口与卡片，调度器会保持待提醒并在下一轮重试。
            CloseAllOnUi();
            throw;
        }
    }

    private void CreateWindowOnUi()
    {
        var callbacks = new ReminderWindowCallbacks(HandleCompleteAsync, HandleSnoozeAsync, HandleDismiss);
        var window = WindowFactory?.Invoke(callbacks)
            ?? new ReminderWindow(_timeProvider, callbacks.Complete, callbacks.Snooze, callbacks.Dismiss);
        window.Closed += OnWindowClosed;
        _window = window;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_window is not null)
        {
            _window.Closed -= OnWindowClosed;
        }

        _window = null;
        _entries.Clear();
    }

    private void OnStoreChanged(TodoSnapshot snapshot)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        if (Volatile.Read(ref _window) is null)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            PruneOnUi();
            return;
        }

        try
        {
            _dispatcher.Post(() =>
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                PruneOnUi();
            });
        }
        catch (Exception ex)
        {
            _log.Warn($"投递提醒窗刷新失败：{ex.GetType().Name}");
        }
    }

    private void PruneOnUi()
    {
        var window = _window;
        if (window is null || window.IsClosed)
        {
            _entries.Clear();
            return;
        }

        var latest = _store.Current;
        foreach (var pair in _entries.ToArray())
        {
            var key = pair.Key;
            var entry = pair.Value;
            var item = latest.Find(entry.ItemId);
            if (item is null ||
                item.CompletedUtc is not null ||
                item.RemindAtUtc is not { } remindAt ||
                remindAt.UtcTicks != entry.RemindAtUtc.UtcTicks)
            {
                RemoveEntryOnUi(key, closeIfEmpty: true);
                continue;
            }

            if (entry.Revision != item.Revision || !string.Equals(entry.Title, item.Title, StringComparison.Ordinal))
            {
                entry.Revision = item.Revision;
                entry.Title = item.Title;
                window.UpdateCard(new ReminderCard(item.Id, item.Title, remindAt, item.Revision));
            }
        }

        window.RefreshNow();
    }

    private async Task HandleCompleteAsync(ReminderCard card)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        if (!_entries.TryGetValue(key, out var entry) || entry.Busy)
        {
            return;
        }

        SetBusyOnUi(key, entry, true);
        try
        {
            var item = await Task.Run(() => _store.Complete(card.ItemId, entry.Revision, _lifetimeToken));
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _log.Info("提醒窗口：任务已完成。");
            RemoveEntryOnUi(key, closeIfEmpty: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ShowFailureOnUi(key, entry, ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound
                ? Strings.task_modified_check_list.CurrentValue
                : ex.Message);
        }
        catch (Exception ex)
        {
            _log.Warn($"提醒窗口完成任务失败：{ex.GetType().Name}");
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ShowFailureOnUi(key, entry, Strings.operation_failed_retry.CurrentValue);
        }
    }

    private async Task HandleSnoozeAsync(ReminderCard card)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        if (!_entries.TryGetValue(key, out var entry) || entry.Busy)
        {
            return;
        }

        SetBusyOnUi(key, entry, true);
        try
        {
            await Task.Run(() => _store.Snooze(card.ItemId, entry.Revision, _lifetimeToken));
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _log.Info("提醒窗口：已稍后提醒 10 分钟。");
            RemoveEntryOnUi(key, closeIfEmpty: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (TodoStoreException ex)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ShowFailureOnUi(key, entry, ex.Kind is TodoStoreError.Stale or TodoStoreError.NotFound
                ? Strings.task_modified_check_list.CurrentValue
                : ex.Message);
        }
        catch (Exception ex)
        {
            _log.Warn($"提醒窗口稍后提醒失败：{ex.GetType().Name}");
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            ShowFailureOnUi(key, entry, Strings.operation_failed_retry.CurrentValue);
        }
    }

    private void HandleDismiss(ReminderCard card)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        if (!_entries.TryGetValue(key, out var entry) || entry.Busy)
        {
            return;
        }

        // 关闭仅表示已看到：不修改任务，也不清除 notifiedForUtc。
        RemoveEntryOnUi(key, closeIfEmpty: true);
    }

    private void SetBusyOnUi(ReminderCardKey key, Entry entry, bool busy)
    {
        entry.Busy = busy;
        var window = _window;
        if (window is null || window.IsClosed)
        {
            return;
        }

        window.SetCardBusy(key, busy);
        if (busy)
        {
            window.SetCardError(key, null);
        }
    }

    private void ShowFailureOnUi(ReminderCardKey key, Entry entry, string message)
    {
        entry.Busy = false;
        var window = _window;
        if (window is null || window.IsClosed || !_entries.ContainsKey(key))
        {
            return;
        }

        window.SetCardBusy(key, false);
        window.SetCardError(key, message);
    }

    private void RemoveEntryOnUi(ReminderCardKey key, bool closeIfEmpty)
    {
        _entries.Remove(key);
        var window = _window;
        if (window is null || window.IsClosed)
        {
            return;
        }

        var remaining = window.RemoveCard(key);
        if (remaining == 0 && closeIfEmpty)
        {
            CloseWindowOnUi();
        }
    }

    private void CloseWindowOnUi()
    {
        var window = _window;
        if (window is not null)
        {
            window.Closed -= OnWindowClosed;
            _window = null;
            window.CloseForGood();
        }

        _entries.Clear();
    }

    private void CloseAllOnUi()
    {
        CloseWindowOnUi();
    }

    private sealed class Entry
    {
        public required Guid ItemId { get; init; }

        public required DateTimeOffset RemindAtUtc { get; init; }

        public required int Revision { get; set; }

        public required string Title { get; set; }

        public bool Busy { get; set; }
    }
}
