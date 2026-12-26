using Avalonia.Controls;
using Todo.Localization;

namespace Todo.Views;

/// <summary>待办列表空状态与无匹配提示的 XAML 视图。</summary>
internal partial class TodoEmptyStateControl : Border
{
    public TodoEmptyStateControl()
    {
        InitializeComponent();
    }

    internal void SetMessage(string message)
    {
        MessageText.Text = message;
        ExamplesPanel.IsVisible = false;
    }

    internal void ShowNoTodos()
    {
        MessageText.Text = Strings.empty_no_todos.CurrentValue;
        ExamplesPanel.IsVisible = true;
    }
}
