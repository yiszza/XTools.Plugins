using Screenshot.Localization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using XTools.Contracts;
using Screenshot.Capture;
using Screenshot.Ocr;

namespace Screenshot.Views;

/// <summary>
/// 截图识别的结果窗口：把与“文字识别”命令完全相同的 <see cref="OcrPanelLayout"/> 放进独立窗口。
/// “截图并识别”是动作命令，宿主隐藏启动器后主窗口不在屏幕上，结果因此在这里展示；
/// 面板布局、识别参数与文本输出格式和“文字识别”命令共用同一份代码，保持一致。
/// Result window for screenshot OCR: hosts the very same <see cref="OcrPanelLayout"/> used by the "recognize" command.
/// "capture-ocr" is an action command, so the launcher is hidden while the region is captured; the result is shown
/// here, reusing the same panel, OCR parameters, and text output format as the "recognize" command.
/// </summary>
internal sealed partial class OcrResultWindow : Window
{
    private readonly OcrPanelLayout _layout;
    private readonly WindowLayoutContext _context;

    public OcrResultWindow(
        IPluginContext plugin,
        IUiDispatcher dispatcher,
        OcrEngine engine,
        OcrSource source,
        string commandId)
    {
        InitializeComponent();
        // 独立窗口没有宿主启动器的外框，需要自己铺一层页面底色，否则内容区会透出透明/黑底。
        Background = new OcrPalette().Page;

        _context = new WindowLayoutContext(this, plugin, dispatcher, commandId);
        _layout = new OcrPanelLayout(_context, engine, source);
        LayoutHost.Content = _layout.Root;
        Closed += OnClosed;
        KeyDown += OnKeyDown;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        KeyDown -= OnKeyDown;
        _context.Cancel();
        _layout.DisposeAsync().AsTask().GetAwaiter().GetResult();
        LayoutHost.Content = null;
    }

    /// <summary>
    /// 与启动器里的界面命令一致：按 Esc 直接关闭识别面板。
    /// Matches UI commands inside the launcher: Esc closes the OCR panel.
    /// </summary>
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    /// <summary>
    /// 执行面板通过 <see cref="ILayoutContext.Close"/> 交回的收尾动作。
    /// Runs the wrap-up action handed back by the panel through <see cref="ILayoutContext.Close"/>.
    /// </summary>
    private void Complete(CommandAction? action)
    {
        if (action is CommandAction.KeepOpen { Toast: { } message })
        {
            _layout.ShowActionWarning(message);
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
            _layout.ShowActionWarning(Strings.view_ocr_result_window_clipboard_write_failed_try_again.CurrentValue);
            return;
        }

        Close();
        if (action is CommandAction.PasteText)
        {
            _ = PasteToForegroundAsync();
        }
    }

    /// <summary>
    /// 等窗口关闭、焦点回到前台窗口后再发送 Ctrl+V。
    /// Waits for the window to close and focus to return to the previous window before sending Ctrl+V.
    /// </summary>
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
        private readonly OcrResultWindow _window;
        private readonly CancellationTokenSource _cts = new();

        public WindowLayoutContext(
            OcrResultWindow window,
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
