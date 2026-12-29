using System.Globalization;
using AwAUI.Platform;
using AwAUI.UI;
using Todo.Localization;
using Todo.Services;

namespace Todo.Views;

/// <summary>
/// 独立提醒窗口：工作区右下角置顶、不主动抢焦点。界面节点全部来自 ReminderWindowView.awaui。
/// </summary>
internal sealed class ReminderWindow : IReminderWindowHandle
{
    internal const double DefaultWidth = 400;
    private const double EdgeMargin = 16;

    private readonly TimeProvider _timeProvider;
    private readonly Func<ReminderCard, Task> _onComplete;
    private readonly Func<ReminderCard, Task> _onSnooze;
    private readonly Action<ReminderCard> _onDismiss;
    private readonly List<ReminderCardItem> _cards = [];
    private readonly AwAUI.UI.Window _window;
    private readonly ReminderWindowView _view;
    private bool _closed;

    public ReminderWindow(
        TimeProvider timeProvider,
        Func<ReminderCard, Task> onComplete,
        Func<ReminderCard, Task> onSnooze,
        Action<ReminderCard> onDismiss)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _onComplete = onComplete ?? throw new ArgumentNullException(nameof(onComplete));
        _onSnooze = onSnooze ?? throw new ArgumentNullException(nameof(onSnooze));
        _onDismiss = onDismiss ?? throw new ArgumentNullException(nameof(onDismiss));
        PluginStyles.EnsureRegistered();

        _view = new ReminderWindowView(_cards, DelegateComplete, DelegateSnooze, DelegateDismiss, CloseForGood);
        _window = new AwAUI.UI.Window(new WindowOptions
        {
            Title = Strings.reminder_window_title.CurrentValue,
            Size = new AwAUI.Size(400, 280),
            MinWidth = 400,
            MaxWidth = 400,
            MaxHeight = 560,
            Resizable = false,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            StartupLocation = WindowStartupLocation.Manual,
            SizeToContent = SizeToContent.Height,
            Decorations = WindowDecorations.ExtendClientArea,
            Backdrop = WindowBackdrop.None,
        })
        {
            Content = _view,
            MinWidth = 400,
            MaxWidth = 400,
            MaxHeight = 560,
            Resizable = false,
            ShowInTaskbar = false,
            Topmost = true,
        };
        _window.Closed += _ => OnWindowClosed();
    }

    public event EventHandler? Closed;

    public int CardCount => _cards.Count;
    internal IReadOnlyList<ReminderCardItem> CardViews => _cards;
    public bool IsClosed => _closed || _window.IsClosed;
    public bool IsVisible => !IsClosed && _window.IsVisible;

    public void Show()
    {
        if (IsClosed) return;
        _window.Show();
        PositionBottomRight();
    }

    public ReminderCardItem AddCard(ReminderCard card)
    {
        if (IsClosed) throw new ObjectDisposedException(nameof(ReminderWindow));
        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        if (_cards.FirstOrDefault(c => c.Key == key) is { } existing)
        {
            UpdateCard(card);
            return existing;
        }
        var item = new ReminderCardItem
        {
            Key = key,
            ItemId = card.ItemId,
            RemindAtUtc = card.RemindAtUtc,
            Revision = card.Revision,
            Title = card.Title,
        };
        RefreshDueText(item);
        _cards.Add(item);
        RefreshNow();
        return item;
    }

    public void UpdateCard(ReminderCard card)
    {
        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        var view = _cards.FirstOrDefault(c => c.Key == key);
        if (view is null) return;
        view.Title = card.Title;
        view.Revision = card.Revision;
        view.RemindAtUtc = card.RemindAtUtc;
        RefreshDueText(view);
        _view.RefreshFromModel();
    }

    public int RemoveCard(ReminderCardKey key)
    {
        var index = _cards.FindIndex(c => c.Key == key);
        if (index >= 0) _cards.RemoveAt(index);
        RefreshNow();
        return _cards.Count;
    }

    internal void RemoveAllCards()
    {
        _cards.Clear();
        RefreshNow();
    }

    public void SetCardBusy(ReminderCardKey key, bool busy)
    {
        var view = _cards.FirstOrDefault(c => c.Key == key);
        if (view is null) return;
        view.Busy = busy;
        _view.RefreshFromModel();
    }

    public void SetCardError(ReminderCardKey key, string? message)
    {
        var view = _cards.FirstOrDefault(c => c.Key == key);
        if (view is null) return;
        view.ErrorText = message ?? string.Empty;
        _view.RefreshFromModel();
    }

    public void RefreshNow()
    {
        foreach (var view in _cards) RefreshDueText(view);
        _view.RefreshFromModel();
    }

    public void PositionBottomRight()
    {
        if (IsClosed || !IsVisible) return;
        try
        {
            var screens = _window.Screens;
            if (screens is null) return;
            var screen = (_window.Host?.Window is { } windowImpl ? screens.FromWindow(windowImpl) : null) ?? screens.Primary;
            if (screen is null) return;
            var area = screen.WorkingArea;
            var width = _window.ClientSize.Width > 0 ? _window.ClientSize.Width : DefaultWidth;
            var height = _window.ClientSize.Height > 0 ? _window.ClientSize.Height : 260;
            _window.Position = new AwAUI.Point(
                (float)Math.Max(area.X, area.Right - width - EdgeMargin),
                (float)Math.Max(area.Y, area.Bottom - height - EdgeMargin));
        }
        catch
        {
        }
    }

    public void CloseForGood()
    {
        if (IsClosed) return;
        try { _window.Close(); }
        finally { OnWindowClosed(); }
    }

    internal void DelegateComplete(ReminderCardItem view)
    {
        if (view.Busy) return;
        _ = RunSafelyAsync(() => _onComplete(ToCard(view)));
    }

    internal void DelegateSnooze(ReminderCardItem view)
    {
        if (view.Busy) return;
        _ = RunSafelyAsync(() => _onSnooze(ToCard(view)));
    }

    internal void DelegateDismiss(ReminderCardItem view)
    {
        if (view.Busy) return;
        _onDismiss(ToCard(view));
    }

    private void OnWindowClosed()
    {
        if (_closed) return;
        _closed = true;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshDueText(ReminderCardItem view)
    {
        var now = _timeProvider.GetUtcNow().ToUniversalTime();
        var local = TimeZoneInfo.ConvertTime(view.RemindAtUtc, _timeProvider.LocalTimeZone);
        var formatted = local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var due = view.RemindAtUtc <= now;
        view.DueText = string.Format(due ? Strings.planned_due.CurrentValue : Strings.planned.CurrentValue, formatted);
        view.IsOverdue = due;
    }

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try { await action(); } catch { }
    }

    private static ReminderCard ToCard(ReminderCardItem view) => new(view.ItemId, view.Title, view.RemindAtUtc, view.Revision);
}
