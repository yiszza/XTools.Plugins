using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using PowerDisplay.Services;

namespace PowerDisplay.Views;

/// <summary>显示器亮度面板的 ILayout 适配层，由宿主 PluginLayoutHost 渲染普通节点树。</summary>
internal sealed class DisplayPanelView : PluginLayout
{
    private readonly DisplayPanelContentView _view;

    public DisplayPanelView(ILayoutContext context, DisplayController controller)
    {
        _view = new DisplayPanelContentView(context, controller);
        _view.RefreshRequested = RaiseInvalidated;
    }

    protected override Node RenderNodes() => _view.RenderNodes();
    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }
    internal DisplayPanelContentView View => _view;
}
