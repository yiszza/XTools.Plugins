using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;

namespace Index.Views;

/// <summary>索引状态面板的 ILayout 适配层，由宿主 PluginLayoutHost 渲染普通节点树。</summary>
internal sealed class IndexStatusLayout : PluginLayout
{
    private readonly IndexStatusView _view;

    public IndexStatusLayout(ILayoutContext context, IPluginContext plugin)
    {
        _view = new IndexStatusView(context, plugin);
        _view.RefreshRequested = RaiseInvalidated;
    }

    protected override Node RenderNodes() => _view.RenderNodes();
    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }
    internal IndexStatusView View => _view;
}
