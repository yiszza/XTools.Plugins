using Screenshot.Localization;
using Avalonia.Controls;
using XTools.Contracts;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;

namespace Screenshot.Views;

/// <summary>
/// “翻译”界面命令与“截图并翻译”独立窗口共用的布局：以 <see cref="TranslatePanelView"/> 为根控件；
/// 文本输入时搜索框作为输入通道，图片或截图输入时先在面板内完成 OCR 再翻译。
/// Shared layout for the "translate" UI command and the "capture-translate" standalone window, wrapping
/// <see cref="TranslatePanelView"/>: the search box drives live text input, while image or screenshot input runs
/// OCR inside the panel before translating.
/// </summary>
internal sealed class TranslatePanelLayout : ILayout
{
    private const double PanelWidth = 880;
    private const double PanelHeight = 472;
    internal const double WindowMaxWidth = 1120;
    internal const double WindowMaxHeight = 720;

    private readonly TranslatePanelView _view;
    private readonly bool _textInput;

    public TranslatePanelLayout(
        ILayoutContext context,
        TranslationPool pool,
        OcrEngine engine,
        ParsedInput input,
        OcrSource? image)
    {
        var standalone = context.CommandId == ScreenshotService.CaptureTranslateCommandId;
        _textInput = image is null && !standalone;
        _view = new TranslatePanelView
        {
            MaxWidth = standalone ? WindowMaxWidth : PanelWidth,
            MaxHeight = standalone ? WindowMaxHeight : PanelHeight
        };
        _view.Initialize(context, pool, engine, input, image, standalone);
    }

    public Control Root => _view;

    internal TranslatePanelView View => _view;

    public string? SearchBoxPlaceholder => _textInput ? Strings.view_translate_panel_layout_type_text_translate_translation_appears_live.CurrentValue : null;

    public void OnSearchTextChanged(string text)
    {
        if (_textInput)
        {
            _view.HandleSearchText(text);
        }
    }

    public ValueTask DisposeAsync()
    {
        _view.Detach();
        return ValueTask.CompletedTask;
    }
}
