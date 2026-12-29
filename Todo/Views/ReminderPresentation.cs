using Todo.Services;

namespace Todo.Views;

internal sealed record ReminderWindowCallbacks(
    Func<ReminderCard, Task> Complete,
    Func<ReminderCard, Task> Snooze,
    Action<ReminderCard> Dismiss);

internal interface IReminderWindowHandle
{
    bool IsClosed { get; }
    bool IsVisible { get; }
    int CardCount { get; }
    event EventHandler? Closed;
    void Show();
    ReminderCardItem AddCard(ReminderCard card);
    void UpdateCard(ReminderCard card);
    int RemoveCard(ReminderCardKey key);
    void SetCardBusy(ReminderCardKey key, bool busy);
    void SetCardError(ReminderCardKey key, string? message);
    void RefreshNow();
    void PositionBottomRight();
    void CloseForGood();
}

internal readonly record struct ReminderCardKey(Guid ItemId, long RemindTicks)
{
    public static ReminderCardKey Create(Guid id, DateTimeOffset remindAt) => new(id, remindAt.UtcTicks);
}

internal sealed class ReminderCardItem
{
    public required ReminderCardKey Key { get; init; }
    public required Guid ItemId { get; init; }
    public required DateTimeOffset RemindAtUtc { get; set; }
    public required int Revision { get; set; }
    public required string Title { get; set; }
    public string DueText { get; set; } = string.Empty;
    public bool IsOverdue { get; set; }
    public string ErrorText { get; set; } = string.Empty;
    public bool HasError => ErrorText.Length > 0;
    public bool Busy { get; set; }
    public string DueClass => IsOverdue ? "rw-due is-overdue" : "rw-due";
}
