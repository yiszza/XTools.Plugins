using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Json.Services;

namespace Json.Views;

/// <summary>
/// JSON 编辑器面板的契约生命周期适配：界面节点由 JsonEditorView.awaui 构建，宿主通过 BuildNode() 渲染普通节点树。
/// </summary>
internal sealed class JsonLayout : PluginLayout
{
    private readonly JsonEditorView _view;

    internal JsonLayout(ILayoutContext context, LauncherInput input)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);
        _view = new JsonEditorView(context, JsonInput.GetInitialText(input));
        _view.RefreshRequested = RaiseInvalidated;
    }

    protected override Node RenderNodes() => _view.RenderNodes();

    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal JsonEditorView View => _view;
}
