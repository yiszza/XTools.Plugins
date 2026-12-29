using Todo.Services;
using Todo.Localization;

namespace Todo.Views;

internal enum TodoTab
{
    Unfinished,
    Today,
    Completed,
}

internal enum BannerTone
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>主面板展示行数据；界面节点统一由 TodoView.awaui 构建。</summary>
internal sealed class TodoRowData
{
    public required TodoItem Item { get; init; }
    public Guid ItemId => Item.Id;
    public string Title => Item.Title;
    public bool Completed { get; init; }
    public bool Overdue { get; init; }
    public bool Busy { get; init; }
    public bool Editing { get; init; }
    public bool ConfirmingDelete { get; init; }
    public string Subtitle { get; init; } = string.Empty;
    public string SubtitleTone { get; init; } = "muted";
    public bool CanWrite { get; init; } = true;
    public TodoView.EditState? Edit { get; init; }

    public string CardClass => (Overdue ? "td-row is-overdue" : "td-row") + (Completed ? " is-completed" : "");
    public string TitleClass => Completed ? "td-row-title is-completed" : "td-row-title";
    public string SubtitleClass => $"td-row-subtitle is-{SubtitleTone}";
    public bool ShowEditError => Edit is not null && !string.IsNullOrEmpty(Edit.Error);
    public string EditTitle => Edit?.Title ?? string.Empty;
    public string EditDate => Edit?.DateText ?? string.Empty;
    public string EditTime => Edit?.TimeText ?? string.Empty;
    public string EditError => Edit?.Error ?? string.Empty;
    public bool EditBusy => Edit?.Busy == true;
    public bool CanToggle => CanWrite && !Busy;
    public bool CanMutate => CanWrite && !Busy;
    public string CheckAria => string.Format(Completed ? Strings.restore_task_aria.CurrentValue : Strings.complete_task_aria.CurrentValue, Title);
}
