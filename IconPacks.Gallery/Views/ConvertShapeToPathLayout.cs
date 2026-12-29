using XTools.Plugins.Shared;
using AwAUI.UI;
using IconPacks.Gallery.Services;
using XTools.Contracts;

namespace IconPacks.Gallery.Views;

/// <summary>
/// convertShapetoPath 面板的契约生命周期适配，使用 BuildNode() 由宿主外壳渲染以支持完整 ALC 卸载回收。
/// </summary>
internal sealed class ConvertShapeToPathLayout : PluginLayout
{
    private readonly ConvertShapeToPathView _view;

    public ConvertShapeToPathLayout(ILayoutContext context, IPluginContext pluginContext, SvgUnionConverter converter, string? initialSvgPath = null)
    {
        _view = new ConvertShapeToPathView(context, pluginContext, converter, initialSvgPath);
        _view.RefreshRequested = RaiseInvalidated;
        _view.StartView();
    }

    protected override Node RenderNodes() => _view.RenderNodes();

    public override void OnSearchTextChanged(string text) => _view.OnReceiveSearchText(text);
    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal ConvertShapeToPathView View => _view;
    internal string PathDataValue => _view.PathDataValue;
    internal string? SourceFilePath => _view.SourceFilePath;
    internal bool IsConverting => _view.IsConverting;
    internal Task PendingLoadTask => _view.PendingLoadTask;
    internal Func<string, Task>? WriteClipboardOverride
    {
        get => _view.WriteClipboardOverride;
        set => _view.WriteClipboardOverride = value;
    }
}
