using XTools.Contracts;
using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Localization;
using Screenshot.Ocr;

namespace Screenshot.Views;

internal sealed class OcrResultWindow : ScreenshotWindowBase
{
    private readonly OcrPanelLayout _layout;
    private readonly StandaloneLayoutContext _context;

    public OcrResultWindow(IPluginContext plugin, IUiDispatcher dispatcher, OcrEngine engine, OcrSource source, string commandId)
        : base(new WindowOptions
        {
            Title = Strings.view_ocr_panel_layout_text_recognition.CurrentValue,
            Size = new AwAUI.Size(920, 392),
            MinWidth = 720, MinHeight = 336,
            Resizable = true, ShowInTaskbar = true,
            StartupLocation = WindowStartupLocation.CenterScreen,
        }, new Div())
    {
        _context = new StandaloneLayoutContext(plugin, dispatcher, commandId, action => ResultWindowActions.Complete(this, _layout!.ShowActionWarning, action));
        _layout = new OcrPanelLayout(_context, engine, source);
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
