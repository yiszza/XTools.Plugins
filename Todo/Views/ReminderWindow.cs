using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Todo.Services;
using Todo.Localization;

namespace Todo.Views;

internal readonly record struct ReminderCardKey(Guid ItemId, long RemindTicks)
{
    public static ReminderCardKey Create(Guid id, DateTimeOffset remindAt) => new(id, remindAt.UtcTicks);
}

/// <summary>提醒窗口中的一张卡片视图；探针通过它断言合并窗口的卡片数量、文字与按钮。</summary>
internal sealed class ReminderCardView
{
    public required ReminderCardKey Key { get; init; }

    public required Guid ItemId { get; init; }

    public required DateTimeOffset RemindAtUtc { get; set; }

    public required int Revision { get; set; }

    public required string Title { get; set; }

    public required Border Container { get; init; }

    internal ReminderCardControl? Control { get; init; }

    public required TextBlock TitleText { get; init; }

    public required TextBlock DueText { get; init; }

    public required TextBlock ErrorText { get; init; }

    public required Button CompleteButton { get; init; }

    public required Button SnoozeButton { get; init; }

    public required Button DismissButton { get; init; }

    public bool Busy { get; set; }

    internal EventHandler<RoutedEventArgs>? CompleteHandler { get; set; }

    internal EventHandler<RoutedEventArgs>? SnoozeHandler { get; set; }

    internal EventHandler<RoutedEventArgs>? DismissHandler { get; set; }
}

/// <summary>
/// 独立提醒窗口：在工作区右下角、置顶、不抢输入焦点。多条到期项合并为一个可滚动列表；
/// 每张卡片提供「完成」「10 分钟后」「关闭」，关闭仅表示已看到，不改变任务状态。
/// </summary>
internal sealed partial class ReminderWindow : Window
{
    internal const double DefaultWidth = 400;
    private const double ScrollMaxHeight = 340;
    private const double EdgeMargin = 16;

    private readonly TodoPalette _palette;
    private readonly TimeProvider _timeProvider;
    private readonly Func<ReminderCard, Task> _onComplete;
    private readonly Func<ReminderCard, Task> _onSnooze;
    private readonly Action<ReminderCard> _onDismiss;
    private readonly Dictionary<ReminderCardKey, ReminderCardView> _cards = new();
    private readonly List<ReminderCardView> _ordered = new();
    private PixelPoint _lastPosition = new(int.MinValue, int.MinValue);
    private bool _panning;

    public ReminderWindow(
        TodoPalette palette,
        TimeProvider timeProvider,
        Func<ReminderCard, Task> onComplete,
        Func<ReminderCard, Task> onSnooze,
        Action<ReminderCard> onDismiss)
    {
        _palette = palette ?? throw new ArgumentNullException(nameof(palette));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _onComplete = onComplete ?? throw new ArgumentNullException(nameof(onComplete));
        _onSnooze = onSnooze ?? throw new ArgumentNullException(nameof(onSnooze));
        _onDismiss = onDismiss ?? throw new ArgumentNullException(nameof(onDismiss));

        InitializeComponent();
        Background = _palette.Page;

        Opened += OnOpened;
        LayoutUpdated += OnLayoutUpdated;
        Closed += OnClosedInternal;
        KeyDown += OnWindowKeyDown;
    }
    internal int CardCount => _cards.Count;

    internal IReadOnlyList<ReminderCardView> CardViews => _ordered;

    internal bool IsClosed { get; private set; }

    /// <summary>加入卡片；相同 (id, remindAtUtc) 已存在时只刷新内容，返回 null。</summary>
    internal ReminderCardView AddCard(ReminderCard card)
    {
        if (IsClosed)
        {
            throw new ObjectDisposedException(nameof(ReminderWindow));
        }

        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        if (_cards.TryGetValue(key, out var existing))
        {
            UpdateCard(card);
            return existing;
        }

        var control = new ReminderCardControl();
        var container = control.CardBorderControl;

        var titleText = control.TitleTextControl;
        titleText.Text = card.Title;
        titleText.Foreground = _palette.PrimaryText;

        var dueText = control.DueTextControl;
        dueText.Foreground = _palette.SecondaryText;

        var errorText = control.ErrorTextControl;
        errorText.Text = string.Empty;
        errorText.Foreground = _palette.Error;
        errorText.IsVisible = false;

        var completeButton = control.CompleteButtonControl;
        var snoozeButton = control.SnoozeButtonControl;
        var dismissButton = control.DismissButtonControl;
        AutomationProperties.SetName(completeButton, string.Format(Strings.complete_aria.CurrentValue, card.Title));
        AutomationProperties.SetName(snoozeButton, string.Format(Strings.snooze_aria.CurrentValue, card.Title));
        AutomationProperties.SetName(dismissButton, string.Format(Strings.dismiss_aria.CurrentValue, card.Title));

        var view = new ReminderCardView
        {
            Key = key,
            ItemId = card.ItemId,
            RemindAtUtc = card.RemindAtUtc,
            Revision = card.Revision,
            Title = card.Title,
            Container = container,
            Control = control,
            TitleText = titleText,
            DueText = dueText,
            ErrorText = errorText,
            CompleteButton = completeButton,
            SnoozeButton = snoozeButton,
            DismissButton = dismissButton,
        };
        view.CompleteHandler = (_, _) => DelegateComplete(view);
        view.SnoozeHandler = (_, _) => DelegateSnooze(view);
        view.DismissHandler = (_, _) => DelegateDismiss(view);
        completeButton.Click += view.CompleteHandler;
        snoozeButton.Click += view.SnoozeHandler;
        dismissButton.Click += view.DismissHandler;
        _cards[key] = view;
        _ordered.Add(view);
        CardsPanel.Children.Add(control);
        RefreshDueText(view);
        UpdateHeader();
        return view;
    }

    internal void UpdateCard(ReminderCard card)
    {
        var key = ReminderCardKey.Create(card.ItemId, card.RemindAtUtc);
        if (!_cards.TryGetValue(key, out var view))
        {
            return;
        }

        view.Title = card.Title;
        view.Revision = card.Revision;
        view.RemindAtUtc = card.RemindAtUtc;
        view.TitleText.Text = card.Title;
        RefreshDueText(view);
    }

    /// <summary>移除卡片并解绑按钮事件；返回剩余卡片数。</summary>
    internal int RemoveCard(ReminderCardKey key)
    {
        if (!_cards.Remove(key, out var view))
        {
            return _cards.Count;
        }

        Detach(view);
        _ordered.Remove(view);
        if (view.Control is { } control) CardsPanel.Children.Remove(control);        UpdateHeader();
        return _cards.Count;
    }

    internal void RemoveAllCards()
    {
        foreach (var view in _ordered.ToArray())
        {
            Detach(view);
            if (view.Control is { } control) CardsPanel.Children.Remove(control);        }

        _cards.Clear();
        _ordered.Clear();
        UpdateHeader();
    }

    internal void SetCardBusy(ReminderCardKey key, bool busy)
    {
        if (!_cards.TryGetValue(key, out var view))
        {
            return;
        }

        view.Busy = busy;
        view.CompleteButton.IsEnabled = !busy;
        view.SnoozeButton.IsEnabled = !busy;
        view.DismissButton.IsEnabled = !busy;
    }

    internal void SetCardError(ReminderCardKey key, string? message)
    {
        if (!_cards.TryGetValue(key, out var view))
        {
            return;
        }

        view.ErrorText.Text = message ?? string.Empty;
        view.ErrorText.IsVisible = !string.IsNullOrEmpty(message);
    }

    internal void RefreshNow()
    {
        foreach (var view in _ordered)
        {
            RefreshDueText(view);
        }
    }

    internal void PositionBottomRight()
    {
        if (IsClosed || _panning || !IsVisible)
        {
            return;
        }

        _panning = true;
        try
        {
            var screens = Screens;
            var screen = screens.ScreenFromWindow(this) ?? screens.Primary;
            if (screen is null)
            {
                return;
            }

            var area = screen.WorkingArea;
            var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
            var widthDip = Bounds.Width > 0 ? Bounds.Width : Width;
            var heightDip = Bounds.Height > 0 ? Bounds.Height : 260;
            var pixelWidth = (int)Math.Ceiling(widthDip * scaling);
            var pixelHeight = (int)Math.Ceiling(heightDip * scaling);
            var x = Math.Max(area.X, area.Right - pixelWidth - (int)Math.Round(EdgeMargin * scaling));
            var y = Math.Max(area.Y, area.Bottom - pixelHeight - (int)Math.Round(EdgeMargin * scaling));
            var target = new PixelPoint(x, y);
            if (target != _lastPosition || Position != target)
            {
                _lastPosition = target;
                Position = target;
            }
        }
        finally
        {
            _panning = false;
        }
    }

    /// <summary>关闭窗口并解绑所有事件（由插件释放时调用，也可重复调用）。</summary>
    internal void CloseForGood()
    {
        if (IsClosed)
        {
            return;
        }

        try
        {
            Close();
        }
        catch (Exception)
        {
            // 窗口尚未显示或平台已关闭时忽略。
            Cleanup();
        }
    }

    private void DelegateComplete(ReminderCardView view)
    {
        if (view.Busy)
        {
            return;
        }

        _ = RunSafelyAsync(() => _onComplete(ToCard(view)));
    }

    private void DelegateSnooze(ReminderCardView view)
    {
        if (view.Busy)
        {
            return;
        }

        _ = RunSafelyAsync(() => _onSnooze(ToCard(view)));
    }

    private void DelegateDismiss(ReminderCardView view)
    {
        if (view.Busy)
        {
            return;
        }

        _onDismiss(ToCard(view));
    }

    private static async Task RunSafelyAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception)
        {
            // 具体错误由回调在卡片或界面上提示。
        }
    }

    private static ReminderCard ToCard(ReminderCardView view) =>
        new(view.ItemId, view.Title, view.RemindAtUtc, view.Revision);

    private void RefreshDueText(ReminderCardView view)
    {
        var now = _timeProvider.GetUtcNow().ToUniversalTime();
        var local = TimeZoneInfo.ConvertTime(view.RemindAtUtc, _timeProvider.LocalTimeZone);
        var formatted = local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var due = view.RemindAtUtc <= now;
        view.DueText.Text = string.Format(due ? Strings.planned_due.CurrentValue : Strings.planned.CurrentValue, formatted);
        view.DueText.Foreground = due ? _palette.Error : _palette.SecondaryText;
        view.DueText.FontWeight = due ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private void UpdateHeader()
    {
        CountText.Text = _cards.Count > 0 ? string.Format(Strings.reminder_count.CurrentValue, _cards.Count) : string.Empty;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        PositionBottomRight();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        PositionBottomRight();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnClosedInternal(object? sender, EventArgs e)
    {
        Cleanup();
    }

    private void Cleanup()
    {
        if (IsClosed)
        {
            return;
        }

        IsClosed = true;
        Opened -= OnOpened;
        LayoutUpdated -= OnLayoutUpdated;
        Closed -= OnClosedInternal;
        KeyDown -= OnWindowKeyDown;
        RemoveAllCards();
    }

    private void Detach(ReminderCardView view)
    {
        if (view.CompleteHandler is not null)
        {
            view.CompleteButton.Click -= view.CompleteHandler;
            view.CompleteHandler = null;
        }

        if (view.SnoozeHandler is not null)
        {
            view.SnoozeButton.Click -= view.SnoozeHandler;
            view.SnoozeHandler = null;
        }

        if (view.DismissHandler is not null)
        {
            view.DismissButton.Click -= view.DismissHandler;
            view.DismissHandler = null;
        }
    }

    private static Control InColumn(Control control, int column)
    {
        Grid.SetColumn(control, column);
        return control;
    }
}
