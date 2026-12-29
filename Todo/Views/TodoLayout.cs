using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Todo.Services;

namespace Todo.Views;

/// <summary>待办列表 ILayout 适配器；界面树由 TodoView.awaui 构建。</summary>
internal sealed class TodoLayout : PluginLayout
{
    private readonly TodoView _view;

    public TodoLayout(ILayoutContext context, TodoStore store, ReminderScheduler? scheduler, TimeProvider timeProvider, string launcherArgument)
    {
        _view = new TodoView(context, store, scheduler, timeProvider, launcherArgument);
        _view.RefreshRequested = RaiseInvalidated;
    }

    protected override Node RenderNodes() => _view.RenderNodes();
    public override string? SearchBoxPlaceholder => _view.SearchBoxPlaceholder;
    public override void OnSearchTextChanged(string text) => _view.OnSearchTextChanged(text);

    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal TodoView View => _view;
}
