using XTools.Contracts;
using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Localization;
using Screenshot.Ocr;
using Screenshot.Translation;

namespace Screenshot.Views;

internal sealed class TranslateResultWindow : ScreenshotWindowBase
{
    private readonly TranslatePanelLayout _layout;
    private readonly StandaloneLayoutContext _context;

    public TranslateResultWindow(IPluginContext plugin, IUiDispatcher dispatcher, TranslationPool pool, OcrEngine engine, OcrSource source, ParsedInput input)
        : base(new WindowOptions
        {
            Title = Strings.view_translate_panel_view_axaml_capture_translate.CurrentValue,
            Size = new AwAUI.Size(920, 520),
            MinWidth = 760, MinHeight = 440,
            MaxWidth = TranslatePanelLayout.WindowMaxWidth, MaxHeight = TranslatePanelLayout.WindowMaxHeight,
            Resizable = true, ShowInTaskbar = true,
            StartupLocation = WindowStartupLocation.CenterScreen,
        }, new Div())
    {
        _context = new StandaloneLayoutContext(plugin, dispatcher, Services.ScreenshotService.CaptureTranslateCommandId, action => ResultWindowActions.Complete(this, _layout!.View.ShowActionWarning, action));
        _layout = new TranslatePanelLayout(_context, pool, engine, input, source);
        _layout.LayoutInvalidated += RefreshContent;
        Window.Content = _layout.BuildNode();
    }

    private void RefreshContent() { if (!IsClosed) Window.Content = _layout.BuildNode(); }

    protected override void OnWindowClosed()
    {
        _layout.LayoutInvalidated -= RefreshContent;
        _context.Cancel();
        _layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.OnWindowClosed();
    }
}
