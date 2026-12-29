using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Bookmarks.Services;

namespace Bookmarks.Views;

/// <summary>
/// 管理面板的契约生命周期适配器。节点由 BookmarksView.awaui 构建，宿主通过 BuildNode() 渲染普通节点树。
/// </summary>
internal sealed class BookmarksLayout : PluginLayout
{
    private readonly BookmarksView _view;

    internal BookmarksLayout(ILayoutContext context, BookmarkStore store, ManageCommand command)
    {
        _view = new BookmarksView(context, store, command);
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

    internal BookmarksView View => _view;
}
