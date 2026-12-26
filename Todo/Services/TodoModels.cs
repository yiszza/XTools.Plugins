namespace Todo.Services;

/// <summary>单条待办事项，时间字段一律为 UTC。</summary>
internal sealed record TodoItem
{
    public required Guid Id { get; init; }

    public required string Title { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required DateTimeOffset UpdatedUtc { get; init; }

    public DateTimeOffset? RemindAtUtc { get; init; }

    public DateTimeOffset? CompletedUtc { get; init; }

    /// <summary>已经展示过的那一次计划提醒时间（不是展示时刻）。</summary>
    public DateTimeOffset? NotifiedForUtc { get; init; }

    public required int Revision { get; init; }

    public bool IsCompleted => CompletedUtc is not null;
}

internal enum TodoStoreHealth
{
    Healthy,
    Corrupted,
    UnsupportedVersion,
}

/// <summary>不可变的数据快照；UI、提醒窗和调度器都只读取它。</summary>
internal sealed record TodoSnapshot(
    IReadOnlyList<TodoItem> Items,
    long Version,
    bool IsLoaded,
    TodoStoreHealth Health,
    string? HealthDetail,
    bool RecoveredFromBackup)
{
    public static TodoSnapshot Loading { get; } = new(
        Array.Empty<TodoItem>(),
        Version: 0,
        IsLoaded: false,
        TodoStoreHealth.Healthy,
        HealthDetail: null,
        RecoveredFromBackup: false);

    public bool CanWrite => IsLoaded && Health == TodoStoreHealth.Healthy;

    public TodoItem? Find(Guid id)
    {
        for (var i = 0; i < Items.Count; i++)
        {
            if (Items[i].Id == id)
            {
                return Items[i];
            }
        }

        return null;
    }
}

internal enum TodoStoreError
{
    Validation,
    Stale,
    NotFound,
    StorageUnavailable,
    IoFailure,
}

internal sealed class TodoStoreException : Exception
{
    public TodoStoreException(TodoStoreError kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public TodoStoreError Kind { get; }
}

internal enum MarkNotifiedResult
{
    Notified,
    NotApplicable,
}

internal sealed record RestoreResult(TodoItem Item, bool ReminderCleared);
