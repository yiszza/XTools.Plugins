using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;

namespace IconPacks.Gallery.Views;

/// <summary>
/// IconPacks.Gallery 面板的契约生命周期适配。
/// 使用 BuildNode() 由宿主 PluginLayoutHost 渲染普通节点树，避免插件 ComponentType 被窗口样式缓存钉住，
/// 保证热插拔卸载时旧 AssemblyLoadContext 可被 GC 回收。
/// </summary>
internal sealed class IconGalleryLayout : PluginLayout
{
    internal const int GridColumns = IconGalleryView.GridColumns;
    private readonly IconGalleryView _view;

    public IconGalleryLayout(ILayoutContext context, IPluginContext pluginContext, Services.IconCatalogService catalog, string initialQuery)
    {
        _view = new IconGalleryView(context, pluginContext, catalog, initialQuery);
        _view.RefreshRequested = RaiseInvalidated;
        _view.StartView();
    }

    protected override Node RenderNodes() => _view.RenderNodes();

    public override void OnSearchTextChanged(string text) => _view.ReceiveSearchText(text);

    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal IconGalleryView View => _view;
    internal string SearchText => _view.SearchText;
    internal int FilteredCount => _view.FilteredCount;
    internal IReadOnlyList<IconCardItem> PageItems => _view.PageItems;
    internal IconCardItem? SelectedCard => _view.SelectedCard;
    internal bool FormatSvgActive => _view.FormatSvgActive;
    internal bool FormatPathActive => _view.FormatPathActive;
    internal string StatusTextValue => _view.StatusTextValue;
    internal bool EmptyVisible => _view.EmptyVisible;
    internal int PageIndex => _view.PageIndex;
    internal int TotalPages => _view.TotalPages;
    internal bool FavoritesModeActive => _view.FavoritesModeActive;
    internal bool RecentModeActive => _view.RecentModeActive;
    internal void ResetAllFilters() => _view.ResetAllFilters();
    internal Services.IconCatalogService Catalog => _view.Catalog;
    internal Task PendingSearchTask => _view.PendingSearchTask;
}
