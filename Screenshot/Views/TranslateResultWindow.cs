using Screenshot.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using XTools.Contracts;
using Screenshot.Capture;
using Screenshot.Ocr;
using Screenshot.Services;
using Screenshot.Translation;

namespace Screenshot.Views;

/// <summary>
/// 截图翻译的结果窗口：把与“翻译”命令完全相同的 <see cref="TranslatePanelLayout"/> 放进独立窗口。
/// “截图并翻译”是动作命令，宿主隐藏启动器后主窗口不在屏幕上，结果因此在这里展示；
/// 面板布局、OCR 与翻译参数、输出格式和错误处理都与“翻译”命令共用同一份代码。
/// Result window for screenshot translation: hosts the very same <see cref="TranslatePanelLayout"/> used by the
/// "translate" command. "capture-translate" is an action command, so the launcher is hidden while the region is
/// captured; the result is shown here, sharing the same panel, OCR and translation parameters, output format and
/// error handling as the "translate" command.
/// </summary>
internal sealed partial class TranslateResultWindow : Window
{
    private readonly TranslatePanelLayout _layout;
    private readonly WindowLayoutContext _context;

    public TranslateResultWindow(
        IPluginContext plugin,
        IUiDispatcher dispatcher,
        TranslationPool pool,
        OcrEngine engine,
        OcrSource source,
        ParsedInput input)
    {
        InitializeComponent();
        // 独立窗口没有宿主启动器的外框，需要自己铺一层页面底色，否则内容区会透出透明/黑底。
        Background = new OcrPalette().Page;

        _context = new WindowLayoutContext(this, plugin, dispatcher, ScreenshotService.CaptureTranslateCommandId);
        _layout = new TranslatePanelLayout(_context, pool, engine, input, source);
        LayoutHost.Content = _layout.Root;
        Closed += OnClosed;
        KeyDown += OnKeyDown;
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Screens.ScreenFromWindow(this) is not { } screen) return;

        var area = screen.WorkingArea;
        MaxWidth = Math.Clamp(area.Width / screen.Scaling - 40, MinWidth, TranslatePanelLayout.WindowMaxWidth);
        MaxHeight = Math.Clamp(area.Height / screen.Scaling - 80, MinHeight, TranslatePanelLayout.WindowMaxHeight);
        Width = Math.Min(Width, MaxWidth);
        Height = Math.Min(Height, MaxHeight);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        KeyDown -= OnKeyDown;
        _context.Cancel();
        _layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
        LayoutHost.Content = null;
    }

    /// <summary>与启动器里的界面命令一致：按 Esc 直接关闭翻译面板。</summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    /// <summary>执行面板通过 <see cref="ILayoutContext.Close"/> 交回的收尾动作。</summary>
    private void Complete(CommandAction? action)
    {
        if (action is CommandAction.KeepOpen { Toast: { } message })
        {
            _layout.View.ShowActionWarning(message);
            return;
        }

        var text = action switch
        {
            CommandAction.CopyText copy => copy.Text,
            CommandAction.PasteText paste => paste.Text,
            _ => null,
        };
        if (text is not null && !ClipboardText.TrySet(text, TryGetPlatformHandle()?.Handle ?? 0))
        {
            _layout.View.ShowActionWarning(Strings.view_ocr_result_window_clipboard_write_failed_try_again.CurrentValue);
            return;
        }

        Close();
        if (action is CommandAction.PasteText)
        {
            _ = PasteToForegroundAsync();
        }
    }

    /// <summary>等窗口关闭、焦点回到前台窗口后再发送 Ctrl+V。</summary>
    private static async Task PasteToForegroundAsync()
    {
        await Task.Delay(120).ConfigureAwait(false);
        ClipboardText.SendPasteShortcut();
    }

    /// <summary>
    /// 窗口模式下的布局上下文：尺寸由窗口按内容自适应，关闭动作交给窗口执行。
    /// Layout context in window mode: sizing follows the content automatically and close actions are handled by the window.
    /// </summary>
    private sealed class WindowLayoutContext : ILayoutContext
    {
        private readonly TranslateResultWindow _window;
        private readonly CancellationTokenSource _cts = new();

        public WindowLayoutContext(
            TranslateResultWindow window,
            IPluginContext plugin,
            IUiDispatcher dispatcher,
            string commandId)
        {
            _window = window;
            Plugin = plugin;
            Dispatcher = dispatcher;
            CommandId = commandId;
        }

        public IPluginContext Plugin { get; }

        public string CommandId { get; }

        public CancellationToken CancellationToken => _cts.Token;

        public IUiDispatcher Dispatcher { get; }

        public void Close(CommandAction action) => _window.Complete(action);

        public void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
