using Avalonia.Controls;

namespace Todo.Views;

/// <summary>
/// 待办列表行与编辑行的 XAML 视图。数据和事件由 <see cref="TodoLayout"/> 绑定，控件结构全部由 XAML 定义。
/// XAML view for a todo display row and edit row; data and events are bound by <see cref="TodoLayout"/>.
/// </summary>
internal partial class TodoRowControl : UserControl
{
    public TodoRowControl()
    {
        InitializeComponent();
    }

    internal Border RowBorderControl => RowBorder;

    internal bool IsOverdue { set => OverdueMark.IsVisible = value; }

    internal Grid DisplayPanelControl => DisplayPanel;

    internal StackPanel ActionsPanelControl => ActionsPanel;

    internal CheckBox CompletionCheckControl => CompletionCheck;

    internal TextBlock TitleTextControl => TitleTextBlock;

    internal TextBlock SubtitleTextControl => SubtitleTextBlock;

    internal Button EditButtonControl => EditButton;

    internal Button DeleteButtonControl => DeleteButton;

    internal Button RestoreButtonControl => RestoreButton;

    internal Button ConfirmDeleteButtonControl => ConfirmDeleteButton;

    internal Button CancelDeleteButtonControl => CancelDeleteButton;

    internal TextBlock ConfirmDeleteButtonTextControl => ConfirmDeleteButtonText;

    internal TextBlock CancelDeleteButtonTextControl => CancelDeleteButtonText;

    internal StackPanel EditPanelControl => EditPanel;

    internal TextBox EditTitleBoxControl => EditTitleBox;

    internal TextBox EditDateBoxControl => EditDateBox;

    internal TextBox EditTimeBoxControl => EditTimeBox;

    internal Button EditRemoveReminderButtonControl => EditRemoveReminderButton;

    internal Button EditSaveButtonControl => EditSaveButton;

    internal Button EditCancelButtonControl => EditCancelButton;

    internal TextBlock EditRemoveReminderButtonTextControl => EditRemoveReminderButtonText;

    internal TextBlock EditSaveButtonTextControl => EditSaveButtonText;

    internal TextBlock EditCancelButtonTextControl => EditCancelButtonText;

    internal TextBlock EditErrorTextControl => EditErrorText;
}
