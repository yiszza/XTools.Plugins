using XTools.Plugins.Shared;
using Screenshot.Localization;
using AwAUI.UI;
using XTools.Contracts;
using Screenshot.Ocr;
using Screenshot.Translation;

namespace Screenshot.Views;

internal sealed class TranslatePanelLayout : PluginLayout
{
    internal const double WindowMaxWidth = 1120;
    internal const double WindowMaxHeight = 720;
    private readonly TranslatePanelView _view;
    private readonly bool _textInput;

    public TranslatePanelLayout(ILayoutContext context, TranslationPool pool, OcrEngine engine, ParsedInput input, OcrSource? image)
    {
        var standalone = context.CommandId == Services.ScreenshotService.CaptureTranslateCommandId;
        _textInput = image is null && !standalone;
        _view = new TranslatePanelView();
        _view.RefreshRequested = RaiseInvalidated;
        _view.Initialize(context, pool, engine, input, image, standalone);
    }

    protected override Node RenderNodes() => _view.RenderNodes();
    public override string? SearchBoxPlaceholder => _textInput ? Strings.view_translate_panel_layout_type_text_translate_translation_appears_live.CurrentValue : null;
    public override void OnSearchTextChanged(string text) { if (_textInput) _view.HandleSearchText(text); }
    protected override void DisposeView()
    {
        _view.RefreshRequested = null;
        _view.Detach();
    }
    internal TranslatePanelView View => _view;
}
