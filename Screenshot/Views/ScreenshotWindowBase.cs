using Screenshot.Services;
using AwAUI.Platform;
using AwAUI.UI;
using XTools.Contracts;

namespace Screenshot.Views;

internal interface IScreenshotWindow
{
    bool IsVisible { get; }
    bool IsClosed { get; }
    StorageProvider? Files { get; }
    AwAUI.UI.Window NativeWindow { get; }
    event EventHandler? Closed;
    void Show();
    void Activate();
    void Close();
}

internal abstract class ScreenshotWindowBase : IScreenshotWindow
{
    protected ScreenshotWindowBase(WindowOptions options, Node content)
    {
        PluginStyles.EnsureRegistered();
        NativeWindow = new AwAUI.UI.Window(options) { Content = content };
        NativeWindow.Closed += _ => HandleClosed();
    }

    public AwAUI.UI.Window NativeWindow { get; }
    protected AwAUI.UI.Window Window => NativeWindow;
    public virtual bool IsVisible => NativeWindow.IsVisible;
    public virtual bool IsClosed => NativeWindow.IsClosed;
    public StorageProvider? Files => NativeWindow.Platform?.Files;
    public event EventHandler? Closed;
    private bool _closedRaised;

    public virtual void Show() => NativeWindow.Show();
    public virtual void Activate() => NativeWindow.Activate();
    public virtual void Close() => NativeWindow.Close();

    private void HandleClosed()
    {
        if (_closedRaised) return;
        _closedRaised = true;
        OnWindowClosed();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    protected virtual void OnWindowClosed() { }

    protected void CloseWithResult(object? result) => NativeWindow.Close(result);
}

internal sealed class StandaloneLayoutContext : ILayoutContext
{
    private readonly Action<CommandAction> _onClose;
    private readonly CancellationTokenSource _cts = new();

    public StandaloneLayoutContext(IPluginContext plugin, IUiDispatcher dispatcher, string commandId, Action<CommandAction> onClose)
    {
        Plugin = plugin;
        Dispatcher = dispatcher;
        CommandId = commandId;
        _onClose = onClose;
    }

    public IPluginContext Plugin { get; }
    public string CommandId { get; }
    public CancellationToken CancellationToken => _cts.Token;
    public IUiDispatcher Dispatcher { get; }
    public void Close(CommandAction action) => _onClose(action);

    public void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }
}
