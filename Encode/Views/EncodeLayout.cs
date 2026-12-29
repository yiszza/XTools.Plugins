using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Encode.Services;

namespace Encode.Views;

/// <summary>
/// 编码转换面板的契约生命周期适配：界面树由 EncodeView.awaui 构建，宿主通过 BuildNode() 渲染普通节点，
/// 避免插件 Component 类型被窗口样式缓存引用，保证热插拔卸载时旧 ALC 可回收。
/// </summary>
internal sealed class EncodeLayout : PluginLayout
{
    private readonly EncodeView _view;

    public EncodeLayout(ILayoutContext context, EncodeInitialState initial)
    {
        _view = new EncodeView(context, initial);
        _view.RefreshRequested = RaiseInvalidated;
        _view.StartView();
    }

    protected override Node RenderNodes() => _view.RenderNodes();

    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal EncodeView View => _view;
}
