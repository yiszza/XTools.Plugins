using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Screenshot.Ocr;

namespace Screenshot.Views;

internal sealed class OcrPanelLayout : PluginLayout
{
    private readonly OcrPanelView _view;

    public OcrPanelLayout(ILayoutContext context, OcrEngine engine, OcrSource? source)
    {
        _view = new OcrPanelView(context, engine, source);
        _view.RefreshRequested = RaiseInvalidated;
        _view.StartView();
    }

    protected override Node RenderNodes() => _view.RenderNodes();
    internal void ShowActionWarning(string message) => _view.ShowActionWarning(message);
    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }
    internal OcrPanelView View => _view;
}
