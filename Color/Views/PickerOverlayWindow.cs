using AwAUI.Platform;
using AwAUI.UI;
using Color.Capture;
using Color.Localization;

namespace Color.Views;

/// <summary>单屏无边框取色窗口生命周期包装；界面节点全部在 PickerOverlayView.awaui 中声明。</summary>
internal sealed class PickerOverlayWindow : IPickerOverlayWindowHandle
{
    private readonly AwAUI.UI.Window _window;
    private readonly PickerOverlayView _view;

    public PickerOverlayWindow(DesktopFrame frame, PickerOverlayInteraction interaction)
    {
        Frame = frame;
        _view = new PickerOverlayView(frame, interaction);
        _window = new AwAUI.UI.Window(new WindowOptions
        {
            Title = Strings.color_picker_overlay_054.CurrentValue,
            Size = new AwAUI.Size((float)Math.Max(1, frame.Width / frame.Scale), (float)Math.Max(1, frame.Height / frame.Scale)),
            Position = new AwAUI.Point(frame.Left, frame.Top),
            StartupLocation = WindowStartupLocation.Manual,
            Decorations = WindowDecorations.None,
            Backdrop = WindowBackdrop.None,
            Resizable = false,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = true,
        })
        {
            Content = _view,
            Decorations = WindowDecorations.None,
            Backdrop = WindowBackdrop.None,
            Resizable = false,
            Topmost = true,
            ShowInTaskbar = false,
            Position = new AwAUI.Point(frame.Left, frame.Top),
        };
    }

    public DesktopFrame Frame { get; }
    public bool IsOpen => !_window.IsClosed && _window.IsShown;

    public void Show()
    {
        _window.Position = new AwAUI.Point(Frame.Left, Frame.Top);
        _window.Show();
    }

    public void Activate() => _window.Activate();
    public void FocusForInput() => _view.FocusRoot();

    public void UpdateMagnifier(bool visible, DesktopFrame frame, int sampleX, int sampleY) =>
        _view.UpdateMagnifier(visible, frame, sampleX, sampleY);

    public void SetFailureVisible(bool visible) => _view.SetFailureVisible(visible);

    public Task<bool> WriteTextAsync(string text, CancellationToken cancellationToken) =>
        _window.Platform.Clipboard.SetTextAsync(text, cancellationToken);

    public void DetachAndDispose()
    {
        _view.DisposeView();
        if (!_window.IsClosed) _window.Close();
    }
}
