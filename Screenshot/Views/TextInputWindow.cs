using AwAUI.Platform;
using AwAUI.UI;
using Screenshot.Localization;

namespace Screenshot.Views;

internal sealed class TextInputWindow : ScreenshotWindowBase
{
    private readonly TextInputView _view;
    private TaskCompletionSource<string?>? _completion;
    private bool _finished;

    public TextInputWindow() : base(new WindowOptions
    {
        Title = Strings.view_text_input_window_add_text.CurrentValue,
        Size = new AwAUI.Size(360, 170),
        Resizable = false,
        StartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
        Topmost = true,
        Decorations = WindowDecorations.ExtendClientArea,
        Backdrop = WindowBackdrop.None,
    }, new TextInputView())
    {
        _view = (TextInputView)GetContentNode();
        _view.Complete = Finish;
    }

    private Node GetContentNode() => NativeWindow.Content ?? throw new InvalidOperationException("Missing content");

    internal Task<string?> ShowForResultAsync(AwAUI.UI.Window? owner = null)
    {
        _completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (owner is not null) Window.Owner = owner;
        Show();
        Activate();
        return _completion.Task;
    }

    private void Finish(string? text)
    {
        if (_finished) return;
        _finished = true;
        var tcs = _completion;
        Close();
        tcs?.TrySetResult(text);
    }

    protected override void OnWindowClosed()
    {
        base.OnWindowClosed();
        if (_finished) return;
        _finished = true;
        _completion?.TrySetResult(null);
    }
}
