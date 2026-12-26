using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using XTools.Contracts;
using Color.Capture;
using Color.Services;
using Color.Localization;

namespace Color.Views;

/// <summary>取色会话的一次用户选择：确认（带颜色）或取消。</summary>
internal readonly record struct PickerChoice(bool Confirmed, RgbColor Color);

/// <summary>
/// 一次取色覆盖层交互：等待确认 / 取消、用覆盖窗的 Avalonia Clipboard 写纯文本、失败后显示可重试提示并等待下一次选择。
/// One picker overlay interaction: waits for confirm/cancel, writes plain text through the overlay's Avalonia clipboard,
/// shows a retryable prompt on failure, and waits for the next choice.
/// </summary>
internal interface IPickerInteraction : IAsyncDisposable
{
    Task<PickerChoice> NextChoiceAsync(CancellationToken cancellationToken);

    Task<bool> TryWriteClipboardAsync(string text, CancellationToken cancellationToken);

    Task NotifyCopyFailedAsync(CancellationToken cancellationToken);
}

/// <summary>为一次抓取快照创建每屏覆盖窗的展示器；测试可替换为替身。</summary>
internal interface IPickerPresenter
{
    Task<IPickerInteraction> ShowAsync(DesktopSnapshot snapshot, PhysicalPoint cursor, CancellationToken cancellationToken);
}

/// <summary>
/// 真实覆盖层展示器：经宿主 Dispatcher 在 UI 线程为每台显示器创建无边框置顶窗口。
/// Real overlay presenter: creates a borderless topmost window per monitor on the UI thread through the host dispatcher.
/// </summary>
internal sealed class PickerOverlayPresenter : IPickerPresenter
{
    private readonly IUiDispatcher _dispatcher;
    private readonly IPluginLogger _log;

    public PickerOverlayPresenter(IUiDispatcher dispatcher, IPluginLogger log)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<IPickerInteraction> ShowAsync(
        DesktopSnapshot snapshot,
        PhysicalPoint cursor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var interaction = new PickerOverlayInteraction(snapshot, cursor, _dispatcher, _log);
        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                interaction.CreateWindows();
            }).ConfigureAwait(false);
            return interaction;
        }
        catch
        {
            await interaction.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>
/// 多屏覆盖窗控制器：共享采样点、确认 / 取消互斥、剪贴板写入与失败提示。
/// Multi-monitor overlay controller: shared sample point, mutually exclusive confirm/cancel, clipboard writes and failure prompt.
/// </summary>
internal sealed class PickerOverlayInteraction : IPickerInteraction
{
    private const int StateIdle = 0;
    private const int StateConfirming = 1;
    private const int StateFinished = 2;

    private readonly DesktopSnapshot _snapshot;
    private readonly IUiDispatcher _dispatcher;
    private readonly IPluginLogger _log;
    private readonly List<PickerOverlayWindow> _windows = [];
    private readonly object _gate = new();

    private TaskCompletionSource<PickerChoice>? _pending;
    private int _state = StateIdle;
    private DesktopFrame _sampleFrame;
    private int _sampleX;
    private int _sampleY;
    private bool _disposed;

    public PickerOverlayInteraction(
        DesktopSnapshot snapshot,
        PhysicalPoint cursor,
        IUiDispatcher dispatcher,
        IPluginLogger log)
    {
        _snapshot = snapshot;
        _dispatcher = dispatcher;
        _log = log;
        if (snapshot.TryFindFrame(cursor.X, cursor.Y, out var frame) && frame is not null)
        {
            _sampleFrame = frame;
            _sampleX = cursor.X;
            _sampleY = cursor.Y;
        }
        else
        {
            // 光标落在显示器空隙或屏外时退回第一台显示器的可见位置。
            _sampleFrame = snapshot.Frames[0];
            _sampleX = Math.Clamp(cursor.X, _sampleFrame.Left, _sampleFrame.Right - 1);
            _sampleY = Math.Clamp(cursor.Y, _sampleFrame.Top, _sampleFrame.Bottom - 1);
        }
    }

    public int WindowCount => _windows.Count;

    /// <summary>在 UI 线程创建并显示所有覆盖窗。</summary>
    public void CreateWindows()
    {
        try
        {
            foreach (var frame in _snapshot.Frames)
            {
                var window = new PickerOverlayWindow(frame, this);
                _windows.Add(window);
            }

            foreach (var window in _windows)
            {
                window.Show();
            }

            ApplySampleToWindows();
            var active = FindWindowFor(_sampleFrame);
            active?.Activate();
            active?.FocusForInput();
        }
        catch
        {
            CloseWindowsOnUiThread();
            throw;
        }
    }

    public Task<PickerChoice> NextChoiceAsync(CancellationToken cancellationToken)
    {
        TaskCompletionSource<PickerChoice> tcs;
        lock (_gate)
        {
            if (_disposed || _state == StateFinished)
            {
                return Task.FromCanceled<PickerChoice>(
                    cancellationToken.IsCancellationRequested ? cancellationToken : new CancellationToken(true));
            }

            tcs = new TaskCompletionSource<PickerChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = tcs;
        }

        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        }

        return tcs.Task;
    }

    public async Task<bool> TryWriteClipboardAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _dispatcher.InvokeAsync(() =>
        {
            var window = FindWindowFor(_sampleFrame);
            var clipboard = window is null ? null : TopLevel.GetTopLevel(window)?.Clipboard;
            if (clipboard is null)
            {
                tcs.TrySetResult(false);
                return;
            }

            _ = WriteTextCoreAsync(clipboard, text, tcs);
        }).ConfigureAwait(false);

        using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task NotifyCopyFailedAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }

        await _dispatcher.InvokeAsync(() =>
        {
            lock (_gate)
            {
                if (_state == StateConfirming)
                {
                    _state = StateIdle;
                }
            }

            foreach (var window in _windows)
            {
                window.SetFailureVisible(true);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>由覆盖窗指针移动调用（UI 线程）。</summary>
    public void HandlePointerMoved(DesktopFrame frame, double dipX, double dipY)
    {
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }
        }

        var global = ToGlobal(frame, dipX, dipY);
        UpdateSample(global.X, global.Y);
    }

    /// <summary>由覆盖窗指针按下调用（UI 线程）。</summary>
    public void HandlePointerPressed(DesktopFrame frame, double dipX, double dipY, bool rightButton, bool leftButton)
    {
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }
        }

        var global = ToGlobal(frame, dipX, dipY);
        UpdateSample(global.X, global.Y);
        if (rightButton)
        {
            Cancel();
        }
        else if (leftButton)
        {
            Confirm();
        }
    }

    /// <summary>由覆盖窗键盘事件调用（UI 线程）。</summary>
    public void HandleKey(Key key)
    {
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }
        }

        switch (key)
        {
            case Key.Escape:
                Cancel();
                break;
            case Key.Enter:
                Confirm();
                break;
            case Key.Left:
                StepSample(-1, 0);
                break;
            case Key.Right:
                StepSample(1, 0);
                break;
            case Key.Up:
                StepSample(0, -1);
                break;
            case Key.Down:
                StepSample(0, 1);
                break;
        }
    }

    private void StepSample(int dx, int dy)
    {
        var next = PickerGeometry.MoveSample(_sampleFrame, _sampleX, _sampleY, dx, dy);
        UpdateSample(next.X, next.Y);
    }

    private void UpdateSample(int globalX, int globalY)
    {
        if (!_snapshot.TryFindFrame(globalX, globalY, out var frame) || frame is null)
        {
            return;
        }

        _sampleFrame = frame;
        _sampleX = globalX;
        _sampleY = globalY;
        ApplySampleToWindows();
    }

    private void ApplySampleToWindows()
    {
        foreach (var window in _windows)
        {
            var active = ReferenceEquals(window.Frame, _sampleFrame);
            window.UpdateMagnifier(active, _sampleFrame, _sampleX, _sampleY);
        }
    }

    private void Confirm()
    {
        TaskCompletionSource<PickerChoice>? pending;
        PickerChoice choice;
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }

            if (!_snapshot.TrySample(_sampleX, _sampleY, out var color))
            {
                return;
            }

            _state = StateConfirming;
            pending = _pending;
            _pending = null;
            choice = new PickerChoice(true, color);
        }

        foreach (var window in _windows)
        {
            window.SetFailureVisible(false);
        }

        pending?.TrySetResult(choice);
    }

    private void Cancel()
    {
        TaskCompletionSource<PickerChoice>? pending;
        lock (_gate)
        {
            if (_state != StateIdle || _disposed)
            {
                return;
            }

            _state = StateFinished;
            pending = _pending;
            _pending = null;
        }

        pending?.TrySetResult(new PickerChoice(false, default));
    }

    private async Task WriteTextCoreAsync(IClipboard clipboard, string text, TaskCompletionSource<bool> tcs)
    {
        try
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
            tcs.TrySetResult(true);
        }
        catch (Exception ex)
        {
            _log.Warn($"写入剪贴板失败：{ex.GetType().Name}");
            tcs.TrySetResult(false);
        }
    }

    private static PhysicalPoint ToGlobal(DesktopFrame frame, double dipX, double dipY)
    {
        var scale = frame.Scale;
        var x = frame.Left + (int)Math.Floor(dipX * scale);
        var y = frame.Top + (int)Math.Floor(dipY * scale);
        return new PhysicalPoint(
            Math.Clamp(x, frame.Left, frame.Right - 1),
            Math.Clamp(y, frame.Top, frame.Bottom - 1));
    }

    private PickerOverlayWindow? FindWindowFor(DesktopFrame frame)
    {
        foreach (var window in _windows)
        {
            if (ReferenceEquals(window.Frame, frame))
            {
                return window;
            }
        }

        return _windows.Count > 0 ? _windows[0] : null;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        TaskCompletionSource<PickerChoice>? pending;
        lock (_gate)
        {
            _state = StateFinished;
            pending = _pending;
            _pending = null;
        }

        pending?.TrySetCanceled();

        if (_dispatcher.CheckAccess())
        {
            CloseWindowsOnUiThread();
        }
        else
        {
            try
            {
                _dispatcher.InvokeAsync(CloseWindowsOnUiThread).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _log.Warn($"关闭取色覆盖窗失败：{ex.GetType().Name}");
            }
        }

        return ValueTask.CompletedTask;
    }

    private void CloseWindowsOnUiThread()
    {
        var windows = _windows.ToArray();
        _windows.Clear();
        foreach (var window in windows)
        {
            try
            {
                window.DetachAndDispose();
            }
            catch (Exception ex)
            {
                _log.Debug($"释放取色覆盖窗失败：{ex.GetType().Name}");
            }
        }
    }
}

/// <summary>
/// 单屏覆盖窗：显示该屏冻结快照（禁用平滑放大）、鼠标旁 11 × 11 放大镜、中心色块与大写 HEX。
/// Per-monitor overlay: shows the frozen snapshot (no smoothing), an 11×11 magnifier beside the cursor, the center swatch and uppercase HEX.
/// </summary>
internal sealed partial class PickerOverlayWindow : Window
{
    private readonly PickerOverlayInteraction _interaction;
    private readonly Grid _root;
    private readonly Image _image;
    private readonly Canvas _canvas;
    private readonly PickerMagnifier _magnifier;
    private readonly Border _failureBanner;
    private WriteableBitmap? _bitmap;

    public PickerOverlayWindow(DesktopFrame frame, PickerOverlayInteraction interaction)
    {
        Frame = frame;
        _interaction = interaction;

        InitializeComponent();
        _root = RootGrid;
        _image = SnapshotImage;
        _canvas = OverlayCanvas;
        _magnifier = MagnifierView;
        _failureBanner = FailureBanner;

        Width = Math.Max(1, frame.Width / frame.Scale);
        Height = Math.Max(1, frame.Height / frame.Scale);
        Position = new PixelPoint(frame.Left, frame.Top);
        Cursor = new Cursor(StandardCursorType.Cross);

        _bitmap = CreateBitmap(frame);
        _image.Source = _bitmap;
        RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.None);

        _root.PointerMoved += OnPointerMoved;
        _root.PointerPressed += OnPointerPressed;
        KeyDown += OnKeyDown;
    }

    public DesktopFrame Frame { get; }

    public void FocusForInput()
    {
        Focus();
    }

    public void UpdateMagnifier(bool visible, DesktopFrame frame, int sampleX, int sampleY)
    {
        if (!visible)
        {
            _magnifier.IsVisible = false;
            return;
        }

        _magnifier.IsVisible = true;
        _magnifier.Update(frame, sampleX, sampleY);
        var scale = frame.Scale;
        var cursorX = (sampleX - frame.Left) / scale;
        var cursorY = (sampleY - frame.Top) / scale;
        var overlayWidth = Math.Max(1, frame.Width / scale);
        var overlayHeight = Math.Max(1, frame.Height / scale);
        var placement = PickerGeometry.ComputeMagnifierPlacement(
            cursorX,
            cursorY,
            PickerGeometry.MagnifierWidth,
            PickerGeometry.MagnifierHeight,
            overlayWidth,
            overlayHeight);
        Canvas.SetLeft(_magnifier, placement.Left);
        Canvas.SetTop(_magnifier, placement.Top);
    }

    public void SetFailureVisible(bool visible) => _failureBanner.IsVisible = visible;

    public void DetachAndDispose()
    {
        _root.PointerMoved -= OnPointerMoved;
        _root.PointerPressed -= OnPointerPressed;
        KeyDown -= OnKeyDown;
        if (IsVisible)
        {
            Close();
        }

        _magnifier.Release();
        _image.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
        Content = null;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var position = e.GetPosition(_root);
        _interaction.HandlePointerMoved(Frame, position.X, position.Y);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_root);
        var position = point.Position;
        _interaction.HandlePointerPressed(
            Frame,
            position.X,
            position.Y,
            point.Properties.IsRightButtonPressed,
            point.Properties.IsLeftButtonPressed);
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.Enter or Key.Left or Key.Right or Key.Up or Key.Down)
        {
            _interaction.HandleKey(e.Key);
            e.Handled = true;
        }
    }

    private static WriteableBitmap CreateBitmap(DesktopFrame frame)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(frame.Width, frame.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        try
        {
            var tight = frame.CopyTightBgra();
            var rowBytes = frame.Width * 4;
            using var locked = bitmap.Lock();
            for (var y = 0; y < frame.Height; y++)
            {
                Marshal.Copy(tight, y * rowBytes, locked.Address + (y * locked.RowBytes), rowBytes);
            }

            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}

/// <summary>
/// 放大镜控件：11 × 11 像素网格（中心对齐、边缘缺失留空）、中心色块与大写 HEX。
/// Magnifier control: 11×11 pixel grid (centered, edge cells blank when missing), center swatch and uppercase HEX.
/// </summary>
internal sealed class PickerMagnifier : Control
{
    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Avalonia.Media.Color.FromArgb(244, 24, 24, 24));
    private static readonly IBrush BorderBrush = new SolidColorBrush(Avalonia.Media.Color.FromArgb(220, 255, 255, 255));
    private static readonly IBrush GridLineBrush = new SolidColorBrush(Avalonia.Media.Color.FromArgb(70, 255, 255, 255));
    private static readonly IBrush WhiteBrush = Brushes.White;
    private static readonly Typeface MonoTypeface =
        new(new FontFamily("Cascadia Mono, Consolas, Courier New"), FontStyle.Normal, FontWeight.SemiBold);

    private DesktopFrame? _frame;
    private int _sampleX;
    private int _sampleY;

    public void Update(DesktopFrame frame, int sampleX, int sampleY)
    {
        _frame = frame;
        _sampleX = sampleX;
        _sampleY = sampleY;
        InvalidateVisual();
    }

    public void Release()
    {
        _frame = null;
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width > 0 ? Bounds.Width : PickerGeometry.MagnifierWidth;
        var height = Bounds.Height > 0 ? Bounds.Height : PickerGeometry.MagnifierHeight;
        var outer = new Rect(0.5, 0.5, Math.Max(0, width - 1), Math.Max(0, height - 1));
        context.DrawRectangle(BackgroundBrush, new Pen(BorderBrush, PickerGeometry.BorderThickness), outer, 8, 8);

        var gridX = PickerGeometry.BorderThickness + PickerGeometry.Padding;
        var gridY = PickerGeometry.BorderThickness + PickerGeometry.Padding;
        var cell = PickerGeometry.CellSize;
        var frame = _frame;

        if (frame is not null)
        {
            var gridPen = new Pen(GridLineBrush, 0.5);
            for (var dy = -PickerGeometry.GridRadius; dy <= PickerGeometry.GridRadius; dy++)
            {
                for (var dx = -PickerGeometry.GridRadius; dx <= PickerGeometry.GridRadius; dx++)
                {
                    var sample = PickerGeometry.SampleCell(frame, _sampleX, _sampleY, dx, dy);
                    if (sample is not { } color)
                    {
                        continue; // 边缘缺失格留空
                    }

                    var rect = new Rect(
                        gridX + ((dx + PickerGeometry.GridRadius) * cell),
                        gridY + ((dy + PickerGeometry.GridRadius) * cell),
                        cell,
                        cell);
                    context.DrawRectangle(
                        new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B)),
                        gridPen,
                        rect);
                }
            }

            // 中心格高亮
            var center = new Rect(
                gridX + (PickerGeometry.GridRadius * cell) + 1,
                gridY + (PickerGeometry.GridRadius * cell) + 1,
                cell - 2,
                cell - 2);
            context.DrawRectangle(null, new Pen(Brushes.Black, 3), center);
            context.DrawRectangle(null, new Pen(Brushes.White, 1.5), center);
        }

        var infoTop = gridY + (PickerGeometry.GridSize * cell) + 6;
        var swatchSize = 28;
        if (frame is not null && frame.TrySample(_sampleX, _sampleY, out var centerColor))
        {
            var swatch = new Rect(gridX, infoTop, swatchSize, swatchSize);
            context.DrawRectangle(
                new SolidColorBrush(Avalonia.Media.Color.FromRgb(centerColor.R, centerColor.G, centerColor.B)),
                new Pen(BorderBrush, 1),
                swatch,
                4,
                4);

            var hex = centerColor.Hex;
            var text = new FormattedText(
                hex,
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MonoTypeface,
                15,
                WhiteBrush);
            context.DrawText(text, new Point(gridX + swatchSize + 10, infoTop + ((swatchSize - text.Height) / 2)));
        }
    }
}
