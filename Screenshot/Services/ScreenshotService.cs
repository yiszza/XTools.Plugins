using Screenshot.Localization;
using System.Drawing;
using XTools.Contracts;
using Screenshot.Capture;
using Screenshot.Ocr;
using Screenshot.Translation;
using Screenshot.Views;

namespace Screenshot.Services;

/// <summary>
/// 截图编排：等启动器隐藏、抓屏、选择区域、长截图拼接，把结果置入剪贴板并打开标注编辑窗口；
/// 同时负责“截图并识别”与“截图并翻译”：抓屏、框选区域、裁剪选区，再把结果交给 OCR / 翻译结果窗口。
/// Capture orchestration: wait for the launcher to hide, grab the screen, select a region, stitch long captures,
/// put the result on the clipboard, and open the annotation editor; it also drives "capture and recognize" and
/// "capture and translate": grab the screen, select a region, crop it, and hand it to the OCR or translation window.
/// </summary>
internal sealed class ScreenshotService : IAsyncDisposable
{
    /// <summary>
    /// 启动器隐藏后等待画面稳定的时间（毫秒）。
    /// How long to wait for the desktop to settle after the launcher hides, in milliseconds.
    /// </summary>
    private const int HideSettleMilliseconds = 320;

    /// <summary>
    /// 蒙版窗口关闭后等待桌面恢复的时间（毫秒）。
    /// How long to wait for the desktop to settle after the overlay closes, in milliseconds.
    /// </summary>
    private const int OverlayCloseDelayMilliseconds = 140;

    /// <summary>
    /// 长截图抓帧间隔（毫秒）。
    /// Frame polling interval for long captures, in milliseconds.
    /// </summary>
    private const int LongCapturePollMilliseconds = 120;

    /// <summary>
    /// “截图并识别”命令标识，交给识别结果窗口的布局上下文。
    /// Command id of "capture and recognize", handed to the OCR result window's layout context.
    /// </summary>
    public const string CaptureOcrCommandId = "capture-ocr";

    /// <summary>
    /// “截图并翻译”命令标识，交给翻译结果窗口的布局上下文。
    /// Command id of "capture and translate", handed to the translation result window's layout context.
    /// </summary>
    public const string CaptureTranslateCommandId = "capture-translate";

    private readonly IPluginContext _context;
    private readonly IPluginLogger _log;
    private readonly OcrEngine _ocr;
    private readonly TranslationPool _translations;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<IScreenshotWindow> _windows = [];
    private IUiDispatcher? _dispatcher;

    public ScreenshotService(IPluginContext context, OcrEngine ocr, TranslationPool translations)
    {
        _context = context;
        _log = context.Log;
        _ocr = ocr;
        _translations = translations;
        SaveDirectory = context.Storage.Get("saveDirectory") is { Length: > 0 } saved
            ? saved
            : ShotStore.ResolveDefaultDirectory(context);
    }

    /// <summary>
    /// 当前保存目录。
    /// The current save directory.
    /// </summary>
    public string SaveDirectory { get; private set; }

    internal IPluginStorage Storage => _context.Storage;

    internal void SetSaveDirectory(string path)
    {
        var directory = path.Length == 0 ? ShotStore.ResolveDefaultDirectory(_context) : Path.GetFullPath(path);
        Directory.CreateDirectory(directory);
        Storage.Set("saveDirectory", path.Length == 0 ? null : directory);
        SaveDirectory = directory;
    }

    /// <summary>
    /// 最近保存的截图。
    /// The most recently saved screenshots.
    /// </summary>
    public IReadOnlyList<RecentShot> GetRecentShots(int maximum) => ShotStore.Enumerate(SaveDirectory, maximum);

    /// <summary>
    /// 快捷键截图立即开始，从启动器执行时等窗口隐藏。
    /// Hotkeys capture immediately. Launcher invocations wait for the window to hide.
    /// </summary>
    public Task StartCaptureAsync(ShotMode mode, IUiDispatcher dispatcher, bool waitForHide)
    {
        _dispatcher = dispatcher;
        var token = _lifetime.Token;
        return Task.Run(() => RunCaptureAsync(mode, dispatcher, waitForHide, token), CancellationToken.None);
    }

    /// <summary>
    /// 启动一次后台“截图并识别”任务；宿主随后按命令返回值隐藏启动器，任务会先等待启动器离开屏幕，
    /// 再冻结桌面、让用户框选区域、裁剪选区并打开识别结果窗口。
    /// Starts a background "capture and recognize" task; the host hides the launcher from the returned action,
    /// the task waits for it to leave the screen, freezes the desktop, lets the user drag a region, crops it,
    /// and opens the OCR result window.
    /// </summary>
    public void StartCaptureOcr(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        var token = _lifetime.Token;
        _ = Task.Run(() => RunCaptureOcrAsync(dispatcher, token), CancellationToken.None);
    }

    /// <summary>
    /// 启动一次后台“截图并翻译”任务；宿主随后按命令返回值隐藏启动器，任务会先等待启动器离开屏幕，
    /// 再冻结桌面、让用户框选区域、裁剪选区、打开翻译结果窗口并依次执行 OCR 与翻译。
    /// Starts a background "capture and translate" task; the host hides the launcher from the returned action,
    /// the task waits for it to leave the screen, freezes the desktop, lets the user drag a region, crops it,
    /// opens the translation window, and runs OCR followed by translation.
    /// </summary>
    public void StartCaptureTranslate(IUiDispatcher dispatcher, ParsedInput input)
    {
        _dispatcher = dispatcher;
        var token = _lifetime.Token;
        _ = Task.Run(() => RunCaptureTranslateAsync(dispatcher, input, token), CancellationToken.None);
    }

    /// <summary>
    /// 把一张 PNG 保存到当前保存目录，返回完整路径；失败时返回空字符串。
    /// Saves PNG bytes to the current save directory and returns the full path, or an empty string on failure.
    /// </summary>
    public string SavePng(byte[] png)
    {
        try
        {
            var path = ShotStore.Save(png, SaveDirectory);
            _log.Info($"截图已保存到 {path}。");
            return path;
        }
        catch (Exception exception)
        {
            _log.Error($"截图保存失败：{SaveDirectory}", exception);
            return string.Empty;
        }
    }

    private async Task RunCaptureAsync(ShotMode mode, IUiDispatcher dispatcher, bool waitForHide, CancellationToken token)
    {
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (waitForHide)
                    await Task.Delay(HideSettleMilliseconds, token).ConfigureAwait(false);
                switch (mode)
                {
                    case ShotMode.Region:
                    case ShotMode.Long:
                        await CaptureRegionAsync(mode, dispatcher, token).ConfigureAwait(false);
                        break;

                    default:
                        await CaptureFullScreenAsync(dispatcher, token).ConfigureAwait(false);
                        break;
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _log.Debug("截图任务被取消。");
        }
        catch (Exception exception)
        {
            _log.Error("截图失败。", exception);
        }
    }

    private async Task RunCaptureOcrAsync(IUiDispatcher dispatcher, CancellationToken token)
    {
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await Task.Delay(HideSettleMilliseconds, token).ConfigureAwait(false);
                await CaptureOcrAsync(dispatcher, token).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _log.Debug("截图识别任务被取消。");
        }
        catch (Exception exception)
        {
            _log.Error("截图识别失败。", exception);
        }
    }

    private async Task RunCaptureTranslateAsync(IUiDispatcher dispatcher, ParsedInput input, CancellationToken token)
    {
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await Task.Delay(HideSettleMilliseconds, token).ConfigureAwait(false);
                await CaptureTranslateAsync(dispatcher, input, token).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            _log.Debug("截图翻译任务被取消。");
        }
        catch (Exception exception)
        {
            _log.Error("截图翻译失败。", exception);
        }
    }

    private async Task CaptureOcrAsync(IUiDispatcher dispatcher, CancellationToken token)
    {
        var png = await CaptureSelectionPngAsync(dispatcher, token).ConfigureAwait(false);
        if (png is null)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        await ShowOcrResultAsync(dispatcher, OcrSource.FromBytes(png, Strings.service_captured_selection.CurrentValue), token).ConfigureAwait(false);
    }

    private async Task CaptureTranslateAsync(IUiDispatcher dispatcher, ParsedInput input, CancellationToken token)
    {
        var png = await CaptureSelectionPngAsync(dispatcher, token).ConfigureAwait(false);
        if (png is null)
        {
            return;
        }

        token.ThrowIfCancellationRequested();
        await ShowTranslateResultAsync(dispatcher, OcrSource.FromBytes(png, Strings.service_captured_selection.CurrentValue), input, token).ConfigureAwait(false);
    }

    /// <summary>
    /// 冻结光标所在显示器、让用户框选区域并返回裁剪后的 PNG；“截图并识别”与“截图并翻译”共用同一套截图流程。
    /// Freezes the monitor under the cursor, lets the user select a region, and returns the cropped PNG; shared by
    /// "capture and recognize" and "capture and translate".
    /// </summary>
    private async Task<byte[]?> CaptureSelectionPngAsync(IUiDispatcher dispatcher, CancellationToken token)
    {
        var monitor = ScreenGeometry.MonitorUnderCursor();
        byte[] frozen;
        using (var snapshot = ScreenCapture.Capture(monitor.Bounds))
        {
            frozen = ImageCodec.EncodePng(snapshot);
        }

        // 复用区域截图的冻结快照与框选蒙版：只选区域，不进入标注；裁剪直接取快照，避免重复抓屏。
        // Reuse the region capture's frozen snapshot and selection overlay: select only, no annotation; the crop comes
        // straight from the frozen snapshot instead of grabbing the screen twice.
        var result = await ShowOverlayAsync(
            dispatcher,
            frozen,
            monitor,
            annotateInline: false,
            token).ConfigureAwait(false);
        if (result is null || result.Canceled || result.Region is not { } region)
        {
            return null;
        }

        using var source = ImageCodec.DecodePng(frozen);
        using var cropped = ImageCodec.Crop(source, new Rectangle(region.X, region.Y, region.Width, region.Height));
        return ImageCodec.EncodePng(cropped);
    }

    private async Task ShowTranslateResultAsync(
        IUiDispatcher dispatcher,
        OcrSource source,
        ParsedInput input,
        CancellationToken token)
    {
        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var window = new TranslateResultWindow(_context, dispatcher, _translations, _ocr, source, input);
                TrackWindow(window);
                window.Closed += (_, _) => UntrackWindow(window);
                window.Show();
                window.Activate();
            }
            catch (OperationCanceledException)
            {
                // 插件正在卸载，不再打开新窗口。
            }
            catch (Exception exception)
            {
                _log.Error("无法打开翻译结果窗口。", exception);
            }
        }).ConfigureAwait(false);
    }

    private async Task ShowOcrResultAsync(IUiDispatcher dispatcher, OcrSource source, CancellationToken token)
    {
        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var window = new OcrResultWindow(_context, dispatcher, _ocr, source, CaptureOcrCommandId);
                TrackWindow(window);
                window.Closed += (_, _) => UntrackWindow(window);
                window.Show();
                window.Activate();
            }
            catch (OperationCanceledException)
            {
                // 插件正在卸载，不再打开新窗口。
            }
            catch (Exception exception)
            {
                _log.Error("无法打开文字识别结果窗口。", exception);
            }
        }).ConfigureAwait(false);
    }

    private async Task CaptureFullScreenAsync(IUiDispatcher dispatcher, CancellationToken token)
    {
        byte[] png;
        using (var shot = ScreenCapture.CaptureVirtualScreen())
        {
            png = ImageCodec.EncodePng(shot);
        }

        token.ThrowIfCancellationRequested();
        var annotated = await AnnotateInMaskAsync(dispatcher, png, showLongShot: false, token).ConfigureAwait(false);
        if (annotated is not null)
        {
            await CommitPngAsync(annotated, token).ConfigureAwait(false);
        }
    }

    private async Task CaptureRegionAsync(ShotMode mode, IUiDispatcher dispatcher, CancellationToken token)
    {
        var monitor = ScreenGeometry.MonitorUnderCursor();
        var targets = WindowTarget.Snapshot(monitor.Bounds);
        byte[] frozen;
        using (var snapshot = ScreenCapture.Capture(monitor.Bounds))
        {
            frozen = ImageCodec.EncodePng(snapshot);
        }

        var result = await ShowOverlayAsync(
            dispatcher,
            frozen,
            monitor,
            annotateInline: mode == ShotMode.Region,
            token,
            targets).ConfigureAwait(false);
        if (result is null)
        {
            return;
        }

        if ((mode == ShotMode.Long || result.StartLongShot) && result.Region is { } longArea)
        {
            await CaptureLongFromRegionAsync(dispatcher, monitor, longArea, token).ConfigureAwait(false);
            return;
        }

        if (result.AnnotatedPng is not { Length: > 0 } png)
        {
            return;
        }

        await CommitPngAsync(png, token).ConfigureAwait(false);
    }

    private async Task CaptureLongFromRegionAsync(
        IUiDispatcher dispatcher,
        MonitorInfo monitor,
        PixelRect area,
        CancellationToken token)
    {
        var screenRect = new Rectangle(
            monitor.Bounds.X + area.X,
            monitor.Bounds.Y + area.Y,
            area.Width,
            area.Height);

        // 用选区外围的四条蒙版保持遮罩可见，选区内部不覆盖任何窗口，页面可见并能正常滚动。
        // Keep the mask visible as four strips around the selection; nothing covers the selection itself so the page stays visible and scrollable.
        var maskWindows = new List<IScreenshotWindow>(4);
        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                foreach (var window in LongCaptureMask.Create(monitor, area))
                {
                    var maskWindow = window;
                    maskWindows.Add(maskWindow);
                    TrackWindow(maskWindow);
                    maskWindow.Closed += (_, _) => UntrackWindow(maskWindow);
                    maskWindow.Show();
                }
            }
            catch (Exception exception)
            {
                _log.Error("无法显示长截图选区蒙版。", exception);
            }
        }).ConfigureAwait(false);

        try
        {
            // 等原选区蒙版彻底关闭、桌面恢复后再抓第一帧。
            await Task.Delay(OverlayCloseDelayMilliseconds, token).ConfigureAwait(false);

            var firstFrame = ScreenCapture.Capture(screenRect);
            var stitcher = new ScrollStitcher(firstFrame);
            firstFrame.Dispose();
            try
            {
                var finished = await RunLongCaptureLoopAsync(dispatcher, monitor, area, screenRect, stitcher, token).ConfigureAwait(false);
                if (!finished)
                {
                    return;
                }

                byte[] png;
                using (var stitched = stitcher.Compose())
                {
                    png = ImageCodec.EncodePng(stitched);
                }

                token.ThrowIfCancellationRequested();
                await CloseWindowsAsync(dispatcher, maskWindows).ConfigureAwait(false);
                var annotated = await AnnotateInMaskAsync(dispatcher, png, showLongShot: false, token).ConfigureAwait(false);
                if (annotated is not null)
                {
                    await CommitPngAsync(annotated, token).ConfigureAwait(false);
                }
            }
            finally
            {
                stitcher.Dispose();
            }
        }
        finally
        {
            await CloseWindowsAsync(dispatcher, maskWindows).ConfigureAwait(false);
        }
    }

    private async Task CloseWindowsAsync(IUiDispatcher dispatcher, List<IScreenshotWindow> windows)
    {
        if (windows.Count == 0)
        {
            return;
        }

        var copy = windows.ToArray();
        windows.Clear();
        await dispatcher.InvokeAsync(() =>
        {
            foreach (var window in copy)
            {
                try
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                }
                catch (Exception exception)
                {
                    _log.Debug($"关闭蒙版窗口失败：{exception.Message}");
                }
            }
        }).ConfigureAwait(false);
    }

    private async Task<bool> RunLongCaptureLoopAsync(
        IUiDispatcher dispatcher,
        MonitorInfo monitor,
        PixelRect area,
        Rectangle screenRect,
        ScrollStitcher stitcher,
        CancellationToken token)
    {
        var position = ComputeIndicatorPosition(monitor, area);
        LongCaptureIndicator? indicator = null;
        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                var window = new LongCaptureIndicator(position, stitcher.TotalHeight);
                indicator = window;
                TrackWindow(window);
                window.Closed += (_, _) => UntrackWindow(window);
                window.Show();
            }
            catch (Exception exception)
            {
                _log.Error("无法打开长截图提示窗口。", exception);
            }
        }).ConfigureAwait(false);

        if (indicator is null)
        {
            return false;
        }

        try
        {
            while (!indicator.WasClosed)
            {
                await Task.Delay(LongCapturePollMilliseconds, token).ConfigureAwait(false);
                if (indicator.WasClosed)
                {
                    break;
                }

                // 点击完成后再检查一次当前画面，避免最后一次滚动恰好跨过采样间隔。
                var finishing = indicator.FinishRequested;
                if (!stitcher.ReachedLimit)
                {
                    var wasPaused = stitcher.NeedsOverlap;
                    bool appended;
                    try
                    {
                        using var frame = ScreenCapture.Capture(screenRect);
                        appended = stitcher.TryAppend(frame, out _);
                    }
                    catch (Exception exception)
                    {
                        _log.Debug($"长截图抓帧失败：{exception.Message}");
                        continue;
                    }

                    if (appended || wasPaused != stitcher.NeedsOverlap || stitcher.ReachedLimit)
                    {
                        await dispatcher.InvokeAsync(() =>
                            indicator.UpdateStatus(stitcher.TotalHeight, stitcher.NeedsOverlap, stitcher.ReachedLimit))
                            .ConfigureAwait(false);
                    }
                }

                if (finishing && !stitcher.NeedsOverlap)
                {
                    return !indicator.WasClosed;
                }
            }

            return false;
        }
        finally
        {
            await CloseWindowAsync(dispatcher, indicator).ConfigureAwait(false);
        }
    }

    private async Task CloseWindowAsync(IUiDispatcher dispatcher, IScreenshotWindow? window)
    {
        if (window is null)
        {
            return;
        }

        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _log.Debug($"关闭窗口失败：{exception.Message}");
        }
    }

    private async Task<OverlayResult?> ShowOverlayAsync(
        IUiDispatcher dispatcher,
        byte[] frozen,
        MonitorInfo monitor,
        bool annotateInline,
        CancellationToken token,
        IReadOnlyList<WindowTarget>? targets = null)
    {
        var completion = new TaskCompletionSource<OverlayResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        RegionOverlayWindow? overlay = null;

        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                var window = new RegionOverlayWindow(frozen, monitor, annotateInline, result => completion.TrySetResult(result), targets);
                overlay = window;
                TrackWindow(window);
                window.Closed += (_, _) => UntrackWindow(window);
                window.Show();
                window.Activate();
            }
            catch (Exception exception)
            {
                _log.Error("无法打开截图蒙版窗口。", exception);
                completion.TrySetResult(new OverlayResult(null, null, true, false));
            }
        }).ConfigureAwait(false);

        try
        {
            return await completion.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await CloseWindowAsync(dispatcher, overlay).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<byte[]?> AnnotateInMaskAsync(
        IUiDispatcher dispatcher,
        byte[] png,
        bool showLongShot,
        CancellationToken token)
    {
        var completion = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        MaskAnnotationWindow? window = null;

        await dispatcher.InvokeAsync(() =>
        {
            try
            {
                var mask = new MaskAnnotationWindow(png, showLongShot, result => completion.TrySetResult(result));
                window = mask;
                TrackWindow(mask);
                mask.Closed += (_, _) => UntrackWindow(mask);
                mask.Show();
                mask.Activate();
            }
            catch (Exception exception)
            {
                _log.Error("无法打开截图标注蒙版。", exception);
                completion.TrySetResult(null);
            }
        }).ConfigureAwait(false);

        try
        {
            return await completion.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await CloseWindowAsync(dispatcher, window).ConfigureAwait(false);
            throw;
        }
    }

    private async Task CommitPngAsync(byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var copied = false;
        try
        {
            copied = await Task.Run(() => ClipboardImage.TrySetPng(png), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _log.Error("写入剪贴板失败。", exception);
        }

        _log.Info(copied ? "截图已置入剪贴板。" : "剪贴板正被其他程序占用，未能写入截图。");
        SavePng(png);
    }

    private static PixelPoint ComputeIndicatorPosition(MonitorInfo monitor, PixelRect area)
    {
        const double width = LongCaptureIndicator.WidthDip;
        const double height = LongCaptureIndicator.HeightDip;
        const double margin = 12;

        var scale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var workLeft = (monitor.WorkArea.X - monitor.Bounds.X) / scale;
        var workTop = (monitor.WorkArea.Y - monitor.Bounds.Y) / scale;
        var workWidth = monitor.WorkArea.Width / scale;
        var workHeight = monitor.WorkArea.Height / scale;

        var areaLeft = area.X / scale;
        var areaTop = area.Y / scale;
        var areaWidth = area.Width / scale;
        var areaHeight = area.Height / scale;

        (double X, double Y)[] candidates =
        [
            (areaLeft, areaTop + areaHeight + margin),
            (areaLeft, areaTop - height - margin),
            (areaLeft + areaWidth + margin, areaTop),
            (areaLeft - width - margin, areaTop),
            (workLeft + workWidth - width - margin, workTop + workHeight - height - margin),
        ];

        foreach (var (candidateX, candidateY) in candidates)
        {
            var x = Math.Clamp(candidateX, workLeft, Math.Max(workLeft, workLeft + workWidth - width));
            var y = Math.Clamp(candidateY, workTop, Math.Max(workTop, workTop + workHeight - height));
            var overlaps = x < areaLeft + areaWidth
                && x + width > areaLeft
                && y < areaTop + areaHeight
                && y + height > areaTop;
            if (!overlaps)
            {
                return ToPixelPoint(monitor, scale, x, y);
            }
        }

        var fallbackX = Math.Clamp(workLeft + workWidth - width - margin, workLeft, Math.Max(workLeft, workLeft + workWidth - width));
        var fallbackY = Math.Clamp(workTop + workHeight - height - margin, workTop, Math.Max(workTop, workTop + workHeight - height));
        return ToPixelPoint(monitor, scale, fallbackX, fallbackY);
    }

    private static PixelPoint ToPixelPoint(MonitorInfo monitor, double scale, double xDip, double yDip) =>
        new(
            monitor.Bounds.X + (int)Math.Round(xDip * scale),
            monitor.Bounds.Y + (int)Math.Round(yDip * scale));

    private void TrackWindow(IScreenshotWindow window)
    {
        lock (_windows)
        {
            _windows.Add(window);
        }
    }

    private void UntrackWindow(IScreenshotWindow window)
    {
        lock (_windows)
        {
            _windows.Remove(window);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        IScreenshotWindow[] windows;
        lock (_windows)
        {
            windows = _windows.ToArray();
            _windows.Clear();
        }

        var dispatcher = _dispatcher;
        if (windows.Length > 0 && dispatcher is not null)
        {
            // 同步等待 UI 线程真正关闭窗口，确保加载上下文回收前不再残留插件窗口。
            // Wait for the UI thread to really close the windows so no plugin window survives the load-context reclaim.
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.Post(() =>
            {
                try
                {
                    foreach (var window in windows)
                    {
                        window.Close();
                    }
                }
                finally
                {
                    closed.TrySetResult();
                }
            });

            try
            {
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _log.Warn("关闭截图窗口超时，宿主回收时可能延迟释放。");
            }
        }

        // 取消令牌源不主动释放：后台任务可能仍持有 token，宿主会在回收加载上下文时一并释放托管对象。
        // The token source is not disposed: background work may still hold the token, and the host reclaims the load context afterwards.
        _dispatcher = null;
    }
}
