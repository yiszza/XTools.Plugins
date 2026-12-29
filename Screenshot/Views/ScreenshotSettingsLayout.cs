using XTools.Plugins.Shared;
using AwAUI.UI;
using XTools.Contracts;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;

namespace Screenshot.Views;

internal sealed class ScreenshotSettingsLayout : PluginLayout
{
    private readonly ScreenshotSettingsView _view;

    public ScreenshotSettingsLayout(ScreenshotService service, TranslationPool pool, OcrEngine engine)
    {
        _view = new ScreenshotSettingsView(service, pool, engine);
        _view.RefreshRequested = RaiseInvalidated;
    }

    protected override Node RenderNodes() => _view.RenderNodes();

    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.DisposeView();
    }

    internal ScreenshotSettingsView View => _view;
}
